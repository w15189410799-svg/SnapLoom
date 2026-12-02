using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Windows;

public sealed partial class Win32WindowHelperNoActivateTests
{
    private const uint WsPopup = 0x80000000;

    [Fact]
    public void TryHandleNoActivateMessage_InterceptsWmMouseActivateWithMaNoActivate()
    {
        const int WmMouseActivate = 0x0021;
        const int MaNoActivate = 3;
        const int WmLButtonDown = 0x0201;

        bool handled = Win32WindowHelper.TryHandleNoActivateMessage(WmMouseActivate, out nint result);
        Assert.True(handled);
        Assert.Equal(new nint(MaNoActivate), result);

        bool otherHandled = Win32WindowHelper.TryHandleNoActivateMessage(WmLButtonDown, out nint otherResult);
        Assert.False(otherHandled);
        Assert.Equal(nint.Zero, otherResult);
    }

    [Fact]
    public void ApplyNoActivateToolWindowStyle_AndMoveTopmostWindowNoActivate_WorkOnRealWin32Hwnd()
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        nint hwnd = CreateWindowExW(
            0,
            "STATIC",
            "ScreenshotApp_NoActivateTest",
            WsPopup,
            100,
            100,
            240,
            120,
            nint.Zero,
            nint.Zero,
            nint.Zero,
            nint.Zero);
        Assert.NotEqual(nint.Zero, hwnd);

        try
        {
            Assert.False(Win32WindowHelper.HasNoActivateToolWindowStyle(hwnd));

            Win32WindowHelper.ApplyNoActivateToolWindowStyle(hwnd);
            Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(hwnd));

            Assert.False(Win32WindowHelper.HasClickThroughLayeredNoActivateToolWindowStyle(hwnd));
            Win32WindowHelper.ApplyClickThroughLayeredNoActivateToolWindowStyle(hwnd);
            Assert.True(Win32WindowHelper.HasClickThroughLayeredNoActivateToolWindowStyle(hwnd));

            Assert.False(Win32WindowHelper.TrySetExcludeFromCapture(nint.Zero));
            Assert.False(Win32WindowHelper.IsExcludedFromCapture(nint.Zero));
            bool excluded = Win32WindowHelper.TrySetExcludeFromCapture(hwnd);
            Assert.Equal(excluded, Win32WindowHelper.IsExcludedFromCapture(hwnd));

            const int targetX = 180;
            const int targetY = 140;
            Assert.True(Win32WindowHelper.MoveTopmostWindowNoActivate(hwnd, targetX, targetY, showWindow: false));
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect actualRect));
            Assert.Equal(targetX, actualRect.X);
            Assert.Equal(targetY, actualRect.Y);
            Assert.Equal(240, actualRect.Width);
            Assert.Equal(120, actualRect.Height);
            Assert.NotEqual(hwnd, Win32WindowHelper.GetForegroundWindowHandle());
        }
        finally
        {
            _ = DestroyWindow(hwnd);
        }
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
}
