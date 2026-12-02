using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Settings;

public sealed class SettingsHotkeyValidatorTests
{
    [Theory]
    [InlineData(0x70, "F1")]
    [InlineData(0x71, "F2")]
    [InlineData(0x73, "F4")]
    [InlineData(0x74, "F5")]
    [InlineData(0x75, "F6")]
    [InlineData(0x76, "F7")]
    [InlineData(0x77, "F8")]
    [InlineData(0x78, "F9")]
    [InlineData(0x79, "F10")]
    [InlineData(0x7A, "F11")]
    [InlineData(0x7B, "F12")]
    [InlineData(0x2C, "PrintScreen")]
    public void ValidateCaptureHotkey_UnmodifiedFunctionAndPrintScreenKeys_SucceedWithNormalizedDisplayName(
        int virtualKey,
        string expectedDisplayName)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.None,
            virtualKey);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.Binding);
        Assert.Equal(HotkeyModifiers.None, result.Binding.Value.Modifiers);
        Assert.Equal(virtualKey, result.Binding.Value.VirtualKey);
        Assert.Equal(expectedDisplayName, result.Binding.Value.DisplayName);
    }

    [Theory]
    [InlineData(0x41)] // A
    [InlineData(0x5A)] // Z
    [InlineData(0x30)] // 0
    [InlineData(0x39)] // 9
    [InlineData(0x20)] // Space
    [InlineData(0x0D)] // Enter
    [InlineData(0x1B)] // Esc
    [InlineData(0x09)] // Tab
    [InlineData(0x08)] // Backspace
    [InlineData(0x2E)] // Delete
    public void ValidateCaptureHotkey_UnmodifiedCharacterOrDangerousKeys_AreRejected(int virtualKey)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.None,
            virtualKey);

        Assert.False(result.IsValid);
        Assert.Null(result.Binding);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Theory]
    [InlineData(0x41)] // Shift+A
    [InlineData(0x35)] // Shift+5
    [InlineData(0x20)] // Shift+Space
    [InlineData(0x0D)] // Shift+Enter
    public void ValidateCaptureHotkey_ShiftOnlyWithTypingKeys_IsRejected(int virtualKey)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.Shift,
            virtualKey);

        Assert.False(result.IsValid);
        Assert.Null(result.Binding);
        Assert.Contains("Shift", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x70, "Shift+F1")]
    [InlineData(0x71, "Shift+F2")]
    [InlineData(0x7B, "Shift+F12")]
    [InlineData(0x2C, "Shift+PrintScreen")]
    public void ValidateCaptureHotkey_ShiftOnlyWithFunctionOrPrintScreen_Succeeds(
        int virtualKey,
        string expectedDisplayName)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.Shift,
            virtualKey);

        Assert.True(result.IsValid);
        Assert.NotNull(result.Binding);
        Assert.Equal(expectedDisplayName, result.Binding.Value.DisplayName);
    }

    [Theory]
    [InlineData(0x10)] // VK_SHIFT
    [InlineData(0x11)] // VK_CONTROL
    [InlineData(0x12)] // VK_MENU
    [InlineData(0x5B)] // VK_LWIN
    [InlineData(0x5C)] // VK_RWIN
    [InlineData(0xA0)] // VK_LSHIFT
    [InlineData(0xA2)] // VK_LCONTROL
    [InlineData(0xA4)] // VK_LMENU
    public void ValidateCaptureHotkey_ModifierOnlyVirtualKeys_AreRejected(int modifierVirtualKey)
    {
        Assert.True(SettingsHotkeyValidator.IsModifierVirtualKey(modifierVirtualKey));

        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.Control,
            modifierVirtualKey);

        Assert.False(result.IsValid);
        Assert.Null(result.Binding);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(0xFF)]
    [InlineData(0x100)]
    public void ValidateCaptureHotkey_OutOfRangeVirtualKey_IsRejected(int virtualKey)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.Control,
            virtualKey);

        Assert.False(result.IsValid);
        Assert.Null(result.Binding);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Theory]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x53, "Ctrl+Alt+S")]
    [InlineData(HotkeyModifiers.Alt, 0x41, "Alt+A")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x41, "Ctrl+Shift+A")]
    [InlineData(HotkeyModifiers.Control, 0x31, "Ctrl+1")]
    [InlineData(HotkeyModifiers.Win | HotkeyModifiers.Shift, 0x51, "Shift+Win+Q")]
    [InlineData(HotkeyModifiers.Control, 0x72, "Ctrl+F3")]
    [InlineData(HotkeyModifiers.Alt, 0x2C, "Alt+PrintScreen")]
    [InlineData(HotkeyModifiers.Control, 0x09, "Ctrl+Tab")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x09, "Ctrl+Shift+Tab")]
    [InlineData(HotkeyModifiers.Control, 0x20, "Ctrl+Space")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x20, "Ctrl+Shift+Space")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20, "Ctrl+Alt+Space")]
    [InlineData(HotkeyModifiers.Control, 0x7C, "Ctrl+F13")]
    [InlineData(HotkeyModifiers.Control, 0x87, "Ctrl+F24")]
    [InlineData(HotkeyModifiers.Control, 0xC0, "Ctrl+~")]
    [InlineData(HotkeyModifiers.Control, 0xBD, "Ctrl+-")]
    [InlineData(HotkeyModifiers.Control, 0xBB, "Ctrl+=")]
    [InlineData(HotkeyModifiers.Control, 0xDB, "Ctrl+[")]
    [InlineData(HotkeyModifiers.Control, 0xDD, "Ctrl+]")]
    [InlineData(HotkeyModifiers.Control, 0xDC, @"Ctrl+\")]
    [InlineData(HotkeyModifiers.Control, 0xBA, "Ctrl+;")]
    [InlineData(HotkeyModifiers.Control, 0xDE, "Ctrl+'")]
    [InlineData(HotkeyModifiers.Control, 0xBC, "Ctrl+,")]
    [InlineData(HotkeyModifiers.Control, 0xBE, "Ctrl+.")]
    [InlineData(HotkeyModifiers.Control, 0xBF, "Ctrl+/")]
    [InlineData(HotkeyModifiers.Control, 0xDF, "Ctrl+OEM8")]
    [InlineData(HotkeyModifiers.Control, 0x2D, "Ctrl+Insert")]
    [InlineData(HotkeyModifiers.Control, 0x24, "Ctrl+Home")]
    [InlineData(HotkeyModifiers.Control, 0x23, "Ctrl+End")]
    [InlineData(HotkeyModifiers.Control, 0x21, "Ctrl+PageUp")]
    [InlineData(HotkeyModifiers.Control, 0x22, "Ctrl+PageDown")]
    public void ValidateCaptureHotkey_SafeModifiedCombinations_SucceedWithCanonicalDisplayName(
        HotkeyModifiers modifiers,
        int virtualKey,
        string expectedDisplayName)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(modifiers, virtualKey);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.Binding);
        Assert.Equal(expectedDisplayName, result.Binding.Value.DisplayName);
        Assert.DoesNotContain("0x", result.Binding.Value.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(HotkeyModifiers.None, HotkeyBinding.VirtualKeyF3)]
    [InlineData(HotkeyModifiers.Shift, HotkeyBinding.VirtualKeyF3)]
    [InlineData(HotkeyModifiers.Alt, HotkeyBinding.VirtualKeyF3)]
    public void ValidateCaptureHotkey_BuiltinPinHotkeys_AreBlockedWithClearConflictMessage(
        HotkeyModifiers modifiers,
        int virtualKey)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(modifiers, virtualKey);

        Assert.False(result.IsValid);
        Assert.Null(result.Binding);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("F3", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Shift+F3", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Alt+F3", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateCaptureHotkey_AltF4_IsRejectedToProtectSystemWindowClose()
    {
        SettingsHotkeyValidationResult rejected = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.Alt,
            virtualKey: 0x73); // VK_F4

        Assert.False(rejected.IsValid);
        Assert.Null(rejected.Binding);
        Assert.NotNull(rejected.ErrorMessage);
        Assert.Contains("Alt+F4", rejected.ErrorMessage, StringComparison.Ordinal);

        // 非 Alt+F4 的 F4 组合（如 Ctrl+F4）不受误伤
        SettingsHotkeyValidationResult ctrlF4 = SettingsHotkeyValidator.ValidateCaptureHotkey(
            HotkeyModifiers.Control,
            virtualKey: 0x73);
        Assert.True(ctrlF4.IsValid);
        Assert.Equal("Ctrl+F4", ctrlF4.Binding?.DisplayName);
    }

    [Theory]
    [InlineData(HotkeyModifiers.Alt, 0x09, "Alt+Tab")]
    [InlineData(HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x09, "Alt+Tab")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x09, "Alt+Tab")]
    [InlineData(HotkeyModifiers.Win, 0x09, "Win+Tab")]
    [InlineData(HotkeyModifiers.Win | HotkeyModifiers.Shift, 0x09, "Win+Tab")]
    [InlineData(HotkeyModifiers.Alt, 0x73, "Alt+F4")]
    [InlineData(HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x73, "Alt+F4")]
    [InlineData(HotkeyModifiers.Win, 0x20, "Win+Space")]
    [InlineData(HotkeyModifiers.Win | HotkeyModifiers.Shift, 0x20, "Win+Space")]
    [InlineData(HotkeyModifiers.Alt, 0x20, "Alt+Space")]
    [InlineData(HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x20, "Alt+Space")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x2E, "Ctrl+Alt+Delete")]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x2E, "Ctrl+Alt+Delete")]
    public void ValidateCaptureHotkey_DangerousSystemHotkeys_AreBlockedWithClearChineseMessage(
        HotkeyModifiers modifiers,
        int virtualKey,
        string expectedKeyword)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(modifiers, virtualKey);

        Assert.False(result.IsValid);
        Assert.Null(result.Binding);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains(expectedKeyword, result.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HotkeyModifiers.Control, 0x1B)] // Ctrl+Esc
    [InlineData(HotkeyModifiers.Control, 0x0D)] // Ctrl+Enter
    [InlineData(HotkeyModifiers.Control, 0x08)] // Ctrl+Backspace
    [InlineData(HotkeyModifiers.Control, 0x2E)] // Ctrl+Delete
    [InlineData(HotkeyModifiers.None, 0x7C)]    // F13 without modifier
    [InlineData(HotkeyModifiers.Shift, 0x09)]   // Shift+Tab
    [InlineData(HotkeyModifiers.Shift, 0xC0)]   // Shift+~
    [InlineData(HotkeyModifiers.Shift, 0x24)]   // Shift+Home
    public void ValidateCaptureHotkey_DisallowedOrBoundaryKeys_AreRejected(
        HotkeyModifiers modifiers,
        int virtualKey)
    {
        SettingsHotkeyValidationResult result = SettingsHotkeyValidator.ValidateCaptureHotkey(modifiers, virtualKey);

        Assert.False(result.IsValid);
        Assert.Null(result.Binding);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public void HotkeyConfig_Normalize_FormatsExpandedKeysWithoutHexFallback()
    {
        (HotkeyModifiers Modifiers, int Vk, string Expected)[] samples =
        [
            (HotkeyModifiers.Control, 0x09, "Ctrl+Tab"),
            (HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x09, "Ctrl+Shift+Tab"),
            (HotkeyModifiers.Control, 0x20, "Ctrl+Space"),
            (HotkeyModifiers.Alt, 0xC0, "Alt+~"),
            (HotkeyModifiers.Control, 0x2D, "Ctrl+Insert"),
            (HotkeyModifiers.Control, 0x21, "Ctrl+PageUp"),
            (HotkeyModifiers.Control, 0x87, "Ctrl+F24")
        ];

        foreach ((HotkeyModifiers modifiers, int vk, string expected) in samples)
        {
            ScreenshotApp.Core.Configuration.HotkeyConfig normalized = new ScreenshotApp.Core.Configuration.HotkeyConfig
            {
                Modifiers = modifiers,
                VirtualKey = vk,
                DisplayName = string.Empty
            }.Normalize();

            Assert.Equal(expected, normalized.DisplayName);
        }
    }
}
