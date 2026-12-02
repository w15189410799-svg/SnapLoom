using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

/// <summary>
/// 贴图窗当前 Win32 分层样式与鼠标穿透状态快照（用于单测验证与运行态诊断）。
/// </summary>
public readonly record struct PinWindowLayeredState(
    bool IsLayered,
    bool IsClickThrough,
    bool IsNoActivate,
    byte Alpha);

/// <summary>
/// 基于原生 Win32 WS_EX_LAYERED + SetLayeredWindowAttributes(LWA_ALPHA) 与 WS_EX_TRANSPARENT / WS_EX_NOACTIVATE
/// 实现零 WPF AllowsTransparency 税的贴图透明度调节与鼠标穿透控制。
/// </summary>
public static partial class Win32WindowHelper
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeStyleStruct
    {
        public uint StyleOld;
        public uint StyleNew;
    }

    private const uint PinLayeredManagedMask =
        NativeMethods.WsExLayered |
        NativeMethods.WsExTransparent |
        NativeMethods.WsExNoActivate;

    /// <summary>
    /// 在 WPF Window（AllowsTransparency="False"）的 HwndSource 钩子中处理 WM_STYLECHANGING(GWL_EXSTYLE)：
    /// WPF 内部 HwndTarget 在 UsesPerPixelOpacity=false 时会从 STYLESTRUCT.styleNew 中剥离 WS_EX_LAYERED；
    /// 当贴图窗需要原生 LWA_ALPHA 透明度或鼠标穿透时，在此提前放行并锁定所需扩展样式位，确保硬件加速表面不受破坏。
    /// </summary>
    public static unsafe bool TryHandlePinLayeredStyleMessage(
        int msg,
        nint wParam,
        nint lParam,
        bool requireLayered,
        bool clickThrough,
        out nint result)
    {
        if (requireLayered &&
            (uint)msg == NativeMethods.WmStyleChanging &&
            wParam == new nint(NativeMethods.GwlExStyle) &&
            lParam != nint.Zero)
        {
            NativeStyleStruct* styleStruct = (NativeStyleStruct*)lParam;
            uint desired = (styleStruct->StyleNew & ~PinLayeredManagedMask) | NativeMethods.WsExLayered;
            if (clickThrough)
            {
                desired |= NativeMethods.WsExTransparent | NativeMethods.WsExNoActivate;
            }

            styleStruct->StyleNew = desired;
            result = nint.Zero;
            return true;
        }

        result = nint.Zero;
        return false;
    }

    /// <summary>
    /// 按目标 alpha 字节（0..255）与穿透标志原子更新贴图窗扩展样式与分层透明度：
    /// - 当 alphaByte == 255 且 !clickThrough 时，主动清除 WS_EX_LAYERED / WS_EX_TRANSPARENT / WS_EX_NOACTIVATE（零分层开销）；
    /// - 当 alphaByte &lt; 255 或 clickThrough 时，启用 WS_EX_LAYERED、按需开关 WS_EX_TRANSPARENT | WS_EX_NOACTIVATE，
    ///   并调用 SetLayeredWindowAttributes(LWA_ALPHA)。
    /// </summary>
    public static bool ApplyPinOpacityAndClickThrough(nint hwnd, byte alphaByte, bool clickThrough)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return false;
        }

        nint currentExStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        bool wasLayered = (currentExStyle & (nint)NativeMethods.WsExLayered) != 0;
        bool needsLayered = alphaByte < 255 || clickThrough;

        if (!needsLayered)
        {
            nint clearedExStyle = currentExStyle & ~(nint)PinLayeredManagedMask;
            if (clearedExStyle != currentExStyle)
            {
                _ = NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, clearedExStyle);
                _ = NativeMethods.SetWindowPos(
                    hwnd,
                    nint.Zero,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SwpNoMove |
                    NativeMethods.SwpNoSize |
                    NativeMethods.SwpNoZOrder |
                    NativeMethods.SwpNoActivate |
                    NativeMethods.SwpFrameChanged);

                if (wasLayered)
                {
                    // 按 Win32 分层窗口卸载规范触发非擦除重绘，避免切换回普通硬件重定向表面时出现瞬时残影。
                    _ = NativeMethods.RedrawWindow(
                        hwnd,
                        nint.Zero,
                        nint.Zero,
                        NativeMethods.RdwInvalidate |
                        NativeMethods.RdwFrame |
                        NativeMethods.RdwUpdateNow |
                        NativeMethods.RdwAllChildren);
                }
            }

            return true;
        }

        nint targetExStyle = (currentExStyle & ~(nint)PinLayeredManagedMask) | (nint)NativeMethods.WsExLayered;
        if (clickThrough)
        {
            targetExStyle |= (nint)(NativeMethods.WsExTransparent | NativeMethods.WsExNoActivate);
        }

        bool styleChanged = targetExStyle != currentExStyle;
        if (styleChanged)
        {
            _ = NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, targetExStyle);
        }

        bool applied = NativeMethods.SetLayeredWindowAttributes(hwnd, 0u, alphaByte, NativeMethods.LwaAlpha);

        if (styleChanged)
        {
            _ = NativeMethods.SetWindowPos(
                hwnd,
                nint.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove |
                NativeMethods.SwpNoSize |
                NativeMethods.SwpNoZOrder |
                NativeMethods.SwpNoActivate |
                NativeMethods.SwpFrameChanged);
        }

        return applied;
    }

    /// <summary>
    /// 读取真实 HWND 当前分层样式位、鼠标穿透位与 LWA_ALPHA 不透明度。
    /// </summary>
    public static bool TryGetPinLayeredState(nint hwnd, out PinWindowLayeredState state)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            state = default;
            return false;
        }

        nint exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        bool isLayered = (exStyle & (nint)NativeMethods.WsExLayered) != 0;
        bool isClickThrough = (exStyle & (nint)NativeMethods.WsExTransparent) != 0;
        bool isNoActivate = (exStyle & (nint)NativeMethods.WsExNoActivate) != 0;

        byte alpha = 255;
        if (isLayered &&
            NativeMethods.GetLayeredWindowAttributes(hwnd, out _, out byte observedAlpha, out uint flags) &&
            (flags & NativeMethods.LwaAlpha) != 0)
        {
            alpha = observedAlpha;
        }

        state = new PinWindowLayeredState(isLayered, isClickThrough, isNoActivate, alpha);
        return true;
    }
}
