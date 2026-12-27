using System.Diagnostics;
using System.IO;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V2.0.0 Phase 3 区域录屏子系统生命周期装配、全链路互斥、托盘安全兜底与交付胶囊编排（从 App.xaml.cs 按职责拆分）。
/// 历史库隔离红线：录屏结果严禁调用 RecordHistoryCapture，与静图历史库 LRU 物理隔离。
/// </summary>
public partial class App
{
    private RecordingSessionCoordinator? _recordingCoordinator;
    private RecordingCompletionToastWindow? _recordingCompletionToast;

    private bool IsRecordingSessionActive => _recordingCoordinator is { IsSessionActive: true };

    private void InitializeRecordingSubsystem(IMonitorService monitorService)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        if (_clipboardService is null)
        {
            return;
        }

        _recordingCoordinator = new RecordingSessionCoordinator(
            monitorService: monitorService,
            clipboardService: _clipboardService,
            preferencesProvider: () => _appConfig.Recording,
            exportPreferencesProvider: () => _appConfig.Export,
            dispatcher: Dispatcher);
        _recordingCoordinator.CanStartSessionGuard = () =>
            _overlayCoordinator is not { IsSessionActive: true } &&
            _scrollingCaptureCoordinator is not { IsSessionActive: true } &&
            !IsAudioRecordingSessionActive;
        _recordingCoordinator.BeforeRecordingSession += OnBeforeRecordingSession;
        _recordingCoordinator.RecordingSessionEnded += OnRecordingSessionEnded;
        _recordingCoordinator.PreferencesChanged += OnRecordingPreferencesChanged;
        _recordingCoordinator.RecordingCompleted += OnRecordingCompleted;
        _recordingCoordinator.SessionFailed += OnRecordingSessionFailed;
        _recordingCoordinator.SelectionRejected += OnRecordingSelectionRejected;
    }

    private void DisposeRecordingSubsystem()
    {
        CloseRecordingCompletionToastIfOpen();

        if (_recordingCoordinator is not null)
        {
            _recordingCoordinator.CanStartSessionGuard = null;
            _recordingCoordinator.BeforeRecordingSession -= OnBeforeRecordingSession;
            _recordingCoordinator.RecordingSessionEnded -= OnRecordingSessionEnded;
            _recordingCoordinator.PreferencesChanged -= OnRecordingPreferencesChanged;
            _recordingCoordinator.RecordingCompleted -= OnRecordingCompleted;
            _recordingCoordinator.SessionFailed -= OnRecordingSessionFailed;
            _recordingCoordinator.SelectionRejected -= OnRecordingSelectionRejected;
            _recordingCoordinator.Dispose();
            _recordingCoordinator = null;
        }
    }

    private void OnOverlayRecordingRequested(RecordingRequestedInfo info)
    {
        if (_recordingCoordinator is null)
        {
            return;
        }

        try
        {
            _ = _recordingCoordinator.BeginReadySession(
                info.SelectionBounds,
                info.SourceWindowTitle,
                info.SourceProcessName);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("区域录屏启动失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void OnBeforeRecordingSession()
    {
        CloseRecordingCompletionToastIfOpen();
        _queueDockManager?.SuspendForCapture();
        NotifySettingsWindowStateChanged();
    }

    private void OnRecordingSessionEnded()
    {
        if (_overlayCoordinator is not { IsSessionActive: true } &&
            _scrollingCaptureCoordinator is not { IsSessionActive: true })
        {
            _queueDockManager?.ResumeAfterCapture();
        }

        NotifySettingsWindowStateChanged();
    }

    private void OnRecordingPreferencesChanged(RecordingPreferences preferences)
    {
        PersistConfigMutation(config => config with
        {
            Recording = (preferences with
            {
                AudioRecordingHotkey = config.Recording.AudioRecordingHotkey
            }).Normalize()
        });
        NotifySettingsWindowStateChanged();
    }

    private void OnRecordingCompleted(RecordingCompletedInfo info)
    {
        Debug.Assert(GdiResourceTracker.LiveDIBs == 0, $"Expected LiveDIBs=0 after recording exit, got {GdiResourceTracker.LiveDIBs}.");
        Debug.Assert(!MediaResourceTracker.HasAnyLiveResources, "Expected MediaResourceTracker live resources == 0 after recording exit.");

        CloseRecordingCompletionToastIfOpen();

        try
        {
            IReadOnlyList<CustomActionConfig> compatibleActions = GetEnabledRecordingCustomActions();
            RecordingCompletionToastWindow toast = new(
                completedInfo: info,
                copyFileAction: CopyRecordingFileToClipboard,
                openLocationAction: RevealRecordingFileInExplorer,
                compatiblePipelineActions: compatibleActions,
                runPipelineAction: OnRecordingCustomActionRequested,
                copyPathAction: CopyTextToClipboard);
            toast.Closed += OnRecordingCompletionToastClosed;
            _recordingCompletionToast = toast;

            PixelRect initialBounds = ComputeRecordingToastPhysicalBounds(toast, info.TargetMonitor);
            toast.PresentNoActivate(
                initialBounds,
                actual => ComputeRecordingToastPhysicalBounds(info.TargetMonitor, actual.Width, actual.Height));
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            string fallbackTitle = info.Format.IsAudioOnly() ? "系统内录已完成" : "录屏已完成";
            ShowTrayBalloonSafe(
                fallbackTitle,
                $"已保存 {Path.GetFileName(info.OutputFilePath)} 并复制到剪贴板。",
                TrayBalloonIcon.Info);
        }
    }

    private void OnRecordingSessionFailed(RecordingSessionFailureInfo failure)
    {
        ShowTrayBalloonSafe(failure.Title, failure.Message, TrayBalloonIcon.Warning);
    }

    private void OnRecordingSelectionRejected(string title, string message)
    {
        ShowTrayBalloonSafe(title, message, TrayBalloonIcon.Info);
    }

    private bool CopyRecordingFileToClipboard(string filePath)
    {
        if (_clipboardService is null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        // 剪贴板红线：仅写纯 CF_HDROP，绝不混写 CF_DIB / PNG。
        return _clipboardService.SetFileDropList([filePath]);
    }

    private void RevealRecordingFileInExplorer(string filePath)
    {
        try
        {
            if (!TryPrepareRevealFileInExplorerStartInfo(filePath, out ProcessStartInfo? psi, out string? errorMessage) ||
                psi is null)
            {
                ShowTrayBalloonSafe("打开文件位置失败", errorMessage ?? "录屏文件路径无效。", TrayBalloonIcon.Warning);
                return;
            }

            _ = Process.Start(psi);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("打开文件位置失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    internal static bool TryPrepareRevealFileInExplorerStartInfo(
        string? filePath,
        out ProcessStartInfo? startInfo,
        out string? errorMessage)
    {
        startInfo = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(filePath))
        {
            errorMessage = "录屏文件路径为空。";
            return false;
        }

        string trimmed = filePath.Trim();
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsControl(trimmed[i]) || trimmed[i] == '"')
            {
                errorMessage = "录屏文件路径包含非法字符。";
                return false;
            }
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            errorMessage = "录屏文件路径必须为完整绝对路径。";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorMessage = $"录屏文件路径格式无效：{ex.Message}";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            errorMessage = $"录屏文件不存在：{fullPath}";
            return false;
        }

        string explorerPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "explorer.exe");
        startInfo = new ProcessStartInfo
        {
            FileName = File.Exists(explorerPath) ? explorerPath : "explorer.exe",
            Arguments = $"/select,\"{fullPath}\"",
            UseShellExecute = false
        };
        return true;
    }

    private IReadOnlyList<TrayMenuItem> BuildRecordingTrayMenuItems()
    {
        RecordingSessionState state = _recordingCoordinator?.State ?? RecordingSessionState.Idle;
        return CreateRecordingTrayMenuItems(
            state,
            onStopRecording: () => _ = _recordingCoordinator?.StopRecordingAsync(),
            onCancelRecording: () => _ = _recordingCoordinator?.CancelSessionAsync());
    }

    internal static IReadOnlyList<TrayMenuItem> CreateRecordingTrayMenuItems(
        RecordingSessionState state,
        Action onStopRecording,
        Action onCancelRecording)
    {
        ArgumentNullException.ThrowIfNull(onStopRecording);
        ArgumentNullException.ThrowIfNull(onCancelRecording);

        return state switch
        {
            RecordingSessionState.Recording =>
            [
                TrayMenuItem.Command("停止当前录屏", onStopRecording, iconKey: "IconStopSquareGeometry"),
                TrayMenuItem.Command("取消当前录屏", onCancelRecording, iconKey: "IconCancelGeometry", isDanger: true)
            ],
            RecordingSessionState.Ready or RecordingSessionState.Encoding =>
            [
                TrayMenuItem.Command("取消当前录屏", onCancelRecording, iconKey: "IconCancelGeometry", isDanger: true)
            ],
            _ => []
        };
    }

    private PixelRect ComputeRecordingToastPhysicalBounds(
        RecordingCompletionToastWindow toast,
        MonitorInfo targetMonitor)
    {
        (double logicalWidth, double logicalHeight) = toast.MeasureDesiredLogicalSize();
        int physW = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalWidth, targetMonitor.ScaleX));
        int physH = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalHeight, targetMonitor.ScaleY));
        return ComputeRecordingToastPhysicalBounds(targetMonitor, physW, physH);
    }

    private PixelRect ComputeRecordingToastPhysicalBounds(MonitorInfo targetMonitor, int physW, int physH)
    {
        int marginPhys = Math.Max(12, DpiScaleMath.ToPhysicalPixel(QueueDockPlacementMath.DefaultEdgeMarginPhysical, targetMonitor.ScaleX));
        PixelRect bounds = QueueDockPlacementMath.ComputeDefaultBounds(targetMonitor, physW, physH, marginPhys);

        if (_queueDockManager is { IsDockVisible: true } && !_queueDockManager.LastDockPhysicalBounds.IsEmpty)
        {
            PixelRect dockRect = _queueDockManager.LastDockPhysicalBounds;
            bool overlaps = bounds.Left < dockRect.Right && bounds.Right > dockRect.Left &&
                bounds.Top < dockRect.Bottom && bounds.Bottom > dockRect.Top;
            if (overlaps)
            {
                int gapPhys = Math.Max(8, DpiScaleMath.ToPhysicalPixel(10.0, targetMonitor.ScaleY));
                int shiftedY = Math.Max(targetMonitor.WorkAreaBounds.Top + marginPhys, dockRect.Top - physH - gapPhys);
                bounds = new PixelRect(bounds.X, shiftedY, physW, physH);
            }
        }

        return bounds;
    }

    private void CloseRecordingCompletionToastIfOpen()
    {
        RecordingCompletionToastWindow? toast = _recordingCompletionToast;
        _recordingCompletionToast = null;
        if (toast is null)
        {
            return;
        }

        toast.Closed -= OnRecordingCompletionToastClosed;
        try
        {
            toast.CloseToast();
        }
        catch
        {
        }
    }

    private void OnRecordingCompletionToastClosed(object? sender, EventArgs e)
    {
        if (sender is RecordingCompletionToastWindow closed)
        {
            closed.Closed -= OnRecordingCompletionToastClosed;
            if (ReferenceEquals(_recordingCompletionToast, closed))
            {
                _recordingCompletionToast = null;
            }
        }
    }
}
