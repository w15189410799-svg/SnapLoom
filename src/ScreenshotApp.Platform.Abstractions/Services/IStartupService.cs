namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 系统开机自启注册状态。
/// </summary>
public enum StartupRegistrationStatus
{
    Disabled,
    EnabledForCurrentExecutable,
    EnabledForDifferentExecutable
}

/// <summary>
/// 当前用户级开机自启注册服务契约。
/// </summary>
public interface IStartupService
{
    bool IsSupported { get; }

    StartupRegistrationStatus GetStatus();

    bool IsEnabled();

    bool TrySetEnabled(bool enabled, out string? errorMessage);
}
