using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Processes;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 宿主侧录制子进程调度客户端：
/// - 启动同目录主程序 --recorder-worker 子进程并绑定 <see cref="ChildProcessJobObject"/>（KILL_ON_JOB_CLOSE）；
/// - 使用显式 UTF-8 无 BOM 管道按 <see cref="RecordingIpcJsonProtocol"/> 收发 NDJSON；
/// - 意外崩溃时立即回调 <see cref="RecordingErrorCode.WorkerCrashed"/> 并回收全部句柄与 JobObject（0 孤儿进程）。
/// </summary>
public sealed class OutOfProcessRecordingClient : IRecordingSessionClient
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const int MaxCapturedStderrChars = 2048;
    private const int CleanupWriteLockWaitMilliseconds = 150;
    private const int PrematureExitTakeoverWaitMilliseconds = 200;
    private const int PrematureExitPollIntervalMilliseconds = 15;

    private readonly OutOfProcessRecordingOptions _options;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _lifecycleLock = new();
    private readonly TaskCompletionSource<RecordingWorkerEvent> _terminalEventTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ChildProcessJobObject? _jobObject;
    private Process? _process;
    private CancellationTokenSource? _pumpCts;
    private Task? _stdoutPumpTask;
    private Task<string>? _stderrDrainTask;
    private int _started;
    private int _cancelRequested;
    private int _disposed;

    public OutOfProcessRecordingClient(OutOfProcessRecordingOptions? options = null)
    {
        _options = options ?? new OutOfProcessRecordingOptions();
    }

    public event Action<RecordingWorkerEvent>? EventReceived;

    public event Action<RecordingWorkerEvent>? Ready;

    public event Action<RecordingWorkerEvent>? Progress;

    public event Action<RecordingWorkerEvent>? AudioLevel;

    public event Action<RecordingWorkerEvent>? EncodingProgress;

    public event Action<RecordingWorkerEvent>? Completed;

    public event Action<RecordingWorkerEvent>? Cancelled;

    public event Action<RecordingWorkerEvent>? Error;

    public Task<RecordingWorkerEvent> CompletionTask => _terminalEventTcs.Task;

    public int? WorkerProcessId
    {
        get
        {
            lock (_lifecycleLock)
            {
                try
                {
                    return _process?.Id;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }
    }

    public async Task StartAsync(RecordingStartRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("OutOfProcessRecordingClient 单实例仅服务一次录制会话，禁止重复启动。");
        }

        string exePath = _options.ResolveExecutablePath();
        IReadOnlyList<string> args = _options.ResolveArguments();

        ProcessStartInfo startInfo = new()
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom
        };

        for (int i = 0; i < args.Count; i++)
        {
            startInfo.ArgumentList.Add(args[i]);
        }

        ChildProcessJobObject? jobObject = null;
        Process? process = null;
        bool processStarted = false;

        try
        {
            jobObject = new ChildProcessJobObject();
            process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            if (!process.Start())
            {
                throw new InvalidOperationException($"无法启动录制子进程：'{exePath}'。");
            }

            processStarted = true;

            try
            {
                jobObject.AssignProcess(process);
            }
            catch (Win32Exception) when (process.HasExited)
            {
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }

            CancellationTokenSource? pumpCts = null;
            try
            {
                pumpCts = new CancellationTokenSource();
                lock (_lifecycleLock)
                {
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

                    Process startedProcess = process;
                    CancellationToken pumpToken = pumpCts.Token;
                    _jobObject = jobObject;
                    _process = startedProcess;
                    _pumpCts = pumpCts;
                    _stderrDrainTask = DrainStderrAsync(startedProcess.StandardError);
                    _stdoutPumpTask = Task.Run(() => ReadStdoutLoopAsync(startedProcess, pumpToken), CancellationToken.None);

                    jobObject = null;
                    process = null;
                    pumpCts = null;
                }
            }
            finally
            {
                pumpCts?.Dispose();
            }

            try
            {
                await SendCommandAsync(RecordingWorkerCommand.CreateStart(request), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (IsStartPipeWriteFailure(ex) &&
                Volatile.Read(ref _disposed) == 0 &&
                !cancellationToken.IsCancellationRequested)
            {
                // 子进程秒退时 stdin 写入可能遇到断管或句柄已由早退流程接管；
                // 确认进程已退出或终态已接管时放行返回，避免打断 stderr 排空并确保宿主稳定收到 WorkerCrashed。
                if (!await WaitForPrematureExitTakeoverAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw;
                }
            }
        }
        catch
        {
            if (process is not null)
            {
                _ = jobObject?.TryTerminate(1);
                if (processStarted)
                {
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                        }
                    }
                    catch
                    {
                    }
                }

                process.Dispose();
            }

            jobObject?.Dispose();
            CleanupProcessResources(forceTerminate: true);
            throw;
        }
    }

    public async Task<RecordingWorkerEvent> StopAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Volatile.Read(ref _started) == 0)
        {
            throw new InvalidOperationException("尚未启动录制会话。");
        }

        await TrySendCommandAsync(RecordingWorkerCommand.CreateStop(), cancellationToken).ConfigureAwait(false);

        RecordingWorkerEvent terminal = await _terminalEventTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        await WaitForProcessExitAndCleanupAsync(_options.GracefulExitTimeout).ConfigureAwait(false);
        return terminal;
    }

    public async Task<RecordingWorkerEvent> CancelAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Interlocked.Exchange(ref _cancelRequested, 1);

        if (Volatile.Read(ref _started) == 0)
        {
            RecordingWorkerEvent cancelled = RecordingWorkerEvent.CreateCancelled();
            CompleteAndDispatchTerminal(cancelled);
            return cancelled;
        }

        await TrySendCommandAsync(RecordingWorkerCommand.CreateCancel(), cancellationToken).ConfigureAwait(false);

        try
        {
            using CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            waitCts.CancelAfter(_options.CancelExitTimeout);
            RecordingWorkerEvent terminal = await _terminalEventTcs.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
            await WaitForProcessExitAndCleanupAsync(_options.CancelExitTimeout).ConfigureAwait(false);
            return terminal;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            CleanupProcessResources(forceTerminate: true);
            RecordingWorkerEvent fallback = RecordingWorkerEvent.CreateCancelled();
            CompleteAndDispatchTerminal(fallback);
            return await _terminalEventTcs.Task.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_terminalEventTcs.Task.IsCompleted)
        {
            await WaitForProcessExitAndCleanupAsync(TimeSpan.FromMilliseconds(500), forceOnTimeout: true).ConfigureAwait(false);
        }
        else
        {
            _terminalEventTcs.TrySetResult(RecordingWorkerEvent.CreateCancelled());
            CleanupProcessResources(forceTerminate: true);
        }

        DisposeWriteLockSafe();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _terminalEventTcs.TrySetResult(RecordingWorkerEvent.CreateCancelled());
        CleanupProcessResources(forceTerminate: true);
        DisposeWriteLockSafe();
    }

    private async Task SendCommandAsync(RecordingWorkerCommand command, CancellationToken cancellationToken)
    {
        bool lockAcquired = false;
        try
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            Process? process;
            lock (_lifecycleLock)
            {
                process = _process;
            }

            if (process is null)
            {
                throw new InvalidOperationException("录制子进程句柄已释放。");
            }

            await RecordingIpcJsonProtocol.WriteCommandLineAsync(process.StandardInput, command, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (lockAcquired)
            {
                ReleaseWriteLockSafe();
            }
        }
    }

    private static bool IsStartPipeWriteFailure(Exception ex)
    {
        return ex is IOException
            or ObjectDisposedException
            or InvalidOperationException;
    }

    private async Task<bool> WaitForPrematureExitTakeoverAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (IsPrematureExitTakenOver())
        {
            return true;
        }

        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromMilliseconds(PrematureExitTakeoverWaitMilliseconds))
        {
            using CancellationTokenSource sliceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task delayTask = Task.Delay(PrematureExitPollIntervalMilliseconds, sliceCts.Token);
            Task completed = await Task.WhenAny(_terminalEventTcs.Task, delayTask).ConfigureAwait(false);
            if (!ReferenceEquals(completed, delayTask))
            {
                sliceCts.Cancel();
            }
            else
            {
                await delayTask.ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            if (IsPrematureExitTakenOver())
            {
                return true;
            }
        }

        return false;
    }

    private bool IsPrematureExitTakenOver()
    {
        if (_terminalEventTcs.Task.IsCompleted)
        {
            return true;
        }

        lock (_lifecycleLock)
        {
            if (_process is null || _stdoutPumpTask?.IsCompleted == true)
            {
                return true;
            }

            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                // ObjectDisposedException 亦继承自 InvalidOperationException。
                return true;
            }
        }
    }

    private bool TryWaitWriteLockForCleanup()
    {
        try
        {
            return _writeLock.Wait(CleanupWriteLockWaitMilliseconds);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void ReleaseWriteLockSafe()
    {
        try
        {
            _writeLock.Release();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private void DisposeWriteLockSafe()
    {
        try
        {
            _ = _writeLock.Wait(CleanupWriteLockWaitMilliseconds);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            _writeLock.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task TrySendCommandAsync(RecordingWorkerCommand command, CancellationToken cancellationToken)
    {
        try
        {
            await SendCommandAsync(command, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private async Task ReadStdoutLoopAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            StreamReader reader = process.StandardOutput;
            while (!cancellationToken.IsCancellationRequested)
            {
                BoundedLineReadResult read = await RecordingIpcJsonProtocol
                    .ReadBoundedLineAsync(reader, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                if (read.ReachedEof)
                {
                    break;
                }

                if (read.ExceededLimit || string.IsNullOrWhiteSpace(read.Line))
                {
                    continue;
                }

                if (RecordingIpcJsonProtocol.TryDeserializeEvent(read.Line, out RecordingWorkerEvent? evt, out _))
                {
                    if (IsTerminalEvent(evt.Kind))
                    {
                        CompleteAndDispatchTerminal(evt);
                        break;
                    }

                    DispatchNonTerminalEvent(evt);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _terminalEventTcs.TrySetResult(RecordingWorkerEvent.CreateCancelled());
            }
            else if (!_terminalEventTcs.Task.IsCompleted)
            {
                await HandlePrematureExitAsync(process).ConfigureAwait(false);
            }
        }
    }

    private async Task HandlePrematureExitAsync(Process process)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            _terminalEventTcs.TrySetResult(RecordingWorkerEvent.CreateCancelled());
            CleanupProcessResources(forceTerminate: true);
            return;
        }

        int? exitCode = null;
        try
        {
            using CancellationTokenSource waitCts = new(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch
        {
        }

        Task<string>? stderrDrainTask;
        lock (_lifecycleLock)
        {
            stderrDrainTask = _stderrDrainTask;
        }

        string stderrSnippet = string.Empty;
        if (stderrDrainTask is not null)
        {
            try
            {
                stderrSnippet = await stderrDrainTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            _terminalEventTcs.TrySetResult(RecordingWorkerEvent.CreateCancelled());
            CleanupProcessResources(forceTerminate: true);
            return;
        }

        if (Volatile.Read(ref _cancelRequested) != 0)
        {
            CompleteAndDispatchTerminal(RecordingWorkerEvent.CreateCancelled());
        }
        else
        {
            string exitCodeText = exitCode.HasValue
                ? exitCode.Value.ToString(CultureInfo.InvariantCulture)
                : "unknown";
            string detail = string.IsNullOrWhiteSpace(stderrSnippet)
                ? $"录制子进程意外退出（ExitCode={exitCodeText}）。"
                : $"录制子进程意外退出（ExitCode={exitCodeText}）：{stderrSnippet}";
            CompleteAndDispatchTerminal(RecordingWorkerEvent.CreateError(RecordingErrorCode.WorkerCrashed, detail));
        }

        CleanupProcessResources(forceTerminate: true);
    }

    private async Task WaitForProcessExitAndCleanupAsync(TimeSpan timeout, bool forceOnTimeout = true)
    {
        Process? process;
        Task? stdoutTask;
        lock (_lifecycleLock)
        {
            process = _process;
            stdoutTask = _stdoutPumpTask;
        }

        if (process is not null)
        {
            try
            {
                using CancellationTokenSource waitCts = new(timeout);
                await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (stdoutTask is not null)
        {
            try
            {
                await stdoutTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        CleanupProcessResources(forceTerminate: forceOnTimeout);
    }

    private void CleanupProcessResources(bool forceTerminate)
    {
        ChildProcessJobObject? jobObject;
        Process? process;
        CancellationTokenSource? pumpCts;

        lock (_lifecycleLock)
        {
            jobObject = _jobObject;
            process = _process;
            pumpCts = _pumpCts;
            _jobObject = null;
            _process = null;
            _pumpCts = null;
        }

        if (pumpCts is not null)
        {
            try
            {
                pumpCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            pumpCts.Dispose();
        }

        if (process is not null)
        {
            if (forceTerminate)
            {
                _ = jobObject?.TryTerminate(1);
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }
            }

            // 与进行中的 StandardInput 写入有界同步，杜绝并发 process.Dispose() 撕裂 SafeFileHandle。
            bool writeLockAcquired = TryWaitWriteLockForCleanup();
            try
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch
                {
                }

                process.Dispose();
            }
            finally
            {
                if (writeLockAcquired)
                {
                    ReleaseWriteLockSafe();
                }
            }
        }

        jobObject?.Dispose();
    }

    private void CompleteAndDispatchTerminal(RecordingWorkerEvent evt)
    {
        if (!_terminalEventTcs.TrySetResult(evt))
        {
            return;
        }

        DispatchEventCore(evt);
    }

    private void DispatchNonTerminalEvent(RecordingWorkerEvent evt)
    {
        DispatchEventCore(evt);
    }

    private void DispatchEventCore(RecordingWorkerEvent evt)
    {
        try
        {
            switch (evt.Kind)
            {
                case RecordingEventKind.Ready:
                    Ready?.Invoke(evt);
                    break;
                case RecordingEventKind.Progress:
                    Progress?.Invoke(evt);
                    break;
                case RecordingEventKind.AudioLevel:
                    AudioLevel?.Invoke(evt);
                    break;
                case RecordingEventKind.EncodingProgress:
                    EncodingProgress?.Invoke(evt);
                    break;
                case RecordingEventKind.Completed:
                    Completed?.Invoke(evt);
                    break;
                case RecordingEventKind.Cancelled:
                    Cancelled?.Invoke(evt);
                    break;
                case RecordingEventKind.Error:
                    Error?.Invoke(evt);
                    break;
            }

            EventReceived?.Invoke(evt);
        }
        catch
        {
            // 保护 IPC 读取线程不被上层 UI/订阅者异常击穿。
        }
    }

    private static bool IsTerminalEvent(RecordingEventKind kind)
    {
        return kind is RecordingEventKind.Completed
            or RecordingEventKind.Cancelled
            or RecordingEventKind.Error;
    }

    private static async Task<string> DrainStderrAsync(StreamReader stderr)
    {
        StringBuilder sb = new();
        char[] buffer = new char[256];
        try
        {
            while (true)
            {
                int read = await stderr.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (sb.Length < MaxCapturedStderrChars)
                {
                    int take = Math.Min(read, MaxCapturedStderrChars - sb.Length);
                    sb.Append(buffer, 0, take);
                }
            }
        }
        catch
        {
        }

        return sb.ToString().Trim();
    }
}
