using System.Diagnostics;
using System.IO.Pipes;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 单个活跃 OcrWorker 子进程会话：
/// 负责私有随机命名管道服务端创建、子进程无窗口启动、Win32 Job Object 绑定、
/// 协议帧收发及优雅关闭/异常强杀清理。
/// </summary>
internal sealed class OcrWorkerSession : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly Process _process;
    private readonly OcrWorkerJobObject _jobObject;
    private readonly string _packId;
    private int _disposed;

    private OcrWorkerSession(
        NamedPipeServerStream pipe,
        Process process,
        OcrWorkerJobObject jobObject,
        string packId)
    {
        _pipe = pipe;
        _process = process;
        _jobObject = jobObject;
        _packId = packId;
    }

    public int ProcessId => _process.Id;

    public string PackId => _packId;

    public bool IsAlive
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            try
            {
                return _pipe.IsConnected && !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public static async Task<OcrWorkerSession> StartAsync(
        OutOfProcessOcrOptions options,
        string activePackId,
        CancellationToken cancellationToken)
    {
        string pipeName = $"ScreenshotApp_OcrWorker_{Environment.ProcessId}_{Guid.NewGuid():N}";
        NamedPipeServerStream? pipe = null;
        OcrWorkerJobObject? jobObject = null;
        Process? process = null;

        try
        {
            pipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            jobObject = new OcrWorkerJobObject();
            ProcessStartInfo startInfo = options.BuildWorkerStartInfo(pipeName, activePackId);

            process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            if (!process.Start())
            {
                throw new InvalidOperationException($"Failed to start OcrWorker process: '{options.WorkerExecutablePath}'.");
            }

            jobObject.AssignProcess(process);
            await WaitForWorkerConnectionAsync(pipe, process, options.StartupConnectTimeout, cancellationToken)
                .ConfigureAwait(false);

            OcrWorkerSession session = new(pipe, process, jobObject, activePackId);
            pipe = null;
            process = null;
            jobObject = null;
            return session;
        }
        finally
        {
            if (process is not null)
            {
                TryKillProcess(process);
                process.Dispose();
            }

            pipe?.Dispose();
            jobObject?.Dispose();
        }
    }

    private static async Task WaitForWorkerConnectionAsync(
        NamedPipeServerStream pipe,
        Process process,
        TimeSpan connectTimeout,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(connectTimeout);

        void OnProcessExited(object? sender, EventArgs e)
        {
            try
            {
                connectCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Connection wait already completed.
            }
        }

        process.Exited += OnProcessExited;
        try
        {
            if (process.HasExited)
            {
                throw new IOException($"OcrWorker exited immediately with code {process.ExitCode} before connecting.");
            }

            await pipe.WaitForConnectionAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (process.HasExited)
            {
                throw new IOException($"OcrWorker exited prematurely with code {process.ExitCode}.");
            }

            throw new TimeoutException($"Timed out waiting {connectTimeout.TotalSeconds:0.#}s for OcrWorker to connect.");
        }
        finally
        {
            process.Exited -= OnProcessExited;
        }
    }

    public async Task<OcrWorkerPongDto> PingAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await OcrWorkerProtocol.WriteFrameAsync(
            _pipe,
            OcrWorkerMessageType.Ping,
            ReadOnlyMemory<byte>.Empty,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        OcrWorkerFrame? frame = await OcrWorkerProtocol
            .TryReadFrameAsync(_pipe, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (frame is null)
        {
            throw new EndOfStreamException("OcrWorker closed pipe before replying to Ping.");
        }

        if (frame.Value.Type != OcrWorkerMessageType.Pong)
        {
            throw new InvalidDataException($"Unexpected response frame to Ping: {frame.Value.Type}.");
        }

        return OcrWorkerProtocol.DeserializeJson<OcrWorkerPongDto>(frame.Value.Payload);
    }

    public async Task<OcrWorkerResponseDto> RecognizeAsync(
        int width,
        int height,
        int stride,
        byte[] bgraPixels,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await OcrWorkerProtocol.WriteRecognizeRequestAsync(
            _pipe,
            width,
            height,
            stride,
            bgraPixels,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        OcrWorkerFrame? frame = await OcrWorkerProtocol
            .TryReadFrameAsync(_pipe, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (frame is null)
        {
            throw new EndOfStreamException("OcrWorker disconnected before returning RecognizeResponse.");
        }

        return frame.Value.Type switch
        {
            OcrWorkerMessageType.RecognizeResponse => OcrWorkerProtocol.DeserializeJson<OcrWorkerResponseDto>(frame.Value.Payload),
            OcrWorkerMessageType.Error => throw new InvalidOperationException(
                OcrWorkerProtocol.DeserializeJson<OcrWorkerErrorDto>(frame.Value.Payload).Message),
            _ => throw new InvalidDataException($"Unexpected response frame type: {frame.Value.Type}.")
        };
    }

    public async Task TryGracefulShutdownAsync(TimeSpan timeout)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_pipe.IsConnected)
        {
            return;
        }

        try
        {
            using CancellationTokenSource cts = new(timeout);
            await OcrWorkerProtocol.WriteFrameAsync(
                _pipe,
                OcrWorkerMessageType.Shutdown,
                ReadOnlyMemory<byte>.Empty,
                cancellationToken: cts.Token).ConfigureAwait(false);

            _ = await OcrWorkerProtocol
                .TryReadFrameAsync(_pipe, cancellationToken: cts.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Fall through to deterministic hard kill in Dispose().
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.WaitForExit((int)Math.Clamp(timeout.TotalMilliseconds, 50, 2000));
            }
        }
        catch (Exception)
        {
            // Ignore race if process already exited or disposed.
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
            _pipe.Dispose();
        }
        catch (Exception)
        {
            // Best-effort pipe cleanup.
        }

        TryKillProcess(_process);
        try
        {
            _process.Dispose();
        }
        catch (Exception)
        {
            // Best-effort process handle cleanup.
        }

        _jobObject.Dispose();
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                _ = process.WaitForExit(1000);
            }
        }
        catch (Exception)
        {
            // Ignore race when process exits concurrently.
        }
    }
}
