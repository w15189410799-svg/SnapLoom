using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ScreenshotApp.Platform.Windows.Recording;

internal readonly record struct MonitorSurfaceInfo(nint HMonitor, PixelRect Bounds);

internal readonly record struct ResolvedMonitorCrop(
    nint HMonitor,
    PixelRect MonitorBounds,
    int CropX,
    int CropY,
    int Width,
    int Height);

/// <summary>
/// Windows.Graphics.Capture 原生 COM/WinRT 互操作封装：
/// - CreateForMonitor（脱离 picker 对话框）；
/// - 零 TFM 升级通过 QI(IGraphicsCaptureSession3) 抑制 Win11 黄框（Win10 返回 E_NOINTERFACE 时静默降级）；
/// - 通过 IDirect3DDxgiInterfaceAccess 提取 ID3D11Texture2D 并纳入 MediaResourceTracker 计数；
/// - 多屏物理选区重叠解析与偶数尺寸对齐。
/// </summary>
internal static unsafe partial class WgcInterop
{
    private const string GraphicsCaptureItemClassName = "Windows.Graphics.Capture.GraphicsCaptureItem";

    public static readonly Guid IidIGraphicsCaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    public static readonly Guid IidIGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    public static readonly Guid IidIGraphicsCaptureSession3 = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");
    public static readonly Guid IidIDirect3DDxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");

