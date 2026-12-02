using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Processes;

/// <summary>
/// 原生 Windows 自定义本地 CLI 安全执行器：
/// - 强制 UseShellExecute=false、CreateNoWindow=true、ProcessStartInfo.ArgumentList 逐项注入，杜绝 Shell 注入；
/// - 每个运行实例独享 ChildProcessJobObject（KILL_ON_JOB_CLOSE），超时或主进程退出瞬间强杀整棵子进程树；
/// - 全局 SemaphoreSlim(2) 并发限流，超并发立即返回友好忙状态而非堆叠进程；
/// - 异步并发排空 stdout/stderr 防 4KB 管道死锁，并硬限内存封顶（stdout ≤ 2MB、stderr ≤ 256KB）；
/// - 按需落盘临时上下文文件（UTF-8 无 BOM），子进程退出后确定性清理。
/// </summary>
public sealed class Win32CustomActionRunner : ICustomActionRunner
{
    public const int DefaultMaxConcurrency = 2;
    public const int DefaultMaxStdoutBytes = 2 * 1024 * 1024;
    public const int DefaultMaxStderrBytes = 256 * 1024;

    private const int Win32ErrorFileNotFound = 2;
    private const int Win32ErrorPathNotFound = 3;
    private const int StreamDrainBufferSize = 8192;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _concurrencyGate;
    private readonly int _maxStdoutBytes;
    private readonly int _maxStderrBytes;
    private readonly object _activeJobsLock = new();
    private readonly HashSet<ChildProcessJobObject> _activeJobs = [];
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposeCtsRefCount = 1;
    private int _disposed;

