namespace ScreenshotApp.Platform.Abstractions.Services;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1 << 0,
    Control = 1 << 1,
    Shift = 1 << 2,
    Win = 1 << 3
}

/// <summary>
/// 系统全局热键注册契约。
/// </summary>
public interface IHotkeyService : IDisposable
{
    IDisposable Register(HotkeyModifiers modifiers, int virtualKey, Action callback);
}
