using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Geometry;

public sealed class SelectionMathTests
{
    [Fact]
    public void Normalize_ReverseDragIncludingNegativeCoordinates_ReturnsValidPhysicalRect()
    {
        PixelRect rect = SelectionMath.Normalize(startX: -100, startY: 500, endX: -400, endY: 200);

        Assert.Equal(new PixelRect(-400, 200, 300, 300), rect);
        Assert.False(rect.IsEmpty);
    }

    [Fact]
    public void Clamp_PartiallyOutsideMonitorBounds_ClampsToVisibleIntersection()
    {
        PixelRect monitor = new(0, 0, 2560, 1440);
        PixelRect selection = new(2400, -50, 300, 250);

        PixelRect clamped = SelectionMath.Clamp(selection, monitor);

        Assert.Equal(new PixelRect(2400, 0, 160, 200), clamped);
    }

    [Fact]
    public void Clamp_NonOverlappingSelection_ReturnsEmpty()
    {
        PixelRect monitor = new(0, 0, 1920, 1080);
        PixelRect outside = new(2000, 0, 100, 100);

        PixelRect clamped = SelectionMath.Clamp(outside, monitor);

        Assert.True(clamped.IsEmpty);
    }

    [Fact]
    public void SelectBadgeOwnerMonitorIndex_LShapedHeterogeneousMonitors_AssignsUniqueOwnerWhenTopLeftIsInVoid()
    {
        // 主屏 2560x1600 在右 (0,0)-(2560,1600)，副屏 1920x1080 底部对齐在左 (-1920,520)-(0,1600)
        // 左上角 (-500, 100) 位于 L 形虚空区域，但选区与两块屏均相交。
        MonitorInfo primary = new(@"\\.\DISPLAY1", new PixelRect(0, 0, 2560, 1600), new PixelRect(0, 0, 2560, 1540), 144, 144, true);
        MonitorInfo leftLower = new(@"\\.\DISPLAY2", new PixelRect(-1920, 520, 1920, 1080), new PixelRect(-1920, 520, 1920, 1040), 96, 96, false);
        MonitorInfo[] monitors = [primary, leftLower];

        PixelRect crossSelectionWithVoidTopLeft = new(-500, 100, 900, 700);
        int owner = SelectionMath.SelectBadgeOwnerMonitorIndex(crossSelectionWithVoidTopLeft, monitors);

        // 与主屏交集顶部 y=100 < 与副屏交集顶部 y=520 -> 唯一归属主屏 (index 0)
        Assert.Equal(0, owner);

        // 若选区左上角落在副屏内部 -> 归属副屏 (index 1)
        PixelRect insideLeft = new(-500, 600, 900, 300);
        Assert.Equal(1, SelectionMath.SelectBadgeOwnerMonitorIndex(insideLeft, monitors));

        // 完全位于虚空区无任何交集 -> 返回 -1
        PixelRect voidOnly = new(-500, 100, 200, 200);
        Assert.Equal(-1, SelectionMath.SelectBadgeOwnerMonitorIndex(voidOnly, monitors));
    }
}
