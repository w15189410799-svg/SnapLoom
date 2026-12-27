using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class GeneralSettingsView
{
    private const string RecordIdleLabel = "录制自定义热键";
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
                // 录制刚结束但用户尚未松开主键触发自动连发（KeyRepeat），继续吞掉直至配对 KeyUp 到达。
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

        // 录制态下所有按键必须由 PreviewKeyDown 完整吞掉，彻底阻止 Tab/Ctrl+Tab 焦点切换、ScrollViewer 滚动与 Button 默认响应。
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

        // 部分 Windows 环境按 PrintScreen 时仅派发 KeyUp 而不派发 KeyDown，在此兜底捕获。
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

        HotkeyBinding? currentHistoryHotkey = _lastSnapshot?.HistoryPreferences.OpenHistoryHotkey?.ToHotkeyBinding();
        HotkeyBinding? currentAudioHotkey = _lastSnapshot?.RecordingPreferences.AudioRecordingHotkey?.ToHotkeyBinding();
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateCaptureHotkey(
            modifiers,
            virtualKey,
            currentHistoryHotkey,
            currentAudioHotkey);
        if (!validation.IsValid || validation.Binding is null)
        {
            ShowHotkeyFeedback(validation.ErrorMessage ?? "无效的截屏热键组合。", isError: true, isSuccess: false);
            return;
        }

        HotkeyBinding validated = validation.Binding.Value;
        if (_lastSnapshot is { IsCaptureHotkeyRegistered: true } snap &&
            snap.CaptureHotkey.Modifiers == validated.Modifiers &&
            snap.CaptureHotkey.VirtualKey == validated.VirtualKey)
        {
            ShowHotkeyFeedback($"已生效：继续沿用当前截屏热键 {validated.DisplayName}。", isError: false, isSuccess: true);
            return;
        }

        ApplyCaptureHotkey(validated);
    }

    private void UpdateRecordingModifierPrompt(HotkeyModifiers modifiers)
    {
        string preview = FormatModifierPrefix(modifiers);
        RecordHotkeyButton.Content = string.IsNullOrEmpty(preview)
            ? RecordActiveLabel
            : $"{preview}+... · Esc 取消";
    }

    private void BeginHotkeyRecording()
    {
        _pendingSwallowKeyUp = Key.None;
        _isRecordingHotkey = true;
        RecordHotkeyButton.Content = RecordActiveLabel;
        HideHotkeyFeedback();
        _bridge.SetCaptureHotkeyRecordingMode?.Invoke(true);
        _ = Keyboard.Focus(RecordHotkeyButton);
    }

    private void ExitHotkeyRecording()
    {
        bool wasRecording = _isRecordingHotkey;
        _isRecordingHotkey = false;
        RecordHotkeyButton.Content = RecordIdleLabel;
        if (wasRecording)
        {
            _bridge.SetCaptureHotkeyRecordingMode?.Invoke(false);
        }
    }

    private void ApplyCaptureHotkey(HotkeyBinding binding)
    {
        CancelHotkeyRecording();
        HotkeyBinding? currentHistoryHotkey = _lastSnapshot?.HistoryPreferences.OpenHistoryHotkey?.ToHotkeyBinding();
        HotkeyBinding? currentAudioHotkey = _lastSnapshot?.RecordingPreferences.AudioRecordingHotkey?.ToHotkeyBinding();
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateCaptureHotkey(
            binding.Modifiers,
            binding.VirtualKey,
            currentHistoryHotkey,
            currentAudioHotkey);
        if (!validation.IsValid)
        {
            ShowHotkeyFeedback(validation.ErrorMessage ?? "无效的截屏热键组合。", isError: true, isSuccess: false);
            return;
        }

        (bool succeeded, string message) = _bridge.TryApplyCaptureHotkey(binding);
        ShowHotkeyFeedback(message, isError: false, isSuccess: succeeded);
    }

    private void OnRecordHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
        {
            ExitHotkeyRecording();
            return;
        }

        BeginHotkeyRecording();
    }

    private void OnRecordButtonPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        _ = HandleWindowPreviewKeyDown(e);
    }

    private void OnRecordButtonPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        _ = HandleWindowPreviewKeyUp(e);
    }

    private ModifierKeys GetCurrentModifiers() => ModifiersProviderOverride?.Invoke() ?? Keyboard.Modifiers;

    private void OnRecordButtonLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        CancelHotkeyRecording();
    }

    private void OnViewPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isRecordingHotkey)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsDescendantOf(source, RecordHotkeyButton))
        {
            return;
        }

        CancelHotkeyRecording();
    }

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
