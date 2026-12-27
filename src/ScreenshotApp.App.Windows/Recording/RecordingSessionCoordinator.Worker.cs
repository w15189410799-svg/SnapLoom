using System.IO;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class RecordingSessionCoordinator
{
    private Action<RecordingWorkerEvent>? _boundReadyHandler;
    private Action<RecordingWorkerEvent>? _boundProgressHandler;
    private Action<RecordingWorkerEvent>? _boundAudioLevelHandler;
    private Action<RecordingWorkerEvent>? _boundEncodingHandler;
    private Action<RecordingWorkerEvent>? _boundCompletedHandler;
    private Action<RecordingWorkerEvent>? _boundCancelledHandler;
    private Action<RecordingWorkerEvent>? _boundErrorHandler;

    public async Task<bool> StartRecordingAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            _state != RecordingSessionState.Ready ||
            _isStartingWorker ||
            _isCancelling ||
            _isFinalizingTerminal)
        {
            return false;
        }

        if (_selectedFormat == RecordingFormat.Mp4 && _probeResult is { MissingMediaFeaturePack: true })
        {
            RefreshControlBarUi();
            return false;
        }

        _isStartingWorker = true;
        RefreshControlBarUi();

        long generation = _sessionGeneration;
        IRecordingSessionClient? client = null;
        string? outputPath = null;
        string? tempDir = null;
        bool attachedToSession = false;

        try
        {
            RecordingPreferences prefs = (_preferencesProvider() ?? new RecordingPreferences()).Normalize();
            ExportPreferences exportPrefs = (_exportPreferencesProvider() ?? new ExportPreferences()).Normalize();
            string outputDirectory = prefs.ResolveEffectiveOutputDirectory(exportPrefs);
            string baseFileName = RecordingFileNaming.FormatFileName(
                prefs.FileNameTemplate,
                _selectedFormat,
                _clock(),
                _alignedRegion.Width,
                _alignedRegion.Height,
                _sourceWindowTitle);
            outputPath = RecordingRegionMath.ResolveUniqueOutputPath(outputDirectory, baseFileName, _selectedFormat);

            tempDir = Path.Combine(_tempRootDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            int fps = ResolveFpsForFormat(_selectedFormat, prefs);
            int maxDurationSeconds = _selectedFormat == RecordingFormat.Mp4
                ? prefs.MaxMp4DurationSeconds
                : prefs.MaxGifDurationSeconds;

            bool effectiveCaptureSystemAudio = _selectedFormat == RecordingFormat.Mp4
                && _captureSystemAudio
                && IsAacAvailableForCurrentSession();

            RecordingStartRequest request = new()
            {
                Format = _selectedFormat,
                Region = _alignedRegion,
                Fps = fps,
                Mp4Quality = prefs.Mp4Quality,
                CaptureCursor = _captureCursor,
                CaptureSystemAudio = effectiveCaptureSystemAudio,
                OutputFilePath = outputPath,
                TempDirectory = tempDir,
                MaxDurationSeconds = maxDurationSeconds,
                SourceWindowTitle = _sourceWindowTitle
            };

            _activeFps = fps;
            _activeHasAudioTrack = effectiveCaptureSystemAudio;
            _runtimeAudioNotice = null;
            _isRuntimeAudioNoticeWarning = false;
            _elapsedMs = 0;
            _encodingPercent = 0;
            _activeOutputFilePath = outputPath;
            _activeTempDirectory = tempDir;

            client = _clientFactory();
            lock (_clientLifecycleLock)
            {
                _activeClient = client;
            }

            attachedToSession = true;
            AttachClientEvents(client, generation);

            // 启动子进程期间保持 Ready 态（禁用开始按钮、保留取消按钮），待 StartAsync 真正成功后才切入 Recording 态，
            // 杜绝启动竞态期间误触 Stop 导致命令丢失或卡死在 Encoding 0%。
            Task startTask = client.StartAsync(request, cancellationToken);
            if (!startTask.IsCompleted)
            {
                await startTask.ConfigureAwait(false);
            }
            else
            {
                startTask.GetAwaiter().GetResult();
            }

            bool transitionedToRecording = false;
            await InvokeOnUiThreadAsync(() =>
            {
                if (Volatile.Read(ref _disposed) != 0 ||
                    generation != _sessionGeneration ||
                    _isCancelling ||
                    _isFinalizingTerminal ||
                    _state != RecordingSessionState.Ready)
                {
                    return;
                }

                _isStartingWorker = false;
                _state = RecordingSessionState.Recording;
                _frameWindow?.UpdateStateVisual(RecordingSessionState.Recording);
                RefreshControlBarUi();
                transitionedToRecording = true;
            }).ConfigureAwait(false);

            return transitionedToRecording;
        }
        catch (Exception ex)
        {
            RecordingErrorCode errorCode = ex is RecordingOperationException recEx
                ? recEx.ErrorCode
                : RecordingErrorCode.Unknown;

            Task failureTask = Task.CompletedTask;
            bool handledBySession = false;
            await InvokeOnUiThreadAsync(() =>
            {
                if (Volatile.Read(ref _disposed) == 0 &&
                    generation == _sessionGeneration &&
                    !_isCancelling &&
                    !_isFinalizingTerminal &&
                    _state != RecordingSessionState.Idle)
                {
                    _isStartingWorker = false;
                    handledBySession = true;
                    failureTask = EnsureTerminalFinalizedAsync(
                        generation,
                        RecordingWorkerEvent.CreateError(errorCode, $"无法启动录屏子进程：{ex.Message}"));
                }
            }).ConfigureAwait(false);

            if (handledBySession)
            {
                if (!failureTask.IsCompleted)
                {
                    await failureTask.ConfigureAwait(false);
                }
                else
                {
                    failureTask.GetAwaiter().GetResult();
                }
            }
            else if (!attachedToSession)
            {
                ValueTask disposeTask = DisposeClientAsyncSafe(client);
                if (!disposeTask.IsCompleted)
                {
                    await disposeTask.ConfigureAwait(false);
                }

                TryDeleteFileSafe(outputPath);
                TryDeleteDirectorySafe(tempDir);
            }

            return false;
        }
        finally
        {
            if (Volatile.Read(ref _disposed) == 0 &&
                generation == Volatile.Read(ref _sessionGeneration) &&
                _isStartingWorker)
            {
                await InvokeOnUiThreadAsync(() =>
                {
                    if (Volatile.Read(ref _disposed) == 0 &&
                        generation == Volatile.Read(ref _sessionGeneration) &&
                        _isStartingWorker)
                    {
                        _isStartingWorker = false;
                        if (_state == RecordingSessionState.Ready)
                        {
                            RefreshControlBarUi();
                        }
                    }
                }).ConfigureAwait(false);
            }
        }
    }

    public async Task StopRecordingAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            _state != RecordingSessionState.Recording ||
            _isStartingWorker ||
            _isCancelling ||
            _isFinalizingTerminal)
        {
            return;
        }

        IRecordingSessionClient? client;
        lock (_clientLifecycleLock)
        {
            client = _activeClient;
        }

        if (client is null)
        {
            return;
        }

        long generation = _sessionGeneration;
        TransitionToEncodingOnUiThread(initialPercent: 0);

        try
        {
            Task<RecordingWorkerEvent> stopTask = client.StopAsync(cancellationToken);
            if (generation == _sessionGeneration && !_isCancelling && !_isFinalizingTerminal)
            {
                _activeStopTask = stopTask;
            }

            RecordingWorkerEvent terminal = stopTask.IsCompleted
                ? stopTask.GetAwaiter().GetResult()
                : await stopTask.ConfigureAwait(false);

            if (Volatile.Read(ref _disposed) != 0 || generation != Volatile.Read(ref _sessionGeneration))
            {
                return;
            }

            MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, terminal));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (Volatile.Read(ref _disposed) != 0 || generation != Volatile.Read(ref _sessionGeneration))
            {
                return;
            }

            MarshalToUiThread(() =>
            {
                if (Volatile.Read(ref _disposed) == 0 &&
                    generation == Volatile.Read(ref _sessionGeneration) &&
                    !_isCancelling &&
                    !_isFinalizingTerminal)
                {
                    _ = CancelSessionAsync();
                }
            });
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) != 0 || generation != Volatile.Read(ref _sessionGeneration))
            {
                return;
            }

            RecordingErrorCode errorCode = ex is RecordingOperationException recEx
                ? recEx.ErrorCode
                : RecordingErrorCode.WorkerCrashed;

            MarshalToUiThread(() =>
            {
                if (Volatile.Read(ref _disposed) == 0 &&
                    generation == Volatile.Read(ref _sessionGeneration) &&
                    !_isCancelling &&
                    !_isFinalizingTerminal)
                {
                    _ = EnsureTerminalFinalizedAsync(
                        generation,
                        RecordingWorkerEvent.CreateError(errorCode, $"停止录屏时发生异常：{ex.Message}"));
                }
            });
        }
    }

    public Task CancelSessionAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        if (_isCancelling)
        {
            return _activeCancelTask ?? Task.CompletedTask;
        }

        if (_isFinalizingTerminal)
        {
            return _activeTerminalFinalizeTask ?? Task.CompletedTask;
        }

        if (_state == RecordingSessionState.Idle)
        {
            return Task.CompletedTask;
        }

        IRecordingSessionClient? client;
        lock (_clientLifecycleLock)
        {
            client = _activeClient;
        }

        if (client is null && !_isStartingWorker)
        {
            Interlocked.Increment(ref _sessionGeneration);
            ResetSessionToIdle(notifyEnded: false, deletePartialOutput: true, deleteTempDirectory: true);
            try
            {
                SessionCancelled?.Invoke();
            }
            finally
            {
                NotifySessionEndedIfNeeded();
            }

            return Task.CompletedTask;
        }

        long cancelGeneration = Interlocked.Increment(ref _sessionGeneration);
        _isCancelling = true;
        _isStartingWorker = false;

        string? partialOutput = _activeOutputFilePath;
        string? tempDir = _activeTempDirectory;
        _activeOutputFilePath = null;
        _activeTempDirectory = null;
        _activeStopTask = null;

        lock (_clientLifecycleLock)
        {
            _activeClient = null;
            _teardownClient = client;
            _teardownOutputToDelete = partialOutput;
            _teardownTempDirToDelete = tempDir;
        }

        if (client is not null)
        {
            DetachClientEvents(client);
        }

        CloseWindowSafe(ref _controlBarWindow);
        CloseWindowSafe(ref _frameWindow);

        Task cancelWork = RunCancelWorkerAndFinalizeAsync(client, partialOutput, tempDir, cancelGeneration);
        _activeCancelTask = cancelWork;
        return cancelWork;
    }

    private async Task RunCancelWorkerAndFinalizeAsync(
        IRecordingSessionClient? client,
        string? partialOutput,
        string? tempDir,
        long cancelGeneration)
    {
        try
        {
            if (client is not null)
            {
                try
                {
                    Task<RecordingWorkerEvent> cancelTask = client.CancelAsync();
                    if (!cancelTask.IsCompleted)
                    {
                        _ = await cancelTask.ConfigureAwait(false);
                    }
                    else
                    {
                        _ = cancelTask.GetAwaiter().GetResult();
                    }
                }
                catch
                {
                }

                ValueTask disposeTask = DisposeClientAsyncSafe(client);
                if (!disposeTask.IsCompleted)
                {
                    await disposeTask.ConfigureAwait(false);
                }

                lock (_clientLifecycleLock)
                {
                    if (ReferenceEquals(_teardownClient, client))
                    {
                        _teardownClient = null;
                    }
                }
            }
        }
        finally
        {
            // 仅在子进程优雅取消或超时强杀并释放全部句柄后再删除半成品与临时目录。
            TryDeleteFileSafe(partialOutput);
            TryDeleteDirectorySafe(tempDir);

            lock (_clientLifecycleLock)
            {
                if (string.Equals(_teardownOutputToDelete, partialOutput, StringComparison.Ordinal))
                {
                    _teardownOutputToDelete = null;
                }

                if (string.Equals(_teardownTempDirToDelete, tempDir, StringComparison.Ordinal))
                {
                    _teardownTempDirToDelete = null;
                }
            }

            if (Volatile.Read(ref _disposed) == 0 && cancelGeneration == Volatile.Read(ref _sessionGeneration))
            {
                await InvokeOnUiThreadAsync(() =>
                {
                    if (Volatile.Read(ref _disposed) != 0 || cancelGeneration != Volatile.Read(ref _sessionGeneration))
                    {
                        return;
                    }

                    _isCancelling = false;
                    _activeCancelTask = null;
                    ResetSessionToIdle(notifyEnded: false, deletePartialOutput: false, deleteTempDirectory: false);
                    try
                    {
                        SessionCancelled?.Invoke();
                    }
                    finally
                    {
                        NotifySessionEndedIfNeeded();
                    }
                }).ConfigureAwait(false);
            }
        }
    }

    private void AttachClientEvents(IRecordingSessionClient client, long generation)
    {
        _boundReadyHandler = evt => MarshalToUiThread(() => HandleReadyOnUiThread(generation, evt));
        _boundProgressHandler = evt => MarshalToUiThread(() => HandleProgressOnUiThread(generation, evt));
        _boundAudioLevelHandler = evt => MarshalToUiThread(() => HandleAudioLevelOnUiThread(generation, evt));
        _boundEncodingHandler = evt => MarshalToUiThread(() => HandleEncodingProgressOnUiThread(generation, evt));
        _boundCompletedHandler = evt => MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, evt));
        _boundCancelledHandler = evt => MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, evt));
        _boundErrorHandler = evt => MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, evt));

        client.Ready += _boundReadyHandler;
        client.Progress += _boundProgressHandler;
        client.AudioLevel += _boundAudioLevelHandler;
        client.EncodingProgress += _boundEncodingHandler;
        client.Completed += _boundCompletedHandler;
        client.Cancelled += _boundCancelledHandler;
        client.Error += _boundErrorHandler;
    }

    private void DetachClientEvents(IRecordingSessionClient client)
    {
        if (_boundReadyHandler is not null)
        {
            client.Ready -= _boundReadyHandler;
            _boundReadyHandler = null;
        }

        if (_boundProgressHandler is not null)
        {
            client.Progress -= _boundProgressHandler;
            _boundProgressHandler = null;
        }

        if (_boundAudioLevelHandler is not null)
        {
            client.AudioLevel -= _boundAudioLevelHandler;
            _boundAudioLevelHandler = null;
        }

        if (_boundEncodingHandler is not null)
        {
            client.EncodingProgress -= _boundEncodingHandler;
            _boundEncodingHandler = null;
        }

        if (_boundCompletedHandler is not null)
        {
            client.Completed -= _boundCompletedHandler;
            _boundCompletedHandler = null;
        }

        if (_boundCancelledHandler is not null)
        {
            client.Cancelled -= _boundCancelledHandler;
            _boundCancelledHandler = null;
        }

        if (_boundErrorHandler is not null)
        {
            client.Error -= _boundErrorHandler;
            _boundErrorHandler = null;
        }
    }

    private void HandleReadyOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            generation != _sessionGeneration ||
            _isCancelling ||
            _isFinalizingTerminal ||
            (_state != RecordingSessionState.Recording && !(_state == RecordingSessionState.Ready && _isStartingWorker)))
        {
            return;
        }

        _activeHasAudioTrack = evt.HasAudioTrack;
        if (!string.IsNullOrWhiteSpace(evt.AudioNotice))
        {
            _runtimeAudioNotice = evt.AudioNotice.Trim();
            _isRuntimeAudioNoticeWarning = !evt.HasAudioTrack || IsAudioNoticeWarningText(_runtimeAudioNotice);
        }

        if (_state == RecordingSessionState.Recording)
        {
            RefreshControlBarUi();
        }
    }

    private void HandleAudioLevelOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            generation != _sessionGeneration ||
            _isCancelling ||
            _isFinalizingTerminal ||
            (_state != RecordingSessionState.Recording && !(_state == RecordingSessionState.Ready && _isStartingWorker)))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(evt.AudioNotice))
        {
            return;
        }

        _runtimeAudioNotice = evt.AudioNotice.Trim();
        _isRuntimeAudioNoticeWarning = IsAudioNoticeWarningText(_runtimeAudioNotice);
        if (_state == RecordingSessionState.Recording)
        {
            RefreshControlBarUi();
        }
    }

    private static bool IsAudioNoticeWarningText(string notice)
    {
        return notice.Contains("断开", StringComparison.Ordinal)
            || notice.Contains("失败", StringComparison.Ordinal)
            || notice.Contains("静音", StringComparison.Ordinal)
            || notice.Contains("未检测到", StringComparison.Ordinal);
    }

    private void HandleProgressOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            generation != _sessionGeneration ||
            _isCancelling ||
            _isFinalizingTerminal ||
            (_state != RecordingSessionState.Recording && !(_state == RecordingSessionState.Ready && _isStartingWorker)))
        {
            return;
        }

        _elapsedMs = Math.Max(0L, evt.ElapsedMs);
        if (_state == RecordingSessionState.Recording)
        {
            RefreshControlBarUi();
        }
    }

    private void HandleEncodingProgressOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            generation != _sessionGeneration ||
            _isCancelling ||
            _isFinalizingTerminal ||
            _state is not (RecordingSessionState.Recording or RecordingSessionState.Encoding))
        {
            return;
        }

        if (_state == RecordingSessionState.Recording)
        {
            TransitionToEncodingOnUiThread(evt.EncodingPercent);
            return;
        }

        _encodingPercent = Math.Clamp(evt.EncodingPercent, 0, 100);
        RefreshControlBarUi();
    }

    private void HandleWorkerTerminalEventOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            generation != _sessionGeneration ||
            _state == RecordingSessionState.Idle ||
            _isCancelling ||
            _isFinalizingTerminal)
        {
            return;
        }

        _ = EnsureTerminalFinalizedAsync(generation, evt);
    }

    private Task EnsureTerminalFinalizedAsync(long generation, RecordingWorkerEvent evt)
    {
        if (_isFinalizingTerminal)
        {
            return _activeTerminalFinalizeTask ?? Task.CompletedTask;
        }

        if (Volatile.Read(ref _disposed) != 0 ||
            generation != _sessionGeneration ||
            _state == RecordingSessionState.Idle ||
            _isCancelling)
        {
            return Task.CompletedTask;
        }

        _isFinalizingTerminal = true;
        _isStartingWorker = false;

        string finalPath = !string.IsNullOrWhiteSpace(evt.OutputFilePath)
            ? evt.OutputFilePath
            : (_activeOutputFilePath ?? string.Empty);
        string? partialOutputToDelete = evt.Kind == RecordingEventKind.Completed ? null : _activeOutputFilePath;
        string? tempDirToDelete = _activeTempDirectory;
        RecordingFormat format = _selectedFormat;
        int width = _alignedRegion.Width;
        int height = _alignedRegion.Height;
        long elapsedMs = evt.ElapsedMs > 0 ? evt.ElapsedMs : _elapsedMs;
        string sourceTitle = _sourceWindowTitle;
        string sourceProcess = _sourceProcessName;
        MonitorInfo? targetMonitor = _ownerMonitor;
        Task<RecordingWorkerEvent>? stopTask = _activeStopTask;

        _activeStopTask = null;
        _activeOutputFilePath = null;
        _activeTempDirectory = null;

        IRecordingSessionClient? client;
        lock (_clientLifecycleLock)
        {
            client = _activeClient;
            _activeClient = null;
            _teardownClient = client;
            _teardownOutputToDelete = partialOutputToDelete;
            _teardownTempDirToDelete = tempDirToDelete;
        }

        if (client is not null)
        {
            DetachClientEvents(client);
        }

        CloseWindowSafe(ref _controlBarWindow);
        CloseWindowSafe(ref _frameWindow);

        Task finalizeWork = RunTerminalFinalizationCoreAsync(
            generation,
            evt,
            client,
            stopTask,
            finalPath,
            partialOutputToDelete,
            tempDirToDelete,
            format,
            width,
            height,
            elapsedMs,
            sourceTitle,
            sourceProcess,
            targetMonitor);
        _activeTerminalFinalizeTask = finalizeWork;
        return finalizeWork;
    }

    private async Task RunTerminalFinalizationCoreAsync(
        long generation,
        RecordingWorkerEvent evt,
        IRecordingSessionClient? client,
        Task<RecordingWorkerEvent>? stopTask,
        string finalPath,
        string? partialOutputToDelete,
        string? tempDirToDelete,
        RecordingFormat format,
        int width,
        int height,
        long elapsedMs,
        string sourceTitle,
        string sourceProcess,
        MonitorInfo? targetMonitor)
    {
        try
        {
            // 若由 StopRecordingAsync 触发，先等待 StopAsync 优雅等待子进程退出，避免与 DisposeAsync 抢杀。
            if (stopTask is not null && !stopTask.IsCompleted)
            {
                try
                {
                    _ = await stopTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (client is not null)
            {
                ValueTask disposeTask = DisposeClientAsyncSafe(client);
                if (!disposeTask.IsCompleted)
                {
                    await disposeTask.ConfigureAwait(false);
                }

                lock (_clientLifecycleLock)
                {
                    if (ReferenceEquals(_teardownClient, client))
                    {
                        _teardownClient = null;
                    }
                }
            }
        }
        finally
        {
            // 仅在子进程退出并释放所有文件句柄后再清理半成品与临时目录。
            TryDeleteFileSafe(partialOutputToDelete);
            TryDeleteDirectorySafe(tempDirToDelete);

            lock (_clientLifecycleLock)
            {
                if (string.Equals(_teardownOutputToDelete, partialOutputToDelete, StringComparison.Ordinal))
                {
                    _teardownOutputToDelete = null;
                }

                if (string.Equals(_teardownTempDirToDelete, tempDirToDelete, StringComparison.Ordinal))
                {
                    _teardownTempDirToDelete = null;
                }
            }
        }

        if (Volatile.Read(ref _disposed) != 0 || generation != Volatile.Read(ref _sessionGeneration))
        {
            return;
        }

        await InvokeOnUiThreadAsync(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || generation != Volatile.Read(ref _sessionGeneration))
            {
                return;
            }

            Interlocked.Increment(ref _sessionGeneration);
            _isFinalizingTerminal = false;
            _activeTerminalFinalizeTask = null;
            ResetSessionToIdle(notifyEnded: false, deletePartialOutput: false, deleteTempDirectory: false);

            switch (evt.Kind)
            {
                case RecordingEventKind.Completed:
                    {
                        long fileSizeBytes = TryGetFileLength(finalPath, evt.ApproximateBytes);
                        // 剪贴板铁律：仅写入纯 CF_HDROP + DROPEFFECT_COPY，严禁混写 CF_DIB / PNG。
                        bool copied = !string.IsNullOrWhiteSpace(finalPath) && _clipboardService.SetFileDropList([finalPath]);

                        try
                        {
                            NotifySessionEndedIfNeeded();
                        }
                        finally
                        {
                            if (targetMonitor is not null)
                            {
                                RecordingCompleted?.Invoke(new RecordingCompletedInfo(
                                    OutputFilePath: finalPath,
                                    Format: format,
                                    Width: width,
                                    Height: height,
                                    ElapsedMs: elapsedMs,
                                    FileSizeBytes: fileSizeBytes,
                                    UsedHardwareEncoder: evt.UsedHardwareEncoder,
                                    CopiedToClipboard: copied,
                                    SourceWindowTitle: sourceTitle,
                                    SourceProcessName: sourceProcess,
                                    TargetMonitor: targetMonitor));
                            }
                        }

                        break;
                    }

                case RecordingEventKind.Cancelled:
                    {
                        try
                        {
                            SessionCancelled?.Invoke();
                        }
                        finally
                        {
                            NotifySessionEndedIfNeeded();
                        }

                        break;
                    }

                case RecordingEventKind.Error:
                    {
                        RecordingSessionFailureInfo failure = FormatFailureInfo(evt.ErrorCode, evt.ErrorMessage);
                        try
                        {
                            NotifySessionEndedIfNeeded();
                        }
                        finally
                        {
                            SessionFailed?.Invoke(failure);
                        }

                        break;
                    }
            }
        }).ConfigureAwait(false);
    }
}
