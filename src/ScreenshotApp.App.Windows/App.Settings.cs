using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V1.5.0 设置中心单例懒创建、关闭即销毁生命周期、运行态同步与精简托盘菜单编排。
/// </summary>
public partial class App
{
    private SettingsWindow? _settingsWindow;
    private SettingsWindowBridge? _settingsBridge;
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
        TryRebindPinHotkey = TryRebindPinHotkeyFromSettings,
        SelectOcrEngineMode = mode => _ocrTrayController?.SelectEngineMode(mode),
        SelectOcrActivePack = packId => _ocrTrayController?.SelectActivePack(packId),
        DownloadOrRepairOcrPack = packId => _ocrTrayController?.StartDownloadOrRepairPack(packId),
        UninstallOcrPack = packId => _ocrTrayController?.StartUninstallPack(packId),
        ImportOcrPackFromDirectory = () => _ocrTrayController?.StartImportFromLocalDirectory(),
        CancelOcrPackActivity = () => _ocrTrayController?.CancelActiveTransfer(),
        OpenOcrPacksDirectory = () => _ocrTrayController?.OpenPacksDirectory(),
        RefreshOcrPacks = () => _ocrTrayController?.RefreshPacks(),
        OpenExternalUrl = OpenExternalHttpsUrlFromSettings
    };

    private AppSettingsSnapshot BuildSettingsSnapshot()
    {
        StartupRegistrationStatus startupStatus = _startupService?.GetStatus() ?? StartupRegistrationStatus.Disabled;
        TimeSpan currentIdle = _overlayCoordinator?.IdleDestroyTimeout ?? _appConfig.GetIdleDestroyTimeout();
        string configDir = Path.GetDirectoryName(_configStore?.ConfigFilePath)
            ?? JsonAppConfigStore.GetDefaultConfigDirectory();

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
            QueuePreferences = _appConfig.Queue,
            CurrentQueueCount = _queueDockManager?.QueueCount ?? 0,
            ScrollingPreferences = _appConfig.Scrolling,
            PinPreferences = _appConfig.Pin,
            ActivePinCount = _pinWindowManager?.ActiveCount ?? 0,
            DockedPinCount = _pinWindowManager?.DockedCount ?? 0,
            ClickThroughPinCount = _pinWindowManager?.ClickThroughCount ?? 0,
            SavedSnapshotPinCount = _pinWorkspaceSnapshotStore?.GetSnapshotItemCount() ?? 0,
            PrivacyPreferences = _appConfig.Privacy,
            Ocr = _ocrTrayController?.BuildSettingsSnapshot(_appConfig.Ocr.WorkerIdleTimeoutSeconds)
                ?? new OcrSettingsSnapshot
                {
                    EngineMode = _appConfig.Ocr.EngineMode,
                    ActivePackId = _appConfig.Ocr.ActivePackId,
                    WorkerIdleTimeoutSeconds = _appConfig.Ocr.WorkerIdleTimeoutSeconds,
                    PacksDirectoryPath = _ocrPackLocator?.PacksCollectionDirectory
                        ?? Path.Combine(OcrPackLocator.GetDefaultPacksRootDirectory(), OcrPackLocator.PacksFolderName)
                }
        };
    }

    private (bool Succeeded, string Message) ApplyCaptureHotkeyFromSettings(HotkeyBinding binding)
    {
        bool ok = TryBindHotkey(binding, showSuccessBalloon: false, persistOnSuccess: true, showFailureBalloon: false);
        NotifySettingsWindowStateChanged();
        if (ok)
        {
            return (true, $"已生效：全局截屏热键已切换为 {binding.DisplayName}。");
        }

        if (IsCaptureHotkeyRegistered && !IsSameHotkey(_currentHotkey, binding))
        {
            return (false, $"热键 {binding.DisplayName} 已被其他软件占用，已保留原热键 {_currentHotkey.DisplayName}。");
        }

        string reason = _captureHotkeyState.IsConflict
            ? $"热键 {binding.DisplayName} 已被其他软件占用，请换用其他组合键。"
            : $"热键 {binding.DisplayName} 注册失败（Win32 错误 {_captureHotkeyState.LastNativeErrorCode}）。";
        return (false, reason);
    }

    private (bool Succeeded, string Message) TryRebindPinHotkeyFromSettings()
    {
        bool ok = TryBindPinHotkey(showSuccessBalloon: false, showFailureBalloon: false);
        NotifySettingsWindowStateChanged();
        return ok
            ? (true, $"已成功重新注册贴图热键 {HotkeyBinding.DefaultPinF3.DisplayName}。")
            : (false, $"贴图热键 {HotkeyBinding.DefaultPinF3.DisplayName} 仍被占用，请释放冲突软件后再试。");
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
        return version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "1.6.0";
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
