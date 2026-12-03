namespace ScreenshotApp.Platform.Abstractions.Mcp;

/// <summary>
/// 本地 MCP Named Pipe IPC 服务端抽象（便于 App 层编排器进行确定性单元测试）。
/// </summary>
public interface IMcpIpcServer : IDisposable
{
    string PipeName { get; }

    bool IsListening { get; }

    void StartListening(Func<McpIpcFrame, CancellationToken, Task<McpIpcFrame>> requestHandler);

    void StopListening();
}

/// <summary>
/// 本地 MCP Named Pipe IPC 短连接客户端抽象（便于 SnapLoom.Mcp 协议分发层单元测试）。
/// </summary>
public interface IMcpIpcClient
{
    Task<McpIpcFrame> SendAsync(
        McpIpcFrame request,
        int connectTimeoutMs,
        TimeSpan readTimeout,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// IPC 传输层异常，携带结构化错误码（如未运行/未开启或权限完整性级别不匹配）。
/// </summary>
public sealed class McpIpcTransportException : Exception
{
    public McpIpcTransportException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
