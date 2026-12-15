using System.Diagnostics;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Pipeline;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Windows.Processes;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// 自定义本地 CLI 后处理管道的装配、三入口触发与生命周期管理（从 App.xaml.cs 按职责拆分）。
/// </summary>
public partial class App
{
    private CustomActionCoordinator? _customActionCoordinator;
    private string _lastQueueSourceWindowTitle = string.Empty;

    private void InitializePipelineSubsystem(
        DiskQueueImageStore queueStore,
        StagingQueueController stagingQueue)
    {
        ArgumentNullException.ThrowIfNull(queueStore);
        ArgumentNullException.ThrowIfNull(stagingQueue);

        if (_clipboardService is null)
        {
            return;
        }

        Win32CustomActionRunner runner = new();
        _customActionCoordinator = new CustomActionCoordinator(
            preferencesProvider: () => _appConfig.Pipeline,
            imageStore: queueStore,
            stagingQueue: stagingQueue,
            runner: runner,
            clipboardService: _clipboardService,
            ocrService: _ocrService,
            feedbackCallback: OnCustomActionGlobalFeedback,
            clipboardTextWriterOverride: WriteCustomActionTextToClipboardOnUiThread);
    }

    private void DisposePipelineSubsystem()
    {
        _customActionCoordinator?.Dispose();
        _customActionCoordinator = null;
    }

    private IReadOnlyList<CustomActionConfig> GetEnabledSingleCustomActions()
    {
        return _customActionCoordinator?.GetEnabledActions(CustomActionTargetScope.Single) ?? [];
    }

    private IReadOnlyList<CustomActionConfig> GetEnabledQueueCustomActions()
    {
        return _customActionCoordinator?.GetEnabledActions(CustomActionTargetScope.Queue) ?? [];
    }

    private IReadOnlyList<CustomActionConfig> GetEnabledRecordingCustomActions()
    {
        return _customActionCoordinator?.GetEnabledRecordingActions() ?? [];
    }

    private void OnRecordingCustomActionRequested(
        CustomActionConfig action,
        RecordingCompletedInfo completedInfo)
    {
        if (_customActionCoordinator is null)
        {
            return;
        }

        ObservePipelineTask(_customActionCoordinator.ExecuteOnRecordingFileAsync(
            action,
            completedInfo.OutputFilePath,
            completedInfo.Width,
            completedInfo.Height,
            completedInfo.SourceWindowTitle));
    }

    private void ApplyPipelinePreferencesFromSettings(PipelinePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        PersistConfigMutation(config => config with { Pipeline = preferences.Normalize() });
        NotifySettingsWindowStateChanged();
    }

    private Task<CustomActionTestRunResult> TestRunCustomActionFromSettingsAsync(
        CustomActionConfig action,
        CancellationToken cancellationToken)
    {
        if (_customActionCoordinator is null)
        {
            return Task.FromResult(new CustomActionTestRunResult(
                Succeeded: false,
                Status: null,
                ExitCode: null,
                Elapsed: TimeSpan.Zero,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                StandardOutputTruncated: false,
                StandardErrorTruncated: false,
                ErrorMessage: "自定义动作执行器尚未初始化。"));
        }

        return _customActionCoordinator.ExecuteTestRunAsync(action, cancellationToken);
    }

    private void OnOverlayCustomActionRequested(
        CustomActionConfig action,
        CapturedImage image,
        string sourceWindowTitle)
    {
        if (_customActionCoordinator is null)
        {
            return;
        }

        ObservePipelineTask(_customActionCoordinator.ExecuteOnSingleImageAsync(
            action,
            image,
            sourceWindowTitle));
    }

    private void OnQueueCustomActionRequested(CustomActionConfig action)
    {
        if (_customActionCoordinator is null)
        {
            return;
        }

        string displayName = string.IsNullOrWhiteSpace(action.Name) ? action.Executable : action.Name.Trim();
        _queueDockManager?.ShowCustomActionFeedback($"正在执行「{displayName}」…", isError: false);

        ObservePipelineTask(_customActionCoordinator.ExecuteOnQueueAsync(
            action,
            sourceWindowTitle: _lastQueueSourceWindowTitle,
            localFeedback: notice =>
            {
                string inline = notice.IsError
                    ? notice.Message
                    : $"✓ {notice.Title}：{notice.Message}";
                _queueDockManager?.ShowCustomActionFeedback(inline, notice.IsError);
            }));
    }

    private void OnPinCustomActionRequested(
        PinWindow pinWindow,
        CustomActionConfig action,
        CapturedImage bakedImage)
    {
        if (_customActionCoordinator is null)
        {
            return;
        }

        RecordPinSecondaryDeliveryForHistory(
            pinWindow,
            bakedImage,
            HistoryDeliveryKind.CustomAction,
            pinWindow.CountCurrentRedactions());

        ObservePipelineTask(_customActionCoordinator.ExecuteOnSingleImageAsync(
            action,
            bakedImage,
            sourceWindowTitle: pinWindow.SourceWindowTitle,
            localFeedback: notice =>
            {
                string badge = notice.IsError ? "执行失败" : "动作完成";
                pinWindow.NotifyCustomActionFeedback(badge);
            }));
    }

    private bool WriteCustomActionTextToClipboardOnUiThread(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (Dispatcher.CheckAccess())
        {
            return CopyTextToClipboard(text);
        }

        try
        {
            return Dispatcher.Invoke(() => CopyTextToClipboard(text));
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    private void OnCustomActionGlobalFeedback(CustomActionFeedbackNotice notice)
    {
        void ShowBalloon()
        {
            try
            {
                _trayIcon?.ShowBalloonTip(notice.Title, notice.Message, notice.Icon);
            }
            catch (ObjectDisposedException)
            {
                // 应用退出期间忽略迟到提示。
            }
        }

        if (Dispatcher.CheckAccess())
        {
            ShowBalloon();
        }
        else
        {
            try
            {
                _ = Dispatcher.BeginInvoke(ShowBalloon);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // Ignore during shutdown.
            }
        }
    }

    private void ObservePipelineTask(Task<CustomActionDispatchResult> task)
    {
        _ = task.ContinueWith(
            completed =>
            {
                if (completed.IsFaulted && completed.Exception is not null)
                {
                    Exception root = completed.Exception.GetBaseException();
                    Debug.WriteLine($"[CustomActions] Unhandled pipeline failure: {root}");
                    HandleBackgroundCallbackError(root);
                    OnCustomActionGlobalFeedback(new CustomActionFeedbackNotice(
                        Title: "自定义动作异常",
                        Message: root.Message,
                        Icon: TrayBalloonIcon.Error,
                        IsError: true));
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }
}
