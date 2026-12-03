using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using ScreenshotApp.Platform.Abstractions.Mcp;

namespace ScreenshotApp.Platform.Windows.Mcp;

/// <summary>
/// 基于 NamedPipeServerStreamAcl 的安全本地 MCP IPC 服务端：
/// - 严禁裸用 PipeOptions.CurrentUserOnly，而是显式构造当前用户 SID FullControl + 显式 Deny NetworkSid/AnonymousSid；
/// - 首个服务端实例使用 maxNumberOfServerInstances: 1 与 PipeOptions.FirstPipeInstance 触发内核防管道抢注，保持同完整性级别隔离；
/// - 仅在显式调用 StartListening 时创建管道与后台监听，未启用时零句柄、零线程、0.00 MB 增量；
/// - StopListening / Dispose 确定性取消监听、释放管道句柄与监听循环，杜绝泄漏。
/// </summary>
public sealed class Win32McpPipeServer : IMcpIpcServer
{
    private const int PipeBufferSize = 64 * 1024;

    private readonly object _lifecycleLock = new();
    private readonly Action<Exception>? _errorHandler;

    private NamedPipeServerStream? _serverStream;
    private CancellationTokenSource? _listenCts;
    private Task? _listenLoopTask;
    private bool _isListening;
    private bool _disposed;

    public Win32McpPipeServer(string? pipeName = null, Action<Exception>? errorHandler = null)
    {
        PipeName = string.IsNullOrWhiteSpace(pipeName)
            ? ResolveDefaultPipeNameForCurrentUser()
            : pipeName.Trim();
        _errorHandler = errorHandler;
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
                return _serverStream?.GetAccessControl();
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
            NamedPipeServerStream serverStream = NamedPipeServerStreamAcl.Create(
                pipeName: PipeName,
                direction: PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                transmissionMode: PipeTransmissionMode.Byte,
                options: PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
                inBufferSize: PipeBufferSize,
                outBufferSize: PipeBufferSize,
                pipeSecurity: security);

            CancellationTokenSource cts = new();
            _serverStream = serverStream;
            _listenCts = cts;
            _isListening = true;
            _listenLoopTask = Task.Run(() => RunAcceptLoopAsync(serverStream, requestHandler, cts.Token), CancellationToken.None);
        }
    }

    public void StopListening()
    {
        NamedPipeServerStream? streamToDispose;
        CancellationTokenSource? ctsToDispose;
        Task? loopTask;

        lock (_lifecycleLock)
        {
            if (!_isListening)
            {
                return;
            }

            _isListening = false;
            streamToDispose = _serverStream;
            ctsToDispose = _listenCts;
            loopTask = _listenLoopTask;
            _serverStream = null;
            _listenCts = null;
            _listenLoopTask = null;
        }

        try
        {
            ctsToDispose?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        try
        {
            streamToDispose?.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[McpPipeServer] Dispose pipe error: {ex.Message}");
        }

        if (loopTask is not null)
        {
            try
            {
                _ = loopTask.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore task cancellation/IO exceptions during shutdown.
            }
        }

        ctsToDispose?.Dispose();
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
        McpIpcFrame? requestFrame = await McpIpcProtocol
            .TryReadFrameAsync(serverStream, cancellationToken: serverToken)
            .ConfigureAwait(false);

        if (requestFrame is null)
        {
            return;
        }

        McpIpcFrame responseFrame;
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

        if (!serverToken.IsCancellationRequested && serverStream.IsConnected)
        {
            await McpIpcProtocol
                .WriteFrameAsync(serverStream, responseFrame, cancellationToken: serverToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<McpIpcFrame> ExecuteWithDisconnectMonitorAsync(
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
        try
        {
            if (serverStream.IsConnected)
            {
                serverStream.Disconnect();
            }
        }
        catch
        {
            // Pipe already broken or disposed.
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
