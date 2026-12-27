using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class AudioRecordingSessionCoordinator
{
    private Action<RecordingWorkerEvent>? _boundReadyHandler;
    private Action<RecordingWorkerEvent>? _boundProgressHandler;
    private Action<RecordingWorkerEvent>? _boundAudioLevelHandler;
    private Action<RecordingWorkerEvent>? _boundEncodingHandler;
    private Action<RecordingWorkerEvent>? _boundCompletedHandler;
    private Action<RecordingWorkerEvent>? _boundCancelledHandler;
    private Action<RecordingWorkerEvent>? _boundErrorHandler;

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
        if (!IsActiveEventGeneration(generation))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(evt.AudioNotice))
        {
            _runtimeAudioNotice = evt.AudioNotice.Trim();
            _isRuntimeAudioNoticeWarning = IsAudioNoticeWarningText(_runtimeAudioNotice);
            if (_state == RecordingSessionState.Recording)
            {
                RefreshBarUi();
            }
        }
    }

    private void HandleAudioLevelOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (!IsActiveEventGeneration(generation))
        {
            return;
        }

        // 20Hz 零 GC 热路径：直接更新预声明 ScaleTransform 电平柱，仅秒数变化或收到设备提示时刷新快照。
        if (_state == RecordingSessionState.Recording)
        {
            _barWindow?.UpdateAudioLevel(evt.AudioRms, evt.AudioPeak);
        }

        bool needsSnapshotRefresh = false;
        if (evt.ElapsedMs > _elapsedMs)
        {
            long prevSec = _elapsedMs / 1000L;
            _elapsedMs = evt.ElapsedMs;
            if ((_elapsedMs / 1000L) != prevSec)
            {
                needsSnapshotRefresh = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(evt.AudioNotice))
        {
            string trimmed = evt.AudioNotice.Trim();
            bool isWarning = IsAudioNoticeWarningText(trimmed);
            if (!string.Equals(_runtimeAudioNotice, trimmed, StringComparison.Ordinal) ||
                _isRuntimeAudioNoticeWarning != isWarning)
            {
                _runtimeAudioNotice = trimmed;
                _isRuntimeAudioNoticeWarning = isWarning;
                needsSnapshotRefresh = true;
            }
        }

        if (needsSnapshotRefresh && _state == RecordingSessionState.Recording)
        {
            RefreshBarUi();
        }
    }

    private void HandleProgressOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (!IsActiveEventGeneration(generation))
        {
            return;
        }

        _elapsedMs = Math.Max(0L, evt.ElapsedMs);
        if (_state == RecordingSessionState.Recording)
        {
            RefreshBarUi();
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
        RefreshBarUi();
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
        long elapsedMs = evt.ElapsedMs > 0 ? evt.ElapsedMs : _elapsedMs;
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

        CloseWindowSafe(ref _barWindow);

        Task finalizeWork = RunTerminalFinalizationCoreAsync(
            generation,
            evt,
            client,
            stopTask,
            finalPath,
            partialOutputToDelete,
            tempDirToDelete,
            format,
            elapsedMs,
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
        long elapsedMs,
        MonitorInfo? targetMonitor)
    {
        try
        {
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
                        // 剪贴板铁律：仅写入纯 CF_HDROP，绝不混写 CF_DIB / PNG。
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
                                    Width: 0,
                                    Height: 0,
                                    ElapsedMs: elapsedMs,
                                    FileSizeBytes: fileSizeBytes,
                                    UsedHardwareEncoder: false,
                                    CopiedToClipboard: copied,
                                    SourceWindowTitle: string.Empty,
                                    SourceProcessName: string.Empty,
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
                        RecordingSessionFailureInfo failure = FormatAudioFailureInfo(evt.ErrorCode, evt.ErrorMessage);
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

    private bool IsActiveEventGeneration(long generation)
    {
        return Volatile.Read(ref _disposed) == 0
            && generation == _sessionGeneration
            && !_isCancelling
            && !_isFinalizingTerminal
            && (_state == RecordingSessionState.Recording || (_state == RecordingSessionState.Ready && _isStartingWorker));
    }

    private static bool IsAudioNoticeWarningText(string notice)
    {
        return notice.Contains("断开", StringComparison.Ordinal)
            || notice.Contains("失败", StringComparison.Ordinal)
            || notice.Contains("静音", StringComparison.Ordinal)
            || notice.Contains("未检测到", StringComparison.Ordinal);
    }
}
