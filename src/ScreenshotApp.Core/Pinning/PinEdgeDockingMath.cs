using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 贴图窗磁吸收纳的屏幕外侧物理边方向。
/// </summary>
public enum PinDockEdge
{
    None = 0,
    Left = 1,
    Right = 2
}

/// <summary>
/// 某块物理显示器在当前多屏拓扑中左右外侧边的可磁吸判定结果。
/// </summary>
public readonly record struct OuterDockableEdges(bool CanDockLeft, bool CanDockRight)
{
    public bool CanDock(PinDockEdge edge) => edge switch
    {
        PinDockEdge.Left => CanDockLeft,
        PinDockEdge.Right => CanDockRight,
        _ => false
    };
}

/// <summary>
/// 同侧已收纳 Edge Tab 占用的物理像素纵向区间 [Top, Bottom]。
/// </summary>
public readonly record struct PinEdgeVerticalSpan(int Top, int Bottom)
{
    public bool IsEmpty => Bottom <= Top;
}

/// <summary>
/// 批量贴边收纳时解析出的目标显示器与外侧物理边。
/// </summary>
public readonly record struct PinOuterDockTarget(MonitorInfo Monitor, PinDockEdge Edge);

/// <summary>
/// 纯 Core 多屏外侧物理边磁吸收纳几何引擎（零平台/WPF 依赖，完整支持负坐标副屏与混合 DPI）：
/// 1. 严格识别多屏外侧物理边，彻底排除双屏接缝防误吸；
/// 2. 拖拽释放自动吸附判定与侧边小标签（Edge Tab）防重叠纵向槽位排布；
/// 3. 点击/拖离解除磁吸的向内退让恢复定位与跨拓扑可用显示器夹紧。
/// </summary>
public static class PinEdgeDockingMath
{
    public const int DefaultSeamTolerancePixels = 8;
    public const int DefaultSnapThresholdLogicalPixels = 18;
    public const int DefaultEdgeTabWidthLogicalPixels = 16;
    public const int DefaultEdgeTabHeightLogicalPixels = 64;
    public const int DefaultEdgeTabMarginLogicalPixels = 8;
    public const int DefaultEdgeTabSpacingLogicalPixels = 6;
    public const int DefaultUndockInsetPaddingLogicalPixels = 8;
    public const int DefaultUndockDragThresholdLogicalPixels = 28;

    public static int ComputeSnapThresholdPixels(double dpiScaleX)
    {
        return Math.Max(8, (int)Math.Round(DefaultSnapThresholdLogicalPixels * SanitizeDpiScale(dpiScaleX), MidpointRounding.AwayFromZero));
    }

    public static int ComputeUndockInsetMarginPixels(double dpiScaleX, int? snapThresholdPixels = null)
    {
        int threshold = snapThresholdPixels is > 0 ? snapThresholdPixels.Value : ComputeSnapThresholdPixels(dpiScaleX);
        int extraPadding = Math.Max(
            DefaultUndockInsetPaddingLogicalPixels,
            (int)Math.Round(DefaultUndockInsetPaddingLogicalPixels * SanitizeDpiScale(dpiScaleX), MidpointRounding.AwayFromZero));
        return threshold + extraPadding;
    }

    public static int ComputeUndockDragThresholdPixels(double dpiScaleX)
    {
        return Math.Max(16, (int)Math.Round(DefaultUndockDragThresholdLogicalPixels * SanitizeDpiScale(dpiScaleX), MidpointRounding.AwayFromZero));
    }

    public static OuterDockableEdges GetOuterDockableEdges(
        MonitorInfo monitor,
        IReadOnlyList<MonitorInfo> allMonitors,
        int seamTolerancePixels = DefaultSeamTolerancePixels)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(allMonitors);

        int tolerance = Math.Max(0, seamTolerancePixels);
        bool hasLeftNeighbor = false;
        bool hasRightNeighbor = false;

        PixelRect current = monitor.PhysicalBounds;
        for (int i = 0; i < allMonitors.Count; i++)
        {
            MonitorInfo other = allMonitors[i];
            if (IsSameMonitor(monitor, other))
            {
                continue;
            }

            PixelRect otherBounds = other.PhysicalBounds;
            if (!HasVerticalOverlap(current, otherBounds))
            {
                continue;
            }

            if (Math.Abs(otherBounds.Right - current.Left) <= tolerance)
            {
                hasLeftNeighbor = true;
            }

            if (Math.Abs(otherBounds.Left - current.Right) <= tolerance)
            {
                hasRightNeighbor = true;
            }

            if (hasLeftNeighbor && hasRightNeighbor)
            {
                break;
            }
        }

