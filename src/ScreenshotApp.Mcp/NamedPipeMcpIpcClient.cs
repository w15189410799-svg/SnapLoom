using System.IO.Pipes;
using ScreenshotApp.Platform.Abstractions.Mcp;

namespace ScreenshotApp.Mcp;

/// <summary>
/// 短连接 Named Pipe IPC 客户端：每次工具调用独立建连、一问一答后立即释放；
/// 连接失败绝不私自拉起 GUI，而是精准映射为结构化错误码。
/// </summary>
internal sealed class NamedPipeMcpIpcClient : IMcpIpcClient
{
    private readonly string _pipeName;

    public NamedPipeMcpIpcClient(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
    }

    public async Task<McpIpcFrame> SendAsync(
        McpIpcFrame request,
        int connectTimeoutMs,
        TimeSpan readTimeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        int safeConnectTimeoutMs = Math.Clamp(connectTimeoutMs, 100, 10_000);
        TimeSpan safeReadTimeout = readTimeout > TimeSpan.Zero ? readTimeout : TimeSpan.FromSeconds(5);

        await using NamedPipeClientStream pipe = new(
            serverName: ".",
            pipeName: _pipeName,
            direction: PipeDirection.InOut,
            options: PipeOptions.Asynchronous);

        try
        {
            await pipe.ConnectAsync(safeConnectTimeoutMs, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new McpIpcTransportException(
                McpIpcErrorCodes.ElevatedMismatch,
                "Cannot connect to SnapLoom MCP pipe because SnapLoom and the MCP client are running at different Windows privilege levels (Standard vs Administrator).",
                ex);
        }
        catch (TimeoutException ex)
        {
            throw new McpIpcTransportException(
                McpIpcErrorCodes.NotRunningOrDisabled,
                "SnapLoom is not running or its local MCP bridge is disabled. Start SnapLoom and enable the MCP bridge in Settings.",
                ex);
        }
        catch (IOException ex)
        {
            throw new McpIpcTransportException(
                McpIpcErrorCodes.NotRunningOrDisabled,
                "SnapLoom local MCP bridge is unavailable. Ensure SnapLoom is running and MCP bridge is enabled in Settings.",
                ex);
        }

        using CancellationTokenSource readTimeoutCts = new(safeReadTimeout);
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            readTimeoutCts.Token);

        try
        {
            await McpIpcProtocol.WriteFrameAsync(pipe, request, cancellationToken: linkedCts.Token).ConfigureAwait(false);
            McpIpcFrame? response = await McpIpcProtocol.TryReadFrameAsync(pipe, cancellationToken: linkedCts.Token).ConfigureAwait(false);
            if (response is null)
            {
                throw new McpIpcTransportException(
                    McpIpcErrorCodes.NotRunningOrDisabled,
                    "SnapLoom closed the local MCP pipe before sending a response.");
            }

            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (readTimeoutCts.IsCancellationRequested)
        {
            throw new McpIpcTransportException(
                McpIpcErrorCodes.InternalError,
                $"Timed out waiting for SnapLoom response after {(int)Math.Ceiling(safeReadTimeout.TotalSeconds)}s.",
                ex);
        }
        catch (InvalidDataException ex)
        {
            throw new McpIpcTransportException(
                McpIpcErrorCodes.InternalError,
                $"Received malformed MCP IPC frame from SnapLoom: {ex.Message}",
                ex);
        }
        catch (IOException ex)
        {
            throw new McpIpcTransportException(
                McpIpcErrorCodes.NotRunningOrDisabled,
                "Connection to SnapLoom local MCP bridge was interrupted.",
                ex);
        }
    }
}
