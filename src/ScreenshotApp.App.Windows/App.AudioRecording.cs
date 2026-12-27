using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V2.3.0 Phase 3 独立纯系统内录（M4A / WAV）子系统装配、可选全局一键启停热键、全链路四向互斥与托盘菜单编排。
/// 历史库隔离红线：独立系统内录结果严禁调用 RecordHistoryCapture，与静图历史库物理隔离。
/// </summary>
public partial class App
{
    private AudioRecordingSessionCoordinator? _audioRecordingCoordinator;
    private AudioRecordingHotkeyController? _audioRecordingHotkeyController;

    private bool IsAudioRecordingSessionActive => _audioRecordingCoordinator is { IsSessionActive: true };

    private bool IsAnyRecordingSessionActive => IsRecordingSessionActive || IsAudioRecordingSessionActive;

    private void InitializeAudioRecordingSubsystem(IMonitorService monitorService)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        if (_clipboardService is null)
        {
            return;
        }

        _audioRecordingCoordinator = new AudioRecordingSessionCoordinator(
            monitorService: monitorService,
            clipboardService: _clipboardService,
            preferencesProvider: () => _appConfig.Recording,
            exportPreferencesProvider: () => _appConfig.Export,
            dispatcher: Dispatcher);
        _audioRecordingCoordinator.CanStartSessionGuard = () =>
            _overlayCoordinator is not { IsSessionActive: true } &&
            _scrollingCaptureCoordinator is not { IsSessionActive: true } &&
            !IsRecordingSessionActive;
        _audioRecordingCoordinator.BeforeAudioRecordingSession += OnBeforeAudioRecordingSession;
        _audioRecordingCoordinator.AudioRecordingSessionEnded += OnAudioRecordingSessionEnded;
        _audioRecordingCoordinator.PreferencesChanged += OnAudioRecordingPreferencesChanged;
        _audioRecordingCoordinator.RecordingCompleted += OnRecordingCompleted;
        _audioRecordingCoordinator.SessionFailed += OnRecordingSessionFailed;

