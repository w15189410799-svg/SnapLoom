using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Dpi;

public sealed class DpiAwarenessScopeTests
{
    private static readonly nint DpiAwarenessContextUnaware = new(-1);
    private static readonly nint DpiAwarenessContextSystemAware = new(-2);

    [Fact]
    public void EnterPerMonitorV2_SwitchesThreadContextAndRestoresOnDispose()
    {
        nint originalContext = NativeMethods.SetThreadDpiAwarenessContext(DpiAwarenessContextUnaware);
        try
        {
            Assert.True(NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                DpiAwarenessContextUnaware));
            Assert.False(NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2));

            using (DpiAwarenessScope scope = DpiAwarenessScope.EnterPerMonitorV2())
            {
                Assert.True(NativeMethods.AreDpiAwarenessContextsEqual(
                    NativeMethods.GetThreadDpiAwarenessContext(),
                    NativeMethods.DpiAwarenessContextPerMonitorAwareV2));
            }

            Assert.True(NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                DpiAwarenessContextUnaware));
            Assert.False(NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2));
        }
        finally
        {
            if (originalContext != nint.Zero)
            {
                _ = NativeMethods.SetThreadDpiAwarenessContext(originalContext);
            }
        }
    }

    [Fact]
    public void Dispose_CalledTwice_IsIdempotentAndDoesNotCorruptSubsequentContext()
    {
        nint originalContext = NativeMethods.SetThreadDpiAwarenessContext(DpiAwarenessContextUnaware);
        try
        {
            DpiAwarenessScope scope = DpiAwarenessScope.EnterPerMonitorV2();
            Assert.True(NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2));

            scope.Dispose();
            Assert.True(NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                DpiAwarenessContextUnaware));

            _ = NativeMethods.SetThreadDpiAwarenessContext(DpiAwarenessContextSystemAware);
            scope.Dispose();

            Assert.True(NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                DpiAwarenessContextSystemAware));
        }
        finally
        {
            if (originalContext != nint.Zero)
            {
                _ = NativeMethods.SetThreadDpiAwarenessContext(originalContext);
            }
        }
    }
}