    public Win32CustomActionRunner(
        int maxConcurrency = DefaultMaxConcurrency,
        int maxStdoutBytes = DefaultMaxStdoutBytes,
        int maxStderrBytes = DefaultMaxStderrBytes)
    {
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), maxConcurrency, "Max concurrency must be >= 1.");
        }

        if (maxStdoutBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStdoutBytes), maxStdoutBytes, "Max stdout bytes must be >= 1.");
        }

        if (maxStderrBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStderrBytes), maxStderrBytes, "Max stderr bytes must be >= 1.");
        }

        _concurrencyGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        _maxStdoutBytes = maxStdoutBytes;
        _maxStderrBytes = maxStderrBytes;
    }

    public async Task<CustomActionExecutionResult> RunAsync(
        CustomActionExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Cancelled,
                ErrorMessage = "自定义动作执行器已关闭。"
            };
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Cancelled,
                ErrorMessage = "动作已取消。"
            };
        }

        if (string.IsNullOrWhiteSpace(request.Executable))
        {
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.StartFailed,
                ErrorMessage = "可执行文件路径或命令名不能为空。"
            };
        }

        if (!await _concurrencyGate.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
        {
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.ConcurrencyLimitReached,
                ErrorMessage = "当前并发执行的自定义动作已达上限，请等待现有任务完成后再试。"
            };
        }

        bool acquiredDisposeCtsRef = TryAcquireDisposeCtsRef();
        if (!acquiredDisposeCtsRef)
        {
            TryReleaseConcurrencyGate();
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Cancelled,
                ErrorMessage = "自定义动作执行器已关闭。"
            };
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        List<string> createdTempFiles = [];
        ChildProcessJobObject? jobObject = null;
        Process? process = null;

        try
        {
            if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
            {
                return new CustomActionExecutionResult
                {
                    Status = CustomActionExecutionStatus.Cancelled,
                    Elapsed = stopwatch.Elapsed,
                    ErrorMessage = "动作已取消。"
                };
            }

            if (request.TempFiles is { Count: > 0 })
            {
                WriteTempFiles(request.TempFiles, createdTempFiles);
            }

            ProcessStartInfo startInfo = BuildStartInfo(request);

            jobObject = new ChildProcessJobObject();
            if (!TryRegisterActiveJob(jobObject))
            {
                return new CustomActionExecutionResult
                {
                    Status = CustomActionExecutionStatus.Cancelled,
                    Elapsed = stopwatch.Elapsed,
                    ErrorMessage = "自定义动作执行器已关闭。"
                };
            }

            process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            try
            {
                if (!process.Start())
                {
                    return new CustomActionExecutionResult
                    {
                        Status = CustomActionExecutionStatus.StartFailed,
                        Elapsed = stopwatch.Elapsed,
                        ErrorMessage = $"无法启动进程：{request.Executable}"
                    };
                }
            }
            catch (Win32Exception ex)
            {
                CustomActionExecutionStatus status = ex.NativeErrorCode is Win32ErrorFileNotFound or Win32ErrorPathNotFound
                    ? CustomActionExecutionStatus.ExecutableNotFound
                    : CustomActionExecutionStatus.StartFailed;
                return new CustomActionExecutionResult
                {
                    Status = status,
                    Elapsed = stopwatch.Elapsed,
                    ErrorMessage = ex.Message
                };
            }

            try
            {
                jobObject.AssignProcess(process);
            }
            catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
            {
                TerminateProcessTree(jobObject, process);
                stopwatch.Stop();
                return new CustomActionExecutionResult
                {
                    Status = CustomActionExecutionStatus.Cancelled,
                    Elapsed = stopwatch.Elapsed,
                    ErrorMessage = "自定义动作执行器已关闭。"
                };
            }
            catch (Win32Exception) when (process.HasExited)
            {
                // 极短进程在 AssignProcessToJobObject 前已正常退出，继续采集其输出与退出码。
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // 同上。
            }

            TryCloseStandardInput(process);

            TimeSpan effectiveTimeout = request.Timeout > TimeSpan.Zero
                ? request.Timeout
                : TimeSpan.FromSeconds(15);

            using CancellationTokenSource timeoutCts = new(effectiveTimeout);
            using CancellationTokenSource linkedWaitCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token,
                timeoutCts.Token);
            using CancellationTokenSource streamDrainCts = new();

            Task<CapturedStreamResult> stdoutTask = DrainStreamWithCapAsync(
                process.StandardOutput.BaseStream,
                _maxStdoutBytes,
                streamDrainCts.Token);
            Task<CapturedStreamResult> stderrTask = DrainStreamWithCapAsync(
                process.StandardError.BaseStream,
                _maxStderrBytes,
                streamDrainCts.Token);

            bool timedOut = false;
            bool cancelled = false;

            try
            {
                await process.WaitForExitAsync(linkedWaitCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !_disposeCts.IsCancellationRequested)
                {
                    timedOut = true;
                }
                else
                {
                    cancelled = true;
                }

                TerminateProcessTree(jobObject, process);
            }

            if (timedOut || cancelled)
            {
                // 进程树已被终止，给管道读取短窗口收尾以保留超时前已写出的诊断信息。
                await WaitDrainTasksBoundedAsync(stdoutTask, stderrTask, streamDrainCts, TimeSpan.FromMilliseconds(350))
                    .ConfigureAwait(false);
            }
            else
            {
                // 若主子进程已退出但有派生孙进程握住 stdout/stderr 句柄不放，超时后强杀整棵 Job 进程树并回收。
                bool drainedCleanly = await WaitDrainTasksBoundedAsync(stdoutTask, stderrTask, streamDrainCts, TimeSpan.FromMilliseconds(1000))
                    .ConfigureAwait(false);
                if (!drainedCleanly)
                {
                    TerminateProcessTree(jobObject, process);
                    _ = await WaitDrainTasksBoundedAsync(stdoutTask, stderrTask, streamDrainCts, TimeSpan.FromMilliseconds(300))
                        .ConfigureAwait(false);
                }
            }

            CapturedStreamResult stdoutResult = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : CapturedStreamResult.Empty;
            CapturedStreamResult stderrResult = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : CapturedStreamResult.Empty;

            string stdoutText = DecodeOutput(stdoutResult.Bytes, request.OutputEncoding);
            string stderrText = DecodeOutput(stderrResult.Bytes, request.OutputEncoding);
            stopwatch.Stop();

            if (timedOut)
            {
                return new CustomActionExecutionResult
                {
                    Status = CustomActionExecutionStatus.TimedOut,
                    ExitCode = TryReadExitCode(process),
                    StandardOutput = stdoutText,
                    StandardError = stderrText,
                    StandardOutputTruncated = stdoutResult.Truncated,
                    StandardErrorTruncated = stderrResult.Truncated,
                    Elapsed = stopwatch.Elapsed,
                    ErrorMessage = $"执行超时（{effectiveTimeout.TotalSeconds:0.#}s），已强制终止进程树。"
                };
            }

            if (cancelled)
            {
                return new CustomActionExecutionResult
                {
                    Status = CustomActionExecutionStatus.Cancelled,
                    ExitCode = TryReadExitCode(process),
                    StandardOutput = stdoutText,
                    StandardError = stderrText,
                    StandardOutputTruncated = stdoutResult.Truncated,
                    StandardErrorTruncated = stderrResult.Truncated,
                    Elapsed = stopwatch.Elapsed,
                    ErrorMessage = "动作已取消。"
                };
            }

            int exitCode = process.ExitCode;
            return new CustomActionExecutionResult
            {
                Status = exitCode == 0 ? CustomActionExecutionStatus.Succeeded : CustomActionExecutionStatus.NonZeroExit,
                ExitCode = exitCode,
                StandardOutput = stdoutText,
                StandardError = stderrText,
                StandardOutputTruncated = stdoutResult.Truncated,
                StandardErrorTruncated = stderrResult.Truncated,
                Elapsed = stopwatch.Elapsed
            };
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            stopwatch.Stop();
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Cancelled,
                Elapsed = stopwatch.Elapsed,
                ErrorMessage = "自定义动作执行器已关闭。"
            };
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Cancelled,
                Elapsed = stopwatch.Elapsed,
                ErrorMessage = "动作已取消。"
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            stopwatch.Stop();
            return new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.StartFailed,
                Elapsed = stopwatch.Elapsed,
                ErrorMessage = ex.Message
            };
        }
        finally
        {
            if (jobObject is not null)
            {
                UnregisterActiveJob(jobObject);
                jobObject.TryTerminate();
                jobObject.Dispose();
            }

            if (process is not null)
            {
                TryKillProcessDirect(process);
                process.Dispose();
            }

            CleanupTempFilesQuietly(createdTempFiles);
            ReleaseDisposeCtsRef();
            TryReleaseConcurrencyGate();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }

        ChildProcessJobObject[] snapshot;
        lock (_activeJobsLock)
        {
            snapshot = [.. _activeJobs];
            _activeJobs.Clear();
        }

        for (int i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].TryTerminate();
            snapshot[i].Dispose();
        }

        ReleaseDisposeCtsRef();
    }

    private bool TryAcquireDisposeCtsRef()
    {
        while (true)
        {
            int current = Volatile.Read(ref _disposeCtsRefCount);
            if (current <= 0 || Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _disposeCtsRefCount, current + 1, current) == current)
            {
                return true;
            }
        }
    }

    private void ReleaseDisposeCtsRef()
    {
        if (Interlocked.Decrement(ref _disposeCtsRefCount) == 0)
        {
            _disposeCts.Dispose();
        }
    }

    private void TryReleaseConcurrencyGate()
    {
        try
        {
            _concurrencyGate.Release();
        }
        catch (ObjectDisposedException)
        {
            // Ignore if runner disposed concurrently.
        }
    }

    private bool TryRegisterActiveJob(ChildProcessJobObject job)
    {
        lock (_activeJobsLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            _ = _activeJobs.Add(job);
            return true;
        }
    }

    private void UnregisterActiveJob(ChildProcessJobObject job)
    {
        lock (_activeJobsLock)
        {
            _ = _activeJobs.Remove(job);
        }
    }

    private static ProcessStartInfo BuildStartInfo(CustomActionExecutionRequest request)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = request.Executable.Trim(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
        {
            startInfo.WorkingDirectory = request.WorkingDirectory.Trim();
        }

        if (request.Arguments is not null)
        {
            for (int i = 0; i < request.Arguments.Count; i++)
            {
                startInfo.ArgumentList.Add(request.Arguments[i] ?? string.Empty);
            }
        }

        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        if (request.EnvironmentVariables is not null)
        {
            foreach (KeyValuePair<string, string> kvp in request.EnvironmentVariables)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key))
                {
                    startInfo.Environment[kvp.Key] = kvp.Value ?? string.Empty;
                }
            }
        }

        return startInfo;
    }

    private static void WriteTempFiles(IReadOnlyList<CustomActionTempFileSpec> specs, List<string> createdPaths)
    {
        for (int i = 0; i < specs.Count; i++)
        {
            CustomActionTempFileSpec spec = specs[i];
            if (string.IsNullOrWhiteSpace(spec.FilePath))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(spec.FilePath);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, spec.Content ?? string.Empty, Utf8NoBom);
            createdPaths.Add(fullPath);
        }
    }

    private static void CleanupTempFilesQuietly(List<string> paths)
    {
        for (int i = 0; i < paths.Count; i++)
        {
            try
            {
                if (File.Exists(paths[i]))
                {
                    File.Delete(paths[i]);
                }
            }
            catch (Exception)
            {
                // 失败静默不抛异常。
            }
        }
    }

    private static async Task<CapturedStreamResult> DrainStreamWithCapAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using MemoryStream captured = new(capacity: Math.Min(maxBytes, StreamDrainBufferSize));
        byte[] buffer = new byte[StreamDrainBufferSize];
        bool truncated = false;

        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                int remaining = maxBytes - (int)captured.Length;
                if (remaining > 0)
                {
                    int toWrite = Math.Min(read, remaining);
                    captured.Write(buffer, 0, toWrite);
                    if (read > remaining)
                    {
                        truncated = true;
                    }
                }
                else
                {
                    truncated = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 超时或强杀后安全返回已读取的前缀内容。
        }
        catch (IOException)
        {
            // 管道被子进程终止关闭。
        }
        catch (ObjectDisposedException)
        {
            // 流已释放。
        }

        return new CapturedStreamResult(captured.ToArray(), truncated);
    }

    private static async Task<bool> WaitDrainTasksBoundedAsync(
        Task stdoutTask,
        Task stderrTask,
        CancellationTokenSource drainCts,
        TimeSpan bound)
    {
        Task both = Task.WhenAll(stdoutTask, stderrTask);
        Task delay = Task.Delay(bound);
        Task completed = await Task.WhenAny(both, delay).ConfigureAwait(false);
        if (completed == both)
        {
            return true;
        }

        try
        {
            drainCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }

        _ = await Task.WhenAny(both, Task.Delay(150)).ConfigureAwait(false);
        return false;
    }

    private static string DecodeOutput(byte[] bytes, CustomActionOutputEncoding encoding)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        return encoding == CustomActionOutputEncoding.SystemDefault
            ? Win32SystemCodePageDecoder.DecodeSystemDefault(bytes)
            : Win32SystemCodePageDecoder.DecodeUtf8(bytes);
    }

    private static void TerminateProcessTree(ChildProcessJobObject jobObject, Process process)
    {
        _ = jobObject.TryTerminate();
        TryKillProcessDirect(process);
    }

    private static void TryKillProcessDirect(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                _ = process.WaitForExit(500);
            }
        }
        catch (Exception)
        {
            // Ignore concurrent exit or disposed handle.
        }
    }

    private static void TryCloseStandardInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception)
        {
            // Ignore if already closed.
        }
    }

    private static int? TryReadExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private readonly record struct CapturedStreamResult(byte[] Bytes, bool Truncated)
    {
        public static readonly CapturedStreamResult Empty = new([], false);
    }
}
