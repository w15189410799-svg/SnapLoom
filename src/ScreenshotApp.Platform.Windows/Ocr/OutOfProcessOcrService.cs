using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 独立子进程高精度离线 OCR 服务（PP-OCRv6 Tiny）：
/// - 构造零启动开销，不提前拉起 OcrWorker；
/// - 使用 SemaphoreSlim 严格串行化命名管道请求，支持按需懒拉起；
/// - 支持单次请求超时熔断（默认 15s）与 CancellationToken 取消，异常或超时立即终止损坏会话防死锁；
/// - Dispose 时发送优雅关闭帧并确定性回收子进程与 Win32 Job Object。
/// </summary>
public sealed class OutOfProcessOcrService : IOcrService, IDisposable
{
    private static readonly TimeSpan GracefulShutdownTimeout = TimeSpan.FromMilliseconds(400);

    private readonly OutOfProcessOcrOptions _options;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private readonly object _sessionLock = new();
    private OcrWorkerSession? _activeSession;
    private string _activePackId;
    private int _workerLaunchCount;
    private int _disposed;

    public OutOfProcessOcrService(OutOfProcessOcrOptions? options = null)
    {
        _options = options ?? new OutOfProcessOcrOptions();
        _options.Validate(nameof(options));
        _activePackId = NormalizeInitialPackId(_options.ActivePackId);
    }

    public OcrPackLocator PackLocator => _options.PackLocator;

    public string ActivePackId
    {
        get
        {
            lock (_sessionLock)
            {
                return _activePackId;
            }
        }
    }

    internal bool IsWorkerRunning => GetSessionSnapshot() is { IsAlive: true };

    internal int? ActiveWorkerProcessId => GetSessionSnapshot() is { IsAlive: true } session ? session.ProcessId : null;

    internal int WorkerLaunchCount => Volatile.Read(ref _workerLaunchCount);

    public bool SetActivePack(string packId)
    {
        string normalized = ValidatePackIdOrThrow(packId);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        lock (_sessionLock)
        {
            if (string.Equals(_activePackId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _activePackId = normalized;
        }

        if (TryAcquireGateImmediately())
        {
            try
            {
                OcrWorkerSession? staleSession = DetachActiveSession();
                if (staleSession is not null)
                {
                    ShutdownAndDisposeSessionSync(staleSession);
                }
            }
            finally
            {
                TryReleaseGate();
            }
        }

        return true;
    }

    public async Task<bool> SetActivePackAsync(string packId, CancellationToken cancellationToken = default)
    {
        string normalized = ValidatePackIdOrThrow(packId);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool changed;
            OcrWorkerSession? staleSession = null;
            lock (_sessionLock)
            {
                changed = !string.Equals(_activePackId, normalized, StringComparison.OrdinalIgnoreCase);
                if (changed)
                {
                    _activePackId = normalized;
                    staleSession = _activeSession;
                    _activeSession = null;
                }
            }

            if (staleSession is not null)
            {
                try
                {
                    await staleSession.TryGracefulShutdownAsync(GracefulShutdownTimeout).ConfigureAwait(false);
                }
                finally
                {
                    staleSession.Dispose();
                }
            }

            return changed;
        }
        finally
        {
            TryReleaseGate();
        }
    }

    public OcrAvailability GetAvailability()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return new OcrAvailability(false, null, "High-accuracy OCR service has been disposed.");
        }

        string activePackId = ActivePackId;
        if (!_options.TryValidatePrerequisites(activePackId, out _, out string? reason, out OcrPackStatus? packStatus))
        {
            return new OcrAvailability(false, null, reason);
        }

        string displayName = packStatus?.DisplayName ?? "PP-OCRv6 Tiny";
        string primaryLang = ResolvePrimaryLanguageTag(packStatus?.Languages);
        return new OcrAvailability(true, primaryLang, $"High-accuracy offline OCR ({displayName}) is ready.");
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(
        OcrImageInput image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_options.TryValidatePrerequisites(ActivePackId, out OcrStatus failureStatus, out string? reason, out _))
        {
            return new OcrRecognitionResult(failureStatus, null, [], reason);
        }

        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            string targetPackId = ActivePackId;
            if (!_options.TryValidatePrerequisites(targetPackId, out failureStatus, out reason, out _))
            {
                return new OcrRecognitionResult(failureStatus, null, [], reason);
            }

