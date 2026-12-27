using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class RecordingSettingsSection
{
    private const string AudioHotkeyRecordIdleLabel = "录制热键";
    private const string AudioHotkeyRecordActiveLabel = "请按下组合键 · Esc 取消";

    private static readonly SolidColorBrush AudioHotkeyUnboundBadgeBg = CreateFrozenBrush(0x22, 0x94, 0xA3, 0xB8);
    private static readonly SolidColorBrush AudioHotkeyFeedbackSuccessBorder = CreateFrozenBrush(0x66, 0x22, 0xC5, 0x5E);
    private static readonly SolidColorBrush AudioHotkeyFeedbackErrorBorder = CreateFrozenBrush(0x66, 0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush AudioHotkeyFeedbackWarningBorder = CreateFrozenBrush(0x66, 0xF5, 0x9E, 0x0B);

    private bool _isRecordingAudioHotkey;
    private Key _pendingAudioSwallowKeyUp = Key.None;

    public bool IsRecordingAudioHotkey => _isRecordingAudioHotkey;

    internal Func<ModifierKeys>? AudioHotkeyModifiersProviderOverride { get; set; }

    public void CancelAudioHotkeyRecording()
    {
        _pendingAudioSwallowKeyUp = Key.None;
        if (!_isRecordingAudioHotkey)
        {
            return;
        }

        ExitAudioHotkeyRecording();
    }

    internal bool HandleWindowPreviewKeyDown(KeyEventArgs e)
    {
        Key realKey = ResolveEffectiveKey(e);
        if (!_isRecordingAudioHotkey)
        {
            if (_pendingAudioSwallowKeyUp != Key.None && realKey == _pendingAudioSwallowKeyUp)
            {
                e.Handled = true;
                return true;
            }

            _pendingAudioSwallowKeyUp = Key.None;
            return false;
        }

        if (realKey != Key.None && ProcessRecordedAudioKeyInput(realKey, GetCurrentAudioModifiers()) && !_isRecordingAudioHotkey)
        {
            _pendingAudioSwallowKeyUp = realKey;
        }

        e.Handled = true;
        return true;
    }

    internal bool HandleWindowPreviewKeyUp(KeyEventArgs e)
    {
        Key realKey = ResolveEffectiveKey(e);
        if (!_isRecordingAudioHotkey)
        {
            if (_pendingAudioSwallowKeyUp != Key.None && realKey == _pendingAudioSwallowKeyUp)
            {
                _pendingAudioSwallowKeyUp = Key.None;
                e.Handled = true;
                return true;
            }

            return false;
        }

        if (realKey != Key.None && ProcessRecordedAudioKeyUp(realKey, GetCurrentAudioModifiers()))
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    internal bool ProcessRecordedAudioKeyInput(Key rawKey, ModifierKeys wpfModifiers)
    {
        if (!_isRecordingAudioHotkey || rawKey == Key.None)
        {
            return false;
        }

        HotkeyModifiers modifiers = ConvertAudioModifiers(wpfModifiers);
        if (rawKey == Key.Escape && modifiers == HotkeyModifiers.None)
        {
            ExitAudioHotkeyRecording();
            HideAudioHotkeyFeedback();
            return true;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(rawKey);
        if (SettingsHotkeyValidator.IsModifierVirtualKey(virtualKey))
        {
            UpdateAudioRecordingModifierPrompt(modifiers);
            return true;
        }

        CompleteRecordedAudioHotkey(modifiers, virtualKey);
        return true;
    }

    internal bool ProcessRecordedAudioKeyUp(Key rawKey, ModifierKeys wpfModifiers)
    {
        if (!_isRecordingAudioHotkey || rawKey == Key.None)
        {
            return false;
        }

        if (rawKey == Key.Snapshot)
        {
            return ProcessRecordedAudioKeyInput(rawKey, wpfModifiers);
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(rawKey);
        if (SettingsHotkeyValidator.IsModifierVirtualKey(virtualKey))
        {
            UpdateAudioRecordingModifierPrompt(ConvertAudioModifiers(wpfModifiers));
            return true;
        }

        return false;
    }

    internal bool ProcessInterceptedGlobalHotkey(HotkeyBinding binding)
    {
        if (!_isRecordingAudioHotkey)
        {
            return false;
        }

        CompleteRecordedAudioHotkey(binding.Modifiers, binding.VirtualKey);
        Key swallowedKey = KeyInterop.KeyFromVirtualKey(binding.VirtualKey);
        if (swallowedKey != Key.None)
        {
            _pendingAudioSwallowKeyUp = swallowedKey;
        }

        return true;
    }

    private void ApplyAudioHotkeyPresentation(RecordingPreferences prefs, AppSettingsSnapshot snapshot)
    {
        HotkeyConfig? configured = prefs.AudioRecordingHotkey;
        bool canApply = _bridge.TryApplyAudioRecordingHotkey is not null;
        RecordAudioHotkeyButton.IsEnabled = canApply;

        if (configured is null)
        {
            AudioHotkeyBadgeText.Text = "未绑定";
            AudioHotkeyStatusText.Text = "未绑定";
            AudioHotkeyStatusBadge.Background = AudioHotkeyUnboundBadgeBg;
            AudioHotkeyStatusText.Foreground = (Brush)FindResource("SettingsTextSecondaryBrush");
            RebindAudioHotkeyButton.Visibility = Visibility.Collapsed;
            ClearAudioHotkeyButton.IsEnabled = false;
            return;
        }

        AudioHotkeyBadgeText.Text = configured.DisplayName;
        bool isRegistered = snapshot.IsAudioRecordingHotkeyRegistered && !snapshot.IsAudioRecordingHotkeyConflict;
        AudioHotkeyStatusBadge.Background = (Brush)FindResource(isRegistered ? "SettingsSuccessBgBrush" : "SettingsWarningBgBrush");
        AudioHotkeyStatusText.Foreground = (Brush)FindResource(isRegistered ? "SettingsSuccessBrush" : "SettingsWarningBrush");
        AudioHotkeyStatusText.Text = isRegistered ? "已就绪" : "注册冲突";

        RebindAudioHotkeyButton.Visibility = !isRegistered && _bridge.TryRebindAudioRecordingHotkey is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        ClearAudioHotkeyButton.IsEnabled = canApply;
    }

    private void CompleteRecordedAudioHotkey(HotkeyModifiers modifiers, int virtualKey)
    {
        ExitAudioHotkeyRecording();

        HotkeyBinding? currentHistoryHotkey = _lastSnapshot?.HistoryPreferences.OpenHistoryHotkey?.ToHotkeyBinding();
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            modifiers,
            virtualKey,
            _lastSnapshot?.CaptureHotkey,
            currentHistoryHotkey);
        if (!validation.IsValid || validation.Binding is null)
        {
            ShowAudioHotkeyFeedback(validation.ErrorMessage ?? "无效的系统内录热键组合。", isError: true, isSuccess: false);
            return;
        }

        HotkeyBinding validated = validation.Binding.Value;
        if (_lastSnapshot is { IsAudioRecordingHotkeyRegistered: true } snap &&
            snap.RecordingPreferences.AudioRecordingHotkey is { } active &&
            active.Modifiers == validated.Modifiers &&
            active.VirtualKey == validated.VirtualKey)
        {
            ShowAudioHotkeyFeedback($"已生效：继续沿用当前系统内录热键 {validated.DisplayName}。", isError: false, isSuccess: true);
            return;
        }

        ApplyAudioRecordingHotkey(validated);
    }

    private void ApplyAudioRecordingHotkey(HotkeyBinding? binding)
    {
        CancelAudioHotkeyRecording();
        if (_bridge.TryApplyAudioRecordingHotkey is null)
        {
            return;
        }

        if (binding is { } candidate)
        {
            HotkeyBinding? currentHistoryHotkey = _lastSnapshot?.HistoryPreferences.OpenHistoryHotkey?.ToHotkeyBinding();
            SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
                candidate.Modifiers,
                candidate.VirtualKey,
                _lastSnapshot?.CaptureHotkey,
                currentHistoryHotkey);
            if (!validation.IsValid)
            {
                ShowAudioHotkeyFeedback(validation.ErrorMessage ?? "无效的系统内录热键组合。", isError: true, isSuccess: false);
                return;
            }
        }

        (bool succeeded, string message) = _bridge.TryApplyAudioRecordingHotkey(binding);
        ShowAudioHotkeyFeedback(message, isError: false, isSuccess: succeeded);
    }

    private void OnRecordAudioHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_isRecordingAudioHotkey)
        {
            ExitAudioHotkeyRecording();
            return;
        }

        BeginAudioHotkeyRecording();
    }

    private void OnClearAudioHotkeyClick(object sender, RoutedEventArgs e) => ApplyAudioRecordingHotkey(null);

    private void OnRebindAudioHotkeyClick(object sender, RoutedEventArgs e)
    {
        CancelAudioHotkeyRecording();
        if (_bridge.TryRebindAudioRecordingHotkey is null)
        {
            return;
        }

        (bool succeeded, string message) = _bridge.TryRebindAudioRecordingHotkey();
        ShowAudioHotkeyFeedback(message, isError: false, isSuccess: succeeded);
    }

    private void BeginAudioHotkeyRecording()
    {
        _pendingAudioSwallowKeyUp = Key.None;
        _isRecordingAudioHotkey = true;
        RecordAudioHotkeyButton.Content = AudioHotkeyRecordActiveLabel;
        HideAudioHotkeyFeedback();
        _bridge.SetCaptureHotkeyRecordingMode?.Invoke(true);
        _ = Keyboard.Focus(RecordAudioHotkeyButton);
    }

    private void ExitAudioHotkeyRecording()
    {
        bool wasRecording = _isRecordingAudioHotkey;
        _isRecordingAudioHotkey = false;
        RecordAudioHotkeyButton.Content = AudioHotkeyRecordIdleLabel;
        if (wasRecording)
        {
            _bridge.SetCaptureHotkeyRecordingMode?.Invoke(false);
        }
    }

    private void UpdateAudioRecordingModifierPrompt(HotkeyModifiers modifiers)
    {
        string preview = FormatAudioModifierPrefix(modifiers);
        RecordAudioHotkeyButton.Content = string.IsNullOrEmpty(preview)
            ? AudioHotkeyRecordActiveLabel
            : $"{preview}+... · Esc 取消";
    }

    private void OnAudioRecordButtonPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!e.Handled)
        {
            _ = HandleWindowPreviewKeyDown(e);
        }
    }

    private void OnAudioRecordButtonPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!e.Handled)
        {
            _ = HandleWindowPreviewKeyUp(e);
        }
    }

    private void OnAudioRecordButtonLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        CancelAudioHotkeyRecording();

    private void OnSectionPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isRecordingAudioHotkey)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsDescendantOf(source, RecordAudioHotkeyButton))
        {
            return;
        }

        CancelAudioHotkeyRecording();
    }

    private void ShowAudioHotkeyFeedback(string message, bool isError, bool isSuccess)
    {
        AudioHotkeyFeedbackText.Text = message;
        if (isSuccess)
        {
            AudioHotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsSuccessBgBrush");
            AudioHotkeyFeedbackBorder.BorderBrush = AudioHotkeyFeedbackSuccessBorder;
            AudioHotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsSuccessBrush");
        }
        else if (isError)
        {
            AudioHotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsDangerBgBrush");
            AudioHotkeyFeedbackBorder.BorderBrush = AudioHotkeyFeedbackErrorBorder;
            AudioHotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsDangerBrush");
        }
        else
        {
            AudioHotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsWarningBgBrush");
            AudioHotkeyFeedbackBorder.BorderBrush = AudioHotkeyFeedbackWarningBorder;
            AudioHotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsWarningBrush");
        }

        AudioHotkeyFeedbackBorder.Visibility = Visibility.Visible;
    }

    private void HideAudioHotkeyFeedback() => AudioHotkeyFeedbackBorder.Visibility = Visibility.Collapsed;

    private ModifierKeys GetCurrentAudioModifiers() => AudioHotkeyModifiersProviderOverride?.Invoke() ?? Keyboard.Modifiers;

    private static Key ResolveEffectiveKey(KeyEventArgs e)
    {
        if (e.Key == Key.System)
        {
            return e.SystemKey;
        }

        return e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
    }

    private static HotkeyModifiers ConvertAudioModifiers(ModifierKeys modifiers)
    {
        HotkeyModifiers result = HotkeyModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            result |= HotkeyModifiers.Control;
        }

        if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            result |= HotkeyModifiers.Alt;
        }

        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            result |= HotkeyModifiers.Shift;
        }

        if (modifiers.HasFlag(ModifierKeys.Windows))
        {
            result |= HotkeyModifiers.Win;
        }

        return result;
    }

    private static string FormatAudioModifierPrefix(HotkeyModifiers modifiers)
    {
        List<string> parts = [];
        if (modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Win))
        {
            parts.Add("Win");
        }

        return string.Join('+', parts);
    }

    private static bool IsDescendantOf(DependencyObject source, DependencyObject ancestor)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}
