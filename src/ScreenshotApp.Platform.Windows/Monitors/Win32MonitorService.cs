using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Monitors;

/// <summary>
/// 基于 Win32 EnumDisplayMonitors + GetMonitorInfoW + GetDpiForMonitor 的多屏物理拓扑与 DPI 查询服务。
/// 完整支持混合 DPI 与副屏负坐标拓扑，不作主屏 (0,0) 或单屏假设。
/// </summary>
public sealed class Win32MonitorService : IMonitorService
{
    private const uint DefaultDpi = 96u;

    public unsafe IReadOnlyList<MonitorInfo> GetMonitors()
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        EnumerationContext context = new();
        GCHandle handle = GCHandle.Alloc(context);
        try
        {
            bool succeeded = NativeMethods.EnumDisplayMonitors(
                nint.Zero,
                nint.Zero,
                &EnumMonitorCallback,
                GCHandle.ToIntPtr(handle));

            if (context.CapturedException is not null)
            {
                ExceptionDispatchInfo.Capture(context.CapturedException).Throw();
            }

            if (!succeeded)
            {
                int error = Marshal.GetLastPInvokeError();
                throw new Win32Exception(error, "EnumDisplayMonitors failed.");
            }

            return MonitorTopologyCalculator.NormalizeOrder(context.Monitors);
        }
        finally
        {
            handle.Free();
        }
    }

    public PixelRect GetVirtualScreenBounds()
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        int x = NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen);
        int width = NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen);
        int height = NativeMethods.GetSystemMetrics(NativeMethods.SmCyVirtualScreen);

        if (width > 0 && height > 0)
        {
            return new PixelRect(x, y, width, height);
        }

        return MonitorTopologyCalculator.ComputeVirtualBounds(GetMonitors());
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int EnumMonitorCallback(nint hMonitor, nint hdcMonitor, NativeRect* lprcMonitor, nint dwData)
    {
        GCHandle handle = GCHandle.FromIntPtr(dwData);
        if (handle.Target is not EnumerationContext context)
        {
            return 0;
        }

        try
        {
            MonitorInfoExW info = new()
            {
                Size = (uint)sizeof(MonitorInfoExW)
            };

            if (!NativeMethods.GetMonitorInfoW(hMonitor, &info))
            {
                int error = Marshal.GetLastPInvokeError();
                throw new Win32Exception(error, "GetMonitorInfoW failed.");
            }

            (uint dpiX, uint dpiY) = QueryMonitorDpi(hMonitor);
            string deviceName = info.GetDeviceName();
            PixelRect physicalBounds = info.MonitorBounds.ToPixelRect();
            PixelRect workAreaBounds = info.WorkAreaBounds.ToPixelRect();
            bool isPrimary = (info.Flags & NativeMethods.MonitorInfoPrimaryFlag) != 0;

            context.Monitors.Add(new MonitorInfo(
                deviceName,
                physicalBounds,
                workAreaBounds,
                dpiX,
                dpiY,
                isPrimary));

            return 1;
        }
        catch (Exception ex)
        {
            context.CapturedException = ex;
            return 0;
        }
    }

    private static (uint DpiX, uint DpiY) QueryMonitorDpi(nint hMonitor)
    {
        int hr = NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MdtEffectiveDpi, out uint dpiX, out uint dpiY);
        if (hr == 0 && dpiX > 0 && dpiY > 0)
        {
            return (dpiX, dpiY);
        }

        nint screenDc = NativeMethods.GetDC(nint.Zero);
        if (screenDc != nint.Zero)
        {
            try
            {
                int fallbackX = NativeMethods.GetDeviceCaps(screenDc, NativeMethods.LogPixelsX);
                int fallbackY = NativeMethods.GetDeviceCaps(screenDc, NativeMethods.LogPixelsY);
                uint resolvedX = fallbackX > 0 ? (uint)fallbackX : DefaultDpi;
                uint resolvedY = fallbackY > 0 ? (uint)fallbackY : DefaultDpi;
                return (resolvedX, resolvedY);
            }
            finally
            {
                _ = NativeMethods.ReleaseDC(nint.Zero, screenDc);
            }
        }

        return (DefaultDpi, DefaultDpi);
    }

    private sealed class EnumerationContext
    {
        public List<MonitorInfo> Monitors { get; } = [];

        public Exception? CapturedException { get; set; }
    }
}
