namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 贴图与工作台持久化偏好设置（隐私默认安全：退出时不自动落盘快照）。
/// </summary>
public sealed record PinPreferences
{
    public bool AutoSaveWorkspaceOnExit { get; init; }

    public PinPreferences Normalize()
    {
        return new PinPreferences
        {
            AutoSaveWorkspaceOnExit = AutoSaveWorkspaceOnExit
        };
    }
}
