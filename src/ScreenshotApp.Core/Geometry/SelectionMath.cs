using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Geometry;

/// <summary>
/// 纯业务几何运算（无平台依赖）：物理像素选区归一化、边界约束与异形多屏浮标归属选择。
/// </summary>
public static class SelectionMath
{
    public static PixelRect Normalize(int startX, int startY, int endX, int endY)
    {
        int left = Math.Min(startX, endX);
        int top = Math.Min(startY, endY);
        int right = Math.Max(startX, endX);
        int bottom = Math.Max(startY, endY);

        return new PixelRect(left, top, right - left, bottom - top);
    }

    public static PixelRect Clamp(PixelRect selection, PixelRect container)
    {
        if (selection.IsEmpty || container.IsEmpty)
        {
            return PixelRect.Empty;
        }

        int left = Math.Max(selection.Left, container.Left);
        int top = Math.Max(selection.Top, container.Top);
        int right = Math.Min(selection.Right, container.Right);
        int bottom = Math.Min(selection.Bottom, container.Bottom);

        if (right <= left || bottom <= top)
        {
            return PixelRect.Empty;
        }

        return new PixelRect(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// 在单屏、正/负坐标多屏或异形 L 型多屏下，为选区尺寸浮标确定唯一的承载显示器索引。
    /// 优先归属包含选区左上角的显示器；若左上角落在异形多屏虚空区域，则归属交集最靠左上（Top 优先，其次 Left）的相交显示器。
    /// </summary>
    public static int SelectBadgeOwnerMonitorIndex(PixelRect highlight, IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        if (highlight.IsEmpty || monitors.Count == 0)
        {
            return -1;
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            PixelRect bounds = monitors[i].PhysicalBounds;
            if (!bounds.IsEmpty &&
                highlight.Left >= bounds.Left &&
                highlight.Left < bounds.Right &&
                highlight.Top >= bounds.Top &&
                highlight.Top < bounds.Bottom)
            {
                return i;
            }
        }

        int bestIndex = -1;
        PixelRect bestClipped = PixelRect.Empty;
        string bestDeviceName = string.Empty;

        for (int i = 0; i < monitors.Count; i++)
        {
            MonitorInfo monitor = monitors[i];
            PixelRect clipped = Clamp(highlight, monitor.PhysicalBounds);
            if (clipped.IsEmpty)
            {
                continue;
            }

            if (bestIndex == -1 ||
                clipped.Top < bestClipped.Top ||
                (clipped.Top == bestClipped.Top && clipped.Left < bestClipped.Left) ||
                (clipped.Top == bestClipped.Top &&
                 clipped.Left == bestClipped.Left &&
                 string.CompareOrdinal(monitor.DeviceName, bestDeviceName) < 0))
            {
                bestIndex = i;
                bestClipped = clipped;
                bestDeviceName = monitor.DeviceName;
            }
        }

        return bestIndex;
    }
}
