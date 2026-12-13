namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 录制子进程客户端配置项（默认复用当前主程序同目录可执行文件 + --recorder-worker 参数）。
/// </summary>
public sealed class OutOfProcessRecordingOptions
{
    public const string DefaultWorkerArgument = "--recorder-worker";

    public string? WorkerExecutablePath { get; init; }

    public IReadOnlyList<string>? WorkerArguments { get; init; }

    public TimeSpan GracefulExitTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan CancelExitTimeout { get; init; } = TimeSpan.FromSeconds(3);

    public string ResolveExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(WorkerExecutablePath))
        {
            return WorkerExecutablePath;
        }

        string? currentPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentPath))
        {
            throw new InvalidOperationException("无法解析当前主程序可执行文件路径以启动 --recorder-worker。");
        }

        return currentPath;
    }

    public IReadOnlyList<string> ResolveArguments()
    {
        return WorkerArguments is { Count: > 0 }
            ? WorkerArguments
            : [DefaultWorkerArgument];
    }
}
