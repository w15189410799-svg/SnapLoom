using System.Diagnostics;
using ScreenshotApp.Platform.Windows.Processes;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// OcrWorker 子进程 Job Object 适配器（底层委托至共用 ChildProcessJobObject，保持既有调用与单测 100% 兼容）。
/// </summary>
internal sealed class OcrWorkerJobObject : IDisposable
{
    private readonly ChildProcessJobObject _inner = new();

    public bool IsDisposed => _inner.IsDisposed;

    internal static int ExtendedLimitInfoStructSize => ChildProcessJobObject.ExtendedLimitInfoStructSize;

    public void AssignProcess(Process process)
    {
        _inner.AssignProcess(process);
    }

    public void Dispose()
    {
        _inner.Dispose();
    }
}
