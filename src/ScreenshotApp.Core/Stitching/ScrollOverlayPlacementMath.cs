using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Stitching;

public enum ScrollPanelDockSide
{
    Right,
    Left,
    Bottom,
    Top,
    AdjacentMonitor,
    FallbackInside
}

public readonly record struct ScrollPanelPlacementResult(
    PixelRect PanelPhysicalBounds,
    MonitorInfo TargetMonitor,
    ScrollPanelDockSide DockSide,
    bool OverlapsSelection);

/// <summary>
/// 滚动长截图镂空高亮边框与非激活控制/预览面板的纯数学布局计算（零 WPF/Win32 依赖）。
/// 保证高亮边框严格外扩在目标物理选区之外、控制面板优先在工作区内严格避让选区，
/// 完整支持负坐标副屏与混合 DPI 多屏拓扑。
/// </summary>
public static class ScrollOverlayPlacementMath
{
    public const int DefaultFrameBorderPhysicalPixels = 3;
    public const int DefaultPanelGapPhysicalPixels = 10;
    public const int DefaultWorkAreaMarginPhysicalPixels = 8;

    public static PixelRect ComputeOuterFrameBounds(
        PixelRect selectionRect,
        int borderThicknessPhysical = DefaultFrameBorderPhysicalPixels)
    {
        if (selectionRect.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(selectionRect), selectionRect, "Selection rect must not be empty.");
        }

