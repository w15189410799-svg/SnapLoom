using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Windows;

public sealed partial class Win32WindowHelperLayeredOpacityTests
{
    private const uint WsPopup = 0x80000000;
    private const int GwlExStyle = -20;
    private const uint WsExToolWindow = 0x00000080u;

    [Fact]
    public void ApplyPinOpacityAndClickThrough_ZeroHandle_ReturnsFalseSafely()
    {
        Assert.False(Win32WindowHelper.ApplyPinOpacityAndClickThrough(nint.Zero, 180, clickThrough: false));
        Assert.False(Win32WindowHelper.TryGetPinLayeredState(nint.Zero, out _));
    }

    [Fact]
    public unsafe void TryHandlePinLayeredStyleMessage_PreservesLayeredAndClickThroughBitsOnlyWhenRequired()
    {
        const int WmStyleChanging = 0x007C;
        const uint WsExLayered = 0x00080000u;
        const uint WsExTransparent = 0x00000020u;
        const uint WsExNoActivate = 0x08000000u;

        TestStyleStruct style = new()
        {
            StyleOld = WsExToolWindow,
            StyleNew = WsExToolWindow
        };

        // 未启用分层时完全放行，不修改原样式
        bool handledWhenNotRequired = Win32WindowHelper.TryHandlePinLayeredStyleMessage(
            WmStyleChanging,
            new nint(GwlExStyle),
            new nint(&style),
            requireLayered: false,
            clickThrough: false,
            out _);
        Assert.False(handledWhenNotRequired);
        Assert.Equal(WsExToolWindow, style.StyleNew);

        // 需要分层透明度（不穿透）时保留 WS_EX_TOOLWINDOW 与 WS_EX_LAYERED，且不附加穿透/免激活位
        bool handledLayered = Win32WindowHelper.TryHandlePinLayeredStyleMessage(
            WmStyleChanging,
            new nint(GwlExStyle),
            new nint(&style),
            requireLayered: true,
            clickThrough: false,
            out nint layeredResult);
        Assert.True(handledLayered);
        Assert.Equal(nint.Zero, layeredResult);
        Assert.Equal(WsExToolWindow | WsExLayered, style.StyleNew);

        // 开启穿透时同步锁定 WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
        bool handledClickThrough = Win32WindowHelper.TryHandlePinLayeredStyleMessage(
            WmStyleChanging,
            new nint(GwlExStyle),
            new nint(&style),
            requireLayered: true,
            clickThrough: true,
            out _);
        Assert.True(handledClickThrough);
        Assert.Equal(WsExToolWindow | WsExLayered | WsExTransparent | WsExNoActivate, style.StyleNew);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TestStyleStruct
    {
        public uint StyleOld;
        public uint StyleNew;
    }

    [Fact]
    public void ApplyPinOpacityAndClickThrough_TogglesLayeredAlphaClickThroughAndCleansUpOnOpaqueRestore()
    {
        nint hwnd = CreateWindowExW(
            0,
            "STATIC",
            "ScreenshotApp_PinLayeredOpacityTest",
            WsPopup,
            120,
            120,
            200,
            140,
            nint.Zero,
            nint.Zero,
            nint.Zero,
            nint.Zero);
        Assert.NotEqual(nint.Zero, hwnd);

        try
        {
            Win32WindowHelper.ApplyOverlayToolWindowStyle(hwnd);

            // 1. 初始非分层、非穿透、全不透明
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState initial));
            Assert.False(initial.IsLayered);
            Assert.False(initial.IsClickThrough);
            Assert.False(initial.IsNoActivate);
            Assert.Equal((byte)255, initial.Alpha);

            // 2. 调节至 70%（alpha=179）且未穿透：启用 WS_EX_LAYERED，但绝不启用 WS_EX_TRANSPARENT/WS_EX_NOACTIVATE
            Assert.True(Win32WindowHelper.ApplyPinOpacityAndClickThrough(hwnd, alphaByte: 179, clickThrough: false));
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState dimmed));
            Assert.True(dimmed.IsLayered);
            Assert.False(dimmed.IsClickThrough);
            Assert.False(dimmed.IsNoActivate);
            Assert.Equal((byte)179, dimmed.Alpha);
            Assert.True(HasToolWindowFlag(hwnd));

            // 3. 开启鼠标穿透（alpha=191）：同步启用 WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
            Assert.True(Win32WindowHelper.ApplyPinOpacityAndClickThrough(hwnd, alphaByte: 191, clickThrough: true));
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState clickThrough));
            Assert.True(clickThrough.IsLayered);
            Assert.True(clickThrough.IsClickThrough);
            Assert.True(clickThrough.IsNoActivate);
            Assert.Equal((byte)191, clickThrough.Alpha);
            Assert.True(HasToolWindowFlag(hwnd));

            // 4. 关闭穿透但保持 60%（alpha=153）：清除穿透位与免激活位，保留分层透明度
            Assert.True(Win32WindowHelper.ApplyPinOpacityAndClickThrough(hwnd, alphaByte: 153, clickThrough: false));
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState restoredInteractive));
            Assert.True(restoredInteractive.IsLayered);
            Assert.False(restoredInteractive.IsClickThrough);
            Assert.False(restoredInteractive.IsNoActivate);
            Assert.Equal((byte)153, restoredInteractive.Alpha);

            // 5. 恢复 100% 且关闭穿透：主动卸载 WS_EX_LAYERED 恢复零分层开销，并保留 WS_EX_TOOLWINDOW
            Assert.True(Win32WindowHelper.ApplyPinOpacityAndClickThrough(hwnd, alphaByte: 255, clickThrough: false));
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState restoredOpaque));
            Assert.False(restoredOpaque.IsLayered);
            Assert.False(restoredOpaque.IsClickThrough);
            Assert.False(restoredOpaque.IsNoActivate);
            Assert.Equal((byte)255, restoredOpaque.Alpha);
            Assert.True(HasToolWindowFlag(hwnd));
        }
        finally
        {
            _ = DestroyWindow(hwnd);
        }
    }

    private static bool HasToolWindowFlag(nint hwnd)
    {
        nint exStyle = nint.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle) : new nint(GetWindowLong32(hwnd, GwlExStyle));
        return (exStyle & (nint)WsExToolWindow) == (nint)WsExToolWindow;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial int GetWindowLong32(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr64(nint hWnd, int nIndex);
}
