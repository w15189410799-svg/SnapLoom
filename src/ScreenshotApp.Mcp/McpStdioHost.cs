using System.Collections.Concurrent;

namespace ScreenshotApp.Mcp;

/// <summary>
/// 严格遵循 MCP stdio 规范的循环宿主：
/// - stdout 仅输出 UTF-8 无 BOM 单行 JSON + '\n'；
/// - 诊断日志仅写往 stderr；
/// - 并发分发在途请求以确保 notifications/cancelled 及时生效；
/// - 监听 stdin EOF 后立即取消在途请求并秒退（零孤儿进程）。
/// </summary>
internal sealed class McpStdioHost : IDisposable
{
    private readonly McpJsonRpcDispatcher _dispatcher;
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly TextWriter _errorOutput;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, Task> _activeTasks = new();
    private int _disposed;

    internal int ActiveTaskCount => _activeTasks.Count;

    public McpStdioHost(
        McpJsonRpcDispatcher dispatcher,
        TextReader input,
        TextWriter output,
        TextWriter errorOutput)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errorOutput);

        _dispatcher = dispatcher;
        _input = input;
        _output = output;
        _errorOutput = errorOutput;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int taskIdSequence = 0;

        try
        {
            while (!shutdownCts.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await _input.ReadLineAsync(shutdownCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException ex)
                {
                    WriteDiagnostic($"[SnapLoom.Mcp] stdin read error: {ex.Message}");
                    break;
                }

                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                McpJsonRpcDispatcher.PreparedDispatch prepared = _dispatcher.PrepareMessageLine(line, shutdownCts.Token);
                if (!string.IsNullOrEmpty(prepared.ImmediateResponseJson))
                {
                    await WriteLineAsync(prepared.ImmediateResponseJson, shutdownCts.Token).ConfigureAwait(false);
                    continue;
                }

                if (prepared.AsyncWork is not { } asyncWork)
                {
                    continue;
                }

                int taskId = Interlocked.Increment(ref taskIdSequence);
                Task dispatchTask = Task.Run(async () =>
                {
                    try
                    {
                        string? responseJson = await asyncWork().ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(responseJson))
                        {
                            await WriteLineAsync(responseJson, shutdownCts.Token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Shutdown or client cancellation.
                    }
                    catch (Exception ex)
                    {
                        WriteDiagnostic($"[SnapLoom.Mcp] Unhandled dispatch error: {ex.Message}");
                    }
                    finally
                    {
                        _ = _activeTasks.TryRemove(taskId, out _);
                    }
                }, CancellationToken.None);

                _activeTasks[taskId] = dispatchTask;
                if (dispatchTask.IsCompleted)
                {
                    _ = _activeTasks.TryRemove(taskId, out _);
                }
            }
        }
        finally
        {
            // 先立即取消在途的交互式截屏请求（关闭主进程未确认胶囊），再短暂排空已读入的轻量请求响应，最后强制收尾秒退。
            await _dispatcher.CancelInFlightCaptureRequestsAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);

            Task[] remaining = _activeTasks.Values.ToArray();
            if (remaining.Length > 0 && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.WhenAll(remaining).WaitAsync(TimeSpan.FromMilliseconds(1500), CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // 超出短暂排空窗口则立即强制取消并退出，绝不滞留孤儿进程。
                }
            }

            await _dispatcher.CancelAllInFlightAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            await shutdownCts.CancelAsync().ConfigureAwait(false);

            Task[] stillActive = _activeTasks.Values.ToArray();
            if (stillActive.Length > 0)
            {
                try
                {
                    await Task.WhenAll(stillActive).WaitAsync(TimeSpan.FromMilliseconds(250), CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // 秒退兜底，绝不挂起成孤儿进程。
                }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _writeLock.Dispose();
        }
    }

    private async Task WriteLineAsync(string singleLineJson, CancellationToken cancellationToken)
    {
        // 防御性去除意外换行，严守 MCP stdio 单行 JSON + '\n' 契约。
        string normalized = singleLineJson
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(normalized).ConfigureAwait(false);
            await _output.WriteAsync('\n').ConfigureAwait(false);
            await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void WriteDiagnostic(string message)
    {
        try
        {
            _errorOutput.WriteLine(message);
            _errorOutput.Flush();
        }
        catch
        {
            // Ignore stderr write failures during host shutdown.
        }
    }
}
