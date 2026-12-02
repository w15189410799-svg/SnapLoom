using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Dpi;

/// <summary>
/// 临时将当前线程切换到 PerMonitorV2 DPI 感知上下文，确保 Win32 显示器拓扑与抓屏坐标始终为真实物理像素。
/// </summary>
public ref struct DpiAwarenessScope
{
    private nint _previousContext;

    private DpiAwarenessScope(nint previousContext)
    {
        _previousContext = previousContext;
    }

    public static DpiAwarenessScope EnterPerMonitorV2()
    {
        nint previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        return new DpiAwarenessScope(previous);
    }

    public static bool TrySetProcessPerMonitorV2()
    {
        return NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
    }

    public void Dispose()
    {
        if (_previousContext != nint.Zero)
        {
            NativeMethods.SetThreadDpiAwarenessContext(_previousContext);
            _previousContext = nint.Zero;
        }
    }
}
