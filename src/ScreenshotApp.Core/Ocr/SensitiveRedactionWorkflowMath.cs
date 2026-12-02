using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 智能脱敏工作流纯逻辑数学辅助（零 WinRT / WPF 依赖）：
/// - 精确计算候选敏感区域被画布既有马赛克矩形并集覆盖的比例，过滤已覆盖 ≥ 90% 的候选区防重复堆叠；
/// - 统一计算覆盖层非模态提示胶囊相对工具条的防越界布局坐标。
/// </summary>
public static class SensitiveRedactionWorkflowMath
{
    public const double DefaultExistingCoverageThreshold = 0.90;
    public const double DefaultFeedbackGap = 6.0;
    public const double DefaultFeedbackEdgeMargin = 8.0;

    /// <summary>
    /// 从脱敏候选矩形列表中过滤掉已被既有马赛克矩形覆盖比例达到阈值（默认 ≥ 90%）或完全包含的区域。
    /// </summary>
    public static IReadOnlyList<PixelRect> FilterUncoveredRegions(
        IReadOnlyList<PixelRect>? candidateRegions,
        IReadOnlyList<AnnotationItem>? existingAnnotations,
        double coverageThreshold = DefaultExistingCoverageThreshold)
    {
        if (candidateRegions is null || candidateRegions.Count == 0)
        {
            return [];
        }

        if (existingAnnotations is null || existingAnnotations.Count == 0)
        {
            return FilterNonEmpty(candidateRegions);
        }

        List<MosaicRectAnnotation> existingMosaics = [];
        for (int i = 0; i < existingAnnotations.Count; i++)
        {
            if (existingAnnotations[i] is MosaicRectAnnotation mosaic && !mosaic.Bounds.IsEmpty)
            {
                existingMosaics.Add(mosaic);
            }
        }

        return FilterUncoveredRegions(candidateRegions, existingMosaics, coverageThreshold);
    }

    /// <summary>
    /// 从携带分类元数据的脱敏候选区域中过滤已被既有马赛克覆盖 ≥ 阈值的区域，保留每块主类别标签供微交互提示使用。
    /// </summary>
    public static IReadOnlyList<SensitiveRedactionRegion> FilterUncoveredLabeledRegions(
        IReadOnlyList<SensitiveRedactionRegion>? candidateRegions,
        IReadOnlyList<AnnotationItem>? existingAnnotations,
        double coverageThreshold = DefaultExistingCoverageThreshold)
    {
        if (candidateRegions is null || candidateRegions.Count == 0)
        {
            return [];
        }

        List<PixelRect> existingRects = [];
        if (existingAnnotations is not null)
        {
            for (int i = 0; i < existingAnnotations.Count; i++)
            {
                if (existingAnnotations[i] is MosaicRectAnnotation mosaic && !mosaic.Bounds.IsEmpty)
                {
                    existingRects.Add(mosaic.Bounds);
                }
            }
        }

        double threshold = Math.Clamp(coverageThreshold, 0.0, 1.0);
        List<SensitiveRedactionRegion> uncovered = new(candidateRegions.Count);
        for (int i = 0; i < candidateRegions.Count; i++)
        {
            SensitiveRedactionRegion candidate = candidateRegions[i];
            if (candidate.Bounds.IsEmpty)
            {
                continue;
            }

            if (existingRects.Count == 0 ||
                ComputeCoverageRatio(candidate.Bounds, existingRects) + 1e-9 < threshold)
            {
                uncovered.Add(candidate);
            }
        }

        return uncovered;
    }

