using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Queue;

/// <summary>
/// 桌面悬浮队列胶囊的多屏物理停靠坐标计算与缩略图拖拽重排索引计算（纯 Core，无 WPF/Win32 依赖）。
/// 完整支持混合 DPI 与负坐标副屏。
/// </summary>
public static class QueueDockPlacementMath
{
    public const int DefaultEdgeMarginPhysical = 16;

    /// <summary>
    /// 解析胶囊默认停靠的目标显示器：
    /// 优先选择最后一次入队截图所在显示器（按交集面积最大），无记录时回退主显示器。
    /// </summary>
    public static MonitorInfo? ResolveTargetMonitor(
        IReadOnlyList<MonitorInfo> monitors,
        PixelRect? lastCapturedSourceBounds = null)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        if (monitors.Count == 0)
        {
            return null;
        }

        if (lastCapturedSourceBounds is { IsEmpty: false } source)
        {
            MonitorInfo? bestOverlapMonitor = null;
            long bestOverlapArea = 0;

            foreach (MonitorInfo monitor in monitors)
            {
                PixelRect intersection = SelectionMath.Clamp(source, monitor.PhysicalBounds);
                if (intersection.IsEmpty)
                {
                    continue;
                }

                long area = (long)intersection.Width * intersection.Height;
                if (area > bestOverlapArea)
                {
                    bestOverlapArea = area;
                    bestOverlapMonitor = monitor;
                }
            }

            if (bestOverlapMonitor is not null)
            {
                return bestOverlapMonitor;
            }
        }

        foreach (MonitorInfo monitor in monitors)
        {
            if (monitor.IsPrimary)
            {
                return monitor;
            }
        }

        return monitors[0];
    }

    /// <summary>
    /// 计算胶囊在目标显示器工作区右下角的默认物理位置（自动避开任务栏并支持负坐标副屏）。
    /// </summary>
    public static PixelRect ComputeDefaultBounds(
        MonitorInfo targetMonitor,
        int dockPhysicalWidth,
        int dockPhysicalHeight,
        int edgeMarginPhysical = DefaultEdgeMarginPhysical)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);

        int width = Math.Max(1, dockPhysicalWidth);
        int height = Math.Max(1, dockPhysicalHeight);
        int margin = Math.Max(0, edgeMarginPhysical);

        PixelRect workArea = targetMonitor.WorkAreaBounds.IsEmpty
            ? targetMonitor.PhysicalBounds
            : targetMonitor.WorkAreaBounds;

        if (workArea.IsEmpty)
        {
            return new PixelRect(0, 0, width, height);
        }

        int desiredX = workArea.Right - width - margin;
        int desiredY = workArea.Bottom - height - margin;

        int minX = workArea.Left + margin;
        int maxX = Math.Max(minX, workArea.Right - width - margin);
        int minY = workArea.Top + margin;
        int maxY = Math.Max(minY, workArea.Bottom - height - margin);

        int clampedX = width + (margin * 2) >= workArea.Width
            ? workArea.Left
            : Math.Clamp(desiredX, minX, maxX);
        int clampedY = height + (margin * 2) >= workArea.Height
            ? workArea.Top
            : Math.Clamp(desiredY, minY, maxY);

        return new PixelRect(clampedX, clampedY, width, height);
    }

    /// <summary>
    /// 将用户拖动后或尺寸变化后的胶囊位置钳位至最邻近显示器的可见工作区内，防止掉出屏幕边界。
    /// </summary>
    public static PixelRect ClampToMonitors(
        PixelRect desiredBounds,
        IReadOnlyList<MonitorInfo> monitors,
        int edgeMarginPhysical = 8)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        if (monitors.Count == 0 || desiredBounds.IsEmpty)
        {
            return desiredBounds;
        }

        int centerX = desiredBounds.Left + (desiredBounds.Width / 2);
        int centerY = desiredBounds.Top + (desiredBounds.Height / 2);

        MonitorInfo nearest = monitors[0];
        long bestDistSq = long.MaxValue;

        foreach (MonitorInfo monitor in monitors)
        {
            PixelRect area = monitor.WorkAreaBounds.IsEmpty ? monitor.PhysicalBounds : monitor.WorkAreaBounds;
            if (area.IsEmpty)
            {
                continue;
            }

            int clampedCx = Math.Clamp(centerX, area.Left, area.Right - 1);
            int clampedCy = Math.Clamp(centerY, area.Top, area.Bottom - 1);
            long dx = centerX - clampedCx;
            long dy = centerY - clampedCy;
            long distSq = (dx * dx) + (dy * dy);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = monitor;
            }
        }

        PixelRect targetArea = nearest.WorkAreaBounds.IsEmpty ? nearest.PhysicalBounds : nearest.WorkAreaBounds;
        int margin = Math.Max(0, edgeMarginPhysical);

        int x = desiredBounds.Width + (margin * 2) >= targetArea.Width
            ? targetArea.Left
            : Math.Clamp(desiredBounds.X, targetArea.Left + margin, targetArea.Right - desiredBounds.Width - margin);

        int y = desiredBounds.Height + (margin * 2) >= targetArea.Height
            ? targetArea.Top
            : Math.Clamp(desiredBounds.Y, targetArea.Top + margin, targetArea.Bottom - desiredBounds.Height - margin);

        return new PixelRect(x, y, desiredBounds.Width, desiredBounds.Height);
    }

    /// <summary>
    /// 根据拖拽光标沿缩略图排布轴的偏移量计算重排目标索引（钳位在 [0, itemCount - 1]）。
    /// </summary>
    public static int ComputeReorderTargetIndex(
        int itemCount,
        double pointerOffsetAlongAxis,
        double itemExtent,
        double itemGap)
    {
        if (itemCount <= 1 || itemExtent <= 0d)
        {
            return 0;
        }

        double slotStride = itemExtent + Math.Max(0d, itemGap);
        if (slotStride <= 0d)
        {
            return 0;
        }

        int index = (int)Math.Floor(pointerOffsetAlongAxis / slotStride);
        return Math.Clamp(index, 0, itemCount - 1);
    }
}
