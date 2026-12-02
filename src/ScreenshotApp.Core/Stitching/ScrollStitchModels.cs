using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 单帧追加至滚动长截图会话后的处理状态。
/// </summary>
public enum ScrollStitchFrameStatus
{
    /// <summary>首帧初始化成功，或后续帧精准匹配并追加新内容。</summary>
    Appended,

    /// <summary>帧内容无有效向下滚动（完全一致或仅光标闪烁等微小变动），计入连续触底计数。</summary>
    NoChange,

    /// <summary>动态内容带为大面积纯色或纹理不足，无法可靠对齐，安全跳过。</summary>
    LowTextureSkipped,

    /// <summary>画面无法可靠向下对齐（如向上回滚、内容跳变、动态带过窄或置信度不足），安全跳过。</summary>
    UnmatchedSkipped,

    /// <summary>输入帧为空或会话已完成，安全跳过。</summary>
    InvalidFrameSkipped,

    /// <summary>输入帧宽/高与首帧不一致，安全跳过。</summary>
    DimensionMismatchSkipped,

    /// <summary>已触及最大安全高度或总像素上限（本帧可能已按上限截断追加，后续帧不再接收）。</summary>
    LimitReached
}

/// <summary>
/// 滚动长截图会话结束时的最终输出状态。
/// </summary>
public enum ScrollStitchCompletionStatus
{
    /// <summary>未收到任何有效帧。</summary>
    Empty,

    /// <summary>仅收到 1 帧即结束，直接输出该帧。</summary>
    SingleFrame,

    /// <summary>多帧无缝拼接完成。</summary>
    Completed,

    /// <summary>因触及最大安全高度或总像素上限而截断完成。</summary>
    CompletedAtLimit
}

/// <summary>
/// 滚动偏移匹配器的内部匹配结果分类。
/// </summary>
public enum ScrollMatchOutcome
{
    Matched,
    NoChange,
    LowTexture,
    Unmatched
}

/// <summary>
/// 纯 Core 滚动长截图拼接引擎的配置参数。
/// </summary>
public sealed class ScrollStitchOptions
{
    public static ScrollStitchOptions Default { get; } = new();

    /// <summary>最大允许拼接高度（像素），防长滚动导致内存飙升或 OOM。</summary>
    public int MaxTotalHeight { get; init; } = 30_000;

    /// <summary>最大允许拼接总像素数（Width * Height），防超宽巨图 OOM。</summary>
    public long MaxTotalPixels { get; init; } = 60_000_000L;

    /// <summary>连续无变化帧达到该阈值时，建议判定已触底。</summary>
    public int MaxConsecutiveNoChangeFrames { get; init; } = 3;

    /// <summary>匹配时忽略左侧边缘的比例（排除左侧滚动条/边框微动）。</summary>
    public double LeftMarginRatio { get; init; } = 0.02;

    public int MinLeftMarginPixels { get; init; } = 4;

    public int MaxLeftMarginPixels { get; init; } = 24;

    /// <summary>匹配时忽略右侧滚动条区域的宽度比例。</summary>
    public double RightScrollbarMarginRatio { get; init; } = 0.06;

    public int MinRightScrollbarMarginPixels { get; init; } = 16;

    public int MaxRightScrollbarMarginPixels { get; init; } = 48;

    /// <summary>动态内容带最小高度（像素），过窄则无法可靠对齐。</summary>
    public int MinDynamicBandHeight { get; init; } = 32;

    /// <summary>有效向下滚动的最小像素位移。</summary>
    public int MinScrollStepPixels { get; init; } = 2;

    /// <summary>允许的最大单次滚动步进占动态带高度比例（支持翻页达 ~85%）。</summary>
    public double MaxScrollStepRatio { get; init; } = 0.88;

    /// <summary>前后帧重叠区最小高度（像素）。</summary>
    public int MinOverlapPixels { get; init; } = 20;

    /// <summary>静态行检测中判定单像素发生变动的 RGB 通道均值差阈值。</summary>
    public int StaticPixelDiffThreshold { get; init; } = 6;

    /// <summary>判定某行为静态不变行时允许的最大变动采样像素占比。</summary>
    public double StaticRowMaxChangedPixelRatio { get; init; } = 0.005;

    /// <summary>判定某行为静态不变行时允许的最大行平均像素差。</summary>
    public double StaticRowMaxMeanDiff { get; init; } = 1.5;

    /// <summary>整帧近零变化（含闪烁光标等局部极微变动）的最大变动像素占比。</summary>
    public double NoChangeMaxChangedPixelRatio { get; init; } = 0.015;

    /// <summary>整帧近零变化的最大全局平均像素差。</summary>
    public double NoChangeMaxMeanDiff { get; init; } = 2.5;

    /// <summary>判定图像/重叠区具备足够纹理的最小亮度标准差。</summary>
    public double MinTextureStdDev { get; init; } = 2.5;

    /// <summary>判定动态带存在垂直方向变化（排除纯色与纯竖条纹）的最小行间差分均值。</summary>
    public double MinVerticalRowDiff { get; init; } = 0.8;

    /// <summary>阶段二精确匹配允许的最大像素通道平均绝对误差（0~255）。</summary>
    public double MaxMatchMeanAbsoluteError { get; init; } = 12.0;

    /// <summary>阶段二精确匹配要求的最小亮度归一化互相关系数（NCC，防稀疏白底误拼）。</summary>
    public double MinMatchNcc { get; init; } = 0.85;

