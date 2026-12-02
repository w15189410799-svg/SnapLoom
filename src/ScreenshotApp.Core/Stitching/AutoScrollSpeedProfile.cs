using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 自动滚动速度档位对应的采样节拍、重绘等待、单步滚轮增量及控制条展示文案。
/// </summary>
public sealed record AutoScrollSpeedProfile(
    AutoScrollSpeedPreset Preset,
    TimeSpan StepInterval,
    TimeSpan PostWheelWait,
    int WheelDelta,
    string ShortLabel,
    string DisplayName,
    string Tooltip);

/// <summary>
/// 维护慢速 / 标准 / 快速三档自动滚动预设的标定参数与循环切换规则（纯 Core，零 Win32 依赖）。
/// </summary>
public static class AutoScrollSpeedProfiles
{
    public static AutoScrollSpeedProfile Slow { get; } = new(
        Preset: AutoScrollSpeedPreset.Slow,
        StepInterval: TimeSpan.FromMilliseconds(340),
        PostWheelWait: TimeSpan.FromMilliseconds(280),
        WheelDelta: -IScrollInputService.WheelDeltaUnit,
        ShortLabel: "慢",
        DisplayName: "慢速",
        Tooltip: "自动滚动速度：慢速（适合平滑网页 / 动效页，等待更充裕防残影）· 点击切标准");

    public static AutoScrollSpeedProfile Normal { get; } = new(
        Preset: AutoScrollSpeedPreset.Normal,
        StepInterval: TimeSpan.FromMilliseconds(220),
        PostWheelWait: TimeSpan.FromMilliseconds(160),
        WheelDelta: -IScrollInputService.WheelDeltaUnit * 2,
        ShortLabel: "标",
        DisplayName: "标准",
        Tooltip: "自动滚动速度：标准（默认，适合通用网页 / 微信 / 飞书聊天窗口）· 点击切快速");

    public static AutoScrollSpeedProfile Fast { get; } = new(
        Preset: AutoScrollSpeedPreset.Fast,
        StepInterval: TimeSpan.FromMilliseconds(140),
        PostWheelWait: TimeSpan.FromMilliseconds(100),
        WheelDelta: -IScrollInputService.WheelDeltaUnit * 3,
        ShortLabel: "快",
        DisplayName: "快速",
        Tooltip: "自动滚动速度：快速（适合代码编辑器 / 终端 / 长文档，大步进提速）· 点击切慢速");

    public static AutoScrollSpeedProfile Resolve(AutoScrollSpeedPreset preset)
    {
        return preset switch
        {
            AutoScrollSpeedPreset.Slow => Slow,
            AutoScrollSpeedPreset.Fast => Fast,
            _ => Normal
        };
    }

    public static AutoScrollSpeedPreset CycleNext(AutoScrollSpeedPreset current)
    {
        return current switch
        {
            AutoScrollSpeedPreset.Slow => AutoScrollSpeedPreset.Normal,
            AutoScrollSpeedPreset.Normal => AutoScrollSpeedPreset.Fast,
            AutoScrollSpeedPreset.Fast => AutoScrollSpeedPreset.Slow,
            _ => AutoScrollSpeedPreset.Normal
        };
    }
}