    /// <summary>
    /// 从脱敏候选矩形列表中过滤掉已被既有 MosaicRectAnnotation 列表覆盖比例达到阈值（默认 ≥ 90%）或完全包含的区域。
    /// </summary>
    public static IReadOnlyList<PixelRect> FilterUncoveredRegions(
        IReadOnlyList<PixelRect>? candidateRegions,
        IReadOnlyList<MosaicRectAnnotation>? existingMosaics,
        double coverageThreshold = DefaultExistingCoverageThreshold)
    {
        if (candidateRegions is null || candidateRegions.Count == 0)
        {
            return [];
        }

        if (existingMosaics is null || existingMosaics.Count == 0)
        {
            return FilterNonEmpty(candidateRegions);
        }

        double threshold = Math.Clamp(coverageThreshold, 0.0, 1.0);
        List<PixelRect> existingRects = new(existingMosaics.Count);
        for (int i = 0; i < existingMosaics.Count; i++)
        {
            PixelRect bounds = existingMosaics[i].Bounds;
            if (!bounds.IsEmpty)
            {
                existingRects.Add(bounds);
            }
        }

        if (existingRects.Count == 0)
        {
            return FilterNonEmpty(candidateRegions);
        }

        List<PixelRect> uncovered = new(candidateRegions.Count);
        for (int i = 0; i < candidateRegions.Count; i++)
        {
            PixelRect candidate = candidateRegions[i];
            if (candidate.IsEmpty)
            {
                continue;
            }

            double coverage = ComputeCoverageRatio(candidate, existingRects);
            if (coverage + 1e-9 < threshold)
            {
                uncovered.Add(candidate);
            }
        }

        return uncovered;
    }

    /// <summary>
    /// 计算候选矩形被一组已有矩形并集覆盖的面积比例（范围 0.0 ~ 1.0，支持多块拼接覆盖与负坐标副屏）。
    /// </summary>
    public static double ComputeCoverageRatio(PixelRect candidate, IReadOnlyList<PixelRect>? existingRects)
    {
        if (candidate.IsEmpty || existingRects is null || existingRects.Count == 0)
        {
            return 0.0;
        }

        long totalArea = (long)candidate.Width * candidate.Height;
        if (totalArea <= 0)
        {
            return 0.0;
        }

        List<PixelRect> clipped = [];
        for (int i = 0; i < existingRects.Count; i++)
        {
            PixelRect overlap = SelectionMath.Clamp(candidate, existingRects[i]);
            if (overlap.IsEmpty)
            {
                continue;
            }

            if (overlap == candidate)
            {
                return 1.0;
            }

            clipped.Add(overlap);
        }

        if (clipped.Count == 0)
        {
            return 0.0;
        }

        if (clipped.Count == 1)
        {
            long singleArea = (long)clipped[0].Width * clipped[0].Height;
            return Math.Clamp((double)singleArea / totalArea, 0.0, 1.0);
        }

        long unionArea = ComputeUnionArea(clipped);
        return Math.Clamp((double)unionArea / totalArea, 0.0, 1.0);
    }

