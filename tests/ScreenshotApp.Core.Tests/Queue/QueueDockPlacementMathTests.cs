using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Queue;

public sealed class QueueDockPlacementMathTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo LeftSecondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 200, 1920, 1080),
        new PixelRect(-1920, 200, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void ResolveTargetMonitor_PrefersLargestOverlapMonitorIncludingNegativeSecondary()
    {
        MonitorInfo[] monitors = [Primary150, LeftSecondary100];

        // 截图大部分落在负坐标副屏
        MonitorInfo? resolved = QueueDockPlacementMath.ResolveTargetMonitor(
            monitors,
            new PixelRect(-400, 300, 500, 300));
        Assert.Equal(LeftSecondary100, resolved);

        // 无来源记录时回退主屏
        MonitorInfo? fallback = QueueDockPlacementMath.ResolveTargetMonitor(monitors, null);
        Assert.Equal(Primary150, fallback);
    }

    [Fact]
    public void ComputeDefaultBounds_DocksBottomRightOfWorkAreaAboveTaskbar()
    {
        PixelRect primaryDock = QueueDockPlacementMath.ComputeDefaultBounds(Primary150, 600, 280, edgeMarginPhysical: 24);
        Assert.Equal(2560 - 600 - 24, primaryDock.X);
        Assert.Equal(1528 - 280 - 24, primaryDock.Y);
        Assert.True(primaryDock.Bottom <= Primary150.WorkAreaBounds.Bottom);

        PixelRect secondaryDock = QueueDockPlacementMath.ComputeDefaultBounds(LeftSecondary100, 400, 190, edgeMarginPhysical: 16);
        Assert.Equal(0 - 400 - 16, secondaryDock.X);
        Assert.Equal(1240 - 190 - 16, secondaryDock.Y);
        Assert.True(secondaryDock.Left >= LeftSecondary100.WorkAreaBounds.Left);
        Assert.True(secondaryDock.Bottom <= LeftSecondary100.WorkAreaBounds.Bottom);
    }

    [Fact]
    public void ClampToMonitors_ClampsOutOfBoundsDragBackIntoNearestWorkArea()
    {
        MonitorInfo[] monitors = [Primary150, LeftSecondary100];

        // 拖到负坐标副屏左外侧 -> 应钳回副屏工作区左边界
        PixelRect draggedLeft = new(-2500, 1500, 400, 190);
        PixelRect clamped = QueueDockPlacementMath.ClampToMonitors(draggedLeft, monitors, edgeMarginPhysical: 8);

        Assert.Equal(LeftSecondary100.WorkAreaBounds.Left + 8, clamped.X);
        Assert.Equal(LeftSecondary100.WorkAreaBounds.Bottom - 190 - 8, clamped.Y);
        Assert.Equal(400, clamped.Width);
        Assert.Equal(190, clamped.Height);
    }

    [Fact]
    public void ComputeReorderTargetIndex_MapsPointerOffsetDeterministicallyAndClampsBounds()
    {
        // 每项 74 + 间距 6 = 80 步长
        Assert.Equal(0, QueueDockPlacementMath.ComputeReorderTargetIndex(4, -20, 74, 6));
        Assert.Equal(0, QueueDockPlacementMath.ComputeReorderTargetIndex(4, 35, 74, 6));
        Assert.Equal(1, QueueDockPlacementMath.ComputeReorderTargetIndex(4, 85, 74, 6));
        Assert.Equal(2, QueueDockPlacementMath.ComputeReorderTargetIndex(4, 180, 74, 6));
        Assert.Equal(3, QueueDockPlacementMath.ComputeReorderTargetIndex(4, 999, 74, 6));
        Assert.Equal(0, QueueDockPlacementMath.ComputeReorderTargetIndex(1, 120, 74, 6));
    }
}
