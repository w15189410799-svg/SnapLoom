using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using ScreenshotApp.Platform.Abstractions.Mcp;

namespace ScreenshotApp.Platform.Windows.Mcp;

/// <summary>
/// 基于 NamedPipeServerStreamAcl 的安全本地 MCP IPC 服务端：
/// - 严禁裸用 PipeOptions.CurrentUserOnly，而是显式构造当前用户 SID FullControl + 显式 Deny NetworkSid/AnonymousSid；
/// - 启动时一次性预创建并占满受控固定实例池（首实例附加 PipeOptions.FirstPipeInstance 触发内核防抢注），
///   既确保外部进程可抢注名额严格为 0，又允许长截屏等待期间并发处理查询、Busy 判定与 CancelCaptureRequest；
/// - 仅在显式调用 StartListening 时创建管道与后台监听，未启用时零句柄、零线程、0.00 MB 增量；
/// - 首帧读取强制有界超时，StopListening / Dispose 确定性取消监听、释放全部管道句柄与监听循环，杜绝泄漏。
/// </summary>
public sealed class Win32McpPipeServer : IMcpIpcServer
{
    public const int MaxServerInstances = 4;
    public static readonly TimeSpan DefaultRequestReadTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultResponseDrainTimeout = TimeSpan.FromSeconds(2);

    private const int PipeBufferSize = 64 * 1024;

    private readonly object _lifecycleLock = new();
    private readonly Action<Exception>? _errorHandler;
    private readonly TimeSpan _requestReadTimeout;
    private readonly TimeSpan _responseDrainTimeout;

    private NamedPipeServerStream[]? _serverStreams;
    private CancellationTokenSource? _listenCts;
    private Task[]? _listenLoopTasks;
    private bool _isListening;
    private bool _disposed;

    public Win32McpPipeServer(
        string? pipeName = null,
        Action<Exception>? errorHandler = null,
        TimeSpan? requestReadTimeout = null,
        TimeSpan? responseDrainTimeout = null)
    {
        PipeName = string.IsNullOrWhiteSpace(pipeName)
            ? ResolveDefaultPipeNameForCurrentUser()
            : pipeName.Trim();
        _errorHandler = errorHandler;
        _requestReadTimeout = requestReadTimeout is { } custom && custom > TimeSpan.Zero
            ? custom
            : DefaultRequestReadTimeout;
        _responseDrainTimeout = responseDrainTimeout is { } customDrain && customDrain > TimeSpan.Zero
            ? customDrain
            : DefaultResponseDrainTimeout;
    }

    public string PipeName { get; }

