using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 原生 Direct3D11 / DXGI blittable 结构体、P/Invoke 与纯 vtable 调用封装（零第三方依赖）。
/// </summary>
internal static unsafe partial class D3D11Interop
{
    public const uint DxgiFormatB8G8R8A8UNorm = 87u;
    public const uint D3DDriverTypeHardware = 1u;
    public const uint D3DDriverTypeWarp = 5u;
    public const uint D3D11CreateDeviceBgraSupport = 0x20u;
    public const uint D3D11SdkVersion = 7u;
    public const uint D3D11UsageStaging = 3u;
    public const uint D3D11CpuAccessRead = 0x00020000u;
    public const uint D3D11MapRead = 1u;

    public static readonly Guid IidIDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    public static readonly Guid IidID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    public static readonly Guid IidID3D10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11SampleDesc
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11Texture2DDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public D3D11SampleDesc SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11Box
    {
        public uint Left;
        public uint Top;
        public uint Front;
        public uint Right;
        public uint Bottom;
        public uint Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11MappedSubresource
    {
        public nint DataPointer;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DxgiAdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public Luid AdapterLuid;
        public uint Flags;
    }

    [LibraryImport("d3d11.dll")]
    public static partial int D3D11CreateDevice(
        nint pAdapter,
        uint driverType,
        nint software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);

    [LibraryImport("d3d11.dll")]
    public static partial int CreateDirect3D11DeviceFromDXGIDevice(
        nint dxgiDevice,
        out nint graphicsDevice);

    public static int CreateDeviceWithWarpFallback(out nint devicePtr, out nint contextPtr)
    {
        uint* levels = stackalloc uint[4];
        levels[0] = 0xb100u; // D3D_FEATURE_LEVEL_11_1
        levels[1] = 0xb000u; // D3D_FEATURE_LEVEL_11_0
        levels[2] = 0xa100u; // D3D_FEATURE_LEVEL_10_1
        levels[3] = 0xa000u; // D3D_FEATURE_LEVEL_10_0

        int hr = D3D11CreateDevice(
            pAdapter: nint.Zero,
            driverType: D3DDriverTypeHardware,
            software: nint.Zero,
            flags: D3D11CreateDeviceBgraSupport,
            pFeatureLevels: levels,
            featureLevels: 4,
            sdkVersion: D3D11SdkVersion,
            out devicePtr,
            out _,
            out contextPtr);

        if (hr < 0)
        {
            hr = D3D11CreateDevice(
                pAdapter: nint.Zero,
                driverType: D3DDriverTypeWarp,
                software: nint.Zero,
                flags: D3D11CreateDeviceBgraSupport,
                pFeatureLevels: levels,
                featureLevels: 4,
                sdkVersion: D3D11SdkVersion,
                out devicePtr,
                out _,
                out contextPtr);
        }

        if (hr >= 0)
        {
            MediaResourceTracker.OnD3D11ObjectAcquired(); // device
            MediaResourceTracker.OnD3D11ObjectAcquired(); // immediate context
        }

        return hr;
    }

    public static void TryEnableMultithreadProtection(nint d3d11DevicePtr)
    {
        if (d3d11DevicePtr == nint.Zero)
        {
            return;
        }

        int hr = ComInteropHelper.QueryInterface(d3d11DevicePtr, IidID3D10Multithread, out nint mtPtr);
        if (hr < 0 || mtPtr == nint.Zero)
        {
            return;
        }

        MediaResourceTracker.OnD3D11ObjectAcquired();
        try
        {
            nint* vtable = *(nint**)mtPtr;
            delegate* unmanaged[Stdcall]<nint, int, int> setProtected =
                (delegate* unmanaged[Stdcall]<nint, int, int>)vtable[5];
            _ = setProtected(mtPtr, 1);
        }
        finally
        {
            ComInteropHelper.ReleaseD3D11(ref mtPtr);
        }
    }

    public static int DeviceCreateTexture2D(
        nint devicePtr,
        ref D3D11Texture2DDesc desc,
        out nint texturePtr)
    {
        nint* vtable = *(nint**)devicePtr;
        delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, nint, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, nint, nint*, int>)vtable[5];

        nint output = nint.Zero;
        int hr;
        fixed (D3D11Texture2DDesc* descPtr = &desc)
        {
            hr = fn(devicePtr, descPtr, nint.Zero, &output);
        }

        if (hr >= 0 && output != nint.Zero)
        {
            MediaResourceTracker.OnD3D11ObjectAcquired();
            texturePtr = output;
        }
        else
        {
            texturePtr = nint.Zero;
        }

        return hr;
    }

    public static void ContextCopySubresourceRegion(
        nint contextPtr,
        nint dstResource,
        uint dstSubresource,
        uint dstX,
        uint dstY,
        uint dstZ,
        nint srcResource,
        uint srcSubresource,
        ref D3D11Box srcBox)
    {
        nint* vtable = *(nint**)contextPtr;
        delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, D3D11Box*, void> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, D3D11Box*, void>)vtable[46];
        fixed (D3D11Box* boxPtr = &srcBox)
        {
            fn(contextPtr, dstResource, dstSubresource, dstX, dstY, dstZ, srcResource, srcSubresource, boxPtr);
        }
    }

    public static int ContextMap(
        nint contextPtr,
        nint resourcePtr,
        uint subresource,
        uint mapType,
        uint mapFlags,
        out D3D11MappedSubresource mapped)
    {
        nint* vtable = *(nint**)contextPtr;
        delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, D3D11MappedSubresource*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, D3D11MappedSubresource*, int>)vtable[14];
        D3D11MappedSubresource result = default;
        int hr = fn(contextPtr, resourcePtr, subresource, mapType, mapFlags, &result);
        mapped = result;
        return hr;
    }

    public static void ContextUnmap(nint contextPtr, nint resourcePtr, uint subresource)
    {
        nint* vtable = *(nint**)contextPtr;
        delegate* unmanaged[Stdcall]<nint, nint, uint, void> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, uint, void>)vtable[15];
        fn(contextPtr, resourcePtr, subresource);
    }

    public static void Texture2DGetDesc(nint texturePtr, out D3D11Texture2DDesc desc)
    {
        nint* vtable = *(nint**)texturePtr;
        delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, void> fn =
            (delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, void>)vtable[10];
        D3D11Texture2DDesc result = default;
        fn(texturePtr, &result);
        desc = result;
    }
}