    /// <summary>精细匹配中单像素被计为离群点的 RGB 均值差阈值。</summary>
    public int FineOutlierPixelDiffThreshold { get; init; } = 28;

    /// <summary>精细匹配允许的最大离群像素占比。</summary>
    public double MaxFineOutlierRatio { get; init; } = 0.08;

    /// <summary>阶段一粗搜保留的局部极小值候选位移数量。</summary>
    public int CoarseCandidateCount { get; init; } = 10;

    public void Validate()
    {
        if (MaxTotalHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTotalHeight), MaxTotalHeight, "MaxTotalHeight must be positive.");
        }

        if (MaxTotalPixels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTotalPixels), MaxTotalPixels, "MaxTotalPixels must be positive.");
        }

        if (MaxConsecutiveNoChangeFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConsecutiveNoChangeFrames), MaxConsecutiveNoChangeFrames, "MaxConsecutiveNoChangeFrames must be positive.");
        }

        if (LeftMarginRatio < 0 || LeftMarginRatio >= 0.45)
        {
            throw new ArgumentOutOfRangeException(nameof(LeftMarginRatio), LeftMarginRatio, "LeftMarginRatio must be in [0, 0.45).");
        }

        if (RightScrollbarMarginRatio < 0 || RightScrollbarMarginRatio >= 0.45)
        {
            throw new ArgumentOutOfRangeException(nameof(RightScrollbarMarginRatio), RightScrollbarMarginRatio, "RightScrollbarMarginRatio must be in [0, 0.45).");
        }

        if (MinLeftMarginPixels < 0 || MaxLeftMarginPixels < MinLeftMarginPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(MinLeftMarginPixels), "Invalid left margin pixel bounds.");
        }

        if (MinRightScrollbarMarginPixels < 0 || MaxRightScrollbarMarginPixels < MinRightScrollbarMarginPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(MinRightScrollbarMarginPixels), "Invalid right scrollbar margin pixel bounds.");
        }

        if (MinDynamicBandHeight <= 0 || MinScrollStepPixels <= 0 || MinOverlapPixels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MinDynamicBandHeight), "Band, step and overlap pixel minimums must be positive.");
        }

        if (MaxScrollStepRatio <= 0 || MaxScrollStepRatio >= 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxScrollStepRatio), MaxScrollStepRatio, "MaxScrollStepRatio must be in (0, 1).");
        }

        if (MaxMatchMeanAbsoluteError < 0 || MinMatchNcc < -1.0 || MinMatchNcc > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxMatchMeanAbsoluteError), "Invalid match threshold values.");
        }

        if (CoarseCandidateCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(CoarseCandidateCount), CoarseCandidateCount, "CoarseCandidateCount must be positive.");
        }
    }
}

/// <summary>
/// 自动侦测出的有效动态匹配区域（已剔除左右滚动条边距与顶部吸顶/底部固定带）。
/// 坐标区间均为左闭右开：[ContentLeft, ContentRight) × [DynamicTop, DynamicBottom)。
/// </summary>
public readonly record struct ScrollDynamicRegion(
    int FrameWidth,
    int FrameHeight,
    int ContentLeft,
    int ContentRight,
    int DynamicTop,
    int DynamicBottom)
{
    public int ContentWidth => Math.Max(0, ContentRight - ContentLeft);

    public int DynamicHeight => Math.Max(0, DynamicBottom - DynamicTop);

    public int HeaderHeight => DynamicTop;

    public int FooterHeight => Math.Max(0, FrameHeight - DynamicBottom);

    public int LeftMargin => ContentLeft;

    public int RightMargin => Math.Max(0, FrameWidth - ContentRight);

    public bool HasValidHorizontalBand => ContentWidth > 0;
}

/// <summary>
/// 区域侦测器的输出，包含动态内容带与全局静止判定辅助指标。
/// </summary>
public readonly record struct ScrollRegionDetectionResult(
    ScrollDynamicRegion Region,
    bool IsExactNoChange,
    bool IsNearZeroChange,
    double GlobalChangedPixelRatio,
    double GlobalMeanDiff);

/// <summary>
/// 二阶段位移匹配器的输出结果。
/// </summary>
public readonly record struct ScrollMatchResult(
    ScrollMatchOutcome Outcome,
    int DeltaY,
    double MeanAbsoluteError,
    double Ncc,
    double Confidence,
    double RunnerUpError,
    string? DiagnosticMessage = null);

/// <summary>
/// 单帧追加至滚动拼接会话后的实时反馈结果。
/// </summary>
public sealed record ScrollStitchAppendResult(
    ScrollStitchFrameStatus Status,
    int DeltaY,
    int AppendedRows,
    int TotalWidth,
    int TotalHeight,
    int AcceptedFramesCount,
    int ConsecutiveNoChangeCount,
    bool IsBottomReached,
    bool IsLimitReached,
    double MatchConfidence,
    int DetectedHeaderHeight,
    int DetectedFooterHeight,
    int DetectedLeftMargin,
    int DetectedRightMargin,
    string? DiagnosticMessage = null);

/// <summary>
/// 滚动长截图会话完成后的最终输出。
/// </summary>
public sealed record ScrollStitchResult(
    ScrollStitchCompletionStatus Status,
    CapturedImage? Image,
    int Width,
    int Height,
    int TotalFramesReceived,
    int AcceptedFramesCount,
    int SkippedFramesCount,
    int ConsecutiveNoChangeCount,
    bool ReachedBottom,
    bool ReachedLimit,
    int DetectedHeaderHeight,
    int DetectedFooterHeight);
