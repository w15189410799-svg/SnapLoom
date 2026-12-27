using System.IO;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class RecordingSessionCoordinator
{
    void IRecordingControlBarCallbacks.RequestStartRecording() => _ = StartRecordingAsync();

    void IRecordingControlBarCallbacks.RequestStopRecording() => _ = StopRecordingAsync();

    void IRecordingControlBarCallbacks.RequestCancelSession() => _ = CancelSessionAsync();

    void IRecordingControlBarCallbacks.RequestSwitchFormat(RecordingFormat format) => _ = SetFormat(format);

    void IRecordingControlBarCallbacks.RequestToggleCaptureCursor() => ToggleCaptureCursor();

    void IRecordingControlBarCallbacks.RequestToggleCaptureSystemAudio() => ToggleCaptureSystemAudio();

    void IRecordingControlBarCallbacks.CommitDraggedControlBarBounds(PixelRect draggedBounds)
    {
        if (!IsSessionActive || draggedBounds.IsEmpty || _controlBarWindow is null)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        PixelRect clamped = monitors.Count > 0
            ? ScrollOverlayPlacementMath.ClampPanelToMonitors(draggedBounds, monitors)
            : draggedBounds;

        _hasUserDraggedBar = true;
        _userDraggedBarBounds = clamped;

        if (_controlBarWindow.IsVisible && _controlBarWindow.WindowHandle != nint.Zero)
        {
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_controlBarWindow.WindowHandle, clamped.X, clamped.Y);
        }
    }

    void IRecordingControlBarCallbacks.AlignControlBarAfterLayout(PixelRect actualBounds)
    {
        if (!IsSessionActive ||
            _isAligningBar ||
            actualBounds.IsEmpty ||
            _controlBarWindow is not { IsVisible: true } ||
            _controlBarWindow.WindowHandle == nint.Zero)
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
            if (!_hasInitialBarPlacement && !_hasUserDraggedBar)
            {
                ScrollPanelPlacementResult placement = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
                    _alignedSelectionRect,
                    actualBounds.Width,
                    actualBounds.Height,
                    monitors,
                    ScrollOverlayPlacementMath.DefaultFrameBorderPhysicalPixels);
                target = placement.PanelPhysicalBounds;
                _hasInitialBarPlacement = true;
            }
            else
            {
                // 首次定位完成后，任何状态切换或提示条显隐均原地锚定当前物理左上角 (X, Y)，仅防出屏夹紧。
                target = ScrollOverlayPlacementMath.ClampPanelToMonitors(actualBounds, monitors, edgeMarginPhysical: 0);
                if (_hasUserDraggedBar)
                {
                    _userDraggedBarBounds = target;
                }
            }

            if (target.X != actualBounds.X || target.Y != actualBounds.Y)
            {
                _ = Win32WindowHelper.MoveTopmostWindowNoActivate(
                    _controlBarWindow.WindowHandle,
                    target.X,
                    target.Y);
            }
        }
        finally
        {
            _isAligningBar = false;
        }
    }

    void IRecordingControlBarCallbacks.HandleControlBarClosedExternally(RecordingControlBarWindow closedWindow)
    {
        if (ReferenceEquals(_controlBarWindow, closedWindow))
        {
            _controlBarWindow = null;
        }

        if (IsSessionActive)
        {
            _ = CancelSessionAsync();
        }
    }

    private void TransitionToEncodingOnUiThread(int initialPercent)
    {
        _state = RecordingSessionState.Encoding;
        _encodingPercent = Math.Clamp(initialPercent, 0, 100);
        CloseWindowSafe(ref _frameWindow);
        RefreshControlBarUi();
    }

    private void ResetSessionToIdle(bool notifyEnded, bool deletePartialOutput, bool deleteTempDirectory = true)
    {
        string? outputToDelete = deletePartialOutput ? _activeOutputFilePath : null;
        string? tempDirToDelete = deleteTempDirectory ? _activeTempDirectory : null;

        _state = RecordingSessionState.Idle;
        _isStartingWorker = false;
        _ownerMonitor = null;
        _alignedSelectionRect = PixelRect.Empty;
        _alignedRegion = default;
        _wasCrossMonitorCropped = false;
        _probeResult = null;
        _activeHasAudioTrack = false;
        _runtimeAudioNotice = null;
        _isRuntimeAudioNoticeWarning = false;
        _elapsedMs = 0;
        _encodingPercent = 0;
        _sourceWindowTitle = string.Empty;
        _sourceProcessName = string.Empty;
        _activeOutputFilePath = null;
        _activeTempDirectory = null;
        _hasInitialBarPlacement = false;
        _hasUserDraggedBar = false;
        _userDraggedBarBounds = PixelRect.Empty;
        _isAligningBar = false;

        CloseWindowSafe(ref _controlBarWindow);
        CloseWindowSafe(ref _frameWindow);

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
        RecordingSessionEnded?.Invoke();
    }

    private void RefreshControlBarUi()
    {
        _controlBarWindow?.UpdateSnapshot(BuildControlBarSnapshot());
    }

    private RecordingControlBarSnapshot BuildControlBarSnapshot()
    {
        bool missingPack = _probeResult is { MissingMediaFeaturePack: true };
        bool isAacAvailable = IsAacAvailableForCurrentSession();
        bool canStart = !(_selectedFormat == RecordingFormat.Mp4 && missingPack)
            && !_isStartingWorker
            && !_isCancelling
            && !_isFinalizingTerminal;
        string? noticeText = null;
        bool isWarning = false;

        if (_state == RecordingSessionState.Ready)
        {
            if (missingPack && _selectedFormat == RecordingFormat.Mp4)
            {
                noticeText = "当前系统缺少 Windows 媒体功能包，暂无法录 MP4，可一键切 GIF 录制。";
                isWarning = true;
            }
            else if (_wasCrossMonitorCropped)
            {
                noticeText = "选区跨屏，已自动对齐至主覆盖显示器边界。";
            }
        }
        else if (_state == RecordingSessionState.Recording && !string.IsNullOrWhiteSpace(_runtimeAudioNotice))
        {
            noticeText = _runtimeAudioNotice;
            isWarning = _isRuntimeAudioNoticeWarning;
        }

        return new RecordingControlBarSnapshot(
            State: _state,
            Format: _selectedFormat,
            Fps: _activeFps,
            CaptureCursor: _captureCursor,
            Width: _alignedRegion.Width,
            Height: _alignedRegion.Height,
            ElapsedMs: _elapsedMs,
            EncodingPercent: _encodingPercent,
            WasCrossMonitorCropped: _wasCrossMonitorCropped,
            MissingMediaFeaturePack: missingPack,
            NoticeText: noticeText,
            IsNoticeWarning: isWarning,
            CanStartRecording: canStart,
            CaptureSystemAudio: _captureSystemAudio,
            IsAacAvailable: isAacAvailable,
            HasAudioTrack: _activeHasAudioTrack);
    }

    private bool IsAacAvailableForCurrentSession()
    {
        return _probeResult is { IsAacAvailable: true, MissingMediaFeaturePack: false };
    }

    private PixelRect ComputeControlBarBounds(
        RecordingControlBarWindow bar,
        IReadOnlyList<MonitorInfo> monitors,
        MonitorInfo ownerMonitor)
    {
        (double logicalW, double logicalH) = bar.MeasureDesiredLogicalSize();
        int physW = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalW, ownerMonitor.ScaleX));
        int physH = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalH, ownerMonitor.ScaleY));

        ScrollPanelPlacementResult placement = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            _alignedSelectionRect,
            physW,
            physH,
            monitors,
            ScrollOverlayPlacementMath.DefaultFrameBorderPhysicalPixels);
        return placement.PanelPhysicalBounds;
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
                DiagnosticSummary: ex.Message);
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
            if (Volatile.Read(ref _disposed) != 0 || !IsSessionActive || _controlBarWindow is null)
            {
                return;
            }

            if (_controlBarWindow.WindowHandle != nint.Zero &&
                Win32WindowHelper.TryGetWindowPhysicalRect(_controlBarWindow.WindowHandle, out PixelRect rect))
            {
                ((IRecordingControlBarCallbacks)this).CommitDraggedControlBarBounds(rect);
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

    private static int ResolveFpsForFormat(RecordingFormat format, RecordingPreferences prefs)
    {
        return format == RecordingFormat.Gif ? prefs.GifFps : prefs.Mp4Fps;
    }

    internal static RecordingSessionFailureInfo FormatFailureInfo(RecordingErrorCode code, string? detail)
    {
        string safeDetail = string.IsNullOrWhiteSpace(detail) ? string.Empty : detail.Trim();
        return code switch
        {
            RecordingErrorCode.MediaFeaturePackMissing => new RecordingSessionFailureInfo(
                code,
                "缺少 Windows 媒体功能包",
                string.IsNullOrEmpty(safeDetail)
                    ? "当前系统缺少 Windows Media Feature Pack，无法录制 MP4，建议改用 GIF 格式录制。"
                    : safeDetail,
                CanFallbackToGif: true),
            RecordingErrorCode.WorkerCrashed => new RecordingSessionFailureInfo(
                code,
                "录屏子进程意外中止",
                string.IsNullOrEmpty(safeDetail)
                    ? "录屏工作进程意外退出，已清理临时文件并恢复空闲状态。"
                    : safeDetail,
                CanFallbackToGif: false),
            RecordingErrorCode.DiskFull => new RecordingSessionFailureInfo(
                code,
                "磁盘空间不足",
                string.IsNullOrEmpty(safeDetail) ? "目标磁盘空间不足，录屏已安全中止。" : safeDetail,
                CanFallbackToGif: false),
            RecordingErrorCode.CaptureAccessDenied => new RecordingSessionFailureInfo(
                code,
                "画面采集受限",
                string.IsNullOrEmpty(safeDetail) ? "无法捕获目标区域画面（可能处于锁屏或受保护界面）。" : safeDetail,
                CanFallbackToGif: false),
            RecordingErrorCode.AudioDeviceUnavailable => new RecordingSessionFailureInfo(
                code,
                "音频输出设备不可用",
                string.IsNullOrEmpty(safeDetail) ? "未检测到可用的系统默认音频播放设备。" : safeDetail,
                CanFallbackToGif: false),
            _ => new RecordingSessionFailureInfo(
                code,
                "录屏失败",
                string.IsNullOrEmpty(safeDetail) ? "录制过程中发生未知错误，已自动恢复空闲状态。" : safeDetail,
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

    private static void CloseWindowSafe(ref RecordingRegionFrameWindow? window)
    {
        RecordingRegionFrameWindow? target = window;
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

    private static void CloseWindowSafe(ref RecordingControlBarWindow? window)
    {
        RecordingControlBarWindow? target = window;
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