    /// <summary>
    /// 计算覆盖层轻量非模态反馈胶囊的逻辑坐标：自动紧邻工具条上方或下方（优先远离选区一侧），且严格不越出显示器边界。
    /// </summary>
    public static LogicalRect ComputeFeedbackBadgePlacement(
        LogicalRect toolbarPlacement,
        PixelRect physicalSelection,
        Platform.Abstractions.Models.MonitorInfo ownerMonitor,
        double badgeLogicalWidth,
        double badgeLogicalHeight,
        double gap = DefaultFeedbackGap,
        double edgeMargin = DefaultFeedbackEdgeMargin)
    {
        ArgumentNullException.ThrowIfNull(ownerMonitor);

        if (toolbarPlacement.IsEmpty || badgeLogicalWidth <= 0 || badgeLogicalHeight <= 0)
        {
            return LogicalRect.Empty;
        }

        double canvasWidth = DpiScaleMath.ToLogicalLength(ownerMonitor.PhysicalBounds.Width, ownerMonitor.ScaleX);
        double canvasHeight = DpiScaleMath.ToLogicalLength(ownerMonitor.PhysicalBounds.Height, ownerMonitor.ScaleY);

        double maxX = Math.Max(edgeMargin, canvasWidth - badgeLogicalWidth - edgeMargin);
        double preferredX = toolbarPlacement.Right - badgeLogicalWidth;
        double x = Math.Clamp(preferredX, edgeMargin, maxX);

        bool preferAboveToolbar = false;
        if (!physicalSelection.IsEmpty)
        {
            PixelRect clippedSelection = SelectionMath.Clamp(physicalSelection, ownerMonitor.PhysicalBounds);
            if (!clippedSelection.IsEmpty)
            {
                LogicalRect localSelection = DpiScaleMath.ToLocalLogicalRect(
                    clippedSelection,
                    ownerMonitor.PhysicalBounds,
                    ownerMonitor.ScaleX,
                    ownerMonitor.ScaleY);

                // 工具条位于选区上方时优先将提示胶囊放到工具条更上方，避免遮挡选区画面。
                preferAboveToolbar = toolbarPlacement.Bottom <= localSelection.Top + 1.0;
            }
        }

        double belowY = toolbarPlacement.Bottom + gap;
        double aboveY = toolbarPlacement.Y - badgeLogicalHeight - gap;
        bool fitsBelow = belowY + badgeLogicalHeight + edgeMargin <= canvasHeight;
        bool fitsAbove = aboveY >= edgeMargin;
        double maxY = Math.Max(edgeMargin, canvasHeight - badgeLogicalHeight - edgeMargin);

        double y;
        if (preferAboveToolbar)
        {
            y = fitsAbove
                ? aboveY
                : (fitsBelow ? belowY : Math.Clamp(aboveY, edgeMargin, maxY));
        }
        else
        {
            y = fitsBelow
                ? belowY
                : (fitsAbove ? aboveY : Math.Clamp(belowY, edgeMargin, maxY));
        }

        return new LogicalRect(x, y, badgeLogicalWidth, badgeLogicalHeight);
    }

    private static List<PixelRect> FilterNonEmpty(IReadOnlyList<PixelRect> candidateRegions)
    {
        List<PixelRect> result = new(candidateRegions.Count);
        for (int i = 0; i < candidateRegions.Count; i++)
        {
            if (!candidateRegions[i].IsEmpty)
            {
                result.Add(candidateRegions[i]);
            }
        }

        return result;
    }

    private static long ComputeUnionArea(List<PixelRect> rects)
    {
        int[] xs = new int[rects.Count * 2];
        for (int i = 0; i < rects.Count; i++)
        {
            xs[i * 2] = rects[i].Left;
            xs[(i * 2) + 1] = rects[i].Right;
        }

        Array.Sort(xs);
        List<(int Top, int Bottom)> activeIntervals = new(rects.Count);
        long totalArea = 0;

        for (int i = 0; i < xs.Length - 1; i++)
        {
            int x0 = xs[i];
            int x1 = xs[i + 1];
            if (x1 <= x0)
            {
                continue;
            }

            activeIntervals.Clear();
            for (int r = 0; r < rects.Count; r++)
            {
                PixelRect rect = rects[r];
                if (rect.Left <= x0 && rect.Right >= x1)
                {
                    activeIntervals.Add((rect.Top, rect.Bottom));
                }
            }

            if (activeIntervals.Count == 0)
            {
                continue;
            }

            activeIntervals.Sort(static (a, b) => a.Top != b.Top ? a.Top.CompareTo(b.Top) : a.Bottom.CompareTo(b.Bottom));

            long coveredY = 0;
            int currentTop = activeIntervals[0].Top;
            int currentBottom = activeIntervals[0].Bottom;
            for (int k = 1; k < activeIntervals.Count; k++)
            {
                (int nextTop, int nextBottom) = activeIntervals[k];
                if (nextTop <= currentBottom)
                {
                    if (nextBottom > currentBottom)
                    {
                        currentBottom = nextBottom;
                    }
                }
                else
                {
                    coveredY += (long)currentBottom - currentTop;
                    currentTop = nextTop;
                    currentBottom = nextBottom;
                }
            }

            coveredY += (long)currentBottom - currentTop;
            totalArea += ((long)x1 - x0) * coveredY;
        }

        return totalArea;
    }
}
