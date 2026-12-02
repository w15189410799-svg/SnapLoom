using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Windows.Monitors;

/// <summary>
/// 多屏物理拓扑纯计算工具：负责稳定排序、虚拟桌面外包矩形计算（完整支持负坐标）与物理坐标命中查询。
/// </summary>
public static class MonitorTopologyCalculator
{
    public static IReadOnlyList<MonitorInfo> NormalizeOrder(IEnumerable<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        return monitors
            .OrderByDescending(static m => m.IsPrimary)
            .ThenBy(static m => m.PhysicalBounds.Left)
            .ThenBy(static m => m.PhysicalBounds.Top)
            .ThenBy(static m => m.DeviceName, StringComparer.Ordinal)
            .ToArray();
    }

    public static PixelRect ComputeVirtualBounds(IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        int minLeft = int.MaxValue;
        int minTop = int.MaxValue;
        int maxRight = int.MinValue;
        int maxBottom = int.MinValue;
        bool hasAny = false;

        foreach (MonitorInfo monitor in monitors)
        {
            PixelRect bounds = monitor.PhysicalBounds;
            if (bounds.IsEmpty)
            {
                continue;
            }

            hasAny = true;
            if (bounds.Left < minLeft)
            {
                minLeft = bounds.Left;
            }

            if (bounds.Top < minTop)
            {
                minTop = bounds.Top;
            }

            if (bounds.Right > maxRight)
            {
                maxRight = bounds.Right;
            }

            if (bounds.Bottom > maxBottom)
            {
                maxBottom = bounds.Bottom;
            }
        }

        if (!hasAny)
        {
            return PixelRect.Empty;
        }

        return new PixelRect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop);
    }

    public static MonitorInfo? FindMonitorContainingPoint(
        IReadOnlyList<MonitorInfo> monitors,
        int physicalX,
        int physicalY)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        foreach (MonitorInfo monitor in monitors)
        {
            PixelRect bounds = monitor.PhysicalBounds;
            if (!bounds.IsEmpty &&
                physicalX >= bounds.Left &&
                physicalX < bounds.Right &&
                physicalY >= bounds.Top &&
                physicalY < bounds.Bottom)
            {
                return monitor;
            }
        }

        return null;
    }
}