        _audioRecordingHotkeyController = new AudioRecordingHotkeyController(
            hotkeyServiceProvider: () => _hotkeyService,
            captureHotkeyProvider: () => _currentHotkey,
            historyHotkeyProvider: () => _historyHotkeyController?.CurrentBinding,
            tryForwardRecordedHotkey: TryForwardRecordedGlobalHotkey,
            isOtherSessionActive: IsNonAudioCaptureOrRecordingSessionActive,
            triggerAudioRecordingToggle: OnAudioRecordingHotkeyToggleRequested,
            persistAudioRecordingHotkey: PersistAudioRecordingHotkeyChange,
            notifyStateChanged: NotifySettingsWindowStateChanged);
    }

    private void InitializeAudioRecordingHotkeyOnStartup(HotkeyRegistrationMode registrationMode)
    {
        _audioRecordingHotkeyController?.InitializeFromConfig(
            _appConfig.Recording.AudioRecordingHotkey,
            startupRegistrar: (modifiers, virtualKey, displayName, callback) =>
                RegisterHotkeyWithMode(modifiers, virtualKey, displayName, callback, registrationMode));
    }

    private void DisposeAudioRecordingHotkey()
    {
        _audioRecordingHotkeyController?.Dispose();
    }

    private void DisposeAudioRecordingSubsystem()
    {
        DisposeAudioRecordingHotkey();
        _audioRecordingHotkeyController = null;

        if (_audioRecordingCoordinator is not null)
        {
            _audioRecordingCoordinator.CanStartSessionGuard = null;
            _audioRecordingCoordinator.BeforeAudioRecordingSession -= OnBeforeAudioRecordingSession;
            _audioRecordingCoordinator.AudioRecordingSessionEnded -= OnAudioRecordingSessionEnded;
            _audioRecordingCoordinator.PreferencesChanged -= OnAudioRecordingPreferencesChanged;
            _audioRecordingCoordinator.RecordingCompleted -= OnRecordingCompleted;
            _audioRecordingCoordinator.SessionFailed -= OnRecordingSessionFailed;
            _audioRecordingCoordinator.Dispose();
            _audioRecordingCoordinator = null;
        }
    }

    private bool IsNonAudioCaptureOrRecordingSessionActive()
    {
        return _overlayCoordinator is { IsSessionActive: true } ||
            _scrollingCaptureCoordinator is { IsSessionActive: true } ||
            IsRecordingSessionActive;
    }

    private void OnTriggerAudioRecordingFromTray()
    {
        if (_audioRecordingCoordinator is null)
        {
            return;
        }

        if (IsNonAudioCaptureOrRecordingSessionActive())
        {
            ShowTrayBalloonSafe(
                "当前有截屏或录屏会话进行中",
                "请先完成或取消当前截屏、滚动长截图或区域录屏后再启动系统内录。",
                TrayBalloonIcon.Info);
            return;
        }

        try
        {
            _ = _audioRecordingCoordinator.BeginReadySession();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("系统内录启动失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void OnAudioRecordingHotkeyToggleRequested()
    {
        if (_audioRecordingCoordinator is null || IsNonAudioCaptureOrRecordingSessionActive())
        {
            return;
        }

        try
        {
            _ = _audioRecordingCoordinator.HandleHotkeyToggle();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("系统内录启动失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void OnBeforeAudioRecordingSession()
    {
        CloseRecordingCompletionToastIfOpen();
        NotifySettingsWindowStateChanged();
    }

    private void OnAudioRecordingSessionEnded()
    {
        NotifySettingsWindowStateChanged();
    }

    private void OnAudioRecordingPreferencesChanged(RecordingPreferences preferences)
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

    private void PersistAudioRecordingHotkeyChange(HotkeyConfig? hotkey)
    {
        PersistConfigMutation(config => config with
        {
            Recording = (config.Recording with { AudioRecordingHotkey = hotkey }).Normalize()
        });
    }

    private (bool Succeeded, string Message) TryApplyAudioRecordingHotkey(HotkeyBinding? binding)
    {
        return _audioRecordingHotkeyController?.TryApply(binding)
            ?? (false, "系统内录热键服务尚未初始化。");
    }

    private (bool Succeeded, string Message) TryRebindAudioRecordingHotkey()
    {
        return _audioRecordingHotkeyController?.TryRebind()
            ?? (false, "系统内录热键服务尚未初始化。");
    }

    private IReadOnlyList<TrayMenuItem> BuildAudioRecordingTrayMenuItems()
    {
        RecordingSessionState state = _audioRecordingCoordinator?.State ?? RecordingSessionState.Idle;
        HotkeyBinding? binding = _audioRecordingHotkeyController?.CurrentBinding
            ?? _appConfig.Recording.AudioRecordingHotkey?.ToHotkeyBinding();
        HotkeyBindState bindState = _audioRecordingHotkeyController?.BindState ?? HotkeyBindState.Unbound;

        return CreateAudioRecordingTrayMenuItems(
            state,
            binding,
            bindState,
            onStartAudioRecording: OnTriggerAudioRecordingFromTray,
            onStopAudioRecording: () => _ = _audioRecordingCoordinator?.StopRecordingAsync(),
            onCancelAudioRecording: () => _ = _audioRecordingCoordinator?.CancelSessionAsync());
    }

    internal static IReadOnlyList<TrayMenuItem> CreateAudioRecordingTrayMenuItems(
        RecordingSessionState state,
        HotkeyBinding? hotkeyBinding,
        HotkeyBindState hotkeyState,
        Action onStartAudioRecording,
        Action onStopAudioRecording,
        Action onCancelAudioRecording)
    {
        ArgumentNullException.ThrowIfNull(onStartAudioRecording);
        ArgumentNullException.ThrowIfNull(onStopAudioRecording);
        ArgumentNullException.ThrowIfNull(onCancelAudioRecording);

        return state switch
        {
            RecordingSessionState.Recording =>
            [
                TrayMenuItem.Command("停止系统内录", onStopAudioRecording, iconKey: "IconStopSquareGeometry"),
                TrayMenuItem.Command("取消系统内录", onCancelAudioRecording, iconKey: "IconCancelGeometry", isDanger: true)
            ],
            RecordingSessionState.Ready or RecordingSessionState.Encoding =>
            [
                TrayMenuItem.Command("取消系统内录", onCancelAudioRecording, iconKey: "IconCancelGeometry", isDanger: true)
            ],
            _ =>
            [
                TrayMenuItem.Command(
                    "录制系统声音",
                    onStartAudioRecording,
                    iconKey: "IconVolumeOnGeometry",
                    shortcutText: FormatOptionalAudioHotkeyShortcut(hotkeyBinding, hotkeyState),
                    requiresDwmFlushBeforeInvoke: false)
            ]
        };
    }

    private static string? FormatOptionalAudioHotkeyShortcut(HotkeyBinding? binding, HotkeyBindState state)
    {
        if (binding is not { } configured || string.IsNullOrWhiteSpace(configured.DisplayName))
        {
            return null;
        }

        return state.IsRegistered
            ? configured.DisplayName
            : $"{configured.DisplayName} (冲突)";
    }
}