    public bool IsListening
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _isListening && !_disposed;
            }
        }
    }

    internal PipeSecurity? ActivePipeSecurity
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _serverStreams is { Length: > 0 } streams ? streams[0].GetAccessControl() : null;
            }
        }
    }

    public static string ResolveDefaultPipeNameForCurrentUser()
    {
        SecurityIdentifier userSid = ResolveCurrentUserSid();
        return McpPipeNaming.ComputePipeNameForSid(userSid.Value);
    }

    public static SecurityIdentifier ResolveCurrentUserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User
            ?? throw new InvalidOperationException("Failed to resolve current Windows user SID.");
    }

    /// <summary>
    /// 构造同用户 SID 加固的 Named Pipe DACL：
    /// - 显式拒绝 NetworkSid 与 AnonymousSid（阻断远程 SMB 与匿名访问）；
    /// - 仅授予当前用户 SID FullControl，保护 DACL 不继承父规则，且不降级完整性级别。
    /// </summary>
    public static PipeSecurity CreatePipeSecurity(SecurityIdentifier? currentUserSid = null)
    {
        SecurityIdentifier userSid = currentUserSid ?? ResolveCurrentUserSid();
        PipeSecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AnonymousSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(
            userSid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return security;
    }

    public void StartListening(Func<McpIpcFrame, CancellationToken, Task<McpIpcFrame>> requestHandler)
    {
        ArgumentNullException.ThrowIfNull(requestHandler);

        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isListening)
            {
                return;
            }

            PipeSecurity security = CreatePipeSecurity();
            NamedPipeServerStream[] streams = new NamedPipeServerStream[MaxServerInstances];
            int createdCount = 0;
            try
            {
                for (int i = 0; i < MaxServerInstances; i++)
                {
                    PipeOptions options = i == 0
                        ? PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance
                        : PipeOptions.Asynchronous;

                    streams[i] = NamedPipeServerStreamAcl.Create(
                        pipeName: PipeName,
                        direction: PipeDirection.InOut,
                        maxNumberOfServerInstances: MaxServerInstances,
                        transmissionMode: PipeTransmissionMode.Byte,
                        options: options,
                        inBufferSize: PipeBufferSize,
                        outBufferSize: PipeBufferSize,
                        pipeSecurity: security);
                    createdCount++;
                }
            }
            catch
            {
                for (int i = 0; i < createdCount; i++)
                {
                    try
                    {
                        streams[i].Dispose();
                    }
                    catch
                    {
                        // Ignore cleanup error during partial startup rollback.
                    }
                }

                throw;
            }

            CancellationTokenSource cts = new();
            Task[] loopTasks = new Task[MaxServerInstances];
            for (int i = 0; i < MaxServerInstances; i++)
            {
                NamedPipeServerStream instance = streams[i];
                loopTasks[i] = Task.Run(() => RunAcceptLoopAsync(instance, requestHandler, cts.Token), CancellationToken.None);
            }

            _serverStreams = streams;
            _listenCts = cts;
            _isListening = true;
            _listenLoopTasks = loopTasks;
        }
    }

    public void StopListening()
    {
        NamedPipeServerStream[]? streamsToDispose;
        CancellationTokenSource? ctsToDispose;
        Task[]? loopTasks;

        lock (_lifecycleLock)
        {
            if (!_isListening)
            {
                return;
            }

            _isListening = false;
            streamsToDispose = _serverStreams;
            ctsToDispose = _listenCts;
            loopTasks = _listenLoopTasks;
            _serverStreams = null;
            _listenCts = null;
            _listenLoopTasks = null;
        }

        try
        {
            ctsToDispose?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        if (streamsToDispose is not null)
        {
            for (int i = 0; i < streamsToDispose.Length; i++)
            {
                try
                {
                    streamsToDispose[i].Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[McpPipeServer] Dispose pipe error: {ex.Message}");
                }
            }
        }

        // 不在调用方线程（可能是 WPF UI 线程）同步阻塞等待 loopTasks，防止与正在访问 Dispatcher 的请求形成死锁；
        // 管道句柄已在上方同步释放，_listenCts 延迟至所有监听循环退出后异步安全释放，杜绝并发 ObjectDisposedException。
        if (loopTasks is { Length: > 0 })
        {
            _ = Task.WhenAll(loopTasks).ContinueWith(
                static (_, state) =>
                {
                    if (state is CancellationTokenSource cts)
                    {
                        try
                        {
                            cts.Dispose();
                        }
                        catch
                        {
                            // Ignore secondary disposal error.
                        }
                    }
                },
                ctsToDispose,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        else
        {
            ctsToDispose?.Dispose();
        }
    }

    public void Dispose()
    {
        bool shouldStop = false;
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            shouldStop = _isListening;
        }

        if (shouldStop)
        {
            StopListening();
        }
    }

    private async Task RunAcceptLoopAsync(
        NamedPipeServerStream serverStream,
        Func<McpIpcFrame, CancellationToken, Task<McpIpcFrame>> requestHandler,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await serverStream.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (IOException ex)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                ReportError(ex);
                continue;
            }

            try
            {
                await HandleSingleConnectionAsync(serverStream, requestHandler, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
            finally
            {
                TryDisconnectSafe(serverStream);
            }
        }
    }

    private async Task HandleSingleConnectionAsync(
        NamedPipeServerStream serverStream,
        Func<McpIpcFrame, CancellationToken, Task<McpIpcFrame>> requestHandler,
        CancellationToken serverToken)
    {
        McpIpcFrame? requestFrame;
        using (CancellationTokenSource readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken))
        {
            readTimeoutCts.CancelAfter(_requestReadTimeout);
            try
            {
                requestFrame = await McpIpcProtocol
                    .TryReadFrameAsync(serverStream, cancellationToken: readTimeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!serverToken.IsCancellationRequested)
            {
                // 异常客户端建连后在限定时间内未发送完整请求帧，静默断开并归还实例槽位。
                return;
            }
        }

        if (requestFrame is null)
        {
            return;
        }

        McpIpcFrame? responseFrame;
        if (requestFrame.Type == McpIpcMessageType.RequestUserCaptureRequest)
        {
            responseFrame = await ExecuteWithDisconnectMonitorAsync(
                serverStream,
                requestFrame,
                requestHandler,
                serverToken).ConfigureAwait(false);
        }
        else
        {
            responseFrame = await InvokeHandlerSafeAsync(requestFrame, requestHandler, serverToken).ConfigureAwait(false);
        }

        if (responseFrame is not null && !serverToken.IsCancellationRequested && serverStream.IsConnected)
        {
            await McpIpcProtocol
                .WriteFrameAsync(serverStream, responseFrame, cancellationToken: serverToken)
                .ConfigureAwait(false);
            await WaitForClientDrainOrCloseAsync(serverStream, serverToken).ConfigureAwait(false);
        }
    }

    private async Task WaitForClientDrainOrCloseAsync(
        NamedPipeServerStream serverStream,
        CancellationToken serverToken)
    {
        // Win32 DisconnectNamedPipe 会直接清空管道内核缓冲区里尚未被客户端读走的字节；
        // 写完响应后以有界超时非阻塞等待短连接客户端读完并关闭句柄（EOF / IOException），
        // 既避免同步 WaitForPipeDrain() 被异常客户端永久挂死，又确保跨进程响应 100% 完整送达。
        using CancellationTokenSource drainCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        drainCts.CancelAfter(_responseDrainTimeout);

        byte[] eofProbe = new byte[1];
        try
        {
            while (serverStream.IsConnected && !drainCts.IsCancellationRequested)
            {
                int read = await serverStream.ReadAsync(eofProbe.AsMemory(0, 1), drainCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Bounded response drain timeout or server shutdown.
        }
        catch (IOException)
        {
            // Client already closed the pipe after consuming the response frame.
        }
        catch (ObjectDisposedException)
        {
            // Server stream disposed during shutdown.
        }
    }

    private async Task<McpIpcFrame?> ExecuteWithDisconnectMonitorAsync(
        NamedPipeServerStream serverStream,
        McpIpcFrame requestFrame,
        Func<McpIpcFrame, CancellationToken, Task<McpIpcFrame>> requestHandler,
        CancellationToken serverToken)
    {
        using CancellationTokenSource requestCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        using CancellationTokenSource monitorCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);

        Task monitorTask = MonitorClientDisconnectAsync(serverStream, requestCts, monitorCts.Token);
        try
        {
            return await InvokeHandlerSafeAsync(requestFrame, requestHandler, requestCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (requestCts.IsCancellationRequested && !serverToken.IsCancellationRequested)
        {
            // 客户端主动断连/取消触发的正常中断，静默消化而不作为服务端异常上报。
            return null;
        }
        finally
        {
            try
            {
                await monitorCts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }

            try
            {
                await monitorTask.ConfigureAwait(false);
            }
            catch
            {
                // Expected on monitor cancellation or broken pipe.
            }
        }
    }

    private static async Task MonitorClientDisconnectAsync(
        NamedPipeServerStream serverStream,
        CancellationTokenSource requestCts,
        CancellationToken monitorToken)
    {
        byte[] probe = new byte[1];
        try
        {
            int read = await serverStream.ReadAsync(probe.AsMemory(0, 1), monitorToken).ConfigureAwait(false);
            if (read == 0)
            {
                await requestCts.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (monitorToken.IsCancellationRequested)
        {
            // Normal completion of request handler stopped the disconnect monitor.
        }
        catch (Exception)
        {
            try
            {
                await requestCts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Handler already finished.
            }
        }
    }

    private async Task<McpIpcFrame> InvokeHandlerSafeAsync(
        McpIpcFrame requestFrame,
        Func<McpIpcFrame, CancellationToken, Task<McpIpcFrame>> requestHandler,
        CancellationToken cancellationToken)
    {
        try
        {
            return await requestHandler(requestFrame, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.Error,
                new McpIpcErrorPayload(McpIpcErrorCodes.InternalError, ex.Message));
        }
    }

    private static void TryDisconnectSafe(NamedPipeServerStream serverStream)
    {
        // 直接调用内核 DisconnectNamedPipe 而非前置依赖托管 IsConnected 缓存，
        // 避免极端断连/超时竞态下状态滞后（如 Broken）导致漏断开并阻塞后续实例复用。
        try
        {
            serverStream.Disconnect();
        }
        catch (ObjectDisposedException)
        {
            // Server stream already disposed during shutdown.
        }
        catch (InvalidOperationException)
        {
            // Pipe already disconnected or waiting to connect.
        }
        catch (IOException)
        {
            // Pipe handle already broken or closed.
        }
    }

    private void ReportError(Exception ex)
    {
        Debug.WriteLine($"[McpPipeServer] {ex.GetType().Name}: {ex.Message}");
        try
        {
            _errorHandler?.Invoke(ex);
        }
        catch
        {
            // Swallow observer error.
        }
    }
}
