using System.IO;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class AudioRecordingSessionCoordinator
{
    void IAudioRecordingBarCallbacks.RequestStartRecording() => _ = StartRecordingAsync();

    void IAudioRecordingBarCallbacks.RequestStopRecording() => _ = StopRecordingAsync();

    void IAudioRecordingBarCallbacks.RequestCancelSession() => _ = CancelSessionAsync();

    void IAudioRecordingBarCallbacks.RequestSwitchFormat(RecordingFormat format) => _ = SetFormat(format);

    void IAudioRecordingBarCallbacks.CommitDraggedBarBounds(PixelRect draggedBounds)
    {
        if (!IsSessionActive || draggedBounds.IsEmpty || _barWindow is null)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        PixelRect clamped = monitors.Count > 0
            ? ScrollOverlayPlacementMath.ClampPanelToMonitors(draggedBounds, monitors)
            : draggedBounds;

        _hasUserDraggedBar = true;
        _userDraggedBarBounds = clamped;

        if (_barWindow.IsVisible && _barWindow.WindowHandle != nint.Zero)
        {
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_barWindow.WindowHandle, clamped.X, clamped.Y);
        }
    }

    void IAudioRecordingBarCallbacks.AlignBarAfterLayout(PixelRect actualBounds)
    {
        if (!IsSessionActive ||
            _isAligningBar ||
            actualBounds.IsEmpty ||
            _barWindow is not { IsVisible: true } ||
            _barWindow.WindowHandle == nint.Zero)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            return;
        }

        _isAligningBar = true;
        try
        {
            PixelRect target;
            if (!_hasInitialBarPlacement && !_hasUserDraggedBar && _ownerMonitor is not null)
            {
                target = ComputeBottomCenterBounds(_ownerMonitor, actualBounds.Width, actualBounds.Height, monitors);
                _hasInitialBarPlacement = true;
            }
            else
            {
                // 首次定位完成后，Ready → Recording → Encoding 与提示栏展开均原地锚定物理左上角 (X, Y)，仅超屏时最小夹紧。
                target = ScrollOverlayPlacementMath.ClampPanelToMonitors(actualBounds, monitors, edgeMarginPhysical: 0);
                if (_hasUserDraggedBar)
                {
                    _userDraggedBarBounds = target;
                }
            }

            if (target.X != actualBounds.X || target.Y != actualBounds.Y)
            {
                _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_barWindow.WindowHandle, target.X, target.Y);
            }
        }
        finally
        {
            _isAligningBar = false;
        }
    }

    void IAudioRecordingBarCallbacks.HandleBarClosedExternally(AudioRecordingBarWindow closedWindow)
    {
        if (ReferenceEquals(_barWindow, closedWindow))
        {
            _barWindow = null;
        }

        if (IsSessionActive)
        {
            _ = CancelSessionAsync();
        }
    }

    internal static PixelRect ComputeBottomCenterBounds(
        MonitorInfo targetMonitor,
        int physWidth,
        int physHeight,
        IReadOnlyList<MonitorInfo> monitors)
    {
        PixelRect workArea = targetMonitor.WorkAreaBounds.IsEmpty
            ? targetMonitor.PhysicalBounds
            : targetMonitor.WorkAreaBounds;
        int bottomMargin = Math.Max(16, DpiScaleMath.ToPhysicalPixel(24.0, targetMonitor.ScaleY));
        int desiredX = workArea.Left + ((workArea.Width - physWidth) / 2);
        int desiredY = workArea.Bottom - bottomMargin - physHeight;
        PixelRect desired = new(desiredX, desiredY, Math.Max(1, physWidth), Math.Max(1, physHeight));
        return monitors.Count > 0
            ? ScrollOverlayPlacementMath.ClampPanelToMonitors(desired, monitors)
            : desired;
    }

    private MonitorInfo ResolveCursorMonitor(IReadOnlyList<MonitorInfo> monitors)
    {
        if (_cursorPositionProvider() is { } cursor)
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                PixelRect bounds = monitors[i].PhysicalBounds;
                if (!bounds.IsEmpty &&
                    cursor.PhysicalX >= bounds.Left && cursor.PhysicalX < bounds.Right &&
                    cursor.PhysicalY >= bounds.Top && cursor.PhysicalY < bounds.Bottom)
                {
                    return monitors[i];
                }
            }
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].IsPrimary)
            {
                return monitors[i];
            }
        }

        return monitors[0];
    }

    private static PixelRect ComputeInitialBarBounds(
        AudioRecordingBarWindow bar,
        IReadOnlyList<MonitorInfo> monitors,
        MonitorInfo targetMonitor)
    {
        (double logicalW, double logicalH) = bar.MeasureDesiredLogicalSize();
        int physW = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalW, targetMonitor.ScaleX));
        int physH = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalH, targetMonitor.ScaleY));
        return ComputeBottomCenterBounds(targetMonitor, physW, physH, monitors);
    }

    private void TransitionToEncodingOnUiThread(int initialPercent)
    {
        _state = RecordingSessionState.Encoding;
        _encodingPercent = Math.Clamp(initialPercent, 0, 100);
        _barWindow?.ResetAudioLevels();
        RefreshBarUi();
    }

    private void ResetSessionToIdle(bool notifyEnded, bool deletePartialOutput, bool deleteTempDirectory = true)
    {
        string? outputToDelete = deletePartialOutput ? _activeOutputFilePath : null;
        string? tempDirToDelete = deleteTempDirectory ? _activeTempDirectory : null;

        _state = RecordingSessionState.Idle;
        _isStartingWorker = false;
        _ownerMonitor = null;
        _probeResult = null;
        _runtimeAudioNotice = null;
        _isRuntimeAudioNoticeWarning = false;
        _elapsedMs = 0;
        _encodingPercent = 0;
        _activeOutputFilePath = null;
        _activeTempDirectory = null;
        _hasInitialBarPlacement = false;
        _hasUserDraggedBar = false;
        _userDraggedBarBounds = PixelRect.Empty;
        _isAligningBar = false;

        CloseWindowSafe(ref _barWindow);

        TryDeleteFileSafe(outputToDelete);
        TryDeleteDirectorySafe(tempDirToDelete);

        if (notifyEnded)
        {
            NotifySessionEndedIfNeeded();
        }
    }

    private void NotifySessionEndedIfNeeded()
    {
        if (!_beforeNotified)
        {
            return;
        }

        _beforeNotified = false;
        AudioRecordingSessionEnded?.Invoke();
    }

    private void RefreshBarUi()
    {
        _barWindow?.UpdateSnapshot(BuildBarSnapshot());
    }

    private bool IsM4aAvailableForCurrentSession()
    {
        return _probeResult is { MissingMediaFeaturePack: false, IsAacAvailable: true };
    }

    private bool CanStartCurrentFormat()
    {
        if (_selectedFormat == RecordingFormat.Wav)
        {
            return true;
        }

        return IsM4aAvailableForCurrentSession();
    }

    private AudioRecordingBarSnapshot BuildBarSnapshot()
    {
        bool missingPack = _probeResult is { MissingMediaFeaturePack: true };
        bool isAacAvailable = _probeResult is { IsAacAvailable: true, MissingMediaFeaturePack: false };
        bool m4aBlocked = _selectedFormat == RecordingFormat.M4a && (missingPack || !isAacAvailable);
        bool canStart = !m4aBlocked
            && !_isStartingWorker
            && !_isCancelling
            && !_isFinalizingTerminal;

        string? noticeText = null;
        bool isWarning = false;
        bool showSwitchToWav = false;

        if (_state == RecordingSessionState.Ready && m4aBlocked)
        {
            noticeText = missingPack
                ? "当前系统缺少 Windows 媒体功能包，暂无法录 M4A，可一键改用无损 WAV。"
                : "未检测到可用的 Media Foundation AAC 编码器，暂无法录 M4A，可一键改用 WAV。";
            isWarning = true;
            showSwitchToWav = true;
        }
        else if (_state == RecordingSessionState.Recording && !string.IsNullOrWhiteSpace(_runtimeAudioNotice))
        {
            noticeText = _runtimeAudioNotice;
            isWarning = _isRuntimeAudioNoticeWarning;
        }

        return new AudioRecordingBarSnapshot(
            State: _state,
            Format: _selectedFormat,
            ElapsedMs: _elapsedMs,
            EncodingPercent: _encodingPercent,
            MissingMediaFeaturePack: missingPack,
            IsAacAvailable: isAacAvailable,
            NoticeText: noticeText,
            IsNoticeWarning: isWarning,
            CanStartRecording: canStart,
            ShowSwitchToWavAction: showSwitchToWav);
    }

    private MediaFoundationProbeResult RunProbeSafe()
    {
        try
        {
            return _mediaFoundationProbe();
        }
        catch (Exception ex)
        {
            return new MediaFoundationProbeResult(
                IsMp4Available: false,
                HasHardwareH264Encoder: false,
                HasSoftwareH264Encoder: false,
                MissingMediaFeaturePack: false,
                DiagnosticSummary: ex.Message,
                IsAacAvailable: false);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        MarshalToUiThread(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || !IsSessionActive || _barWindow is null)
            {
                return;
            }

            if (_barWindow.WindowHandle != nint.Zero &&
                Win32WindowHelper.TryGetWindowPhysicalRect(_barWindow.WindowHandle, out PixelRect rect))
            {
                ((IAudioRecordingBarCallbacks)this).CommitDraggedBarBounds(rect);
            }
        });
    }

    private void MarshalToUiThread(Action action)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            action();
            return;
        }

        try
        {
            _ = _dispatcher.BeginInvoke(action);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private Task InvokeOnUiThreadAsync(Action action)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        if (_dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        try
        {
            return _dispatcher.InvokeAsync(action).Task;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or TaskCanceledException)
        {
            return Task.CompletedTask;
        }
    }

    internal static RecordingSessionFailureInfo FormatAudioFailureInfo(RecordingErrorCode code, string? detail)
    {
        string safeDetail = string.IsNullOrWhiteSpace(detail) ? string.Empty : detail.Trim();
        return code switch
        {
            RecordingErrorCode.MediaFeaturePackMissing => new RecordingSessionFailureInfo(
                code,
                "缺少 Windows 媒体功能包",
                string.IsNullOrEmpty(safeDetail)
                    ? "当前系统缺少 Windows Media Feature Pack，无法封装 M4A，建议改用 WAV 格式内录。"
                    : safeDetail,
                CanFallbackToGif: false),
            RecordingErrorCode.AudioDeviceUnavailable => new RecordingSessionFailureInfo(
                code,
                "音频输出设备不可用",
                string.IsNullOrEmpty(safeDetail)
                    ? "未检测到可用的系统默认音频播放设备，请连接扬声器或耳机后重试。"
                    : safeDetail,
                CanFallbackToGif: false),
            RecordingErrorCode.DiskFull => new RecordingSessionFailureInfo(
                code,
                "磁盘空间不足",
                string.IsNullOrEmpty(safeDetail) ? "目标磁盘空间不足，系统内录已安全中止。" : safeDetail,
                CanFallbackToGif: false),
            RecordingErrorCode.WorkerCrashed => new RecordingSessionFailureInfo(
                code,
                "系统内录子进程意外中止",
                string.IsNullOrEmpty(safeDetail)
                    ? "系统内录工作进程意外退出，已清理临时文件并恢复空闲状态。"
                    : safeDetail,
                CanFallbackToGif: false),
            _ => new RecordingSessionFailureInfo(
                code,
                "系统内录失败",
                string.IsNullOrEmpty(safeDetail) ? "系统内录过程中发生未知错误，已自动恢复空闲状态。" : safeDetail,
                CanFallbackToGif: false)
        };
    }

    private static long TryGetFileLength(string? filePath, long fallbackBytes)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            try
            {
                FileInfo info = new(filePath);
                if (info.Exists)
                {
                    return info.Length;
                }
            }
            catch
            {
            }
        }

        return Math.Max(0L, fallbackBytes);
    }

    private static ValueTask DisposeClientAsyncSafe(IRecordingSessionClient? client)
    {
        if (client is null)
        {
            return ValueTask.CompletedTask;
        }

        try
        {
            ValueTask disposeTask = client.DisposeAsync();
            if (disposeTask.IsCompletedSuccessfully)
            {
                disposeTask.GetAwaiter().GetResult();
                return ValueTask.CompletedTask;
            }

            return AwaitDisposeAsyncSafe(disposeTask);
        }
        catch
        {
            return ValueTask.CompletedTask;
        }

        static async ValueTask AwaitDisposeAsyncSafe(ValueTask pending)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static void DisposeClientSafe(IRecordingSessionClient? client)
    {
        if (client is null)
        {
            return;
        }

        try
        {
            client.Dispose();
        }
        catch
        {
        }
    }

    private static void TryDeleteFileSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectorySafe(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        try
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive: true);
            }
        }
        catch
        {
        }
    }

    private static void CloseWindowSafe(ref AudioRecordingBarWindow? window)
    {
        AudioRecordingBarWindow? target = window;
        window = null;
        if (target is null)
        {
            return;
        }

        try
        {
            target.CloseForDisposal();
        }
        catch
        {
        }
    }
}
