using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinEdgeDockingMathTests
{
    private static readonly MonitorInfo SinglePrimary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo LeftNegative100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 0, 1920, 1080),
        new PixelRect(-1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    private static readonly MonitorInfo RightPrimary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo Top100 = new(
        @"\\.\DISPLAY_TOP",
        new PixelRect(0, -1080, 1920, 1080),
        new PixelRect(0, -1080, 1920, 1080),
        96,
        96,
        IsPrimary: false);

    private static readonly MonitorInfo Bottom100 = new(
        @"\\.\DISPLAY_BOTTOM",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        96,
        96,
        IsPrimary: true);

    [Fact]
    public void SingleMonitor_BothLeftAndRightOuterEdgesDockableAndDetectSnapThreshold()
    {
        MonitorInfo[] monitors = [SinglePrimary150];
        OuterDockableEdges edges = PinEdgeDockingMath.GetOuterDockableEdges(SinglePrimary150, monitors);

        Assert.True(edges.CanDockLeft);
        Assert.True(edges.CanDockRight);

        int threshold = PinEdgeDockingMath.ComputeSnapThresholdPixels(SinglePrimary150.ScaleX); // 18 * 1.5 = 27
        Assert.Equal(27, threshold);

        // 左缘内侧刚好命中阈值 / 拖出左边界均吸附 Left
        Assert.Equal(PinDockEdge.Left, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(27, 200, 300, 200), SinglePrimary150, monitors));
        Assert.Equal(PinDockEdge.Left, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(-40, 200, 300, 200), SinglePrimary150, monitors));
        Assert.Equal(PinDockEdge.None, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(28, 200, 300, 200), SinglePrimary150, monitors));

        // 右缘内侧刚好命中阈值 / 拖出右边界均吸附 Right
        Assert.Equal(PinDockEdge.Right, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(2560 - 27 - 300, 200, 300, 200), SinglePrimary150, monitors));
        Assert.Equal(PinDockEdge.Right, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(2400, 200, 300, 200), SinglePrimary150, monitors));
        Assert.Equal(PinDockEdge.None, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(2560 - 28 - 300, 200, 300, 200), SinglePrimary150, monitors));
    }

    [Fact]
    public void HorizontalDualMonitorsWithNegativeSecondary_ExcludesCenterSeamAndAllowsOuterEdgesOnly()
    {
        MonitorInfo[] monitors = [LeftNegative100, RightPrimary150];

        OuterDockableEdges leftEdges = PinEdgeDockingMath.GetOuterDockableEdges(LeftNegative100, monitors);
        OuterDockableEdges rightEdges = PinEdgeDockingMath.GetOuterDockableEdges(RightPrimary150, monitors);

        Assert.True(leftEdges.CanDockLeft);
        Assert.False(leftEdges.CanDockRight);
        Assert.False(rightEdges.CanDockLeft);
        Assert.True(rightEdges.CanDockRight);

        // 紧贴双屏共享接缝 X=0 的左右两侧严禁误吸
        Assert.Equal(PinDockEdge.None, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(-300, 200, 300, 200), LeftNegative100, monitors));
        Assert.Equal(PinDockEdge.None, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(0, 200, 300, 200), RightPrimary150, monitors));

        // 负坐标左屏最左外缘与右屏最右外缘可正常吸附
        Assert.Equal(PinDockEdge.Left, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(-1915, 200, 300, 200), LeftNegative100, monitors));
        Assert.Equal(PinDockEdge.Right, PinEdgeDockingMath.DetectSnapEdge(new PixelRect(2280, 200, 300, 200), RightPrimary150, monitors));
    }

    [Fact]
    public void HorizontalTripleMonitors_MiddleMonitorHasNoOuterEdgeAndBatchResolvesNearestOuterEdge()
    {
        MonitorInfo middle = new(@"\\.\DISPLAY_MID", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 96, 96, IsPrimary: true);
        MonitorInfo rightmost = new(@"\\.\DISPLAY_RIGHT", new PixelRect(1920, 0, 1920, 1080), new PixelRect(1920, 0, 1920, 1040), 96, 96, IsPrimary: false);
        MonitorInfo[] monitors = [LeftNegative100, middle, rightmost];

        OuterDockableEdges middleEdges = PinEdgeDockingMath.GetOuterDockableEdges(middle, monitors);
        Assert.False(middleEdges.CanDockLeft);
        Assert.False(middleEdges.CanDockRight);

        PinOuterDockTarget leftHalfTarget = PinEdgeDockingMath.ResolveNearestOuterDockTarget(new PixelRect(100, 300, 200, 150), monitors);
        Assert.Equal(LeftNegative100.DeviceName, leftHalfTarget.Monitor.DeviceName);
        Assert.Equal(PinDockEdge.Left, leftHalfTarget.Edge);

        PinOuterDockTarget rightHalfTarget = PinEdgeDockingMath.ResolveNearestOuterDockTarget(new PixelRect(1600, 300, 200, 150), monitors);
        Assert.Equal(rightmost.DeviceName, rightHalfTarget.Monitor.DeviceName);
        Assert.Equal(PinDockEdge.Right, rightHalfTarget.Edge);
    }

    [Fact]
    public void VerticalDualMonitors_BothMonitorsAllowLeftAndRightOuterDocking()
    {
        MonitorInfo[] monitors = [Top100, Bottom100];

        OuterDockableEdges topEdges = PinEdgeDockingMath.GetOuterDockableEdges(Top100, monitors);
        OuterDockableEdges bottomEdges = PinEdgeDockingMath.GetOuterDockableEdges(Bottom100, monitors);

        Assert.True(topEdges.CanDockLeft);
        Assert.True(topEdges.CanDockRight);
        Assert.True(bottomEdges.CanDockLeft);
        Assert.True(bottomEdges.CanDockRight);
    }

    [Fact]
    public void ComputeEdgeTabBounds_StacksMultipleSameSideTabsWithoutOverlapAndClampsToWorkArea()
    {
        PixelRect tab1 = PinEdgeDockingMath.ComputeEdgeTabBounds(PinDockEdge.Right, 500, SinglePrimary150, []);
        Assert.Equal(24, tab1.Width);   // 16 * 1.5
        Assert.Equal(96, tab1.Height);  // 64 * 1.5
        Assert.Equal(SinglePrimary150.WorkAreaBounds.Right - tab1.Width, tab1.Left);

        List<PinEdgeVerticalSpan> occupied = [new(tab1.Top, tab1.Bottom)];
        PixelRect tab2 = PinEdgeDockingMath.ComputeEdgeTabBounds(PinDockEdge.Right, 500, SinglePrimary150, occupied);
        occupied.Add(new(tab2.Top, tab2.Bottom));
        PixelRect tab3 = PinEdgeDockingMath.ComputeEdgeTabBounds(PinDockEdge.Right, 500, SinglePrimary150, occupied);

        PixelRect[] tabs = [tab1, tab2, tab3];
        for (int i = 0; i < tabs.Length; i++)
        {
            Assert.True(tabs[i].Top >= SinglePrimary150.WorkAreaBounds.Top + 12);
            Assert.True(tabs[i].Bottom <= SinglePrimary150.WorkAreaBounds.Bottom - 12);
            for (int j = i + 1; j < tabs.Length; j++)
            {
                bool overlaps = tabs[i].Top < tabs[j].Bottom && tabs[i].Bottom > tabs[j].Top;
                Assert.False(overlaps);
            }
        }

        // 极端越界中心点严格夹紧在工作区边距内
        PixelRect clampedTop = PinEdgeDockingMath.ComputeEdgeTabBounds(PinDockEdge.Left, -500, LeftNegative100, []);
        Assert.Equal(LeftNegative100.WorkAreaBounds.Left, clampedTop.Left);
        Assert.Equal(LeftNegative100.WorkAreaBounds.Top + 8, clampedTop.Top);
    }

    [Fact]
    public void ComputeUndockedBounds_InsetsInwardPastSnapThresholdAndClampsCrossTopology()
    {
        int threshold = PinEdgeDockingMath.ComputeSnapThresholdPixels(SinglePrimary150.ScaleX);

        // 左缘展开：原本靠在 X=0，展开后向屏内退让至少 threshold + 8px 避免立刻再次误吸
        PixelRect undockedLeft = PinEdgeDockingMath.ComputeUndockedBounds(
            PinDockEdge.Left,
            new PixelRect(0, 200, 320, 240),
            dragReleaseOverrideBounds: null,
            SinglePrimary150);
        Assert.True(undockedLeft.Left >= SinglePrimary150.WorkAreaBounds.Left + threshold + 8);
        Assert.Equal(PinDockEdge.None, PinEdgeDockingMath.DetectSnapEdge(undockedLeft, SinglePrimary150, [SinglePrimary150]));

        // 右缘展开：原本靠在最右侧，展开后向屏内退让至少 threshold + 8px
        PixelRect undockedRight = PinEdgeDockingMath.ComputeUndockedBounds(
            PinDockEdge.Right,
            new PixelRect(SinglePrimary150.WorkAreaBounds.Right - 320, 200, 320, 240),
            dragReleaseOverrideBounds: null,
            SinglePrimary150);
        Assert.True(undockedRight.Right <= SinglePrimary150.WorkAreaBounds.Right - threshold - 8);
        Assert.Equal(PinDockEdge.None, PinEdgeDockingMath.DetectSnapEdge(undockedRight, SinglePrimary150, [SinglePrimary150]));

        // preDockBounds 为空且从右侧展开时，必须定位于右侧向内退让处，严禁错误跳至屏幕最左侧
        int inset = PinEdgeDockingMath.ComputeUndockInsetMarginPixels(SinglePrimary150.ScaleX);
        PixelRect undockedRightFallback = PinEdgeDockingMath.ComputeUndockedBounds(
            PinDockEdge.Right,
            PixelRect.Empty,
            dragReleaseOverrideBounds: null,
            SinglePrimary150);
        Assert.Equal(SinglePrimary150.WorkAreaBounds.Right - inset, undockedRightFallback.Right);
        Assert.True(undockedRightFallback.Left > SinglePrimary150.WorkAreaBounds.Left + (SinglePrimary150.WorkAreaBounds.Width / 2));

        // 副屏拔掉后，负坐标原贴图必须安全夹紧回主屏工作区
        PixelRect clamped = PinEdgeDockingMath.ClampBoundsToAvailableMonitors(
            new PixelRect(-1500, 300, 320, 240),
            [SinglePrimary150],
            out MonitorInfo resolved);
        Assert.Equal(SinglePrimary150.DeviceName, resolved.DeviceName);
        Assert.True(clamped.Left >= SinglePrimary150.WorkAreaBounds.Left);
        Assert.True(clamped.Right <= SinglePrimary150.WorkAreaBounds.Right);
        Assert.True(clamped.Top >= SinglePrimary150.WorkAreaBounds.Top);
        Assert.True(clamped.Bottom <= SinglePrimary150.WorkAreaBounds.Bottom);
    }
}
