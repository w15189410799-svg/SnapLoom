using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 双贴图对比视图模式。
/// </summary>
public enum PinCompareMode
{
    SplitCurtain = 0,
    PixelDiff = 1,
    OnionSkin = 2
}

/// <summary>
/// 卷帘对比分割方向。
/// </summary>
public enum PinCurtainOrientation
{
    Vertical = 0,
    Horizontal = 1
}

/// <summary>
/// 参与拖拽重叠判定的候选贴图描述（按 Z-order 从低到高排列）。
/// </summary>
public readonly record struct PinOverlapCandidate(string PinId, PixelRect Bounds);

/// <summary>
/// 双贴图重叠候选匹配与对比参数纯数学计算（零 WPF / Win32 依赖）。
/// </summary>
public static class PinCompareMath
{
    public const double DefaultMinOverlapRatio = 0.50;
    public const int MinDiffTolerance = 0;
    public const int MaxDiffTolerance = 64;

    /// <summary>
    /// 计算两个物理矩形的重叠比例：IntersectionArea / Min(AreaA, AreaB)。
    /// 任一矩形为空或无交集时返回 0.0。
    /// </summary>
    public static double ComputeOverlapRatio(PixelRect boundsA, PixelRect boundsB)
    {
        if (boundsA.IsEmpty || boundsB.IsEmpty)
        {
            return 0.0;
        }

        PixelRect intersection = SelectionMath.Clamp(boundsA, boundsB);
        if (intersection.IsEmpty)
        {
            return 0.0;
        }

        long areaA = (long)boundsA.Width * boundsA.Height;
        long areaB = (long)boundsB.Width * boundsB.Height;
        long minArea = Math.Min(areaA, areaB);
        if (minArea <= 0)
        {
            return 0.0;
        }

        long intersectionArea = (long)intersection.Width * intersection.Height;
        return Math.Clamp((double)intersectionArea / minArea, 0.0, 1.0);
    }

    /// <summary>
    /// 在候选列表中选出重叠率 >= minOverlapRatio 且重叠率最高的候选；
    /// 并列时取列表靠后者（更高 Z-order）；不足阈值返回 null。
    /// </summary>
    public static PinOverlapCandidate? FindBestOverlapCandidate(
        PixelRect draggedBounds,
        IReadOnlyList<PinOverlapCandidate> candidates,
        double minOverlapRatio = DefaultMinOverlapRatio)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (draggedBounds.IsEmpty || candidates.Count == 0)
        {
            return null;
        }

        double threshold = double.IsFinite(minOverlapRatio)
            ? Math.Clamp(minOverlapRatio, 0.0, 1.0)
            : DefaultMinOverlapRatio;

        PinOverlapCandidate? best = null;
        double bestRatio = -1.0;

        for (int i = 0; i < candidates.Count; i++)
        {
            PinOverlapCandidate candidate = candidates[i];
            if (candidate.Bounds.IsEmpty)
            {
                continue;
            }

            double ratio = ComputeOverlapRatio(draggedBounds, candidate.Bounds);
            if (ratio <= 0.0 || ratio < threshold)
            {
                continue;
            }

            if (best is null || ratio >= bestRatio)
            {
                best = candidate;
                bestRatio = ratio;
            }
        }

        return best;
    }

    public static double ClampSplitRatio(double ratio)
    {
        if (double.IsNaN(ratio))
        {
            return 0.5;
        }

        if (double.IsNegativeInfinity(ratio))
        {
            return 0.0;
        }

        if (double.IsPositiveInfinity(ratio))
        {
            return 1.0;
        }

        return Math.Clamp(ratio, 0.0, 1.0);
    }

    public static double ClampBlendAlpha(double alpha)
    {
        if (double.IsNaN(alpha))
        {
            return 0.5;
        }

        if (double.IsNegativeInfinity(alpha))
        {
            return 0.0;
        }

        if (double.IsPositiveInfinity(alpha))
        {
            return 1.0;
        }

        return Math.Clamp(alpha, 0.0, 1.0);
    }

    public static int ClampDiffTolerance(int tolerance)
    {
        return Math.Clamp(tolerance, MinDiffTolerance, MaxDiffTolerance);
    }
}
