using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Stitching;

public sealed class ScrollOverlayPlacementMathTests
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
    public void ComputeOuterFrameBounds_ExpandsStrictlyOutsideSelectionIncludingNegativeCoordinates()
    {
        PixelRect selection = new(-1400, 320, 600, 480);
        PixelRect outer = ScrollOverlayPlacementMath.ComputeOuterFrameBounds(selection, borderThicknessPhysical: 3);

        Assert.Equal(-1403, outer.Left);
        Assert.Equal(317, outer.Top);
        Assert.Equal(-797, outer.Right);
        Assert.Equal(803, outer.Bottom);
        Assert.Equal(606, outer.Width);
        Assert.Equal(486, outer.Height);

        Assert.Throws<ArgumentOutOfRangeException>(() => ScrollOverlayPlacementMath.ComputeOuterFrameBounds(PixelRect.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScrollOverlayPlacementMath.ComputeOuterFrameBounds(selection, borderThicknessPhysical: 0));
    }

    [Fact]
    public void ComputeControlPanelPlacement_NormalSelection_PlacesRightOfOuterFrameWithoutOverlap()
    {
        PixelRect selection = new(400, 220, 900, 700);
        ScrollPanelPlacementResult result = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            selection,
            panelPhysicalWidth: 360,
            panelPhysicalHeight: 420,
            [Primary150]);

        Assert.Equal(ScrollPanelDockSide.Right, result.DockSide);
        Assert.False(result.OverlapsSelection);
        Assert.Equal(Primary150, result.TargetMonitor);
        Assert.False(ScrollOverlayPlacementMath.Intersects(result.PanelPhysicalBounds, selection));
        Assert.True(result.PanelPhysicalBounds.Left >= selection.Right + 3);
        Assert.True(result.PanelPhysicalBounds.Right <= Primary150.WorkAreaBounds.Right);
        Assert.True(result.PanelPhysicalBounds.Bottom <= Primary150.WorkAreaBounds.Bottom);
    }

    [Fact]
    public void ComputeControlPanelPlacement_EdgeHuggingSelections_FlipsLeftBottomAndTopStrictlyOutside()
    {
        // 贴右边 -> 自动翻到左侧
        PixelRect rightEdgeSel = new(1800, 200, 750, 800);
        ScrollPanelPlacementResult leftResult = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            rightEdgeSel, 360, 420, [Primary150]);
        Assert.Equal(ScrollPanelDockSide.Left, leftResult.DockSide);
        Assert.False(leftResult.OverlapsSelection);
        Assert.True(leftResult.PanelPhysicalBounds.Right <= rightEdgeSel.Left - 3);

        // 左右两侧均不足 -> 翻到下方
        PixelRect wideUpperSel = new(120, 80, 2320, 820);
        ScrollPanelPlacementResult bottomResult = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            wideUpperSel, 360, 420, [Primary150]);
        Assert.Equal(ScrollPanelDockSide.Bottom, bottomResult.DockSide);
        Assert.False(bottomResult.OverlapsSelection);
        Assert.True(bottomResult.PanelPhysicalBounds.Top >= wideUpperSel.Bottom + 3);
        Assert.True(bottomResult.PanelPhysicalBounds.Bottom <= Primary150.WorkAreaBounds.Bottom);

        // 左右与下方均不足 -> 翻到上方
        PixelRect wideLowerSel = new(120, 620, 2320, 880);
        ScrollPanelPlacementResult topResult = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            wideLowerSel, 360, 420, [Primary150]);
        Assert.Equal(ScrollPanelDockSide.Top, topResult.DockSide);
        Assert.False(topResult.OverlapsSelection);
        Assert.True(topResult.PanelPhysicalBounds.Bottom <= wideLowerSel.Top - 3);
        Assert.True(topResult.PanelPhysicalBounds.Top >= Primary150.WorkAreaBounds.Top);
    }

    [Fact]
    public void ComputeControlPanelPlacement_NegativeSecondaryAndMultiMonitorFullscreen_AvoidsSelection()
    {
        // 负坐标副屏内普通选区
        PixelRect secSel = new(-1700, 280, 800, 620);
        ScrollPanelPlacementResult secResult = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            secSel, 260, 300, [Primary150, LeftSecondary100]);
        Assert.Equal(LeftSecondary100, secResult.TargetMonitor);
        Assert.False(secResult.OverlapsSelection);
        Assert.True(secResult.PanelPhysicalBounds.Left >= LeftSecondary100.WorkAreaBounds.Left);
        Assert.True(secResult.PanelPhysicalBounds.Right <= LeftSecondary100.WorkAreaBounds.Right);
        Assert.True(secResult.PanelPhysicalBounds.Bottom <= LeftSecondary100.WorkAreaBounds.Bottom);

        // 主屏近全屏选区 -> 有副屏时自动迁往邻屏实现零遮挡
        PixelRect fullPrimarySel = new(0, 0, 2560, 1528);
        ScrollPanelPlacementResult adjacentResult = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            fullPrimarySel, 320, 360, [Primary150, LeftSecondary100]);
        Assert.Equal(ScrollPanelDockSide.AdjacentMonitor, adjacentResult.DockSide);
        Assert.Equal(LeftSecondary100, adjacentResult.TargetMonitor);
        Assert.False(adjacentResult.OverlapsSelection);
        Assert.False(ScrollOverlayPlacementMath.Intersects(adjacentResult.PanelPhysicalBounds, fullPrimarySel));

        // 单屏近全屏选区 -> 回退至工作区内且明确标记 OverlapsSelection=true
        ScrollPanelPlacementResult singleFull = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            fullPrimarySel, 320, 360, [Primary150]);
        Assert.Equal(ScrollPanelDockSide.FallbackInside, singleFull.DockSide);
        Assert.True(singleFull.OverlapsSelection);
        Assert.True(singleFull.PanelPhysicalBounds.Right <= Primary150.WorkAreaBounds.Right);
        Assert.True(singleFull.PanelPhysicalBounds.Bottom <= Primary150.WorkAreaBounds.Bottom);
    }

    [Fact]
    public void ComputeSafeAutoScrollCursorPoint_AndClampPanelToMonitors_HandleNegativeAndMultiMonitor()
    {
        PixelRect sel = new(-1200, 300, 600, 500);
        (int cx, int cy) = ScrollOverlayPlacementMath.ComputeSafeAutoScrollCursorPoint(sel, [Primary150, LeftSecondary100]);
        Assert.InRange(cx, sel.Left, sel.Right - 1);
        Assert.InRange(cy, sel.Top, sel.Bottom - 1);
        Assert.True(cx < sel.Left + (sel.Width / 2));

        PixelRect offScreenDrag = new(-2500, 1800, 260, 300);
        PixelRect clamped = ScrollOverlayPlacementMath.ClampPanelToMonitors(offScreenDrag, [Primary150, LeftSecondary100]);
        Assert.True(clamped.Left >= LeftSecondary100.WorkAreaBounds.Left);
        Assert.True(clamped.Bottom <= LeftSecondary100.WorkAreaBounds.Bottom);
    }

    [Fact]
    public void ScrollStitchSession_RenderPreviewThumbnail_TallImageRendersFullWidthTailPreview()
    {
        CapturedImage page = SyntheticScrollPageBuilder.CreateRichDocument(width: 400, totalHeight: 1800);
        ScrollStitchSession session = new();

        for (int offset = 0; offset <= 1400; offset += 200)
        {
            CapturedImage frame = SyntheticScrollPageBuilder.SliceViewport(page, offset, viewportHeight: 400);
            _ = session.AppendFrame(frame);
        }

        Assert.Equal(1800, session.TotalHeight);
        ThumbnailData? tail = session.RenderPreviewThumbnail(maxWidth: 200, maxHeight: 160);
        Assert.NotNull(tail);
        Assert.Equal(200, tail.Width);
        Assert.Equal(160, tail.Height);
        Assert.True(tail.PngBytes.Length > 0);
    }
}
