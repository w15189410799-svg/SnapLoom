namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 自定义本地 CLI 动作的标准输出与错误流解码编码模式。
/// </summary>
public enum CustomActionOutputEncoding
{
    Utf8,
    SystemDefault
}

/// <summary>
/// 自定义本地 CLI 动作的执行状态分类。
/// </summary>
public enum CustomActionExecutionStatus
{
    Succeeded,
    NonZeroExit,
    TimedOut,
    ConcurrencyLimitReached,
    ExecutableNotFound,
    StartFailed,
    Cancelled
}

/// <summary>
/// 由执行器按需创建并在子进程退出后确定性清理的临时上下文文件规格（UTF-8 无 BOM）。
/// </summary>
public sealed record CustomActionTempFileSpec(
    string FilePath,
    string Content);

/// <summary>
/// 平台无关的自定义本地 CLI 动作执行请求契约（严禁传单条整串 Shell 命令）。
/// </summary>
public sealed record CustomActionExecutionRequest
{
    public required string Executable { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string>? EnvironmentVariables { get; init; }

    public CustomActionOutputEncoding OutputEncoding { get; init; } = CustomActionOutputEncoding.Utf8;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    public IReadOnlyList<CustomActionTempFileSpec> TempFiles { get; init; } = [];
}

/// <summary>
/// 自定义本地 CLI 动作执行结果（含退出码、截断保护后的 stdout/stderr 及耗时）。
/// </summary>
public sealed record CustomActionExecutionResult
{
    public required CustomActionExecutionStatus Status { get; init; }

    public int? ExitCode { get; init; }

    public string StandardOutput { get; init; } = string.Empty;

    public string StandardError { get; init; } = string.Empty;

    public bool StandardOutputTruncated { get; init; }

    public bool StandardErrorTruncated { get; init; }

    public TimeSpan Elapsed { get; init; }

    public string? ErrorMessage { get; init; }

    public bool Succeeded => Status == CustomActionExecutionStatus.Succeeded && ExitCode == 0;
}

/// <summary>
/// 纯本地自定义 CLI 后处理动作执行器契约（零 Shell、Job Object 进程树清理、并发限流）。
/// </summary>
public interface ICustomActionRunner : IDisposable
{
    Task<CustomActionExecutionResult> RunAsync(
        CustomActionExecutionRequest request,
        CancellationToken cancellationToken = default);
}
