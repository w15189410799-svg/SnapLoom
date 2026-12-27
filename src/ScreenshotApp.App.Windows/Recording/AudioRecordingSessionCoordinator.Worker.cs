using System.IO;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class AudioRecordingSessionCoordinator
{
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

        if (!CanStartCurrentFormat())
        {
            RefreshBarUi();
            return false;
        }

        _isStartingWorker = true;
        RefreshBarUi();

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
            string fileName = RecordingFileNaming.FormatAudioFileName(
                RecordingFileNaming.DefaultAudioFileNameTemplate,
                _selectedFormat,
                _clock());
            outputPath = RecordingRegionMath.ResolveUniqueOutputPath(outputDirectory, fileName, _selectedFormat);

            tempDir = Path.Combine(_tempRootDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            RecordingStartRequest request = new()
            {
                Format = _selectedFormat,
                Region = default,
                Fps = 0,
                CaptureCursor = false,
                CaptureSystemAudio = true,
                OutputFilePath = outputPath,
                TempDirectory = tempDir,
                MaxDurationSeconds = prefs.MaxAudioDurationSeconds,
                SourceWindowTitle = string.Empty
            };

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
                _barWindow?.ResetAudioLevels();
                RefreshBarUi();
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
                        RecordingWorkerEvent.CreateError(errorCode, $"无法启动系统内录子进程：{ex.Message}"));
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
                            RefreshBarUi();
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
                        RecordingWorkerEvent.CreateError(errorCode, $"停止系统内录时发生异常：{ex.Message}"));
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

        CloseWindowSafe(ref _barWindow);

        Task cancelWork = RunCancelWorkerAndFinalizeAsync(client, partialOutput, tempDir, cancelGeneration);
        _activeCancelTask = cancelWork;
        return cancelWork;
    }
}
