using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Geometry;

/// <summary>
/// 选区浮动快捷操作栏的多屏归属与防遮挡逻辑坐标计算。
/// 优先紧贴选区下沿右对齐；底部空间不足时自动翻转至上沿；选区铺满屏幕时自动缩入内侧底边。
/// </summary>
public static class ToolbarPlacementMath
{
    public const double DefaultGap = 8.0;
    public const double DefaultEdgeMargin = 8.0;

    /// <summary>
    /// 在多屏拓扑下为浮动操作栏确定唯一承载显示器：
    /// 优先包含选区右下角像素的显示器；若右下角落在异形多屏虚空区域，则归属交集最靠底、最靠右的相交显示器。
    /// </summary>
    public static int SelectToolbarOwnerMonitorIndex(PixelRect selection, IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        if (selection.IsEmpty || monitors.Count == 0)
        {
            return -1;
        }

        int anchorX = selection.Right - 1;
        int anchorY = selection.Bottom - 1;

        for (int i = 0; i < monitors.Count; i++)
        {
            PixelRect bounds = monitors[i].PhysicalBounds;
            if (!bounds.IsEmpty &&
                anchorX >= bounds.Left &&
                anchorX < bounds.Right &&
                anchorY >= bounds.Top &&
                anchorY < bounds.Bottom)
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
            PixelRect clipped = SelectionMath.Clamp(selection, monitor.PhysicalBounds);
            if (clipped.IsEmpty)
            {
                continue;
            }

            if (bestIndex == -1 ||
                clipped.Bottom > bestClipped.Bottom ||
                (clipped.Bottom == bestClipped.Bottom && clipped.Right > bestClipped.Right) ||
                (clipped.Bottom == bestClipped.Bottom &&
                 clipped.Right == bestClipped.Right &&
                 string.CompareOrdinal(monitor.DeviceName, bestDeviceName) < 0))
            {
                bestIndex = i;
                bestClipped = clipped;
                bestDeviceName = monitor.DeviceName;
            }
        }

        return bestIndex;
    }

    public static LogicalRect ComputePlacement(
        PixelRect physicalSelection,
        MonitorInfo ownerMonitor,
        double toolbarLogicalWidth,
        double toolbarLogicalHeight,
        double gap = DefaultGap,
        double edgeMargin = DefaultEdgeMargin)
    {
        ArgumentNullException.ThrowIfNull(ownerMonitor);

        if (physicalSelection.IsEmpty || toolbarLogicalWidth <= 0 || toolbarLogicalHeight <= 0)
        {
            return LogicalRect.Empty;
        }

        PixelRect clipped = SelectionMath.Clamp(physicalSelection, ownerMonitor.PhysicalBounds);
        if (clipped.IsEmpty)
        {
            return LogicalRect.Empty;
        }

        double canvasWidth = DpiScaleMath.ToLogicalLength(ownerMonitor.PhysicalBounds.Width, ownerMonitor.ScaleX);
        double canvasHeight = DpiScaleMath.ToLogicalLength(ownerMonitor.PhysicalBounds.Height, ownerMonitor.ScaleY);
        LogicalRect localSelection = DpiScaleMath.ToLocalLogicalRect(
            clipped,
            ownerMonitor.PhysicalBounds,
            ownerMonitor.ScaleX,
            ownerMonitor.ScaleY);

        double maxX = Math.Max(edgeMargin, canvasWidth - toolbarLogicalWidth - edgeMargin);
        double preferredX = localSelection.Right - toolbarLogicalWidth;
        double x = Math.Clamp(preferredX, edgeMargin, maxX);

        double belowY = localSelection.Bottom + gap;
        double aboveY = localSelection.Top - toolbarLogicalHeight - gap;
        double maxY = Math.Max(edgeMargin, canvasHeight - toolbarLogicalHeight - edgeMargin);

        double y;
        if (belowY + toolbarLogicalHeight + edgeMargin <= canvasHeight)
        {
            y = belowY;
        }
        else if (aboveY >= edgeMargin)
        {
            y = aboveY;
        }
        else
        {
            double insideBottomY = localSelection.Bottom - toolbarLogicalHeight - gap;
            y = Math.Clamp(insideBottomY, edgeMargin, maxY);
        }

        return new LogicalRect(x, y, toolbarLogicalWidth, toolbarLogicalHeight);
    }
}
