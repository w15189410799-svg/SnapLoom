using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class HistorySettingsSection
{
    private const string RecordIdleLabel = "录制热键";
    private const string RecordActiveLabel = "请按下组合键 · Esc 取消";

    private bool _isRecordingHotkey;
    private Key _pendingSwallowKeyUp = Key.None;

    public bool IsRecordingHotkey => _isRecordingHotkey;

    internal Func<ModifierKeys>? ModifiersProviderOverride { get; set; }

    public void CancelHotkeyRecording()
    {
        _pendingSwallowKeyUp = Key.None;
        if (!_isRecordingHotkey)
        {
            return;
        }

        ExitHotkeyRecording();
    }

    internal bool HandleWindowPreviewKeyDown(KeyEventArgs e)
    {
        Key realKey = ResolveEffectiveKey(e);
        if (!_isRecordingHotkey)
        {
            if (_pendingSwallowKeyUp != Key.None && realKey == _pendingSwallowKeyUp)
            {
                e.Handled = true;
                return true;
            }

            _pendingSwallowKeyUp = Key.None;
            return false;
        }

        if (realKey != Key.None && ProcessRecordedKeyInput(realKey, GetCurrentModifiers()) && !_isRecordingHotkey)
        {
            _pendingSwallowKeyUp = realKey;
        }

        e.Handled = true;
        return true;
    }

    internal bool HandleWindowPreviewKeyUp(KeyEventArgs e)
    {
        Key realKey = ResolveEffectiveKey(e);
        if (!_isRecordingHotkey)
        {
            if (_pendingSwallowKeyUp != Key.None && realKey == _pendingSwallowKeyUp)
            {
                _pendingSwallowKeyUp = Key.None;
                e.Handled = true;
                return true;
            }

            return false;
        }

        if (realKey != Key.None && ProcessRecordedKeyUp(realKey, GetCurrentModifiers()))
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    internal bool ProcessRecordedKeyInput(Key rawKey, ModifierKeys wpfModifiers)
    {
        if (!_isRecordingHotkey || rawKey == Key.None)
        {
            return false;
        }

        HotkeyModifiers modifiers = ConvertModifiers(wpfModifiers);
        if (rawKey == Key.Escape && modifiers == HotkeyModifiers.None)
        {
            ExitHotkeyRecording();
            HideHotkeyFeedback();
            return true;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(rawKey);
        if (SettingsHotkeyValidator.IsModifierVirtualKey(virtualKey))
        {
            UpdateRecordingModifierPrompt(modifiers);
            return true;
        }

        CompleteRecordedHotkey(modifiers, virtualKey);
        return true;
    }

    internal bool ProcessRecordedKeyUp(Key rawKey, ModifierKeys wpfModifiers)
    {
        if (!_isRecordingHotkey || rawKey == Key.None)
        {
            return false;
        }

        if (rawKey == Key.Snapshot)
        {
            return ProcessRecordedKeyInput(rawKey, wpfModifiers);
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(rawKey);
        if (SettingsHotkeyValidator.IsModifierVirtualKey(virtualKey))
        {
            UpdateRecordingModifierPrompt(ConvertModifiers(wpfModifiers));
            return true;
        }

        return false;
    }

    internal bool ProcessInterceptedGlobalHotkey(HotkeyBinding binding)
    {
        if (!_isRecordingHotkey)
        {
            return false;
        }

        CompleteRecordedHotkey(binding.Modifiers, binding.VirtualKey);
        Key swallowedKey = KeyInterop.KeyFromVirtualKey(binding.VirtualKey);
        if (swallowedKey != Key.None)
        {
            _pendingSwallowKeyUp = swallowedKey;
        }

        return true;
    }

    private void CompleteRecordedHotkey(HotkeyModifiers modifiers, int virtualKey)
    {
        ExitHotkeyRecording();

        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateHistoryHotkey(
            modifiers,
            virtualKey,
            _lastSnapshot?.CaptureHotkey,
            _lastSnapshot?.RecordingPreferences.AudioRecordingHotkey?.ToHotkeyBinding());
        if (!validation.IsValid || validation.Binding is null)
        {
            ShowHotkeyFeedback(validation.ErrorMessage ?? "无效的历史热键组合。", isError: true, isSuccess: false);
            return;
        }

        HotkeyBinding validated = validation.Binding.Value;
        if (_lastSnapshot is { IsHistoryHotkeyRegistered: true } snap &&
            snap.HistoryPreferences.OpenHistoryHotkey is { } active &&
            active.Modifiers == validated.Modifiers &&
            active.VirtualKey == validated.VirtualKey)
        {
            ShowHotkeyFeedback($"已生效：继续沿用当前历史热键 {validated.DisplayName}。", isError: false, isSuccess: true);
            return;
        }

        ApplyHistoryHotkey(validated);
    }

    private void ApplyHistoryHotkey(HotkeyBinding? binding)
    {
        CancelHotkeyRecording();
        if (_bridge.TryApplyHistoryHotkey is null)
        {
            return;
        }

        if (binding is { } candidate)
        {
            SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateHistoryHotkey(
                candidate.Modifiers,
                candidate.VirtualKey,
                _lastSnapshot?.CaptureHotkey,
                _lastSnapshot?.RecordingPreferences.AudioRecordingHotkey?.ToHotkeyBinding());
            if (!validation.IsValid)
            {
                ShowHotkeyFeedback(validation.ErrorMessage ?? "无效的历史热键组合。", isError: true, isSuccess: false);
                return;
            }
        }

        (bool succeeded, string message) = _bridge.TryApplyHistoryHotkey(binding);
        ShowHotkeyFeedback(message, isError: false, isSuccess: succeeded);
    }

    private void OnPresetCtrlShiftHClick(object sender, RoutedEventArgs e) => ApplyHistoryHotkey(HotkeyBinding.CtrlShiftH);

    private void OnClearHistoryHotkeyClick(object sender, RoutedEventArgs e) => ApplyHistoryHotkey(null);

    private void OnRebindHistoryHotkeyClick(object sender, RoutedEventArgs e)
    {
        CancelHotkeyRecording();
        if (_bridge.TryRebindHistoryHotkey is null)
        {
            return;
        }

        (bool succeeded, string message) = _bridge.TryRebindHistoryHotkey();
        ShowHotkeyFeedback(message, isError: false, isSuccess: succeeded);
    }

    private void OnRecordHistoryHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
        {
            ExitHotkeyRecording();
            return;
        }

        BeginHotkeyRecording();
    }

    private void BeginHotkeyRecording()
    {
        _pendingSwallowKeyUp = Key.None;
        _isRecordingHotkey = true;
        RecordHistoryHotkeyButton.Content = RecordActiveLabel;
        HideHotkeyFeedback();
        _bridge.SetCaptureHotkeyRecordingMode?.Invoke(true);
        _ = Keyboard.Focus(RecordHistoryHotkeyButton);
    }

    private void ExitHotkeyRecording()
    {
        bool wasRecording = _isRecordingHotkey;
        _isRecordingHotkey = false;
        RecordHistoryHotkeyButton.Content = RecordIdleLabel;
        if (wasRecording)
        {
            _bridge.SetCaptureHotkeyRecordingMode?.Invoke(false);
        }
    }

    private void UpdateRecordingModifierPrompt(HotkeyModifiers modifiers)
    {
        string preview = FormatModifierPrefix(modifiers);
        RecordHistoryHotkeyButton.Content = string.IsNullOrEmpty(preview)
            ? RecordActiveLabel
            : $"{preview}+... · Esc 取消";
    }

    private void OnRecordButtonPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!e.Handled)
        {
            _ = HandleWindowPreviewKeyDown(e);
        }
    }

    private void OnRecordButtonPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!e.Handled)
        {
            _ = HandleWindowPreviewKeyUp(e);
        }
    }

    private void OnRecordButtonLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CancelHotkeyRecording();

    private void OnSectionPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isRecordingHotkey)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsDescendantOf(source, RecordHistoryHotkeyButton))
        {
            return;
        }

        CancelHotkeyRecording();
    }

    private void ShowHotkeyFeedback(string message, bool isError, bool isSuccess)
    {
        HistoryHotkeyFeedbackText.Text = message;
        if (isSuccess)
        {
            HistoryHotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsSuccessBgBrush");
            HistoryHotkeyFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x22, 0xC5, 0x5E));
            HistoryHotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsSuccessBrush");
        }
        else if (isError)
        {
            HistoryHotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsDangerBgBrush");
            HistoryHotkeyFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xEF, 0x44, 0x44));
            HistoryHotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsDangerBrush");
        }
        else
        {
            HistoryHotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsWarningBgBrush");
            HistoryHotkeyFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xF5, 0x9E, 0x0B));
            HistoryHotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsWarningBrush");
        }

        HistoryHotkeyFeedbackBorder.Visibility = Visibility.Visible;
    }

    private void HideHotkeyFeedback() => HistoryHotkeyFeedbackBorder.Visibility = Visibility.Collapsed;

    private ModifierKeys GetCurrentModifiers() => ModifiersProviderOverride?.Invoke() ?? Keyboard.Modifiers;

    private static Key ResolveEffectiveKey(KeyEventArgs e)
    {
        if (e.Key == Key.System)
        {
            return e.SystemKey;
        }

        return e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
    }

    private static HotkeyModifiers ConvertModifiers(ModifierKeys modifiers)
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

    private static string FormatModifierPrefix(HotkeyModifiers modifiers)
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
