using System.IO;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class RecordingSessionCoordinator
{
    private Action<RecordingWorkerEvent>? _boundProgressHandler;
    private Action<RecordingWorkerEvent>? _boundEncodingHandler;
    private Action<RecordingWorkerEvent>? _boundCompletedHandler;
    private Action<RecordingWorkerEvent>? _boundCancelledHandler;
    private Action<RecordingWorkerEvent>? _boundErrorHandler;

    public async Task<bool> StartRecordingAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || _state != RecordingSessionState.Ready || _isStartingWorker)
        {
            return false;
        }

        if (_selectedFormat == RecordingFormat.Mp4 && _probeResult is { MissingMediaFeaturePack: true })
        {
            RefreshControlBarUi();
            return false;
        }

        _isStartingWorker = true;
        long generation = _sessionGeneration;
        IRecordingSessionClient? client = null;
        string? outputPath = null;
        string? tempDir = null;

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

            RecordingStartRequest request = new()
            {
                Format = _selectedFormat,
                Region = _alignedRegion,
                Fps = fps,
                Mp4Quality = prefs.Mp4Quality,
                CaptureCursor = _captureCursor,
                OutputFilePath = outputPath,
                TempDirectory = tempDir,
                MaxDurationSeconds = maxDurationSeconds,
                SourceWindowTitle = _sourceWindowTitle
            };

            _activeFps = fps;
            _elapsedMs = 0;
            _encodingPercent = 0;
            _activeOutputFilePath = outputPath;
            _activeTempDirectory = tempDir;

            client = _clientFactory();
            _activeClient = client;
            AttachClientEvents(client, generation);

            _state = RecordingSessionState.Recording;
            _frameWindow?.UpdateStateVisual(RecordingSessionState.Recording);
            RefreshControlBarUi();

            await client.StartAsync(request, cancellationToken);
            return generation == _sessionGeneration;
        }
        catch (Exception ex)
        {
            if (generation == _sessionGeneration)
            {
                HandleFailureOnUiThread(
                    generation,
                    RecordingErrorCode.Unknown,
                    $"无法启动录屏子进程：{ex.Message}");
            }
            else
            {
                DisposeClientSafe(client);
                TryDeleteFileSafe(outputPath);
                TryDeleteDirectorySafe(tempDir);
            }

            return false;
        }
        finally
        {
            _isStartingWorker = false;
        }
    }

    public async Task StopRecordingAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || _state != RecordingSessionState.Recording)
        {
            return;
        }

        IRecordingSessionClient? client = _activeClient;
        if (client is null)
        {
            return;
        }

        long generation = _sessionGeneration;
        TransitionToEncodingOnUiThread(initialPercent: 0);

        try
        {
            RecordingWorkerEvent terminal = await client.StopAsync(cancellationToken);
            MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, terminal));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await CancelSessionAsync();
        }
        catch (Exception ex)
        {
            MarshalToUiThread(() => HandleFailureOnUiThread(
                generation,
                RecordingErrorCode.WorkerCrashed,
                $"停止录屏时发生异常：{ex.Message}"));
        }
    }

    public async Task CancelSessionAsync()
    {
        if (_state == RecordingSessionState.Idle)
        {
            return;
        }

        _sessionGeneration++;
        IRecordingSessionClient? client = _activeClient;
        _activeClient = null;
        string? partialOutput = _activeOutputFilePath;
        string? tempDir = _activeTempDirectory;

        ResetSessionToIdle(notifyEnded: false, deletePartialOutput: false);

        try
        {
            if (client is not null)
            {
                DetachClientEvents(client);
                try
                {
                    _ = await client.CancelAsync();
                }
                catch
                {
                }
            }
        }
        finally
        {
            DisposeClientSafe(client);
            TryDeleteFileSafe(partialOutput);
            TryDeleteDirectorySafe(tempDir);
            try
            {
                SessionCancelled?.Invoke();
            }
            finally
            {
                NotifySessionEndedIfNeeded();
            }
        }
    }

    private void AttachClientEvents(IRecordingSessionClient client, long generation)
    {
        _boundProgressHandler = evt => MarshalToUiThread(() => HandleProgressOnUiThread(generation, evt));
        _boundEncodingHandler = evt => MarshalToUiThread(() => HandleEncodingProgressOnUiThread(generation, evt));
        _boundCompletedHandler = evt => MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, evt));
        _boundCancelledHandler = evt => MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, evt));
        _boundErrorHandler = evt => MarshalToUiThread(() => HandleWorkerTerminalEventOnUiThread(generation, evt));

        client.Progress += _boundProgressHandler;
        client.EncodingProgress += _boundEncodingHandler;
        client.Completed += _boundCompletedHandler;
        client.Cancelled += _boundCancelledHandler;
        client.Error += _boundErrorHandler;
    }

    private void DetachClientEvents(IRecordingSessionClient client)
    {
        if (_boundProgressHandler is not null)
        {
            client.Progress -= _boundProgressHandler;
            _boundProgressHandler = null;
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

    private void HandleProgressOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (generation != _sessionGeneration || _state != RecordingSessionState.Recording)
        {
            return;
        }

        _elapsedMs = Math.Max(0L, evt.ElapsedMs);
        RefreshControlBarUi();
    }

    private void HandleEncodingProgressOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (generation != _sessionGeneration || _state is not (RecordingSessionState.Recording or RecordingSessionState.Encoding))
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
        if (generation != _sessionGeneration || _state == RecordingSessionState.Idle)
        {
            return;
        }

        switch (evt.Kind)
        {
            case RecordingEventKind.Completed:
                HandleCompletedOnUiThread(generation, evt);
                break;

            case RecordingEventKind.Cancelled:
                HandleWorkerCancelledOnUiThread(generation);
                break;

            case RecordingEventKind.Error:
                HandleFailureOnUiThread(generation, evt.ErrorCode, evt.ErrorMessage);
                break;
        }
    }

    private void HandleCompletedOnUiThread(long generation, RecordingWorkerEvent evt)
    {
        if (generation != _sessionGeneration || _state == RecordingSessionState.Idle)
        {
            return;
        }

        _sessionGeneration++;
        string finalPath = !string.IsNullOrWhiteSpace(evt.OutputFilePath)
            ? evt.OutputFilePath
            : (_activeOutputFilePath ?? string.Empty);
        RecordingFormat format = _selectedFormat;
        int width = _alignedRegion.Width;
        int height = _alignedRegion.Height;
        long elapsedMs = evt.ElapsedMs > 0 ? evt.ElapsedMs : _elapsedMs;
        long fileSizeBytes = TryGetFileLength(finalPath, evt.ApproximateBytes);
        string sourceTitle = _sourceWindowTitle;
        string sourceProcess = _sourceProcessName;
        MonitorInfo targetMonitor = _ownerMonitor!;
        IRecordingSessionClient? client = _activeClient;
        _activeClient = null;
        string? tempDir = _activeTempDirectory;

        try
        {
            if (client is not null)
            {
                DetachClientEvents(client);
                DisposeClientSafe(client);
            }

            ResetSessionToIdle(notifyEnded: false, deletePartialOutput: false);
        }
        finally
        {
            TryDeleteDirectorySafe(tempDir);
        }

        // 剪贴板铁律：仅写入纯 CF_HDROP + DROPEFFECT_COPY，严禁混写 CF_DIB / PNG。
        bool copied = !string.IsNullOrWhiteSpace(finalPath) && _clipboardService.SetFileDropList([finalPath]);

        try
        {
            NotifySessionEndedIfNeeded();
        }
        finally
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
}
