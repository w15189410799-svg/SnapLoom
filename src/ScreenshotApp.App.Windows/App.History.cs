using System.Diagnostics;
using System.IO;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V1.8.0 本地截屏历史子系统装配、可选全局历史热键、实时限额剪枝、退出 1.5s 有界 Flush 与托盘快捷控制。
/// </summary>
public partial class App
{
    private DiskHistoryStore? _historyStore;
    private HistoryCoordinator? _historyCoordinator;
    private HistoryHotkeyController? _historyHotkeyController;
    private QueueHistoryMetadataTracker? _queueHistoryMetadata;
    private int _historyFlushedForShutdown;

    private void InitializeHistorySubsystem()
    {
        _historyStore = new DiskHistoryStore(
            defaultLimits: HistoryRetentionLimits.FromPreferences(_appConfig.History));
        _historyCoordinator = new HistoryCoordinator(
            _historyStore,
            preferencesProvider: () => _appConfig.History,
            onFirstCaptureStored: OnFirstHistoryCaptureStored,
            errorHandler: HandleBackgroundCallbackError,
            stateChanged: OnHistoryStateChanged);
        _historyHotkeyController = new HistoryHotkeyController(
            hotkeyServiceProvider: () => _hotkeyService,
            captureHotkeyProvider: () => _currentHotkey,
            tryForwardRecordedHotkey: TryForwardRecordedGlobalHotkey,
            isCaptureOrScrollingActive: IsActiveCaptureOrScrollingSession,
            openHistoryGallery: ShowOrActivateHistoryGallery,
            persistHistoryHotkey: PersistHistoryHotkeyChange,
            notifyStateChanged: NotifySettingsWindowStateChanged,
            audioRecordingHotkeyProvider: () => _audioRecordingHotkeyController?.CurrentBinding);
    }

    private void InitializeHistoryHotkeyOnStartup(HotkeyRegistrationMode registrationMode)
    {
        _historyHotkeyController?.InitializeFromConfig(
            _appConfig.History.OpenHistoryHotkey,
            startupRegistrar: (modifiers, virtualKey, displayName, callback) =>
                RegisterHotkeyWithMode(modifiers, virtualKey, displayName, callback, registrationMode));
    }

    private void DisposeHistoryHotkey()
    {
        _historyHotkeyController?.Dispose();
    }

    private void FlushHistoryBeforeShutdownOnce()
    {
        try
        {
            _ = FlushHistoryBeforeShutdownOnce(
                ref _historyFlushedForShutdown,
                _historyCoordinator,
                HistoryCoordinator.DefaultShutdownFlushTimeout);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[History] Shutdown flush failed: {ex}");
        }
    }

    internal static bool FlushHistoryBeforeShutdownOnce(
        ref int flushedFlag,
        HistoryCoordinator? coordinator,
        TimeSpan? timeout = null)
    {
        if (Interlocked.Exchange(ref flushedFlag, 1) != 0)
        {
            return false;
        }

        _ = coordinator?.FlushAndStop(timeout ?? HistoryCoordinator.DefaultShutdownFlushTimeout);
        return true;
    }

    private void InitializeQueueHistoryMetadataTracking(StagingQueueController stagingQueue)
    {
        ArgumentNullException.ThrowIfNull(stagingQueue);
        _queueHistoryMetadata?.Dispose();
        _queueHistoryMetadata = new QueueHistoryMetadataTracker(stagingQueue);
    }

    private void DisposeHistorySubsystem()
    {
        _queueHistoryMetadata?.Dispose();
        _queueHistoryMetadata = null;
        DisposeHistoryHotkey();
        _historyHotkeyController = null;
        FlushHistoryBeforeShutdownOnce();
        _historyCoordinator?.Dispose();
        _historyCoordinator = null;
        _historyStore = null;
    }

    private void PersistHistoryHotkeyChange(HotkeyConfig? hotkey)
    {
        PersistConfigMutation(config => config with
        {
            History = (config.History with { OpenHistoryHotkey = hotkey }).Normalize()
        });
    }

    private void ApplyHistoryPreferences(HistoryPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        HistoryPreferences previous = _appConfig.History;
        PersistConfigMutation(config => config with
        {
            History = (preferences with
            {
                HasShownFirstCaptureNotice = config.History.HasShownFirstCaptureNotice,
                OpenHistoryHotkey = config.History.OpenHistoryHotkey
            }).Normalize()
        });

        HistoryPreferences current = _appConfig.History;
        bool limitsLowered = current.MaxItems < previous.MaxItems ||
            current.MaxTotalMegabytes < previous.MaxTotalMegabytes;
        _ = _historyCoordinator?.ApplyRetentionLimits(current, pruneImmediately: limitsLowered);
        OnHistoryStateChanged();
    }

