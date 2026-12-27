using System.Text.Json;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Configuration;

public sealed class AudioRecordingPreferencesAndHotkeyTests
{
    [Fact]
    public void RecordingPreferences_AudioRecordingHotkey_RoundTripsAndStaysCompatibleWithLegacyJson()
    {
        // 1. 老版本 config.json 不含 AudioRecordingHotkey -> 反序列化默认 null 且 Normalize 保持默认 M4A
        const string legacyJson = """
            {
              "DefaultFormat": 0,
              "Mp4Fps": 30,
              "CaptureSystemAudio": true
            }
            """;
        RecordingPreferences? legacy = JsonSerializer.Deserialize<RecordingPreferences>(legacyJson);
        Assert.NotNull(legacy);
        RecordingPreferences normalizedLegacy = legacy!.Normalize();
        Assert.Null(normalizedLegacy.AudioRecordingHotkey);
        Assert.Equal(RecordingFormat.M4a, normalizedLegacy.DefaultAudioOnlyFormat);
        Assert.True(normalizedLegacy.CaptureSystemAudio);

        // 2. 配置合法热键与 WAV 格式 -> JSON 往返完全保真
        HotkeyBinding customAudioKey = new(HotkeyModifiers.Control | HotkeyModifiers.Shift, 'A', "Ctrl+Shift+A");
        RecordingPreferences configured = new()
        {
            DefaultAudioOnlyFormat = RecordingFormat.Wav,
            AudioRecordingHotkey = HotkeyConfig.FromHotkeyBinding(customAudioKey)
        };
        string json = JsonSerializer.Serialize(configured);
        RecordingPreferences? restored = JsonSerializer.Deserialize<RecordingPreferences>(json);
        Assert.NotNull(restored);
        RecordingPreferences normalizedRestored = restored!.Normalize();
        Assert.Equal(RecordingFormat.Wav, normalizedRestored.DefaultAudioOnlyFormat);
        Assert.NotNull(normalizedRestored.AudioRecordingHotkey);
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, normalizedRestored.AudioRecordingHotkey!.Modifiers);
        Assert.Equal('A', normalizedRestored.AudioRecordingHotkey.VirtualKey);
        Assert.Equal("Ctrl+Shift+A", normalizedRestored.AudioRecordingHotkey.DisplayName);

        // 3. 篡改 JSON 写入非法内置贴图热键 F3 -> Normalize 安全清理回退 null
        RecordingPreferences tampered = new()
        {
            AudioRecordingHotkey = HotkeyConfig.FromHotkeyBinding(HotkeyBinding.DefaultPinF3)
        };
        Assert.Null(tampered.Normalize().AudioRecordingHotkey);
    }

    [Fact]
    public void SettingsHotkeyValidator_EnforcesFourWayMutualExclusionAcrossCaptureHistoryAudioAndPins()
    {
        HotkeyBinding captureKey = HotkeyBinding.DefaultF1;
        HotkeyBinding historyKey = HotkeyBinding.CtrlShiftH;
        HotkeyBinding audioKey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'A', "Ctrl+Alt+A");

        // 1. 合法独立系统内录热键通过校验并产出规范 DisplayName
        SettingsHotkeyValidationResult validAudio = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            audioKey.Modifiers,
            audioKey.VirtualKey,
            captureKey,
            historyKey);
        Assert.True(validAudio.IsValid);
        Assert.Equal("Ctrl+Alt+A", validAudio.Binding?.DisplayName);

        // 2. 系统内录热键不得与截屏热键、历史热键或内置贴图热键（F3 / Shift+F3 / Alt+F3）冲突
        SettingsHotkeyValidationResult conflictWithCapture = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            captureKey.Modifiers,
            captureKey.VirtualKey,
            captureKey,
            historyKey);
        Assert.False(conflictWithCapture.IsValid);
        Assert.Contains("全局截屏热键", conflictWithCapture.ErrorMessage, StringComparison.Ordinal);

        SettingsHotkeyValidationResult conflictWithHistory = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            historyKey.Modifiers,
            historyKey.VirtualKey,
            captureKey,
            historyKey);
        Assert.False(conflictWithHistory.IsValid);
        Assert.Contains("本地历史热键", conflictWithHistory.ErrorMessage, StringComparison.Ordinal);

        foreach (HotkeyBinding pinKey in new[]
                 {
                     HotkeyBinding.DefaultPinF3,
                     HotkeyBinding.DefaultTogglePinVisibilityShiftF3,
                     HotkeyBinding.DefaultDisablePinClickThroughAltF3
                 })
        {
            SettingsHotkeyValidationResult conflictWithPin = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
                pinKey.Modifiers,
                pinKey.VirtualKey,
                captureKey,
                historyKey);
            Assert.False(conflictWithPin.IsValid);
            Assert.Contains("贴图", conflictWithPin.ErrorMessage, StringComparison.Ordinal);
        }

        // 3. 截屏热键与历史热键同样反向拦截已占用的系统内录热键
        SettingsHotkeyValidationResult captureConflictsAudio = SettingsHotkeyValidator.ValidateCaptureHotkey(
            audioKey.Modifiers,
            audioKey.VirtualKey,
            historyKey,
            audioKey);
        Assert.False(captureConflictsAudio.IsValid);
        Assert.Contains("系统内录热键", captureConflictsAudio.ErrorMessage, StringComparison.Ordinal);

        SettingsHotkeyValidationResult historyConflictsAudio = SettingsHotkeyValidator.ValidateHistoryHotkey(
            audioKey.Modifiers,
            audioKey.VirtualKey,
            captureKey,
            audioKey);
        Assert.False(historyConflictsAudio.IsValid);
        Assert.Contains("系统内录热键", historyConflictsAudio.ErrorMessage, StringComparison.Ordinal);

        // 4. 拦截危险系统热键（如 Alt+F4）
        SettingsHotkeyValidationResult altF4 = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            HotkeyModifiers.Alt,
            0x73,
            captureKey,
            historyKey);
        Assert.False(altF4.IsValid);
        Assert.Contains("Alt+F4", altF4.ErrorMessage, StringComparison.Ordinal);
    }
}
