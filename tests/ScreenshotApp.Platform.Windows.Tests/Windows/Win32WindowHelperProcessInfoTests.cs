using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Windows;

public sealed partial class Win32WindowHelperProcessInfoTests
{
    private const uint WsPopup = 0x80000000;

    [Fact]
    public void TryGetWindowProcessName_InvalidOrZeroHandle_ReturnsNullWithoutThrowing()
    {
        Assert.Null(Win32WindowHelper.TryGetWindowProcessName(nint.Zero));
        Assert.Null(Win32WindowHelper.TryGetWindowProcessName(new nint(0x7FFF1234)));
        Assert.False(Win32WindowHelper.IsWindowOwnedByCurrentProcess(nint.Zero));
        Assert.False(Win32WindowHelper.IsWindowOwnedByCurrentProcess(new nint(0x7FFF1234)));
    }

    [Fact]
    public void TryGetWindowProcessName_RealCurrentProcessWindow_ReturnsExecutableFileNameOnly()
    {
        nint hwnd = CreateWindowExW(
            0,
            "STATIC",
            "SnapLoom_ProcessInfoTestWindow",
            WsPopup,
            0,
            0,
            64,
            64,
            nint.Zero,
            nint.Zero,
            nint.Zero,
            nint.Zero);
        Assert.NotEqual(nint.Zero, hwnd);

        try
        {
            string? processName = Win32WindowHelper.TryGetWindowProcessName(hwnd);

            Assert.True(Win32WindowHelper.IsWindowOwnedByCurrentProcess(hwnd));
            Assert.False(string.IsNullOrWhiteSpace(processName));
            Assert.DoesNotContain('\\', processName);
            Assert.DoesNotContain('/', processName);
            Assert.EndsWith(".exe", processName, StringComparison.OrdinalIgnoreCase);

            string? expectedName = Path.GetFileName(Environment.ProcessPath);
            if (!string.IsNullOrEmpty(expectedName))
            {
                Assert.Equal(expectedName, processName, StringComparer.OrdinalIgnoreCase);
            }
        }
        finally
        {
            _ = DestroyWindow(hwnd);
        }
    }

    [Fact]
    public void TryGetProcessFileNameById_ZeroOrInvalidPid_ReturnsNullAndCurrentPidSucceeds()
    {
        Assert.Null(Win32WindowHelper.TryGetProcessFileNameById(0));
        Assert.Null(Win32WindowHelper.TryGetProcessFileNameById(uint.MaxValue - 3));

        string? currentName = Win32WindowHelper.TryGetProcessFileNameById((uint)Environment.ProcessId);
        Assert.False(string.IsNullOrWhiteSpace(currentName));
        Assert.EndsWith(".exe", currentName, StringComparison.OrdinalIgnoreCase);
    }

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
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