    private (bool Succeeded, string Message) TryApplyHistoryHotkey(HotkeyBinding? binding)
    {
        return _historyHotkeyController?.TryApply(binding)
            ?? (false, "历史热键服务尚未初始化。");
    }

    private (bool Succeeded, string Message) TryRebindHistoryHotkey()
    {
        return _historyHotkeyController?.TryRebind()
            ?? (false, "历史热键服务尚未初始化。");
    }

    private void OpenHistoryDirectoryFromSettings()
    {
        try
        {
            string directory = _historyStore?.HistoryDirectory ?? DiskHistoryStore.GetDefaultHistoryDirectory();
            Directory.CreateDirectory(directory);
            _ = Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("打开历史目录失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    private void ResumeHistoryFromSettings()
    {
        _historyCoordinator?.Resume();
        NotifySettingsWindowStateChanged();
    }

    private void ClearAllHistoryFromSettings()
    {
        try
        {
            _historyCoordinator?.ClearHistory();
            NotifySettingsWindowStateChanged();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("清空截屏历史失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    internal void RecordHistoryCapture(
        CapturedImage image,
        HistoryDeliveryKind deliveryKinds,
        string? sourceWindowTitle,
        string? sourceProcessName,
        byte[]? preEncodedPngBytes = null,
        IReadOnlyList<AnnotationItem>? localAnnotations = null,
        int redactionCount = 0,
        HistoryPinBinding? pinBinding = null,
        bool bypassHistory = false)
    {
        if (bypassHistory || _historyCoordinator is null)
        {
            pinBinding?.MarkExcludedFromHistory();
            return;
        }

        _ = _historyCoordinator.TryEnqueueCapture(
            new HistoryCaptureInput(
                Image: image,
                DeliveryKinds: deliveryKinds,
                SourceWindowTitle: sourceWindowTitle,
                SourceProcessName: sourceProcessName,
                PreEncodedPngBytes: preEncodedPngBytes,
                LocalAnnotations: localAnnotations,
                RedactionCount: redactionCount,
                PinBinding: pinBinding,
                BypassHistory: bypassHistory),
            bypassHistory);
    }

    private void OnPinDeliveredForHistory(
        PinWindow pinWindow,
        CapturedImage bakedComposite,
        HistoryDeliveryKind deliveryKind,
        int redactionCount)
    {
        if ((deliveryKind & HistoryDeliveryKind.Clipboard) != 0)
        {
            TryAutoSaveOnCopyIfEnabled(bakedComposite, pinWindow.SourceWindowTitle);
        }

        RecordPinSecondaryDeliveryForHistory(pinWindow, bakedComposite, deliveryKind, redactionCount, preEncodedPngBytes: null);
    }

    private void RecordPinSecondaryDeliveryForHistory(
        PinWindow pinWindow,
        CapturedImage bakedComposite,
        HistoryDeliveryKind deliveryKind,
        int redactionCount,
        byte[]? preEncodedPngBytes = null,
        bool bypassHistory = false)
    {
        if (bypassHistory || _historyCoordinator is null)
        {
            return;
        }

        _ = _historyCoordinator.TryEnqueuePinSecondaryDelivery(
            new HistoryPinDeliveryInput(
                BakedCompositeImage: bakedComposite,
                DeliveryKinds: deliveryKind,
                PinBinding: pinWindow.HistoryBinding,
                SourceWindowTitle: pinWindow.SourceWindowTitle,
                SourceProcessName: pinWindow.SourceProcessName,
                PreEncodedPngBytes: preEncodedPngBytes,
                RedactionCount: redactionCount,
                BypassHistory: bypassHistory),
            bypassHistory);
    }

    private void OnPinActiveTextExtractedForHistory(PinWindow pinWindow, string extractedText)
    {
        if (_historyCoordinator is null)
        {
            return;
        }

        _ = _historyCoordinator.TryEnqueueActiveOcrTextUpdate(pinWindow.HistoryBinding, extractedText);
    }

    private void OnBeautifyDeliveredForHistory(
        string sourceWindowTitle,
        string sourceProcessName,
        HistoryPinBinding? sourcePinBinding,
        CapturedImage beautifiedImage,
        HistoryDeliveryKind deliveryKind,
        int redactionCount)
    {
        if ((deliveryKind & HistoryDeliveryKind.Clipboard) != 0)
        {
            TryAutoSaveOnCopyIfEnabled(beautifiedImage, sourceWindowTitle);
        }

        RecordBeautifyDeliveryForHistory(
            sourceWindowTitle,
            sourceProcessName,
            sourcePinBinding,
            beautifiedImage,
            deliveryKind,
            preEncodedPngBytes: null,
            redactionCount: redactionCount);
    }

    private void RecordBeautifyDeliveryForHistory(
        string sourceWindowTitle,
        string sourceProcessName,
        HistoryPinBinding? sourcePinBinding,
        CapturedImage beautifiedImage,
        HistoryDeliveryKind deliveryKind,
        byte[]? preEncodedPngBytes = null,
        bool bypassHistory = false,
        int redactionCount = 0)
    {
        _ = TryRecordBeautifyDeliveryCore(
            _historyCoordinator,
            sourceWindowTitle,
            sourceProcessName,
            sourcePinBinding,
            beautifiedImage,
            deliveryKind,
            preEncodedPngBytes,
            bypassHistory,
            redactionCount);
    }

    internal static bool TryRecordBeautifyDeliveryCore(
        HistoryCoordinator? coordinator,
        string sourceWindowTitle,
        string sourceProcessName,
        HistoryPinBinding? sourcePinBinding,
        CapturedImage beautifiedImage,
        HistoryDeliveryKind deliveryKind,
        byte[]? preEncodedPngBytes = null,
        bool bypassHistory = false,
        int redactionCount = 0)
    {
        if (bypassHistory || coordinator is null || sourcePinBinding is { IsExcludedFromHistory: true })
        {
            return false;
        }

        return coordinator.TryEnqueueCapture(
            new HistoryCaptureInput(
                Image: beautifiedImage,
                DeliveryKinds: deliveryKind,
                SourceWindowTitle: sourceWindowTitle,
                SourceProcessName: sourceProcessName,
                PreEncodedPngBytes: preEncodedPngBytes,
                RedactionCount: Math.Max(0, redactionCount),
                BypassHistory: bypassHistory),
            bypassHistory);
    }

    internal static HistoryPinBinding? CreateSelectionBeautifyHistoryBindingCore(
        HistoryCoordinator? coordinator,
        HistoryPreferences? preferences,
        string? sourceWindowTitle,
        string? sourceProcessName)
    {
        return QueueHistoryMetadataTracker.CreateCaptureMomentHistoryBinding(
            coordinator,
            preferences,
            sourceWindowTitle,
            sourceProcessName);
    }

    private HistoryPinBinding? CreateSelectionBeautifyHistoryBinding(
        string? sourceWindowTitle,
        string? sourceProcessName)
    {
        return CreateSelectionBeautifyHistoryBindingCore(
            _historyCoordinator,
            _appConfig.History,
            sourceWindowTitle,
            sourceProcessName);
    }

    private void RecordQueueItemHistoryMetadata(
        Guid itemId,
        string? sourceWindowTitle,
        string? sourceProcessName,
        int redactionCount = 0,
        HistoryPinBinding? sourceBinding = null,
        bool bypassHistory = false,
        IReadOnlyList<QueueHistorySourceAttribution>? additionalSources = null)
    {
        if (_queueHistoryMetadata is null || itemId == Guid.Empty)
        {
            return;
        }

        QueueItemHistoryMetadata metadata = QueueHistoryMetadataTracker.CreateItemMetadata(
            _historyCoordinator,
            _appConfig.History,
            sourceWindowTitle,
            sourceProcessName,
            redactionCount,
            sourceBinding,
            bypassHistory,
            additionalSources);
        _queueHistoryMetadata.RecordItem(itemId, metadata);
    }

    private CollageHistoryEvaluation EvaluateCollageHistoryForDelivery(IReadOnlyList<Guid> itemIds)
    {
        return EvaluateCollageHistoryCore(
            _queueHistoryMetadata,
            itemIds,
            _historyCoordinator,
            _appConfig.History,
            freezePreviewBinding: false);
    }

    private CollageHistoryEvaluation EvaluateCollageHistoryForPreview(IReadOnlyList<Guid> itemIds)
    {
        return EvaluateCollageHistoryCore(
            _queueHistoryMetadata,
            itemIds,
            _historyCoordinator,
            _appConfig.History,
            freezePreviewBinding: true);
    }

    internal static CollageHistoryEvaluation EvaluateCollageHistoryCore(
        QueueHistoryMetadataTracker? tracker,
        IReadOnlyList<Guid> itemIds,
        HistoryCoordinator? coordinator,
        HistoryPreferences? currentPreferences,
        bool freezePreviewBinding)
    {
        if (tracker is not null)
        {
            return tracker.EvaluateCollageHistory(itemIds, coordinator, currentPreferences, freezePreviewBinding);
        }

        HistoryPreferences normalized = (currentPreferences ?? new HistoryPreferences()).Normalize();
        bool shouldSkip = !normalized.Enabled || coordinator is null || !coordinator.IsEnabled || coordinator.IsPaused;
        HistoryPinBinding? binding = null;
        if (freezePreviewBinding && shouldSkip)
        {
            binding = new HistoryPinBinding();
            binding.MarkExcludedFromHistory();
        }

        return new CollageHistoryEvaluation(shouldSkip, 0, binding);
    }

    private void OnFirstHistoryCaptureStored(HistoryEntry _)
    {
        PersistConfigMutation(config => config with
        {
            History = (config.History with { HasShownFirstCaptureNotice = true }).Normalize()
        });

        ShowTrayBalloonSafe(
            "已开启本地截屏历史",
            "截屏仅保存在本机并自动跳过密码与无痕窗；可随时在托盘暂停、清空或在设置中关闭。",
            TrayBalloonIcon.Info);
    }

    private List<TrayMenuItem> BuildHistoryTrayMenuItems()
    {
        bool enabled = _appConfig.History.Enabled;
        TimeSpan remainingPause = _historyCoordinator?.GetRemainingPauseDuration() ?? TimeSpan.Zero;
        int storedCount = 0;

        if (_historyStore is not null && (enabled || Directory.Exists(_historyStore.HistoryDirectory)))
        {
            storedCount = _historyStore.GetStats().TotalCount;
        }

        return CreateHistoryTrayMenuItems(
            historyEnabled: enabled,
            remainingPauseDuration: remainingPause,
            storedCount: storedCount,
            onPauseHistory: PauseHistoryFor15Minutes,
            onResumeHistory: ResumeHistoryRecording,
            onClearHistory: ClearAllHistoryFromTray,
            onOpenHistory: OpenHistoryGalleryWindow);
    }

    internal static List<TrayMenuItem> CreateHistoryTrayMenuItems(
        bool historyEnabled,
        TimeSpan remainingPauseDuration,
        int storedCount,
        Action onPauseHistory,
        Action onResumeHistory,
        Action onClearHistory,
        Action? onOpenHistory = null)
    {
        ArgumentNullException.ThrowIfNull(onPauseHistory);
        ArgumentNullException.ThrowIfNull(onResumeHistory);
        ArgumentNullException.ThrowIfNull(onClearHistory);

        List<TrayMenuItem> items = [];

        if (onOpenHistory is not null)
        {
            items.Add(TrayMenuItem.Command("历史记录...", onOpenHistory, iconKey: "IconHistoryClockGeometry"));
        }

        bool isPaused = historyEnabled && remainingPauseDuration > TimeSpan.Zero;
        List<TrayMenuItem> managementChildren = [];

        if (historyEnabled)
        {
            if (isPaused)
            {
                int remainingMinutes = Math.Max(1, (int)Math.Ceiling(remainingPauseDuration.TotalMinutes));
                managementChildren.Add(TrayMenuItem.Command(
                    $"恢复历史记录 (剩余 {remainingMinutes} 分钟)",
                    onResumeHistory,
                    iconKey: "IconScrollAutoPlayGeometry"));
            }
            else
            {
                managementChildren.Add(TrayMenuItem.Command(
                    "暂停历史记录 (15 分钟)",
                    onPauseHistory,
                    iconKey: "IconScrollPauseGeometry"));
            }
        }

        if (historyEnabled || storedCount > 0)
        {
            string clearLabel = storedCount > 0 ? $"清空截屏历史 ({storedCount})" : "清空截屏历史";
            managementChildren.Add(TrayMenuItem.Command(
                clearLabel,
                onClearHistory,
                isEnabled: storedCount > 0,
                iconKey: "IconTrashGeometry",
                isDanger: true));
        }

        if (managementChildren.Count > 0)
        {
            string managementTitle = isPaused ? "历史管理 (已暂停)" : "历史管理";
            items.Add(TrayMenuItem.SubMenu(
                managementTitle,
                managementChildren,
                iconKey: "IconSmartRedactGeometry"));
        }

        return items;
    }

    private void PauseHistoryFor15Minutes()
    {
        _historyCoordinator?.PauseFor(HistoryCoordinator.DefaultPauseDuration);
        ShowTrayBalloonSafe(
            "历史记录已暂停",
            "未来 15 分钟内的截屏将不会写入本地历史，到期自动恢复。",
            TrayBalloonIcon.Info);
    }

    private void ResumeHistoryRecording()
    {
        _historyCoordinator?.Resume();
        ShowTrayBalloonSafe(
            "历史记录已恢复",
            "本地截屏历史记录已恢复。",
            TrayBalloonIcon.Info);
    }

    private void ClearAllHistoryFromTray()
    {
        try
        {
            _historyCoordinator?.ClearHistory();
            ShowTrayBalloonSafe(
                "截屏历史已清空",
                "已彻底清除本机全部截屏历史索引与缓存图片。",
                TrayBalloonIcon.Info);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("清空截屏历史失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }
}
