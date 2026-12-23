using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

/// <summary>
/// Windows 10/11 原生 DWM 深色边框、圆角偏好与瞬态磨砂材质辅助封装（零第三方依赖，旧版系统静默降级）。
/// </summary>
public static partial class Win32WindowHelper
{
    /// <summary>
    /// 为窗口启用或关闭 DWM 沉浸式深色模式（兼容 Windows 11 与 Windows 10 1809+，不支持时静默返回 false）。
    /// </summary>
    public static unsafe bool TryApplyImmersiveDarkMode(nint hwnd, bool enabled = true)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        int value = enabled ? 1 : 0;
        try
        {
            int hr = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaUseImmersiveDarkMode, &value, sizeof(int));
            if (hr == 0)
            {
                return true;
            }

            hr = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaUseImmersiveDarkModeBefore20H1, &value, sizeof(int));
            return hr == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 请求 Windows 11 DWM 原生圆角与硬件阴影（Windows 10 下静默返回 false，不抛异常）。
    /// </summary>
    public static unsafe bool TryApplyRoundedCorners(nint hwnd, bool smallRadius = false)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        int preference = smallRadius ? NativeMethods.DwmwcpRoundSmall : NativeMethods.DwmwcpRound;
        try
        {
            return NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaWindowCornerPreference, &preference, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 在 Windows 11 22H2+ (Build 22621+) 上尝试启用原生瞬态亚克力背景（DWMSBT_TRANSIENTWINDOW），
    /// 旧版本系统或不支持时安全返回 false，由调用方维持纯实色深灰背景。
    /// </summary>
    public static unsafe bool TryApplyTransientBackdrop(nint hwnd)
    {
        if (hwnd == nint.Zero ||
            !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) ||
            !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        int backdrop = NativeMethods.DwmsbtTransientWindow;
        try
        {
            return NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaSystemBackdropType, &backdrop, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }
}
