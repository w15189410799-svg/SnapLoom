using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Interop;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Hotkeys;

public sealed class Win32HotkeyServiceTests
{
    private const int VirtualKeyF22 = 0x85;
    private const int VirtualKeyF23 = 0x86;

    [Fact]
    public void Register_ConflictAndUnregisterLifecycle_DetectsConflictAndReleasesCleanly()
    {
        const HotkeyModifiers modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;

        using Win32HotkeyService serviceA = new();
        using Win32HotkeyService serviceB = new();

        using (IDisposable regA = serviceA.Register(modifiers, VirtualKeyF23, static () => { }))
        {
            Assert.Equal(1, serviceA.ActiveCount);

            HotkeyRegistrationException conflict = Assert.Throws<HotkeyRegistrationException>(() =>
                serviceB.Register(modifiers, VirtualKeyF23, static () => { }));

            Assert.True(conflict.IsConflict);
            Assert.Equal(NativeMethods.ErrorHotkeyAlreadyRegistered, conflict.NativeErrorCode);
            Assert.Equal(modifiers, conflict.Modifiers);
            Assert.Equal(VirtualKeyF23, conflict.VirtualKey);
        }

        Assert.Equal(0, serviceA.ActiveCount);

        // 释放后应可重新注册同一热键
        using IDisposable regB = serviceB.Register(modifiers, VirtualKeyF23, static () => { });
        Assert.Equal(1, serviceB.ActiveCount);
    }

    [Fact]
    public void MessageDispatch_WmHotkeyInvokesRegisteredCallback()
    {
        const HotkeyModifiers modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;
        int invoked = 0;

        using Win32HotkeyService service = new();
        using IDisposable reg = service.Register(modifiers, VirtualKeyF23, () => invoked++);

        bool posted = NativeMethods.PostMessageW(service.MessageWindowHandle, NativeMethods.WmHotkey, 1u, nint.Zero);
        Assert.True(posted);

        service.PumpPendingMessages();

        Assert.Equal(1, invoked);
    }

    [Fact]
    public void MessageDispatch_CallbackThrowsException_IsIsolatedAndReportedToHandlerWithoutCrashing()
    {
        const HotkeyModifiers modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;
        List<Exception> captured = [];
        int secondCallbackCount = 0;

        using Win32HotkeyService service = new(ex => captured.Add(ex));
        using IDisposable reg1 = service.Register(modifiers, VirtualKeyF23, static () => throw new InvalidOperationException("boom"));
        using IDisposable reg2 = service.Register(modifiers, VirtualKeyF22, () => secondCallbackCount++);

        Assert.True(NativeMethods.PostMessageW(service.MessageWindowHandle, NativeMethods.WmHotkey, 1u, nint.Zero));
        Assert.True(NativeMethods.PostMessageW(service.MessageWindowHandle, NativeMethods.WmHotkey, 2u, nint.Zero));

        service.PumpPendingMessages();

        Assert.Single(captured);
        Assert.IsType<InvalidOperationException>(captured[0]);
        Assert.Equal("boom", captured[0].Message);
        Assert.Equal(1, secondCallbackCount);
    }

    [Fact]
    public void Dispose_UnregistersAllActiveHotkeysAndBlocksSubsequentRegistration()
    {
        const HotkeyModifiers modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;

        Win32HotkeyService service = new();
        _ = service.Register(modifiers, VirtualKeyF22, static () => { });
        _ = service.Register(modifiers, VirtualKeyF23, static () => { });
        Assert.Equal(2, service.ActiveCount);

        service.Dispose();
        Assert.Equal(0, service.ActiveCount);
        Assert.Throws<ObjectDisposedException>(() => service.Register(modifiers, VirtualKeyF23, static () => { }));

        // 两个热键都必须已被反注册，新服务应可立即重新注册
        using Win32HotkeyService replacement = new();
        using IDisposable r1 = replacement.Register(modifiers, VirtualKeyF22, static () => { });
        using IDisposable r2 = replacement.Register(modifiers, VirtualKeyF23, static () => { });
        Assert.Equal(2, replacement.ActiveCount);
    }

    [Fact]
    public void ToWin32Modifiers_MapsAllFlagsCorrectly()
    {
        uint flags = Win32HotkeyService.ToWin32Modifiers(
            HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Win);

        Assert.Equal(
            NativeMethods.ModAlt | NativeMethods.ModControl | NativeMethods.ModShift | NativeMethods.ModWin,
            flags);
    }
}
