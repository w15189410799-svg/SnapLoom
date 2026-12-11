using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Scrolling;

public enum ScrollingCaptureState
{
    Idle,
    ManualReady,
    AutoScrolling,
    PausedByUserMouseMove,
    PausedByCaptureError,
    BottomReached,
    LimitReached
}

public enum ScrollingCaptureExportKind
{
    CopyToClipboard,
    SaveAsPng,
    QuickSave,
    PinToScreen,
    EnqueueToStaging
}

public sealed record ScrollingCaptureCompletedInfo(
    PixelRect SelectionRect,
    ScrollingCaptureExportKind ExportKind,
    ScrollStitchResult StitchResult,
    string SourceWindowTitle = "",
    string SourceProcessName = "");

public sealed record ScrollingStatusSnapshot(
    ScrollingCaptureState State,
    string StatusTitle,
    string StatusHint,
    int TotalWidth,
    int TotalHeight,
    int AcceptedFramesCount,
    bool IsAutoScrolling,
    bool CanStartAutoScroll,
    ThumbnailData? PreviewThumbnail,
    bool IsCaptureOverlapWarningActive = false,
    AutoScrollSpeedPreset SpeedPreset = AutoScrollSpeedPreset.Normal,
    bool IsSkipNoticeActive = false);

/// <summary>
/// Windows 滚动采集层与自动刹车机制的配置参数。
/// </summary>
public sealed class ScrollingCaptureOptions
{
    public static ScrollingCaptureOptions Default { get; } = new();

    /// <summary>手动滚动模式下的后台串行采样周期。</summary>
    public TimeSpan ManualPollInterval { get; init; } = TimeSpan.FromMilliseconds(140);

    /// <summary>自动滚动模式下相邻滚轮脉冲之间的节拍周期。</summary>
    public TimeSpan AutoScrollStepInterval { get; init; } = AutoScrollSpeedProfiles.Normal.StepInterval;

    /// <summary>单次发送滚轮后等待目标应用平滑滚动与重绘的时间（随后执行 DwmFlush 再抓帧）。</summary>
    public TimeSpan AutoScrollPostWheelWait { get; init; } = AutoScrollSpeedProfiles.Normal.PostWheelWait;

    /// <summary>单次温和自动滚动的 Win32 滚轮增量（负值向下滚动，-240 等于 2 格）。</summary>
    public int AutoScrollWheelDelta { get; init; } = AutoScrollSpeedProfiles.Normal.WheelDelta;

    internal bool HasCustomAutoScrollTiming =>
        AutoScrollStepInterval != AutoScrollSpeedProfiles.Normal.StepInterval ||
        AutoScrollPostWheelWait != AutoScrollSpeedProfiles.Normal.PostWheelWait ||
        AutoScrollWheelDelta != AutoScrollSpeedProfiles.Normal.WheelDelta;

    /// <summary>自动滚动期间检测到用户主动移动鼠标超过该物理像素距离时，立即刹车交还控制权。</summary>
    public int UserMouseMoveBrakeThresholdPixels { get; init; } = 12;

    /// <summary>镂空高亮框向选区外侧扩张的物理像素厚度（2~3px，绝不侵入选区内部）。</summary>
    public int FrameBorderPhysicalPixels { get; init; } = ScrollOverlayPlacementMath.DefaultFrameBorderPhysicalPixels;

    /// <summary>实时尾部缩略预览的最大宽度（像素）。</summary>
    public int PreviewMaxWidth { get; init; } = 220;

    /// <summary>实时尾部缩略预览的最大高度（像素）。</summary>
    public int PreviewMaxHeight { get; init; } = 176;

    /// <summary>连续抓帧异常达到该阈值后暂停后台轮询，防止锁屏或 UAC 期间高频刷屏报错。</summary>
    public int MaxConsecutiveCaptureFailures { get; init; } = 3;

    /// <summary>纯 Core 拼接会话选项。</summary>
    public ScrollStitchOptions StitchOptions { get; init; } = ScrollStitchOptions.Default;

    public void Validate()
    {
        if (ManualPollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ManualPollInterval), ManualPollInterval, "ManualPollInterval must be positive.");
        }

        if (AutoScrollStepInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(AutoScrollStepInterval), AutoScrollStepInterval, "AutoScrollStepInterval must be positive.");
        }

        if (AutoScrollPostWheelWait < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(AutoScrollPostWheelWait), AutoScrollPostWheelWait, "AutoScrollPostWheelWait must be non-negative.");
        }

        if (AutoScrollWheelDelta >= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(AutoScrollWheelDelta), AutoScrollWheelDelta, "AutoScrollWheelDelta must be negative for downward scrolling.");
        }

        if (UserMouseMoveBrakeThresholdPixels < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(UserMouseMoveBrakeThresholdPixels), UserMouseMoveBrakeThresholdPixels, "Brake threshold must be >= 1 pixel.");
        }

        if (FrameBorderPhysicalPixels < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(FrameBorderPhysicalPixels), FrameBorderPhysicalPixels, "Frame border thickness must be >= 2 physical pixels.");
        }

        if (PreviewMaxWidth <= 0 || PreviewMaxHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(PreviewMaxWidth), "Preview bounds must be positive.");
        }

        if (MaxConsecutiveCaptureFailures < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConsecutiveCaptureFailures), MaxConsecutiveCaptureFailures, "MaxConsecutiveCaptureFailures must be >= 1.");
        }

        ArgumentNullException.ThrowIfNull(StitchOptions);
        StitchOptions.Validate();
    }
}