        if (borderThicknessPhysical < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(borderThicknessPhysical),
                borderThicknessPhysical,
                "Border thickness must be at least 1 physical pixel.");
        }

        int expandedWidth = checked(selectionRect.Width + (borderThicknessPhysical * 2));
        int expandedHeight = checked(selectionRect.Height + (borderThicknessPhysical * 2));
        int left = checked(selectionRect.X - borderThicknessPhysical);
        int top = checked(selectionRect.Y - borderThicknessPhysical);

        return new PixelRect(left, top, expandedWidth, expandedHeight);
    }

    public static MonitorInfo ResolveOwnerMonitor(PixelRect selectionRect, IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        if (monitors.Count == 0)
        {
            throw new ArgumentException("Monitor list must not be empty.", nameof(monitors));
        }

        if (!selectionRect.IsEmpty)
        {
            MonitorInfo? best = null;
            long bestArea = 0;

            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorInfo monitor = monitors[i];
                PixelRect overlap = SelectionMath.Clamp(selectionRect, monitor.PhysicalBounds);
                if (overlap.IsEmpty)
                {
                    continue;
                }

                long area = (long)overlap.Width * overlap.Height;
                if (best is null ||
                    area > bestArea ||
                    (area == bestArea && monitor.IsPrimary && !best.IsPrimary) ||
                    (area == bestArea && monitor.IsPrimary == best.IsPrimary &&
                     string.CompareOrdinal(monitor.DeviceName, best.DeviceName) < 0))
                {
                    best = monitor;
                    bestArea = area;
                }
            }

            if (best is not null)
            {
                return best;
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

    /// <summary>
    /// 计算自动滚动时鼠标指针应停靠的选区安全中心点（微微避开右侧滚动条区域），
    /// 并确保落在有效显示器的物理像素范围内。
    /// </summary>
    public static (int PhysicalX, int PhysicalY) ComputeSafeAutoScrollCursorPoint(
        PixelRect selectionRect,
        IReadOnlyList<MonitorInfo>? monitors = null)
    {
        if (selectionRect.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(selectionRect), selectionRect, "Selection rect must not be empty.");
        }

        (int cx, int cy) = ComputeBiasedCenter(selectionRect);
        if (monitors is null || monitors.Count == 0)
        {
            return (cx, cy);
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            if (ContainsPoint(monitors[i].PhysicalBounds, cx, cy))
            {
                return (cx, cy);
            }
        }

        // 若异形 L 型跨屏导致选区中心落在虚空区，回退至交集最大显示器内选区交集的中心。
        PixelRect bestOverlap = PixelRect.Empty;
        long bestArea = 0;
        for (int i = 0; i < monitors.Count; i++)
        {
            PixelRect overlap = SelectionMath.Clamp(selectionRect, monitors[i].PhysicalBounds);
            long area = (long)overlap.Width * overlap.Height;
            if (area > bestArea)
            {
                bestArea = area;
                bestOverlap = overlap;
            }
        }

        return bestOverlap.IsEmpty ? (cx, cy) : ComputeBiasedCenter(bestOverlap);
    }

    public static ScrollPanelPlacementResult ComputeControlPanelPlacement(
        PixelRect selectionRect,
        int panelPhysicalWidth,
        int panelPhysicalHeight,
        IReadOnlyList<MonitorInfo> monitors,
        int borderThicknessPhysical = DefaultFrameBorderPhysicalPixels,
        int gapPhysical = DefaultPanelGapPhysicalPixels,
        int workAreaMarginPhysical = DefaultWorkAreaMarginPhysicalPixels)
    {
        if (selectionRect.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(selectionRect), selectionRect, "Selection rect must not be empty.");
        }

        if (panelPhysicalWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(panelPhysicalWidth), panelPhysicalWidth, "Panel width must be positive.");
        }

        if (panelPhysicalHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(panelPhysicalHeight), panelPhysicalHeight, "Panel height must be positive.");
        }

        if (gapPhysical < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gapPhysical), gapPhysical, "Gap must be non-negative.");
        }

        if (workAreaMarginPhysical < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workAreaMarginPhysical), workAreaMarginPhysical, "Work area margin must be non-negative.");
        }

        MonitorInfo owner = ResolveOwnerMonitor(selectionRect, monitors);
        PixelRect ownerWork = GetEffectiveWorkArea(owner);
        PixelRect outerFrame = ComputeOuterFrameBounds(selectionRect, borderThicknessPhysical);

        // 阶段 1：优先在目标显示器工作区内、保留外框间距与边缘留白，严格避让外扩边框（右 → 左 → 下 → 上）。
        if (TryPlaceAround(outerFrame, selectionRect, ownerWork, panelPhysicalWidth, panelPhysicalHeight, gapPhysical, workAreaMarginPhysical, out PixelRect placed, out ScrollPanelDockSide side))
        {
            return new ScrollPanelPlacementResult(placed, owner, side, OverlapsSelection: false);
        }

        // 阶段 2：收紧间距/边缘留白至 0，但仍严格要求在工作区内且与 selectionRect 零交集。
        if (TryPlaceAround(selectionRect, selectionRect, ownerWork, panelPhysicalWidth, panelPhysicalHeight, gap: 0, margin: 0, out placed, out side))
        {
            return new ScrollPanelPlacementResult(placed, owner, side, OverlapsSelection: false);
        }

        // 阶段 3：多屏场景下若当前屏被选区占满，优先挪到最近邻副屏工作区以实现零遮挡。
        if (TryPlaceOnAdjacentMonitor(selectionRect, owner, monitors, panelPhysicalWidth, panelPhysicalHeight, workAreaMarginPhysical, out PixelRect adjRect, out MonitorInfo? adjMonitor))
        {
            return new ScrollPanelPlacementResult(adjRect, adjMonitor!, ScrollPanelDockSide.AdjacentMonitor, OverlapsSelection: false);
        }

        // 阶段 4：单屏极近全屏兜底——选择工作区四角中与选区重叠面积最小的位置。
        PixelRect fallback = PickMinimalOverlapCorner(selectionRect, ownerWork, panelPhysicalWidth, panelPhysicalHeight, workAreaMarginPhysical);
        return new ScrollPanelPlacementResult(fallback, owner, ScrollPanelDockSide.FallbackInside, OverlapsSelection: Intersects(fallback, selectionRect));
    }

    public static PixelRect ClampPanelToMonitors(
        PixelRect desiredPanelBounds,
        IReadOnlyList<MonitorInfo> monitors,
        int edgeMarginPhysical = DefaultWorkAreaMarginPhysicalPixels)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0 || desiredPanelBounds.IsEmpty)
        {
            return desiredPanelBounds;
        }

        int cx = desiredPanelBounds.Left + (desiredPanelBounds.Width / 2);
        int cy = desiredPanelBounds.Top + (desiredPanelBounds.Height / 2);

        MonitorInfo nearest = monitors[0];
        long bestDistSq = long.MaxValue;
        for (int i = 0; i < monitors.Count; i++)
        {
            PixelRect area = GetEffectiveWorkArea(monitors[i]);
            if (area.IsEmpty)
            {
                continue;
            }

            int clampedX = Math.Clamp(cx, area.Left, area.Right - 1);
            int clampedY = Math.Clamp(cy, area.Top, area.Bottom - 1);
            long dx = cx - clampedX;
            long dy = cy - clampedY;
            long distSq = (dx * dx) + (dy * dy);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = monitors[i];
            }
        }

        return ClampRectInsideWorkArea(desiredPanelBounds, GetEffectiveWorkArea(nearest), Math.Max(0, edgeMarginPhysical));
    }

    public static bool Intersects(PixelRect a, PixelRect b)
    {
        return !a.IsEmpty && !b.IsEmpty &&
               a.Left < b.Right && a.Right > b.Left &&
               a.Top < b.Bottom && a.Bottom > b.Top;
    }

    public static long ComputeIntersectionArea(PixelRect a, PixelRect b)
    {
        PixelRect overlap = SelectionMath.Clamp(a, b);
        return overlap.IsEmpty ? 0L : (long)overlap.Width * overlap.Height;
    }

    private static bool TryPlaceAround(
        PixelRect avoidRect,
        PixelRect selectionRect,
        PixelRect workArea,
        int width,
        int height,
        int gap,
        int margin,
        out PixelRect result,
        out ScrollPanelDockSide side)
    {
        int minX = workArea.Left + margin;
        int maxX = workArea.Right - margin - width;
        int minY = workArea.Top + margin;
        int maxY = workArea.Bottom - margin - height;

        if (maxX >= minX && maxY >= minY)
        {
            int rightX = avoidRect.Right + gap;
            if (rightX <= maxX)
            {
                PixelRect candidate = new(rightX, Math.Clamp(selectionRect.Top, minY, maxY), width, height);
                if (!Intersects(candidate, selectionRect))
                {
                    result = candidate;
                    side = ScrollPanelDockSide.Right;
                    return true;
                }
            }

            int leftX = avoidRect.Left - gap - width;
            if (leftX >= minX)
            {
                PixelRect candidate = new(leftX, Math.Clamp(selectionRect.Top, minY, maxY), width, height);
                if (!Intersects(candidate, selectionRect))
                {
                    result = candidate;
                    side = ScrollPanelDockSide.Left;
                    return true;
                }
            }

            int bottomY = avoidRect.Bottom + gap;
            if (bottomY <= maxY)
            {
                PixelRect candidate = new(Math.Clamp(selectionRect.Right - width, minX, maxX), bottomY, width, height);
                if (!Intersects(candidate, selectionRect))
                {
                    result = candidate;
                    side = ScrollPanelDockSide.Bottom;
                    return true;
                }
            }

            int topY = avoidRect.Top - gap - height;
            if (topY >= minY)
            {
                PixelRect candidate = new(Math.Clamp(selectionRect.Right - width, minX, maxX), topY, width, height);
                if (!Intersects(candidate, selectionRect))
                {
                    result = candidate;
                    side = ScrollPanelDockSide.Top;
                    return true;
                }
            }
        }

        result = PixelRect.Empty;
        side = ScrollPanelDockSide.FallbackInside;
        return false;
    }

    private static bool TryPlaceOnAdjacentMonitor(
        PixelRect selectionRect,
        MonitorInfo owner,
        IReadOnlyList<MonitorInfo> monitors,
        int width,
        int height,
        int margin,
        out PixelRect bestRect,
        out MonitorInfo? bestMonitor)
    {
        bestRect = PixelRect.Empty;
        bestMonitor = null;
        long bestDistSq = long.MaxValue;

        int selCx = selectionRect.Left + (selectionRect.Width / 2);
        int selCy = selectionRect.Top + (selectionRect.Height / 2);

        for (int i = 0; i < monitors.Count; i++)
        {
            MonitorInfo monitor = monitors[i];
            if (monitor == owner)
            {
                continue;
            }

            PixelRect work = GetEffectiveWorkArea(monitor);
            if (work.Width < width || work.Height < height)
            {
                continue;
            }

            int desiredX = selCx - (width / 2);
            int desiredY = selectionRect.Top;
            PixelRect candidate = ClampRectInsideWorkArea(new PixelRect(desiredX, desiredY, width, height), work, margin);
            if (Intersects(candidate, selectionRect))
            {
                continue;
            }

            int candCx = candidate.Left + (candidate.Width / 2);
            int candCy = candidate.Top + (candidate.Height / 2);
            long dx = candCx - selCx;
            long dy = candCy - selCy;
            long distSq = (dx * dx) + (dy * dy);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestRect = candidate;
                bestMonitor = monitor;
            }
        }

        return bestMonitor is not null;
    }

    private static PixelRect PickMinimalOverlapCorner(
        PixelRect selectionRect,
        PixelRect workArea,
        int width,
        int height,
        int margin)
    {
        int effMarginX = width + (margin * 2) <= workArea.Width ? margin : 0;
        int effMarginY = height + (margin * 2) <= workArea.Height ? margin : 0;

        int leftX = workArea.Left + effMarginX;
        int rightX = Math.Max(workArea.Left, workArea.Right - effMarginX - width);
        int topY = workArea.Top + effMarginY;
        int bottomY = Math.Max(workArea.Top, workArea.Bottom - effMarginY - height);

        PixelRect[] corners =
        [
            new PixelRect(rightX, bottomY, width, height),
            new PixelRect(rightX, topY, width, height),
            new PixelRect(leftX, bottomY, width, height),
            new PixelRect(leftX, topY, width, height)
        ];

        PixelRect best = corners[0];
        long bestOverlap = ComputeIntersectionArea(best, selectionRect);
        for (int i = 1; i < corners.Length; i++)
        {
            long area = ComputeIntersectionArea(corners[i], selectionRect);
            if (area < bestOverlap)
            {
                bestOverlap = area;
                best = corners[i];
            }
        }

        return best;
    }

    private static PixelRect ClampRectInsideWorkArea(PixelRect rect, PixelRect workArea, int margin)
    {
        if (workArea.IsEmpty)
        {
            return rect;
        }

        int x = rect.Width + (margin * 2) > workArea.Width
            ? workArea.Left
            : Math.Clamp(rect.X, workArea.Left + margin, workArea.Right - margin - rect.Width);

        int y = rect.Height + (margin * 2) > workArea.Height
            ? workArea.Top
            : Math.Clamp(rect.Y, workArea.Top + margin, workArea.Bottom - margin - rect.Height);

        return new PixelRect(x, y, rect.Width, rect.Height);
    }

    private static (int X, int Y) ComputeBiasedCenter(PixelRect rect)
    {
        int rightAvoid = rect.Width >= 48 ? Math.Min(20, rect.Width / 6) : 0;
        int x = Math.Clamp(rect.Left + ((rect.Width - rightAvoid) / 2), rect.Left, rect.Right - 1);
        int y = Math.Clamp(rect.Top + (rect.Height / 2), rect.Top, rect.Bottom - 1);
        return (x, y);
    }

    private static PixelRect GetEffectiveWorkArea(MonitorInfo monitor)
    {
        return monitor.WorkAreaBounds.IsEmpty ? monitor.PhysicalBounds : monitor.WorkAreaBounds;
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return !rect.IsEmpty && x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }
}