    [LibraryImport("combase.dll")]
    private static partial int WindowsCreateString(char* sourceString, uint length, out nint hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint hstring);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint activatableClassId, Guid* iid, out nint factory);

    public static int CreateCaptureItemForMonitor(nint hMonitor, out GraphicsCaptureItem? item)
    {
        item = null;
        if (hMonitor == nint.Zero)
        {
            return ComInteropHelper.HResultInvalidArg;
        }

        nint classId = nint.Zero;
        nint factoryPtr = nint.Zero;
        nint itemPtr = nint.Zero;

        try
        {
            fixed (char* namePtr = GraphicsCaptureItemClassName)
            {
                int strHr = WindowsCreateString(namePtr, (uint)GraphicsCaptureItemClassName.Length, out classId);
                if (strHr < 0)
                {
                    return strHr;
                }
            }

            Guid interopIid = IidIGraphicsCaptureItemInterop;
            int factoryHr = RoGetActivationFactory(classId, &interopIid, out factoryPtr);
            if (factoryHr < 0 || factoryPtr == nint.Zero)
            {
                return factoryHr < 0 ? factoryHr : ComInteropHelper.HResultNoInterface;
            }

            MediaResourceTracker.OnWgcSessionAcquired();

            nint* vtable = *(nint**)factoryPtr;
            delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int> createForMonitor =
                (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)vtable[4];

            Guid itemIid = IidIGraphicsCaptureItem;
            int createHr = createForMonitor(factoryPtr, hMonitor, &itemIid, &itemPtr);
            if (createHr < 0 || itemPtr == nint.Zero)
            {
                return createHr < 0 ? createHr : ComInteropHelper.HResultInvalidArg;
            }

            MediaResourceTracker.OnWgcSessionAcquired();
            item = GraphicsCaptureItem.FromAbi(itemPtr);
            return ComInteropHelper.HResultOk;
        }
        finally
        {
            ComInteropHelper.ReleaseWgc(ref itemPtr);
            ComInteropHelper.ReleaseWgc(ref factoryPtr);
            if (classId != nint.Zero)
            {
                _ = WindowsDeleteString(classId);
            }
        }
    }

    public static bool TryDisableCaptureBorder(GraphicsCaptureSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        nint session3Ptr = nint.Zero;

        try
        {
            nint sessionAbi = ((IWinRTObject)session).NativeObject.ThisPtr;
            int qiHr = ComInteropHelper.QueryInterface(sessionAbi, IidIGraphicsCaptureSession3, out session3Ptr);
            GC.KeepAlive(session);

            if (qiHr < 0 || session3Ptr == nint.Zero)
            {
                return false;
            }

            MediaResourceTracker.OnWgcSessionAcquired();
            nint* vtable = *(nint**)session3Ptr;
            delegate* unmanaged[Stdcall]<nint, byte, int> putIsBorderRequired =
                (delegate* unmanaged[Stdcall]<nint, byte, int>)vtable[7];
            int hr = putIsBorderRequired(session3Ptr, 0);
            return hr >= 0;
        }
        finally
        {
            ComInteropHelper.ReleaseWgc(ref session3Ptr);
        }
    }

    public static int ExtractD3D11TextureFromSurface(IDirect3DSurface surface, out nint texturePtr)
    {
        texturePtr = nint.Zero;
        nint accessPtr = nint.Zero;

        try
        {
            nint surfaceAbi = ((IWinRTObject)surface).NativeObject.ThisPtr;
            int qiHr = ComInteropHelper.QueryInterface(surfaceAbi, IidIDirect3DDxgiInterfaceAccess, out accessPtr);
            GC.KeepAlive(surface);

            if (qiHr < 0 || accessPtr == nint.Zero)
            {
                return qiHr < 0 ? qiHr : ComInteropHelper.HResultNoInterface;
            }

            MediaResourceTracker.OnDxgiObjectAcquired();
            nint* vtable = *(nint**)accessPtr;
            delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int> getInterface =
                (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtable[3];

            Guid texIid = D3D11Interop.IidID3D11Texture2D;
            nint rawTex = nint.Zero;
            int hr = getInterface(accessPtr, &texIid, &rawTex);
            if (hr >= 0 && rawTex != nint.Zero)
            {
                MediaResourceTracker.OnD3D11ObjectAcquired();
                texturePtr = rawTex;
            }

            return hr;
        }
        finally
        {
            ComInteropHelper.ReleaseDxgi(ref accessPtr);
        }
    }

    public static IReadOnlyList<MonitorSurfaceInfo> EnumerateMonitorSurfaces()
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        List<MonitorSurfaceInfo> monitors = [];
        GCHandle handle = GCHandle.Alloc(monitors);
        try
        {
            _ = NativeMethods.EnumDisplayMonitors(
                nint.Zero,
                nint.Zero,
                &EnumMonitorSurfaceCallback,
                GCHandle.ToIntPtr(handle));
            return monitors;
        }
        finally
        {
            handle.Free();
        }
    }

    public static bool TryResolveMonitorCrop(
        RecordingRegion requested,
        IReadOnlyList<MonitorSurfaceInfo> monitors,
        out ResolvedMonitorCrop resolved)
    {
        resolved = default;
        if (!requested.IsValid || monitors.Count == 0)
        {
            return false;
        }

        RecordingRegion aligned = requested.AlignEvenForVideo();
        long reqLeft = aligned.Left;
        long reqTop = aligned.Top;
        long reqRight = reqLeft + aligned.Width;
        long reqBottom = reqTop + aligned.Height;

        long bestArea = 0;
        MonitorSurfaceInfo bestMonitor = default;
        long bestOverlapLeft = 0;
        long bestOverlapTop = 0;
        long bestOverlapRight = 0;
        long bestOverlapBottom = 0;

        for (int i = 0; i < monitors.Count; i++)
        {
            MonitorSurfaceInfo mon = monitors[i];
            if (mon.HMonitor == nint.Zero || mon.Bounds.IsEmpty)
            {
                continue;
            }

            long overlapLeft = Math.Max(reqLeft, mon.Bounds.X);
            long overlapTop = Math.Max(reqTop, mon.Bounds.Y);
            long overlapRight = Math.Min(reqRight, (long)mon.Bounds.X + mon.Bounds.Width);
            long overlapBottom = Math.Min(reqBottom, (long)mon.Bounds.Y + mon.Bounds.Height);

            long overlapW = overlapRight - overlapLeft;
            long overlapH = overlapBottom - overlapTop;
            if (overlapW <= 0 || overlapH <= 0)
            {
                continue;
            }

            long area = overlapW * overlapH;
            if (area > bestArea)
            {
                bestArea = area;
                bestMonitor = mon;
                bestOverlapLeft = overlapLeft;
                bestOverlapTop = overlapTop;
                bestOverlapRight = overlapRight;
                bestOverlapBottom = overlapBottom;
            }
        }

        if (bestArea <= 0)
        {
            return false;
        }

        int finalWidth = (int)(bestOverlapRight - bestOverlapLeft) & ~1;
        int finalHeight = (int)(bestOverlapBottom - bestOverlapTop) & ~1;
        if (finalWidth < 2 || finalHeight < 2)
        {
            return false;
        }

        int cropX = (int)(bestOverlapLeft - bestMonitor.Bounds.X);
        int cropY = (int)(bestOverlapTop - bestMonitor.Bounds.Y);
        if (cropX < 0 || cropY < 0
            || cropX + finalWidth > bestMonitor.Bounds.Width
            || cropY + finalHeight > bestMonitor.Bounds.Height)
        {
            return false;
        }

        resolved = new ResolvedMonitorCrop(
            bestMonitor.HMonitor,
            bestMonitor.Bounds,
            cropX,
            cropY,
            finalWidth,
            finalHeight);
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumMonitorSurfaceCallback(nint hMonitor, nint hdcMonitor, NativeRect* lprcMonitor, nint dwData)
    {
        GCHandle handle = GCHandle.FromIntPtr(dwData);
        if (handle.Target is not List<MonitorSurfaceInfo> list)
        {
            return 0;
        }

        MonitorInfoExW info = new()
        {
            Size = (uint)sizeof(MonitorInfoExW)
        };

        if (NativeMethods.GetMonitorInfoW(hMonitor, &info))
        {
            PixelRect bounds = info.MonitorBounds.ToPixelRect();
            if (!bounds.IsEmpty)
            {
                list.Add(new MonitorSurfaceInfo(hMonitor, bounds));
            }
        }

        return 1;
    }
}
