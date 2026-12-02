using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Settings;

/// <summary>
/// 自定义截屏热键校验结果。
/// </summary>
public sealed record SettingsHotkeyValidationResult(
    bool IsValid,
    HotkeyBinding? Binding,
    string? ErrorMessage);

/// <summary>
/// 纯 Core 层自定义截屏热键合法性与内置冲突校验器（零 WPF/Win32 依赖）。
/// </summary>
public static class SettingsHotkeyValidator
{
    private const HotkeyModifiers ValidModifierMask =
        HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Win;

    private const int VirtualKeyShift = 0x10;
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyMenu = 0x12;
    private const int VirtualKeyLeftWin = 0x5B;
    private const int VirtualKeyRightWin = 0x5C;
    private const int VirtualKeyLeftShift = 0xA0;
    private const int VirtualKeyRightShift = 0xA1;
    private const int VirtualKeyLeftControl = 0xA2;
    private const int VirtualKeyRightControl = 0xA3;
    private const int VirtualKeyLeftMenu = 0xA4;
    private const int VirtualKeyRightMenu = 0xA5;

    private const int VirtualKeyDigit0 = 0x30;
    private const int VirtualKeyDigit9 = 0x39;
    private const int VirtualKeyLetterA = 0x41;
    private const int VirtualKeyLetterZ = 0x5A;
    private const int VirtualKeyF1 = 0x70;
    private const int VirtualKeyF4 = 0x73;
    private const int VirtualKeyF12 = 0x7B;

    private const string BuiltinPinHotkeyConflictMessage =
        "该组合键已被贴图功能占用（F3 / Shift+F3 / Alt+F3），请选择其他组合键。";

    private const string SystemCloseWindowHotkeyMessage =
        "Alt+F4 为系统关闭窗口快捷键，不能设为截屏热键，请选择其他组合键。";

    /// <summary>
    /// 判断指定虚键码是否属于单独修饰键（Shift / Ctrl / Alt / Win 及其左右变体）。
    /// </summary>
    public static bool IsModifierVirtualKey(int virtualKey)
    {
        return virtualKey is
            VirtualKeyShift or
            VirtualKeyControl or
            VirtualKeyMenu or
            VirtualKeyLeftWin or
            VirtualKeyRightWin or
            VirtualKeyLeftShift or
            VirtualKeyRightShift or
            VirtualKeyLeftControl or
            VirtualKeyRightControl or
            VirtualKeyLeftMenu or
            VirtualKeyRightMenu;
    }

    /// <summary>
    /// 校验自定义截屏热键是否安全合法且不与内置贴图热键冲突，通过时产出规范 DisplayName。
    /// </summary>
    public static SettingsHotkeyValidationResult ValidateCaptureHotkey(
        HotkeyModifiers modifiers,
        int virtualKey)
    {
        if ((modifiers & ~ValidModifierMask) != 0)
        {
            return new SettingsHotkeyValidationResult(
                IsValid: false,
                Binding: null,
                ErrorMessage: "包含不支持的修饰键组合，请使用 Ctrl / Alt / Shift / Win。");
        }

        if (virtualKey < 0x01 || virtualKey > 0xFE)
        {
            return new SettingsHotkeyValidationResult(
                IsValid: false,
                Binding: null,
                ErrorMessage: "未能识别该按键，请按下标准键盘按键。");
        }

        if (IsModifierVirtualKey(virtualKey))
        {
            return new SettingsHotkeyValidationResult(
                IsValid: false,
                Binding: null,
                ErrorMessage: "不能单独使用修饰键，请同时按下主键（如 Ctrl+Alt+S 或 F2）。");
        }

        if (IsBuiltinPinHotkeyConflict(modifiers, virtualKey))
        {
            return new SettingsHotkeyValidationResult(
                IsValid: false,
                Binding: null,
                ErrorMessage: BuiltinPinHotkeyConflictMessage);
        }

        if (modifiers == HotkeyModifiers.Alt && virtualKey == VirtualKeyF4)
        {
            return new SettingsHotkeyValidationResult(
                IsValid: false,
                Binding: null,
                ErrorMessage: SystemCloseWindowHotkeyMessage);
        }

        bool isFunctionOrPrintScreen = IsFunctionKeyF1ToF12(virtualKey) || IsPrintScreen(virtualKey);

        if (modifiers == HotkeyModifiers.None)
        {
            if (!isFunctionOrPrintScreen)
            {
                return new SettingsHotkeyValidationResult(
                    IsValid: false,
                    Binding: null,
                    ErrorMessage: "无修饰键时仅支持 F1~F12 或 PrintScreen，其他按键请搭配 Ctrl / Alt / Win。");
            }
        }
        else if (modifiers == HotkeyModifiers.Shift)
        {
            if (!isFunctionOrPrintScreen)
            {
                return new SettingsHotkeyValidationResult(
                    IsValid: false,
                    Binding: null,
                    ErrorMessage: "仅搭配 Shift 时仅支持 F1~F12 或 PrintScreen，避免影响正常打字输入。");
            }
        }
        else
        {
            bool isStandardKey = isFunctionOrPrintScreen ||
                IsLetterKey(virtualKey) ||
                IsDigitKey(virtualKey);

            if (!isStandardKey)
            {
                return new SettingsHotkeyValidationResult(
                    IsValid: false,
                    Binding: null,
                    ErrorMessage: "组合热键主键仅支持 A-Z、0-9、F1~F12 或 PrintScreen。");
            }
        }

        HotkeyBinding rawBinding = new(modifiers, virtualKey, string.Empty);
        HotkeyBinding normalizedBinding = HotkeyConfig.FromHotkeyBinding(rawBinding).ToHotkeyBinding();

        return new SettingsHotkeyValidationResult(
            IsValid: true,
            Binding: normalizedBinding,
            ErrorMessage: null);
    }

    private static bool IsBuiltinPinHotkeyConflict(HotkeyModifiers modifiers, int virtualKey)
    {
        return IsSameBinding(modifiers, virtualKey, HotkeyBinding.DefaultPinF3) ||
            IsSameBinding(modifiers, virtualKey, HotkeyBinding.DefaultTogglePinVisibilityShiftF3) ||
            IsSameBinding(modifiers, virtualKey, HotkeyBinding.DefaultDisablePinClickThroughAltF3);
    }

    private static bool IsSameBinding(HotkeyModifiers modifiers, int virtualKey, HotkeyBinding target)
    {
        return modifiers == target.Modifiers && virtualKey == target.VirtualKey;
    }

    private static bool IsFunctionKeyF1ToF12(int virtualKey)
    {
        return virtualKey is >= VirtualKeyF1 and <= VirtualKeyF12;
    }

    private static bool IsPrintScreen(int virtualKey)
    {
        return virtualKey == HotkeyBinding.VirtualKeyPrintScreen;
    }

    private static bool IsLetterKey(int virtualKey)
    {
        return virtualKey is >= VirtualKeyLetterA and <= VirtualKeyLetterZ;
    }

    private static bool IsDigitKey(int virtualKey)
    {
        return virtualKey is >= VirtualKeyDigit0 and <= VirtualKeyDigit9;
    }
}
