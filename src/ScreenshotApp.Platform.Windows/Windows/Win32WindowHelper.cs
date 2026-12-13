using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

/// <summary>
/// 底层 Win32 光标物理坐标读取、前景窗焦点保存/恢复与覆盖窗物理置顶定位辅助。
/// </summary>
public static partial class Win32WindowHelper
{
    public static bool TryGetPhysicalCursorPosition(out int physicalX, out int physicalY)
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        if (NativeMethods.GetCursorPos(out NativePoint pt))
        {
            physicalX = pt.X;
            physicalY = pt.Y;
            return true;
        }

        physicalX = 0;
        physicalY = 0;
        return false;
    }

    public static bool TrySetPhysicalCursorPosition(int physicalX, int physicalY)
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        return NativeMethods.SetCursorPos(physicalX, physicalY);
    }

    public static nint GetForegroundWindowHandle()
    {
        return NativeMethods.GetForegroundWindow();
    }

    /// <summary>
    /// 一次性读取指定窗口句柄的标题文本（不发送 WM_GETTEXT 跨进程消息，无挂起死锁风险，严禁后台轮询）。
    /// </summary>
    public static unsafe bool TryGetWindowTitle(nint hwnd, out string title, int maxChars = 512)
    {
        title = string.Empty;
        if (hwnd == nint.Zero || maxChars <= 0 || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        int rawLength = NativeMethods.GetWindowTextLengthW(hwnd);
        if (rawLength <= 0)
        {
            return false;
        }

        int bufferLength = Math.Min(rawLength, maxChars) + 1;
        char[] buffer = new char[bufferLength];
        fixed (char* ptr = buffer)
        {
            int copied = NativeMethods.GetWindowTextW(hwnd, ptr, bufferLength);
            if (copied <= 0)
            {
                return false;
            }

            title = new string(buffer, 0, Math.Min(copied, bufferLength - 1));
            return true;
        }
    }

    public static bool TryRestoreForegroundWindow(nint hwnd)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
        {
            return false;
        }

        return NativeMethods.SetForegroundWindow(hwnd);
    }

    public static bool TryGetWindowPhysicalRect(nint hwnd, out PixelRect rect)
    {
        if (hwnd == nint.Zero)
        {
            rect = PixelRect.Empty;
            return false;
        }

        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        if (NativeMethods.GetWindowRect(hwnd, out NativeRect nativeRect))
        {
            rect = nativeRect.ToPixelRect();
            return !rect.IsEmpty;
        }

        rect = PixelRect.Empty;
        return false;
    }

    /// <summary>
    /// 在隐藏状态下预先将窗口移至目标显示器物理边界，确保首次显示前即进入正确的 PerMonitorV2 DPI 上下文且无跨屏闪烁。
    /// </summary>
    public static bool PositionWindowHidden(nint hwnd, PixelRect physicalBounds)
    {
        if (hwnd == nint.Zero || physicalBounds.IsEmpty)
        {
            return false;
        }

        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        return NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopmost,
            physicalBounds.X,
            physicalBounds.Y,
            physicalBounds.Width,
            physicalBounds.Height,
            NativeMethods.SwpNoActivate);
    }

    /// <summary>
    /// 按真实物理像素更新窗口位置与尺寸，同时严格保持当前可见性、Z-order 与焦点状态（不发送 SWP_SHOWWINDOW）。
    /// </summary>
    public static bool SetPhysicalBoundsPreservingVisibility(nint hwnd, PixelRect physicalBounds)
    {
        if (hwnd == nint.Zero || physicalBounds.IsEmpty)
        {
            return false;
        }

        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        return NativeMethods.SetWindowPos(
            hwnd,
            nint.Zero,
            physicalBounds.X,
            physicalBounds.Y,
            physicalBounds.Width,
            physicalBounds.Height,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    /// <summary>
    /// 直接按真实物理像素定位窗口并置顶（盖住任务栏与普通顶置窗），完整支持负坐标副屏与混合 DPI。
    /// </summary>
    public static bool SetTopmostPhysicalBounds(nint hwnd, PixelRect physicalBounds, bool activate)
    {
        if (hwnd == nint.Zero || physicalBounds.IsEmpty)
        {
            return false;
        }

        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        uint flags = NativeMethods.SwpShowWindow;
        if (!activate)
        {
            flags |= NativeMethods.SwpNoActivate;
        }

        bool moved = NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopmost,
            physicalBounds.X,
            physicalBounds.Y,
            physicalBounds.Width,
            physicalBounds.Height,
            flags);

        if (activate)
        {
            _ = NativeMethods.SetForegroundWindow(hwnd);
        }

        return moved;
    }

    /// <summary>
    /// 为截屏覆盖窗附加 WS_EX_TOOLWINDOW 样式，避免其出现在 Alt+Tab 窗口切换列表中。
    /// </summary>
    public static void ApplyOverlayToolWindowStyle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        nint exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        nint updated = exStyle | (nint)NativeMethods.WsExToolWindow;
        if (updated != exStyle)
        {
            _ = NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, updated);
            _ = NativeMethods.SetWindowPos(
                hwnd,
                nint.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged);
        }
    }

    /// <summary>
    /// 为悬浮队列胶囊附加 WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE 样式，确保既不出现在 Alt+Tab 列表，
    /// 也在点击或拖动时绝不抢占当前前台窗口焦点。
    /// </summary>
    public static void ApplyNoActivateToolWindowStyle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        nint exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        nint updated = exStyle | (nint)NativeMethods.WsExToolWindow | (nint)NativeMethods.WsExNoActivate;
        if (updated != exStyle)
        {
            _ = NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, updated);
            _ = NativeMethods.SetWindowPos(
                hwnd,
                nint.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged);
        }
    }

    /// <summary>
    /// 检查窗口当前扩展样式是否同时包含 WS_EX_TOOLWINDOW 与 WS_EX_NOACTIVATE。
    /// </summary>
    public static bool HasNoActivateToolWindowStyle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        nint exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        nint expected = (nint)(NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate);
        return (exStyle & expected) == expected;
    }

    /// <summary>
    /// 判断窗口消息是否为 WM_MOUSEACTIVATE，供悬浮胶囊 HwndSource 钩子返回 MA_NOACTIVATE 拦截点击激活。
    /// </summary>
    public static bool TryHandleNoActivateMessage(int msg, out nint result)
    {
        if ((uint)msg == NativeMethods.WmMouseActivate)
        {
            result = new nint(NativeMethods.MaNoActivate);
            return true;
        }

        result = nint.Zero;
        return false;
    }

    /// <summary>
    /// 为滚动长截图镂空高亮框附加 WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE，
    /// 确保滚轮、拖拽滚动条与鼠标点击 100% 穿透至下层目标窗口且绝不抢占焦点。
    /// </summary>
    public static void ApplyClickThroughLayeredNoActivateToolWindowStyle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        nint exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        nint required = (nint)(NativeMethods.WsExTransparent | NativeMethods.WsExLayered | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate);
        nint updated = exStyle | required;
        if (updated != exStyle)
        {
            _ = NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, updated);
            _ = NativeMethods.SetWindowPos(
                hwnd,
                nint.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpFrameChanged);
        }
    }

    /// <summary>
    /// 检查窗口当前扩展样式是否同时包含 WS_EX_TRANSPARENT、WS_EX_LAYERED、WS_EX_TOOLWINDOW 与 WS_EX_NOACTIVATE。
    /// </summary>
    public static bool HasClickThroughLayeredNoActivateToolWindowStyle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        nint exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        nint expected = (nint)(NativeMethods.WsExTransparent | NativeMethods.WsExLayered | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate);
        return (exStyle & expected) == expected;
    }

    /// <summary>
    /// 为镂空穿透框窗拦截 WM_NCHITTEST（返回 HTTRANSPARENT）与 WM_MOUSEACTIVATE（返回 MA_NOACTIVATE），提供双保险鼠标穿透。
    /// </summary>
    public static bool TryHandleClickThroughMessage(int msg, out nint result)
    {
        if ((uint)msg == NativeMethods.WmNcHitTest)
        {
            result = new nint(NativeMethods.HtTransparent);
            return true;
        }

        return TryHandleNoActivateMessage(msg, out result);
    }

    /// <summary>
    /// 仅移动置顶窗口物理左上角坐标（保持窗口当前尺寸、不激活焦点），供非激活悬浮窗拖拽与重定位使用。
    /// </summary>
    public static bool MoveTopmostWindowNoActivate(nint hwnd, int physicalX, int physicalY, bool showWindow = false)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        uint flags = NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        if (showWindow)
        {
            flags |= NativeMethods.SwpShowWindow;
        }

        return NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopmost,
            physicalX,
            physicalY,
            0,
            0,
            flags);
    }

    /// <summary>
    /// 请求 DWM 将窗口从 GDI BitBlt / WGC 桌面抓屏画面中排除（Windows 10 2004+ / Windows 11），
    /// 保持桌面可见性与鼠标交互不受影响；旧系统不支持时安全返回 false。
    /// </summary>
    public static bool TrySetExcludeFromCapture(nint hwnd)
    {
        return TrySetExcludeFromCapture(hwnd, exclude: true);
    }

    /// <summary>
    /// 设置或取消窗口的抓屏排除属性（WDA_EXCLUDEFROMCAPTURE = 0x11 / WDA_NONE = 0x00）；
    /// 对无效句柄或旧系统安全返回 false，不抛异常。
    /// </summary>
    public static bool TrySetExcludeFromCapture(nint hwnd, bool exclude)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        uint affinity = exclude
            ? NativeMethods.WdaExcludeFromCapture
            : NativeMethods.WdaNone;
        return NativeMethods.SetWindowDisplayAffinity(hwnd, affinity);
    }

    /// <summary>
    /// 检查窗口当前是否已生效 WDA_EXCLUDEFROMCAPTURE 抓屏排除属性。
    /// </summary>
    public static bool IsExcludedFromCapture(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        return NativeMethods.GetWindowDisplayAffinity(hwnd, out uint affinity)
            && affinity == NativeMethods.WdaExcludeFromCapture;
    }

    /// <summary>
    /// 等待 DWM 完成当前帧合成（用于在抓屏前隐藏悬浮队列胶囊后杜绝残影被截入画面）。
    /// </summary>
    public static void FlushDwmComposition()
    {
        try
        {
            _ = NativeMethods.DwmFlush();
        }
        catch
        {
            // 非 DWM 桌面或无头测试环境下安全忽略。
        }
    }
}
