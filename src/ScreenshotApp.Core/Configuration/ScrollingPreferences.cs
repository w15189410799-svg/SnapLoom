namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 滚动长截图自动滚动速度预设（适配不同桌面应用的平滑滚动与重绘特性）。
/// </summary>
public enum AutoScrollSpeedPreset
{
    /// <summary>慢速：适配浏览器平滑滚动、懒加载与动效网页，提供更充裕的重绘等待防残影。</summary>
    Slow,

    /// <summary>标准（默认）：均衡速度与稳定性，适配常规网页、微信/飞书聊天窗口与文档。</summary>
    Normal,

    /// <summary>快速：适配代码编辑器、终端与无平滑动画的纯文本长文档，增大步进并缩短节拍。</summary>
    Fast
}

/// <summary>
/// 滚动长截图本地持久化偏好设置。
/// </summary>
public sealed record ScrollingPreferences
{
    public AutoScrollSpeedPreset SpeedPreset { get; init; } = AutoScrollSpeedPreset.Normal;

    public ScrollingPreferences Normalize()
    {
        return new ScrollingPreferences
        {
            SpeedPreset = Enum.IsDefined(SpeedPreset) ? SpeedPreset : AutoScrollSpeedPreset.Normal
        };
    }
}
