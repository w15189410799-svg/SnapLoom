using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Geometry;

public sealed class ToolbarPlacementMathTests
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
        new PixelRect(-1920, 520, 1920, 1080),
        new PixelRect(-1920, 520, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void ComputePlacement_NormalSelection_PlacesBelowSelectionRightAligned()
    {
        // 150% DPI 下 (300,300,600x450) 对应逻辑 (200,200,400x300)
        PixelRect selection = new(300, 300, 600, 450);
        LogicalRect placement = ToolbarPlacementMath.ComputePlacement(selection, Primary150, 200.0, 36.0);

        Assert.Equal(400.0, placement.X, precision: 3);
        Assert.Equal(508.0, placement.Y, precision: 3);
        Assert.Equal(200.0, placement.Width);
        Assert.Equal(36.0, placement.Height);
    }

    [Fact]
    public void ComputePlacement_NearBottomEdge_FlipsAboveSelection()
    {
        // 选区紧贴屏幕底部，下方放不下工具栏，应自动翻转到选区上方
        PixelRect selection = new(600, 1200, 600, 390);
        LogicalRect placement = ToolbarPlacementMath.ComputePlacement(selection, Primary150, 200.0, 36.0);

        double localTop = 1200 / 1.5;
        Assert.Equal(localTop - 36.0 - ToolbarPlacementMath.DefaultGap, placement.Y, precision: 3);
    }

    [Fact]
    public void ComputePlacement_FullScreenSelection_TucksInsideBottomWithMargin()
    {
        PixelRect fullScreen = Primary150.PhysicalBounds;
        LogicalRect placement = ToolbarPlacementMath.ComputePlacement(fullScreen, Primary150, 220.0, 36.0);

        double canvasHeight = DpiScaleMath.ToLogicalLength(Primary150.PhysicalBounds.Height, Primary150.ScaleY);
        double canvasWidth = DpiScaleMath.ToLogicalLength(Primary150.PhysicalBounds.Width, Primary150.ScaleX);

        Assert.True(placement.X >= ToolbarPlacementMath.DefaultEdgeMargin);
        Assert.True(placement.Right <= canvasWidth - ToolbarPlacementMath.DefaultEdgeMargin + 0.01);
        Assert.True(placement.Y >= ToolbarPlacementMath.DefaultEdgeMargin);
        Assert.True(placement.Bottom <= canvasHeight - ToolbarPlacementMath.DefaultEdgeMargin + 0.01);
    }

    [Fact]
    public void ComputePlacement_NearLeftEdge_ClampsHorizontalToEdgeMargin()
    {
        // 窄选区贴近屏幕最左侧，右对齐会导致 x < 0，必须夹紧到 edgeMargin
        PixelRect narrowLeft = new(6, 300, 60, 150);
        LogicalRect placement = ToolbarPlacementMath.ComputePlacement(narrowLeft, Primary150, 220.0, 36.0);

        Assert.Equal(ToolbarPlacementMath.DefaultEdgeMargin, placement.X, precision: 3);
    }

    [Fact]
    public void SelectToolbarOwnerMonitorIndex_HandlesCrossMonitorAndLShapedVoidFallback()
    {
        MonitorInfo[] monitors = [Primary150, LeftSecondary100];

        // 选区右下角在主屏 -> 首轮直接命中索引 0
        Assert.Equal(0, ToolbarPlacementMath.SelectToolbarOwnerMonitorIndex(new PixelRect(-200, 600, 600, 300), monitors));

        // 选区完全在左副屏 -> 首轮直接命中索引 1
        Assert.Equal(1, ToolbarPlacementMath.SelectToolbarOwnerMonitorIndex(new PixelRect(-800, 700, 400, 200), monitors));

        // 真实 L 形虚空回退测试 1（按交集 Bottom 最靠底优先）：
        // 主屏 (0,0,2560x1600) + 右上方副屏 (2560,0,1920x1080)，虚空区位于 (2560..4480, 1080..1600)。
        // 选区 (2000,500,1200x800) 的右下角锚点 (3199,1299) 明确落在 L 形虚空中，触发回退循环：
        // 主屏交集 Bottom=1300 > 副屏交集 Bottom=1080 -> 必须命中主屏索引 0。
        MonitorInfo rightUpperSecondary = new(
            @"\\.\DISPLAY3",
            new PixelRect(2560, 0, 1920, 1080),
            new PixelRect(2560, 0, 1920, 1040),
            96,
            96,
            IsPrimary: false);
        Assert.Equal(
            0,
            ToolbarPlacementMath.SelectToolbarOwnerMonitorIndex(
                new PixelRect(2000, 500, 1200, 800),
                [Primary150, rightUpperSecondary]));

        // 真实 L 形虚空回退测试 2（交集 Bottom 相等时，按 Right 最靠右优先）：
        // 两块上方显示器 Bottom 均为 600，选区右下角 (1499,899) 落于下方虚空区：
        // MonitorA 交集 Right=1000，MonitorB 交集 Right=1500 -> 必须命中索引 1。
        MonitorInfo leftTop = new(@"\\.\DISPLAY_A", new PixelRect(0, 0, 1000, 600), new PixelRect(0, 0, 1000, 600), 96, 96, true);
        MonitorInfo rightTop = new(@"\\.\DISPLAY_B", new PixelRect(1000, 0, 1000, 600), new PixelRect(1000, 0, 1000, 600), 96, 96, false);
        Assert.Equal(
            1,
            ToolbarPlacementMath.SelectToolbarOwnerMonitorIndex(
                new PixelRect(500, 200, 1000, 700),
                [leftTop, rightTop]));
    }
}