        return new OuterDockableEdges(CanDockLeft: !hasLeftNeighbor, CanDockRight: !hasRightNeighbor);
    }

    public static bool IsOuterEdgeDockable(
        MonitorInfo monitor,
        PinDockEdge edge,
        IReadOnlyList<MonitorInfo> allMonitors,
        int seamTolerancePixels = DefaultSeamTolerancePixels)
    {
        if (edge is not (PinDockEdge.Left or PinDockEdge.Right))
        {
            return false;
        }

        return GetOuterDockableEdges(monitor, allMonitors, seamTolerancePixels).CanDock(edge);
    }

    public static PinDockEdge DetectSnapEdge(
        PixelRect windowBounds,
        MonitorInfo targetMonitor,
        IReadOnlyList<MonitorInfo> allMonitors,
        int? snapThresholdPixels = null,
        int seamTolerancePixels = DefaultSeamTolerancePixels)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);
        ArgumentNullException.ThrowIfNull(allMonitors);

        if (windowBounds.IsEmpty)
        {
            return PinDockEdge.None;
        }

        OuterDockableEdges dockable = GetOuterDockableEdges(targetMonitor, allMonitors, seamTolerancePixels);
        if (!dockable.CanDockLeft && !dockable.CanDockRight)
        {
            return PinDockEdge.None;
        }

        PixelRect workArea = GetEffectiveWorkArea(targetMonitor);
        if (workArea.IsEmpty)
        {
            return PinDockEdge.None;
        }

        int threshold = snapThresholdPixels is >= 0
            ? snapThresholdPixels.Value
            : ComputeSnapThresholdPixels(targetMonitor.ScaleX);

        int distLeft = windowBounds.Left - workArea.Left;
        int distRight = workArea.Right - windowBounds.Right;
        bool hitLeft = dockable.CanDockLeft && distLeft <= threshold;
        bool hitRight = dockable.CanDockRight && distRight <= threshold;

        if (hitLeft && hitRight)
        {
            if (distLeft != distRight)
            {
                return distLeft < distRight ? PinDockEdge.Left : PinDockEdge.Right;
            }

            int windowCenterX = windowBounds.Left + (windowBounds.Width / 2);
            int workCenterX = workArea.Left + (workArea.Width / 2);
            return windowCenterX <= workCenterX ? PinDockEdge.Left : PinDockEdge.Right;
        }

        if (hitLeft)
        {
            return PinDockEdge.Left;
        }

        return hitRight ? PinDockEdge.Right : PinDockEdge.None;
    }

    public static PixelRect ComputeEdgeTabBounds(
        PinDockEdge edge,
        int preferredCenterY,
        MonitorInfo targetMonitor,
        IReadOnlyList<PinEdgeVerticalSpan>? occupiedVerticalSpans = null)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);
        if (edge is not (PinDockEdge.Left or PinDockEdge.Right))
        {
            throw new ArgumentOutOfRangeException(nameof(edge), edge, "Dock edge must be Left or Right.");
        }

        PixelRect workArea = GetEffectiveWorkArea(targetMonitor);
        double dpiX = SanitizeDpiScale(targetMonitor.ScaleX);
        double dpiY = SanitizeDpiScale(targetMonitor.ScaleY);

        int tabWidth = Math.Clamp(
            (int)Math.Round(DefaultEdgeTabWidthLogicalPixels * dpiX, MidpointRounding.AwayFromZero),
            12,
            Math.Max(12, workArea.Width));
        int marginY = Math.Max(4, (int)Math.Round(DefaultEdgeTabMarginLogicalPixels * dpiY, MidpointRounding.AwayFromZero));
        int maxAllowedHeight = Math.Max(16, workArea.Height - (marginY * 2));
        int tabHeight = Math.Clamp(
            (int)Math.Round(DefaultEdgeTabHeightLogicalPixels * dpiY, MidpointRounding.AwayFromZero),
            Math.Min(32, maxAllowedHeight),
            maxAllowedHeight);
        int spacingY = Math.Max(2, (int)Math.Round(DefaultEdgeTabSpacingLogicalPixels * dpiY, MidpointRounding.AwayFromZero));

        int minTop = workArea.Top + marginY;
        int maxTop = Math.Max(minTop, workArea.Bottom - marginY - tabHeight);
        int desiredTop = Math.Clamp(preferredCenterY - (tabHeight / 2), minTop, maxTop);

        int resolvedTop = ResolveVerticalSlotTop(desiredTop, tabHeight, minTop, maxTop, spacingY, occupiedVerticalSpans);
        int resolvedLeft = edge == PinDockEdge.Left
            ? workArea.Left
            : workArea.Right - tabWidth;

        return new PixelRect(resolvedLeft, resolvedTop, tabWidth, tabHeight);
    }

    public static PixelRect ComputeUndockedBounds(
        PinDockEdge dockedEdge,
        PixelRect preDockBounds,
        PixelRect? dragReleaseOverrideBounds,
        MonitorInfo targetMonitor,
        int? snapThresholdPixels = null)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);
        if (dockedEdge is not (PinDockEdge.Left or PinDockEdge.Right))
        {
            throw new ArgumentOutOfRangeException(nameof(dockedEdge), dockedEdge, "Docked edge must be Left or Right.");
        }

        PixelRect workArea = GetEffectiveWorkArea(targetMonitor);
        int width = !preDockBounds.IsEmpty ? preDockBounds.Width : Math.Min(320, Math.Max(64, workArea.Width / 3));
        int height = !preDockBounds.IsEmpty ? preDockBounds.Height : Math.Min(240, Math.Max(64, workArea.Height / 3));

        int insetMargin = ComputeUndockInsetMarginPixels(targetMonitor.ScaleX, snapThresholdPixels);
        int rawLeft;
        int rawTop;

        if (dragReleaseOverrideBounds is { IsEmpty: false } release)
        {
            int releaseCenterY = release.Top + (release.Height / 2);
            rawTop = releaseCenterY - (height / 2);
            rawLeft = dockedEdge == PinDockEdge.Left
                ? Math.Max(release.Left, workArea.Left + insetMargin)
                : Math.Min(release.Right - width, workArea.Right - insetMargin - width);
        }
        else
        {
            rawTop = !preDockBounds.IsEmpty ? preDockBounds.Top : workArea.Top + ((workArea.Height - height) / 2);
            int baseLeft = !preDockBounds.IsEmpty
                ? preDockBounds.Left
                : (dockedEdge == PinDockEdge.Left
                    ? workArea.Left + insetMargin
                    : workArea.Right - insetMargin - width);
            rawLeft = dockedEdge == PinDockEdge.Left
                ? Math.Max(baseLeft, workArea.Left + insetMargin)
                : Math.Min(baseLeft, workArea.Right - insetMargin - width);
        }

        return ClampRectToWorkArea(rawLeft, rawTop, width, height, workArea);
    }

    public static bool IsDragReleaseUndockTriggered(
        PinDockEdge dockedEdge,
        PixelRect originalTabBounds,
        PixelRect releasedTabBounds,
        double dpiScaleX)
    {
        if (dockedEdge is not (PinDockEdge.Left or PinDockEdge.Right))
        {
            return false;
        }

        int inwardDelta = dockedEdge == PinDockEdge.Left
            ? releasedTabBounds.Left - originalTabBounds.Left
            : originalTabBounds.Right - releasedTabBounds.Right;

        return inwardDelta >= ComputeUndockDragThresholdPixels(dpiScaleX);
    }

    public static PinOuterDockTarget ResolveNearestOuterDockTarget(
        PixelRect windowBounds,
        IReadOnlyList<MonitorInfo> allMonitors,
        int seamTolerancePixels = DefaultSeamTolerancePixels)
    {
        ArgumentNullException.ThrowIfNull(allMonitors);
        if (allMonitors.Count == 0)
        {
            throw new ArgumentException("Monitor list must not be empty.", nameof(allMonitors));
        }

        MonitorInfo currentMonitor = ResolveTargetMonitor(windowBounds, allMonitors);
        OuterDockableEdges currentEdges = GetOuterDockableEdges(currentMonitor, allMonitors, seamTolerancePixels);
        int centerX = windowBounds.IsEmpty
            ? GetEffectiveWorkArea(currentMonitor).Left + (GetEffectiveWorkArea(currentMonitor).Width / 2)
            : windowBounds.Left + (windowBounds.Width / 2);
        int centerY = windowBounds.IsEmpty
            ? GetEffectiveWorkArea(currentMonitor).Top + (GetEffectiveWorkArea(currentMonitor).Height / 2)
            : windowBounds.Top + (windowBounds.Height / 2);

        if (currentEdges.CanDockLeft || currentEdges.CanDockRight)
        {
            PixelRect work = GetEffectiveWorkArea(currentMonitor);
            if (currentEdges.CanDockLeft && currentEdges.CanDockRight)
            {
                long distLeft = Math.Abs((long)centerX - work.Left);
                long distRight = Math.Abs((long)work.Right - centerX);
                return new PinOuterDockTarget(currentMonitor, distLeft <= distRight ? PinDockEdge.Left : PinDockEdge.Right);
            }

            return new PinOuterDockTarget(currentMonitor, currentEdges.CanDockLeft ? PinDockEdge.Left : PinDockEdge.Right);
        }

        // 位于横向三屏及以上中间屏时，自动选择全局拓扑中距离最近的外侧物理边。
        PinOuterDockTarget? best = null;
        long bestDistance = long.MaxValue;

        for (int i = 0; i < allMonitors.Count; i++)
        {
            MonitorInfo monitor = allMonitors[i];
            OuterDockableEdges edges = GetOuterDockableEdges(monitor, allMonitors, seamTolerancePixels);
            PixelRect work = GetEffectiveWorkArea(monitor);
            long dy = ComputeVerticalDistanceToInterval(centerY, work.Top, work.Bottom);

            if (edges.CanDockLeft)
            {
                long dist = Math.Abs((long)centerX - work.Left) + dy;
                if (best is null || dist < bestDistance)
                {
                    best = new PinOuterDockTarget(monitor, PinDockEdge.Left);
                    bestDistance = dist;
                }
            }

            if (edges.CanDockRight)
            {
                long dist = Math.Abs((long)work.Right - centerX) + dy;
                if (best is null || dist < bestDistance)
                {
                    best = new PinOuterDockTarget(monitor, PinDockEdge.Right);
                    bestDistance = dist;
                }
            }
        }

        return best ?? new PinOuterDockTarget(currentMonitor, PinDockEdge.Left);
    }

    public static MonitorInfo ResolveTargetMonitor(PixelRect bounds, IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0)
        {
            throw new ArgumentException("Monitor list must not be empty.", nameof(monitors));
        }

        if (!bounds.IsEmpty)
        {
            MonitorInfo? bestIntersection = null;
            long bestArea = 0;

            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorInfo monitor = monitors[i];
                PixelRect overlap = SelectionMath.Clamp(bounds, monitor.PhysicalBounds);
                if (overlap.IsEmpty)
                {
                    continue;
                }

                long area = (long)overlap.Width * overlap.Height;
                if (bestIntersection is null || area > bestArea || (area == bestArea && monitor.IsPrimary && !bestIntersection.IsPrimary))
                {
                    bestIntersection = monitor;
                    bestArea = area;
                }
            }

            if (bestIntersection is not null)
            {
                return bestIntersection;
            }

            int cx = bounds.Left + (bounds.Width / 2);
            int cy = bounds.Top + (bounds.Height / 2);
            MonitorInfo? nearest = null;
            long bestDistSq = long.MaxValue;

            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorInfo monitor = monitors[i];
                PixelRect rect = monitor.PhysicalBounds;
                long dx = ComputeDistanceToInterval(cx, rect.Left, rect.Right);
                long dy = ComputeDistanceToInterval(cy, rect.Top, rect.Bottom);
                long distSq = (dx * dx) + (dy * dy);
                if (nearest is null || distSq < bestDistSq || (distSq == bestDistSq && monitor.IsPrimary && !nearest.IsPrimary))
                {
                    nearest = monitor;
                    bestDistSq = distSq;
                }
            }

            if (nearest is not null)
            {
                return nearest;
            }
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].IsPrimary)
            {
                return monitors[i];
            }
        }

        return monitors[0];
    }

    public static PixelRect ClampBoundsToAvailableMonitors(
        PixelRect bounds,
        IReadOnlyList<MonitorInfo> monitors,
        out MonitorInfo resolvedMonitor)
    {
        resolvedMonitor = ResolveTargetMonitor(bounds, monitors);
        PixelRect workArea = GetEffectiveWorkArea(resolvedMonitor);
        return ClampRectToWorkArea(bounds.Left, bounds.Top, bounds.Width, bounds.Height, workArea);
    }

    public static PixelRect GetEffectiveWorkArea(MonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return monitor.WorkAreaBounds.IsEmpty ? monitor.PhysicalBounds : monitor.WorkAreaBounds;
    }

    private static int ResolveVerticalSlotTop(
        int desiredTop,
        int tabHeight,
        int minTop,
        int maxTop,
        int spacingY,
        IReadOnlyList<PinEdgeVerticalSpan>? occupiedSpans)
    {
        if (occupiedSpans is null || occupiedSpans.Count == 0 || minTop >= maxTop)
        {
            return desiredTop;
        }

        List<PinEdgeVerticalSpan> validSpans = new(occupiedSpans.Count);
        for (int i = 0; i < occupiedSpans.Count; i++)
        {
            if (!occupiedSpans[i].IsEmpty)
            {
                validSpans.Add(occupiedSpans[i]);
            }
        }

        if (validSpans.Count == 0)
        {
            return desiredTop;
        }

        if (TryFindClosestNonOverlappingTop(desiredTop, tabHeight, minTop, maxTop, spacingY, validSpans, out int spacedTop))
        {
            return spacedTop;
        }

        if (spacingY > 0 && TryFindClosestNonOverlappingTop(desiredTop, tabHeight, minTop, maxTop, 0, validSpans, out int tightTop))
        {
            return tightTop;
        }

        return desiredTop;
    }

    private static bool TryFindClosestNonOverlappingTop(
        int desiredTop,
        int tabHeight,
        int minTop,
        int maxTop,
        int spacingY,
        List<PinEdgeVerticalSpan> spans,
        out int bestTop)
    {
        if (!HasConflict(desiredTop, tabHeight, spacingY, spans))
        {
            bestTop = desiredTop;
            return true;
        }

        List<int> candidates = new((spans.Count * 2) + 2) { minTop, maxTop };
        for (int i = 0; i < spans.Count; i++)
        {
            int above = spans[i].Top - spacingY - tabHeight;
            int below = spans[i].Bottom + spacingY;
            if (above >= minTop && above <= maxTop)
            {
                candidates.Add(above);
            }

            if (below >= minTop && below <= maxTop)
            {
                candidates.Add(below);
            }
        }

        bool found = false;
        bestTop = desiredTop;
        int bestDistance = int.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            int candidate = candidates[i];
            if (HasConflict(candidate, tabHeight, spacingY, spans))
            {
                continue;
            }

            int distance = Math.Abs(candidate - desiredTop);
            if (!found || distance < bestDistance || (distance == bestDistance && candidate < bestTop))
            {
                found = true;
                bestTop = candidate;
                bestDistance = distance;
            }
        }

        return found;
    }

    private static bool HasConflict(int top, int height, int spacingY, List<PinEdgeVerticalSpan> spans)
    {
        int bottom = top + height;
        for (int i = 0; i < spans.Count; i++)
        {
            if (top < spans[i].Bottom + spacingY && bottom > spans[i].Top - spacingY)
            {
                return true;
            }
        }

        return false;
    }

    private static PixelRect ClampRectToWorkArea(int rawLeft, int rawTop, int width, int height, PixelRect workArea)
    {
        if (workArea.IsEmpty || width <= 0 || height <= 0)
        {
            return new PixelRect(rawLeft, rawTop, width, height);
        }

        int maxLeft = Math.Max(workArea.Left, workArea.Right - width);
        int maxTop = Math.Max(workArea.Top, workArea.Bottom - height);
        int clampedLeft = Math.Clamp(rawLeft, workArea.Left, maxLeft);
        int clampedTop = Math.Clamp(rawTop, workArea.Top, maxTop);
        return new PixelRect(clampedLeft, clampedTop, width, height);
    }

    private static bool HasVerticalOverlap(PixelRect left, PixelRect right)
    {
        return Math.Min(left.Bottom, right.Bottom) > Math.Max(left.Top, right.Top);
    }

    private static bool IsSameMonitor(MonitorInfo a, MonitorInfo b)
    {
        return ReferenceEquals(a, b) ||
            (a.PhysicalBounds == b.PhysicalBounds &&
             string.Equals(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase));
    }

    private static double SanitizeDpiScale(double dpiScale)
    {
        return dpiScale > 0d && !double.IsNaN(dpiScale) && !double.IsInfinity(dpiScale) ? dpiScale : 1.0;
    }

    private static long ComputeDistanceToInterval(int value, int min, int max)
    {
        if (value < min)
        {
            return (long)min - value;
        }

        return value > max ? (long)value - max : 0L;
    }

    private static long ComputeVerticalDistanceToInterval(int y, int top, int bottom)
    {
        return ComputeDistanceToInterval(y, top, bottom);
    }
}
