using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V1.5.0 设置中心单例懒创建、关闭即销毁生命周期、运行态同步与精简托盘菜单编排。
/// </summary>
public partial class App
{
    private readonly RecordingEnvironmentProbeCache _recordingEnvProbeCache = new(ExecuteRecordingEnvironmentProbe);
    private SettingsWindow? _settingsWindow;
    private SettingsWindowBridge? _settingsBridge;
    private bool _settingsOcrSectionPrepared;
    private bool _isRecordingCaptureHotkey;

    private void OpenSettingsWindow(SettingsNavigationSection initialSection = SettingsNavigationSection.General)
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }

            _settingsWindow.NavigateTo(initialSection);
            _ = _settingsWindow.Activate();
            return;
        }

        _settingsOcrSectionPrepared = false;
        _settingsBridge = CreateSettingsWindowBridge();
        AttachSettingsLiveSubscriptions();

        _settingsWindow = new SettingsWindow(_settingsBridge, initialSection);
        _settingsWindow.Closed += OnSettingsWindowClosed;
        _settingsWindow.Show();
        _ = _settingsWindow.Activate();
    }

    private void CloseSettingsWindowIfOpen()
    {
        _isRecordingCaptureHotkey = false;
        if (_settingsWindow is null)
        {
            return;
        }

        SettingsWindow window = _settingsWindow;
        window.Closed -= OnSettingsWindowClosed;
        DetachSettingsLiveSubscriptions();
        _settingsOcrSectionPrepared = false;
        _settingsWindow = null;
        _settingsBridge = null;

        try
        {
            window.Close();
        }
        catch
        {
            // 退出阶段忽略窗口已销毁等清理异常。
        }
    }

    private void OnSettingsWindowClosed(object? sender, EventArgs e)
    {
        if (sender is SettingsWindow window)
        {
            window.Closed -= OnSettingsWindowClosed;
        }

        DetachSettingsLiveSubscriptions();
        _isRecordingCaptureHotkey = false;
        _settingsOcrSectionPrepared = false;
        _settingsWindow = null;
        _settingsBridge = null;
    }

    private void AttachSettingsLiveSubscriptions()
    {
        if (_pinWindowManager is not null)
        {
            _pinWindowManager.LiveStateChanged += NotifySettingsWindowStateChanged;
        }

        if (_queueDockManager is not null)
        {
            _queueDockManager.QueueStateChanged += NotifySettingsWindowStateChanged;
        }

        if (_ocrTrayController is not null)
        {
            _ocrTrayController.StateChanged += NotifySettingsWindowStateChanged;
        }

        if (_mcpBridgeCoordinator is not null)
        {
            _mcpBridgeCoordinator.StateChanged += NotifySettingsWindowStateChanged;
        }
    }

    private void DetachSettingsLiveSubscriptions()
    {
        if (_pinWindowManager is not null)
        {
            _pinWindowManager.LiveStateChanged -= NotifySettingsWindowStateChanged;
        }

        if (_queueDockManager is not null)
        {
            _queueDockManager.QueueStateChanged -= NotifySettingsWindowStateChanged;
        }

        if (_ocrTrayController is not null)
        {
            _ocrTrayController.StateChanged -= NotifySettingsWindowStateChanged;
        }

        if (_mcpBridgeCoordinator is not null)
        {
            _mcpBridgeCoordinator.StateChanged -= NotifySettingsWindowStateChanged;
        }
    }

    private void NotifySettingsWindowStateChanged() => _settingsBridge?.NotifyStateChanged();

    private bool TryForwardRecordedGlobalHotkey(HotkeyBinding binding)
    {
        return TryInterceptGlobalHotkeyDuringRecording(_isRecordingCaptureHotkey, binding, _settingsBridge);
    }

    internal static bool TryInterceptGlobalHotkeyDuringRecording(
        bool isRecording,
        HotkeyBinding binding,
        SettingsWindowBridge? bridge)
    {
        if (!isRecording)
        {
            return false;
        }

        bridge?.ForwardInterceptedGlobalHotkey(binding);
        return true;
    }

    private SettingsWindowBridge CreateSettingsWindowBridge() => new()
    {
        GetSnapshot = BuildSettingsSnapshot,
        TryApplyCaptureHotkey = ApplyCaptureHotkeyFromSettings,
        SetCaptureHotkeyRecordingMode = recording => _isRecordingCaptureHotkey = recording,
        SetIdleDestroyTimeout = SetIdleTimeoutFromSettings,
        DestroyWarmWindowsNow = () => { _ = _overlayCoordinator?.DestroyWarmWindowsNow(); NotifySettingsWindowStateChanged(); },
        SetStartupEnabled = ApplyStartupFromSettings,
        TogglePrivilegeMode = () => { if (_isProcessElevated) { RestartAsStandardUser(); } else { RestartAsAdministrator(); } },
        OpenConfigDirectory = OpenConfigDirectory,
        UpdateSmartSubRegionSnap = ApplySmartSubRegionSnapFromSettings,
        UpdateOverlayToolbarPreferences = ApplyOverlayToolbarPreferencesFromSettings,
        UpdateQueuePreferences = ApplyQueuePreferencesFromSettings,
        ShowQueueDock = () => _queueDockManager?.ShowAndRecenterDock(),
        ClearQueue = () => { _queueDockManager?.ClearQueue(); NotifySettingsWindowStateChanged(); },
        UpdateScrollingPreferences = ApplyScrollingPreferencesFromSettings,
        UpdatePinPreferences = preferences => { PersistConfigMutation(c => c with { Pin = preferences.Normalize() }); NotifySettingsWindowStateChanged(); },
        SavePinWorkspace = SaveCurrentPinWorkspace,
        RestorePinWorkspace = RestoreSavedPinWorkspace,
        ClearPinWorkspace = ClearSavedPinWorkspace,
        DockAllPins = OnDockAllPinsRequested,
        UndockAllPins = OnUndockAllPinsRequested,
        DisableAllPinClickThrough = OnDisableAllPinClickThroughRequested,
        UpdatePrivacyPreferences = ApplyPrivacyPreferencesFromSettings,
        TryRebindCaptureHotkey = TryRebindCaptureHotkeyFromSettings,
        TryRebindPinHotkey = TryRebindPinHotkeyFromSettings,
        TryRebindPinVisibilityHotkey = TryRebindPinVisibilityHotkeyFromSettings,
        TryRebindDisablePinClickThroughHotkey = TryRebindDisablePinClickThroughHotkeyFromSettings,
        SelectOcrEngineMode = mode => _ocrTrayController?.SelectEngineMode(mode),
        SelectOcrActivePack = packId => _ocrTrayController?.SelectActivePack(packId),
        DownloadOrRepairOcrPack = packId => _ocrTrayController?.StartDownloadOrRepairPack(packId),
        UninstallOcrPack = packId => _ocrTrayController?.StartUninstallPack(packId),
        ImportOcrPackFromDirectory = () => _ocrTrayController?.StartImportFromLocalDirectory(),
        CancelOcrPackActivity = () => _ocrTrayController?.CancelActiveTransfer(),
        OpenOcrPacksDirectory = () => _ocrTrayController?.OpenPacksDirectory(),
        RefreshOcrPacks = () => _ocrTrayController?.RefreshPacks(),
        PrepareOcrSection = PrepareOcrSectionFromSettings,
        PrepareHistorySection = PrepareHistorySectionFromSettings,
        OpenExternalUrl = OpenExternalHttpsUrlFromSettings,
        UpdatePipelinePreferences = ApplyPipelinePreferencesFromSettings,
        TestRunCustomAction = TestRunCustomActionFromSettingsAsync,
        BrowseExecutableFile = BrowseCustomActionExecutableFileFromSettings,
        BrowseWorkingDirectory = BrowseCustomActionWorkingDirectoryFromSettings,
        UpdateMcpPreferences = ApplyMcpPreferences,
        CopyTextToClipboard = CopyTextToClipboard,
        ClearMcpSilence = ClearMcpSilenceFromSettings,
        ClearMcpAudit = ClearMcpAuditFromSettings,
        UpdateHistoryPreferences = ApplyHistoryPreferences,
        TryApplyHistoryHotkey = TryApplyHistoryHotkey,
        TryRebindHistoryHotkey = TryRebindHistoryHotkey,
        OpenHistoryGallery = ShowOrActivateHistoryGallery,
        OpenHistoryDirectory = OpenHistoryDirectoryFromSettings,
        ResumeHistoryRecording = ResumeHistoryFromSettings,
        ClearAllHistory = ClearAllHistoryFromSettings,
        UpdateExportPreferences = ApplyExportPreferencesFromSettings,
        BrowseQuickSaveDirectory = BrowseQuickSaveDirectoryFromSettings,
        OpenQuickSaveDirectory = OpenQuickSaveDirectoryFromSettings,
        UpdateRecordingPreferences = ApplyRecordingPreferencesFromSettings,
        BrowseRecordingOutputDirectory = BrowseRecordingOutputDirectoryFromSettings,
        OpenRecordingOutputDirectory = OpenRecordingOutputDirectoryFromSettings,
        ProbeRecordingEnvironment = ProbeRecordingEnvironmentFromSettings,
        ProbeRecordingEnvironmentAsync = ProbeRecordingEnvironmentAsyncFromSettings,
        TryApplyAudioRecordingHotkey = TryApplyAudioRecordingHotkey,
        TryRebindAudioRecordingHotkey = TryRebindAudioRecordingHotkey
    };

    private AppSettingsSnapshot BuildSettingsSnapshot()
    {
        StartupRegistrationStatus startupStatus = _startupService?.GetStatus() ?? StartupRegistrationStatus.Disabled;
        TimeSpan currentIdle = _overlayCoordinator?.IdleDestroyTimeout ?? _appConfig.GetIdleDestroyTimeout();
        string configDir = Path.GetDirectoryName(_configStore?.ConfigFilePath)
            ?? JsonAppConfigStore.GetDefaultConfigDirectory();
        string mcpExePath = ResolveMcpBridgeExecutablePath();
        TimeSpan remainingSilence = _mcpBridgeCoordinator?.RemainingSilence ?? TimeSpan.Zero;
        int remainingSilenceSeconds = remainingSilence > TimeSpan.Zero
            ? Math.Max(1, (int)Math.Ceiling(remainingSilence.TotalSeconds))
            : 0;
        McpBridgeRuntimeStatus mcpStatus = _mcpBridgeCoordinator?.GetRuntimeStatus(_appConfig.Mcp)
            ?? (_appConfig.Mcp.Enabled ? McpBridgeRuntimeStatus.Faulted : McpBridgeRuntimeStatus.Disabled);
        HistoryStats historyStats = _historyStore is { IsLoaded: true }
            ? _historyStore.GetStats()
            : new HistoryStats(0, 0, 0L);
        string historyDir = _historyStore?.HistoryDirectory ?? DiskHistoryStore.GetDefaultHistoryDirectory();
        HotkeyBinding? effectiveHistoryHotkey = _historyHotkeyController?.CurrentBinding
            ?? _appConfig.History.OpenHistoryHotkey?.ToHotkeyBinding();
        HistoryPreferences snapshotHistoryPrefs = effectiveHistoryHotkey is { } historyBinding
            ? _appConfig.History with { OpenHistoryHotkey = HotkeyConfig.FromHotkeyBinding(historyBinding) }
            : _appConfig.History with { OpenHistoryHotkey = null };
        bool isHistoryHotkeyRegistered = _historyHotkeyController?.IsRegistered == true;
        bool isHistoryHotkeyConflict = effectiveHistoryHotkey is not null && !isHistoryHotkeyRegistered;
        HotkeyBinding? effectiveAudioHotkey = _audioRecordingHotkeyController?.CurrentBinding
            ?? _appConfig.Recording.AudioRecordingHotkey?.ToHotkeyBinding();
        RecordingPreferences snapshotRecordingPrefs = effectiveAudioHotkey is { } audioBinding
            ? _appConfig.Recording with { AudioRecordingHotkey = HotkeyConfig.FromHotkeyBinding(audioBinding) }
            : _appConfig.Recording with { AudioRecordingHotkey = null };
        bool isAudioHotkeyRegistered = _audioRecordingHotkeyController?.IsRegistered == true;
        bool isAudioHotkeyConflict = effectiveAudioHotkey is not null && !isAudioHotkeyRegistered;

        return new AppSettingsSnapshot
        {
            AppVersion = ResolveAppVersion(),
            CaptureHotkey = _currentHotkey,
            IsCaptureHotkeyRegistered = IsCaptureHotkeyRegistered,
            IsPinHotkeyRegistered = IsPinHotkeyRegistered,
            IsPinVisibilityHotkeyRegistered = _togglePinVisibilityHotkeyState.IsRegistered,
            IsDisableClickThroughHotkeyRegistered = _disablePinClickThroughHotkeyState.IsRegistered,
            IdleDestroyTimeoutMinutes = currentIdle.TotalMinutes,
            HasIdleTimeoutCliOverride = _hasIdleTimeoutCliOverride,
            CachedWarmOverlayCount = _overlayCoordinator?.CachedOverlayWindowCount ?? 0,
            IsStartupEnabled = startupStatus == StartupRegistrationStatus.EnabledForCurrentExecutable,
            IsStartupSupported = _startupService?.IsSupported == true,
            IsProcessElevated = _isProcessElevated,
            CanTogglePrivilege = ProcessPrivilegeHelper.IsSupportedExecutableForRestart(Environment.ProcessPath),
            ConfigDirectoryPath = configDir,
            EnableSmartSubRegionSnap = _appConfig.EnableSmartSubRegionSnap,
            OverlayToolbarPreferences = _appConfig.OverlayToolbar,
            QueuePreferences = _appConfig.Queue,
            CurrentQueueCount = _queueDockManager?.QueueCount ?? 0,
            ScrollingPreferences = _appConfig.Scrolling,
            ExportPreferences = _appConfig.Export,
            DefaultQuickSaveDirectoryPath = ResolveQuickSaveDirectory(
                _appConfig.Export with { QuickSaveDirectory = null },
                _lastSaveDirectory),
            RecordingPreferences = snapshotRecordingPrefs,
            DefaultRecordingOutputDirectoryPath = (_appConfig.Recording with { OutputDirectory = null })
                .ResolveEffectiveOutputDirectory(_appConfig.Export),
            RecordingEnvironment = TryGetCachedRecordingEnvironment(out RecordingEnvironmentSnapshot cachedRecEnv)
                ? cachedRecEnv
                : new RecordingEnvironmentSnapshot(),
            IsRecordingSessionActive = IsRecordingSessionActive,
            IsAudioRecordingSessionActive = IsAudioRecordingSessionActive,
            IsAudioRecordingHotkeyRegistered = isAudioHotkeyRegistered,
            IsAudioRecordingHotkeyConflict = isAudioHotkeyConflict,
            PinPreferences = _appConfig.Pin,
            ActivePinCount = _pinWindowManager?.ActiveCount ?? 0,
            DockedPinCount = _pinWindowManager?.DockedCount ?? 0,
            ClickThroughPinCount = _pinWindowManager?.ClickThroughCount ?? 0,
            SavedSnapshotPinCount = _pinWorkspaceSnapshotStore?.GetSnapshotItemCount() ?? 0,
            PrivacyPreferences = _appConfig.Privacy,
            HistoryPreferences = snapshotHistoryPrefs,
            HistoryStats = historyStats,
            HistoryDirectoryPath = historyDir,
            HistoryRemainingPauseDuration = _historyCoordinator?.GetRemainingPauseDuration() ?? TimeSpan.Zero,
            IsHistoryHotkeyRegistered = isHistoryHotkeyRegistered,
            IsHistoryHotkeyConflict = isHistoryHotkeyConflict,
            Ocr = _ocrTrayController?.BuildSettingsSnapshot(
                    _appConfig.Ocr.WorkerIdleTimeoutSeconds,
                    allowDiskScanIfUncached: _settingsOcrSectionPrepared)
                ?? new OcrSettingsSnapshot
                {
                    EngineMode = _appConfig.Ocr.EngineMode,
                    ActivePackId = _appConfig.Ocr.ActivePackId,
                    WorkerIdleTimeoutSeconds = _appConfig.Ocr.WorkerIdleTimeoutSeconds,
                    PacksDirectoryPath = _ocrPackLocator?.PacksCollectionDirectory
                        ?? Path.Combine(OcrPackLocator.GetDefaultPacksRootDirectory(), OcrPackLocator.PacksFolderName)
                },
            PipelinePreferences = _appConfig.Pipeline,
            McpPreferences = _appConfig.Mcp,
            McpRuntimeStatus = mcpStatus,
            McpLastError = _mcpBridgeCoordinator?.LastStartError,
            IsMcpSilenced = remainingSilenceSeconds > 0,
            McpSilenceRemainingSeconds = remainingSilenceSeconds,
            McpBridgeExecutablePath = mcpExePath,
            IsMcpBridgeExecutablePresent = File.Exists(mcpExePath),
            McpAuditEntries = _mcpBridgeCoordinator?.GetAuditSnapshot() ?? []
        };
    }

    private (bool Succeeded, string Message) ApplyCaptureHotkeyFromSettings(HotkeyBinding binding)
    {
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateCaptureHotkey(
            binding.Modifiers,
            binding.VirtualKey,
            _historyHotkeyController?.CurrentBinding,
            _audioRecordingHotkeyController?.CurrentBinding);
        if (!validation.IsValid || validation.Binding is not { } validated)
        {
            NotifySettingsWindowStateChanged();
            return (false, validation.ErrorMessage ?? "无效的截屏热键组合。");
        }

        bool ok = TryBindHotkey(validated, showSuccessBalloon: false, persistOnSuccess: true, showFailureBalloon: false);
        NotifySettingsWindowStateChanged();
        if (ok)
        {
            return (true, $"已生效：全局截屏热键已切换为 {validated.DisplayName}。");
        }

        if (IsCaptureHotkeyRegistered && !IsSameHotkey(_currentHotkey, validated))
        {
            return (false, $"热键 {validated.DisplayName} 已被其他软件占用，已保留原热键 {_currentHotkey.DisplayName}。");
        }

        string reason = _captureHotkeyState.IsConflict
            ? $"热键 {validated.DisplayName} 已被其他软件占用，请换用其他组合键。"
            : $"热键 {validated.DisplayName} 注册失败（Win32 错误 {_captureHotkeyState.LastNativeErrorCode}）。";
        return (false, reason);
    }

    private (bool Succeeded, string Message) TryRebindCaptureHotkeyFromSettings()
    {
        return TryRebindCaptureHotkeyCore(
            currentHotkey: _currentHotkey,
            isAlreadyRegistered: IsCaptureHotkeyRegistered,
            tryBindWithPersistFlag: (binding, persistOnSuccess) =>
                TryBindHotkey(binding, showSuccessBalloon: false, persistOnSuccess: persistOnSuccess, showFailureBalloon: false),
            getBindState: () => _captureHotkeyState,
            notifyStateChanged: NotifySettingsWindowStateChanged);
    }

    internal static (bool Succeeded, string Message) TryRebindCaptureHotkeyCore(
        HotkeyBinding currentHotkey,
        bool isAlreadyRegistered,
        Func<HotkeyBinding, bool, bool> tryBindWithPersistFlag,
        Func<HotkeyBindState> getBindState,
        Action notifyStateChanged)
    {
        ArgumentNullException.ThrowIfNull(tryBindWithPersistFlag);
        ArgumentNullException.ThrowIfNull(getBindState);
        ArgumentNullException.ThrowIfNull(notifyStateChanged);

        if (isAlreadyRegistered)
        {
            notifyStateChanged();
            return (true, $"全局截屏热键 {currentHotkey.DisplayName} 已处于就绪状态。");
        }

        // 若用户在原热键冲突时改选了另一个同样冲突的新热键，重试注册成功后必须同步持久化，避免重启静默回退旧热键。
        bool ok = tryBindWithPersistFlag(currentHotkey, true);
        notifyStateChanged();
        if (ok)
        {
            return (true, $"已成功重新注册全局截屏热键 {currentHotkey.DisplayName}。");
        }

        HotkeyBindState bindState = getBindState();
        string reason = bindState.IsConflict
            ? $"全局截屏热键 {currentHotkey.DisplayName} 仍被其他软件占用，请释放冲突软件或换用其他热键。"
            : $"全局截屏热键 {currentHotkey.DisplayName} 注册失败（Win32 错误 {bindState.LastNativeErrorCode}）。";
        return (false, reason);
    }

    private (bool Succeeded, string Message) TryRebindPinHotkeyFromSettings()
    {
        if (IsPinHotkeyRegistered)
        {
            NotifySettingsWindowStateChanged();
            return (true, $"贴图热键 {HotkeyBinding.DefaultPinF3.DisplayName} 已处于就绪状态。");
        }

        bool ok = TryBindPinHotkey(showSuccessBalloon: false, showFailureBalloon: false);
        NotifySettingsWindowStateChanged();
        return ok
            ? (true, $"已成功重新注册贴图热键 {HotkeyBinding.DefaultPinF3.DisplayName}。")
            : (false, $"贴图热键 {HotkeyBinding.DefaultPinF3.DisplayName} 仍被占用，请释放冲突软件后再试。");
    }

    private (bool Succeeded, string Message) TryRebindPinVisibilityHotkeyFromSettings()
    {
        HotkeyBinding binding = HotkeyBinding.DefaultTogglePinVisibilityShiftF3;
        if (_togglePinVisibilityHotkeyState.IsRegistered)
        {
            NotifySettingsWindowStateChanged();
            return (true, $"贴图显隐热键 {binding.DisplayName} 已处于就绪状态。");
        }

        bool ok = TryBindTogglePinVisibilityHotkey();
        NotifySettingsWindowStateChanged();
        return ok
            ? (true, $"已成功重新注册贴图显隐热键 {binding.DisplayName}。")
            : (false, $"贴图显隐热键 {binding.DisplayName} 仍被占用，请释放冲突软件后再试。");
    }

    private (bool Succeeded, string Message) TryRebindDisablePinClickThroughHotkeyFromSettings()
    {
        HotkeyBinding binding = HotkeyBinding.DefaultDisablePinClickThroughAltF3;
        if (_disablePinClickThroughHotkeyState.IsRegistered)
        {
            NotifySettingsWindowStateChanged();
            return (true, $"解除穿透热键 {binding.DisplayName} 已处于就绪状态。");
        }

        bool ok = TryBindDisablePinClickThroughHotkey();
        NotifySettingsWindowStateChanged();
        return ok
            ? (true, $"已成功重新注册解除穿透热键 {binding.DisplayName}。")
            : (false, $"解除穿透热键 {binding.DisplayName} 仍被占用，请释放冲突软件后再试。");
    }

    private void SetIdleTimeoutFromSettings(TimeSpan timeout)
    {
        if (_overlayCoordinator is null)
        {
            return;
        }

        _overlayCoordinator.IdleDestroyTimeout = timeout;
        PersistIdleTimeoutChange(timeout);
        NotifySettingsWindowStateChanged();
    }

    private (bool Succeeded, string? Message) ApplyStartupFromSettings(bool desiredEnabled)
    {
        if (_startupService is null || !_startupService.IsSupported)
        {
            return (false, "当前运行环境不支持开机自启设置。");
        }

        bool ok = _startupService.TrySetEnabled(desiredEnabled, out string? error);
        NotifySettingsWindowStateChanged();
        return ok ? (true, null) : (false, error ?? "无法写入当前用户注册表启动项。");
    }

    private void ApplySmartSubRegionSnapFromSettings(bool enabled)
    {
        PersistConfigMutation(config => config with { EnableSmartSubRegionSnap = enabled });
        if (_overlayCoordinator is not null)
        {
            _overlayCoordinator.EnableSmartSubRegionSnap = _appConfig.EnableSmartSubRegionSnap;
        }

        NotifySettingsWindowStateChanged();
    }

    private void ApplyOverlayToolbarPreferencesFromSettings(OverlayToolbarPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        PersistConfigMutation(config => config with { OverlayToolbar = preferences.Normalize() });
        _overlayCoordinator?.ApplyOverlayToolbarPreferences(_appConfig.OverlayToolbar);
        NotifySettingsWindowStateChanged();
    }

    private void ApplyQueuePreferencesFromSettings(QueuePreferences preferences)
    {
        PersistConfigMutation(config => config with { Queue = preferences.Normalize() });
        _queueDockManager?.ApplyPreferences(_appConfig.Queue);
        NotifySettingsWindowStateChanged();
    }

    private void ApplyScrollingPreferencesFromSettings(ScrollingPreferences preferences)
    {
        PersistConfigMutation(config => config with { Scrolling = preferences.Normalize() });
        _scrollingCaptureCoordinator?.ApplyPreferences(_appConfig.Scrolling);
        NotifySettingsWindowStateChanged();
    }

    private void ApplyPrivacyPreferencesFromSettings(PrivacyPreferences preferences)
    {
        PersistConfigMutation(config => config with { Privacy = preferences.Normalize() });
        _overlayCoordinator?.ApplyPrivacyPreferences(_appConfig.Privacy);
        NotifySettingsWindowStateChanged();
    }

    private void ApplyExportPreferencesFromSettings(ExportPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        PersistConfigMutation(config => config with { Export = preferences.Normalize() });
        NotifySettingsWindowStateChanged();
    }

    private string? BrowseQuickSaveDirectoryFromSettings()
    {
        string currentDir = ResolveQuickSaveDirectory(_appConfig.Export, _lastSaveDirectory);
        OpenFolderDialog dialog = new()
        {
            Title = "选择静默快速保存目录",
            InitialDirectory = Directory.Exists(currentDir) ? currentDir : string.Empty
        };

        return _settingsWindow is { IsLoaded: true }
            ? (dialog.ShowDialog(_settingsWindow) == true ? dialog.FolderName : null)
            : (dialog.ShowDialog() == true ? dialog.FolderName : null);
    }

    private void OpenQuickSaveDirectoryFromSettings()
    {
        try
        {
            string directory = ResolveQuickSaveDirectory(_appConfig.Export, _lastSaveDirectory);
            if (!TryPrepareOpenDirectoryStartInfo(
                    directory,
                    out ProcessStartInfo? startInfo,
                    out _,
                    out string? errorMessage,
                    createIfMissing: true)
                || startInfo is null)
            {
                ShowTrayBalloonSafe("打开快速保存目录失败", errorMessage ?? "目录路径无效。", TrayBalloonIcon.Warning);
                return;
            }

            _ = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("打开快速保存目录失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    private void ApplyRecordingPreferencesFromSettings(RecordingPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        PersistConfigMutation(config => config with
        {
            Recording = (preferences with
            {
                AudioRecordingHotkey = config.Recording.AudioRecordingHotkey
            }).Normalize()
        });
        _recordingCoordinator?.ApplyPreferences(_appConfig.Recording);
        _audioRecordingCoordinator?.ApplyPreferences(_appConfig.Recording);
        NotifySettingsWindowStateChanged();
    }

    private string? BrowseRecordingOutputDirectoryFromSettings()
    {
        string currentDir = _appConfig.Recording.ResolveEffectiveOutputDirectory(_appConfig.Export);
        OpenFolderDialog dialog = new()
        {
            Title = "选择区域录屏输出目录",
            InitialDirectory = Directory.Exists(currentDir) ? currentDir : string.Empty
        };

        return _settingsWindow is { IsLoaded: true }
            ? (dialog.ShowDialog(_settingsWindow) == true ? dialog.FolderName : null)
            : (dialog.ShowDialog() == true ? dialog.FolderName : null);
    }

    private void OpenRecordingOutputDirectoryFromSettings()
    {
        try
        {
            string directory = _appConfig.Recording.ResolveEffectiveOutputDirectory(_appConfig.Export);
            if (!TryPrepareOpenDirectoryStartInfo(
                    directory,
                    out ProcessStartInfo? startInfo,
                    out _,
                    out string? errorMessage,
                    createIfMissing: true)
                || startInfo is null)
            {
                ShowTrayBalloonSafe("打开录屏输出目录失败", errorMessage ?? "目录路径无效。", TrayBalloonIcon.Warning);
                return;
            }

            _ = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("打开录屏输出目录失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    private void PrepareOcrSectionFromSettings()
    {
        _settingsOcrSectionPrepared = true;
        _ocrTrayController?.InvalidateDiscoveredPacksCache();
    }

    private void PrepareHistorySectionFromSettings()
    {
        DiskHistoryStore? store = _historyStore;
        if (store is null || store.IsLoaded)
        {
            return;
        }

        bool historyEnabled = _appConfig.History.Enabled;
        SettingsWindowBridge? targetBridge = _settingsBridge;
        _ = Task.Run(() =>
        {
            try
            {
                if (!historyEnabled && !Directory.Exists(store.HistoryDirectory))
                {
                    return;
                }

                _ = store.GetStats();
                if (ReferenceEquals(_settingsBridge, targetBridge))
                {
                    targetBridge?.NotifyStateChanged();
                }
            }
            catch (Exception ex)
            {
                HandleBackgroundCallbackError(ex);
            }
        });
    }

    private bool TryGetCachedRecordingEnvironment(out RecordingEnvironmentSnapshot snapshot) =>
        _recordingEnvProbeCache.TryGetCached(out snapshot);

    private Task<RecordingEnvironmentSnapshot> ProbeRecordingEnvironmentAsyncFromSettings(
        bool forceRefresh,
        CancellationToken cancellationToken) =>
        _recordingEnvProbeCache.ProbeAsync(forceRefresh, cancellationToken);

    private RecordingEnvironmentSnapshot ProbeRecordingEnvironmentFromSettings() =>
        _recordingEnvProbeCache.ProbeSync();

    private static RecordingEnvironmentSnapshot ExecuteRecordingEnvironmentProbe()
    {
        MediaFoundationProbeResult result = MediaFoundationProbe.Probe();
        return new RecordingEnvironmentSnapshot(
            IsProbed: true,
            IsMp4Available: result.IsMp4Available,
            HasHardwareH264Encoder: result.HasHardwareH264Encoder,
            HasSoftwareH264Encoder: result.HasSoftwareH264Encoder,
            MissingMediaFeaturePack: result.MissingMediaFeaturePack,
            DiagnosticSummary: result.DiagnosticSummary,
            IsAacAvailable: result.IsAacAvailable);
    }

    private static string ResolveAppVersion()
    {
        Assembly assembly = typeof(App).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            int plusIndex = informational.IndexOf('+', StringComparison.Ordinal);
            return plusIndex > 0 ? informational[..plusIndex] : informational;
        }

        Version? version = assembly.GetName().Version;
        return version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "2.3.0";
    }

    private string? BrowseCustomActionExecutableFileFromSettings()
    {
        OpenFileDialog dialog = new()
        {
            Title = "选择自定义动作可执行程序或脚本",
            Filter = "程序与脚本 (*.exe;*.cmd;*.bat;*.ps1;*.py)|*.exe;*.cmd;*.bat;*.ps1;*.py|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };

        return _settingsWindow is { IsLoaded: true }
            ? (dialog.ShowDialog(_settingsWindow) == true ? dialog.FileName : null)
            : (dialog.ShowDialog() == true ? dialog.FileName : null);
    }

    private string? BrowseCustomActionWorkingDirectoryFromSettings()
    {
        OpenFolderDialog dialog = new()
        {
            Title = "选择自定义动作工作目录"
        };

        return _settingsWindow is { IsLoaded: true }
            ? (dialog.ShowDialog(_settingsWindow) == true ? dialog.FolderName : null)
            : (dialog.ShowDialog() == true ? dialog.FolderName : null);
    }

    internal static bool TryValidateSafeHttpsUrl(string? url, out Uri? validatedUri)
    {
        validatedUri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(parsed.Host))
        {
            return false;
        }

        validatedUri = parsed;
        return true;
    }

    private void OpenExternalHttpsUrlFromSettings(string url)
    {
        if (!TryValidateSafeHttpsUrl(url, out Uri? validatedUri) || validatedUri is null)
        {
            return;
        }

        try
        {
            _ = Process.Start(new ProcessStartInfo(validatedUri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("打开外部链接失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }
}
