using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Tray;

/// <summary>
/// 现代托盘右键菜单与子菜单物理坐标定位算法（支持多屏、负坐标副屏与混合 DPI，严格钳位在目标显示器工作区内）。
/// </summary>
internal static class TrayMenuPlacementMath
{
    public const int DefaultEdgePaddingPhysical = 6;
    public const int DefaultSubMenuOverlapPhysical = 4;

    public static PixelRect ComputeRootMenuBounds(
        int cursorPhysicalX,
        int cursorPhysicalY,
        int menuPhysicalWidth,
        int menuPhysicalHeight,
        MonitorInfo targetMonitor,
        int edgePaddingPhysical = DefaultEdgePaddingPhysical)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);

        PixelRect workArea = ResolveWorkArea(targetMonitor);
        int width = Math.Max(1, menuPhysicalWidth);
        int height = Math.Max(1, menuPhysicalHeight);
        int padding = Math.Max(0, edgePaddingPhysical);

        // 优先在光标左上方贴近系统托盘弹出；若左侧空间不足则向右翻转，若上方空间不足则向下翻转。
        int preferredX = cursorPhysicalX - width;
        if (preferredX < workArea.Left + padding)
        {
            preferredX = cursorPhysicalX;
        }

        int preferredY = cursorPhysicalY - height;
        if (preferredY < workArea.Top + padding)
        {
            preferredY = cursorPhysicalY;
        }

        int clampedX = ClampAxis(preferredX, width, workArea.Left, workArea.Right, padding);
        int clampedY = ClampAxis(preferredY, height, workArea.Top, workArea.Bottom, padding);
        return new PixelRect(clampedX, clampedY, width, height);
    }

    public static PixelRect ComputeSubMenuBounds(
        PixelRect parentMenuPhysicalBounds,
        int anchorRowPhysicalTop,
        int anchorRowPhysicalBottom,
        int subMenuPhysicalWidth,
        int subMenuPhysicalHeight,
        MonitorInfo targetMonitor,
        int overlapPhysical = DefaultSubMenuOverlapPhysical,
        int edgePaddingPhysical = DefaultEdgePaddingPhysical)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);

        PixelRect workArea = ResolveWorkArea(targetMonitor);
        int width = Math.Max(1, subMenuPhysicalWidth);
        int height = Math.Max(1, subMenuPhysicalHeight);
        int overlap = Math.Max(0, overlapPhysical);
        int padding = Math.Max(0, edgePaddingPhysical);

        // 子菜单优先在父菜单右侧展开；靠显示器右边缘放不下时自动镜像至父菜单左侧。
        int rightSideX = parentMenuPhysicalBounds.Right - overlap;
        int preferredX = rightSideX + width <= workArea.Right - padding
            ? rightSideX
            : parentMenuPhysicalBounds.Left - width + overlap;

        int topPaddingOffset = Math.Min(6, Math.Max(0, padding));
        int preferredY = anchorRowPhysicalTop - topPaddingOffset;
        if (preferredY + height > workArea.Bottom - padding)
        {
            preferredY = anchorRowPhysicalBottom - height + topPaddingOffset;
        }

        int clampedX = ClampAxis(preferredX, width, workArea.Left, workArea.Right, padding);
        int clampedY = ClampAxis(preferredY, height, workArea.Top, workArea.Bottom, padding);
        return new PixelRect(clampedX, clampedY, width, height);
    }

    public static MonitorInfo ResolveTargetMonitor(
        int physicalX,
        int physicalY,
        IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        MonitorInfo? primary = null;
        for (int i = 0; i < monitors.Count; i++)
        {
            MonitorInfo m = monitors[i];
            if (physicalX >= m.PhysicalBounds.Left && physicalX < m.PhysicalBounds.Right &&
                physicalY >= m.PhysicalBounds.Top && physicalY < m.PhysicalBounds.Bottom)
            {
                return m;
            }

            if (m.IsPrimary)
            {
                primary = m;
            }
        }

        if (primary is not null)
        {
            return primary;
        }

        if (monitors.Count > 0)
        {
            return monitors[0];
        }

        return new MonitorInfo(
            "FallbackPrimary",
            new PixelRect(0, 0, 1920, 1080),
            new PixelRect(0, 0, 1920, 1040),
            96,
            96,
            IsPrimary: true);
    }

    private static PixelRect ResolveWorkArea(MonitorInfo monitor)
    {
        return !monitor.WorkAreaBounds.IsEmpty ? monitor.WorkAreaBounds : monitor.PhysicalBounds;
    }

    private static int ClampAxis(int value, int size, int areaStart, int areaEnd, int padding)
    {
        int available = areaEnd - areaStart;
        if (size >= available)
        {
            return areaStart;
        }

        int minPos = areaStart + padding;
        int maxPos = areaEnd - padding - size;
        if (minPos > maxPos)
        {
            return areaStart + ((available - size) / 2);
        }

        return Math.Clamp(value, minPos, maxPos);
    }
}
