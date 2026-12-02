using System.ComponentModel;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Hotkeys;

/// <summary>
/// 当 Win32 RegisterHotKey 注册失败（尤其是热键已被其他软件占用冲突）时抛出。
/// </summary>
public sealed class HotkeyRegistrationException : Win32Exception
{
    public HotkeyRegistrationException(
        HotkeyModifiers modifiers,
        int virtualKey,
        int win32ErrorCode,
        bool isConflict,
        string message)
        : base(win32ErrorCode, message)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
        IsConflict = isConflict;
    }

    public HotkeyModifiers Modifiers { get; }

    public int VirtualKey { get; }

    public bool IsConflict { get; }
}