            return await ExecuteSerializedRecognizeAsync(image, targetPackId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryReleaseGate();
        }
    }

    internal async Task<OcrWorkerPongDto> PingWorkerAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            string targetPackId = ActivePackId;
            (OcrWorkerSession session, _) = await EnsureSessionAsync(targetPackId, cancellationToken).ConfigureAwait(false);
            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.RequestTimeout);
            try
            {
                return await session.PingAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch
            {
                TerminateSession(session);
                throw;
            }
        }
        finally
        {
            TryReleaseGate();
        }
    }

    public async Task StopActiveWorkerAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            OcrWorkerSession? session = DetachActiveSession();
            if (session is null)
            {
                return;
            }

            try
            {
                await session.TryGracefulShutdownAsync(GracefulShutdownTimeout).ConfigureAwait(false);
            }
            finally
            {
                session.Dispose();
            }
        }
        finally
        {
            TryReleaseGate();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        OcrWorkerSession? session = DetachActiveSession();
        if (session is not null)
        {
            bool gateAcquired = false;
            try
            {
                gateAcquired = _requestGate.Wait(0);
            }
            catch (ObjectDisposedException)
            {
                gateAcquired = false;
            }

            if (gateAcquired)
            {
                try
                {
                    Task.Run(() => session.TryGracefulShutdownAsync(GracefulShutdownTimeout))
                        .Wait(GracefulShutdownTimeout + TimeSpan.FromMilliseconds(250));
                }
                catch (Exception)
                {
                    // Proceed directly to deterministic hard kill.
                }
                finally
                {
                    TryReleaseGate();
                }
            }

            session.Dispose();
        }
    }

    private async Task<OcrRecognitionResult> ExecuteSerializedRecognizeAsync(
        OcrImageInput image,
        string targetPackId,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            OcrWorkerSession? session = null;
            bool reusedExisting = false;

            try
            {
                (session, reusedExisting) = await EnsureSessionAsync(targetPackId, cancellationToken).ConfigureAwait(false);

                using CancellationTokenSource requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestCts.CancelAfter(_options.RequestTimeout);

                OcrWorkerResponseDto dto = await session.RecognizeAsync(
                    image.Width,
                    image.Height,
                    image.Stride,
                    image.BgraPixels,
                    requestCts.Token).ConfigureAwait(false);

                if (!string.Equals(session.PackId, ActivePackId, StringComparison.OrdinalIgnoreCase))
                {
                    await ShutdownAndDetachIfStillActiveAsync(session).ConfigureAwait(false);
                }

                return OcrWorkerResultMapper.MapResponseToResult(dto, image.Width, image.Height);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TerminateSession(session);
                throw;
            }
            catch (ObjectDisposedException)
            {
                TerminateSession(session);
                throw;
            }
            catch (OperationCanceledException)
            {
                TerminateSession(session);
                return OcrRecognitionResult.Failed(
                    $"High-accuracy OCR worker timed out after {_options.RequestTimeout.TotalSeconds:0.#}s.",
                    "zh-Hans");
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException)
            {
                TerminateSession(session);
                // If an idle-expired previous worker closed right on reuse boundary, transparently relaunch once.
                if (reusedExisting && attempt == 0 && Volatile.Read(ref _disposed) == 0)
                {
                    continue;
                }

                return OcrRecognitionResult.Failed($"High-accuracy OCR worker pipe error: {ex.Message}", "zh-Hans");
            }
            catch (Exception ex)
            {
                TerminateSession(session);
                return OcrRecognitionResult.Failed($"High-accuracy OCR worker failed: {ex.Message}", "zh-Hans");
            }
        }

        return OcrRecognitionResult.Failed("High-accuracy OCR worker failed after reconnect retry.", "zh-Hans");
    }

    private async Task<(OcrWorkerSession Session, bool ReusedExisting)> EnsureSessionAsync(
        string targetPackId,
        CancellationToken cancellationToken)
    {
        OcrWorkerSession? existing = GetSessionSnapshot();
        if (existing is not null)
        {
            if (existing.IsAlive && string.Equals(existing.PackId, targetPackId, StringComparison.OrdinalIgnoreCase))
            {
                return (existing, true);
            }

            await ShutdownAndDetachIfStillActiveAsync(existing).ConfigureAwait(false);
        }

        OcrWorkerSession created = await OcrWorkerSession
            .StartAsync(_options, targetPackId, cancellationToken)
            .ConfigureAwait(false);

        Interlocked.Increment(ref _workerLaunchCount);

        lock (_sessionLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                created.Dispose();
                throw new ObjectDisposedException(nameof(OutOfProcessOcrService));
            }

            _activeSession = created;
        }

        return (created, false);
    }

    private async Task ShutdownAndDetachIfStillActiveAsync(OcrWorkerSession target)
    {
        lock (_sessionLock)
        {
            if (ReferenceEquals(_activeSession, target))
            {
                _activeSession = null;
            }
        }

        try
        {
            if (target.IsAlive)
            {
                await target.TryGracefulShutdownAsync(GracefulShutdownTimeout).ConfigureAwait(false);
            }
        }
        finally
        {
            target.Dispose();
        }
    }

    private bool TryAcquireGateImmediately()
    {
        try
        {
            return _requestGate.Wait(0);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private static void ShutdownAndDisposeSessionSync(OcrWorkerSession session)
    {
        try
        {
            Task.Run(() => session.TryGracefulShutdownAsync(GracefulShutdownTimeout))
                .Wait(GracefulShutdownTimeout + TimeSpan.FromMilliseconds(250));
        }
        catch (Exception)
        {
            // Proceed directly to deterministic hard kill.
        }
        finally
        {
            session.Dispose();
        }
    }

    private static string NormalizeInitialPackId(string? packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            return OcrPackLocator.DefaultPackId;
        }

        string trimmed = packId.Trim();
        return OcrPackIdRules.IsValidPackId(trimmed) ? trimmed : OcrPackLocator.DefaultPackId;
    }

    private static string ValidatePackIdOrThrow(string packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            throw new ArgumentException("Pack ID cannot be empty.", nameof(packId));
        }

        string trimmed = packId.Trim();
        if (!OcrPackIdRules.IsValidPackId(trimmed))
        {
            throw new ArgumentException($"Invalid OCR pack ID: '{packId}'.", nameof(packId));
        }

        return trimmed;
    }

    private static string ResolvePrimaryLanguageTag(string? languages)
    {
        if (string.IsNullOrWhiteSpace(languages))
        {
            return "zh-Hans";
        }

        int comma = languages.IndexOf(',');
        string first = (comma >= 0 ? languages[..comma] : languages).Trim();
        return string.IsNullOrEmpty(first) ? "zh-Hans" : first;
    }

    private OcrWorkerSession? GetSessionSnapshot()
    {
        lock (_sessionLock)
        {
            return _activeSession;
        }
    }

    private OcrWorkerSession? DetachActiveSession()
    {
        lock (_sessionLock)
        {
            OcrWorkerSession? current = _activeSession;
            _activeSession = null;
            return current;
        }
    }

    private void TerminateSession(OcrWorkerSession? target)
    {
        if (target is null)
        {
            return;
        }

        lock (_sessionLock)
        {
            if (ReferenceEquals(_activeSession, target))
            {
                _activeSession = null;
            }
        }

        target.Dispose();
    }

    private void TryReleaseGate()
    {
        try
        {
            _requestGate.Release();
        }
        catch (ObjectDisposedException)
        {
            // Ignore race on shutdown.
        }
    }
}
