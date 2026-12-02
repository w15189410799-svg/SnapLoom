using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinWindowMathTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo NegativeSecondary = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 0, 1920, 1080),
        new PixelRect(-1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void ComputeInPlacePinBounds_ExpandsByBorderSoContentAlignsZeroOffset()
    {
        PixelRect selection = new(-400, 200, 320, 180);
        PinPlacementResult result = PinWindowMath.ComputeInPlacePinBounds(selection, borderPhysicalPixels: 1);

        Assert.Equal(1.0, result.Scale);
        Assert.Equal(new PixelRect(-401, 199, 322, 182), result.WindowPhysicalBounds);
    }

    [Fact]
    public void ComputeClipboardPinBounds_SmallImage_CentersAtCursorAndClampsToWorkArea()
    {
        PinPlacementResult centered = PinWindowMath.ComputeClipboardPinBounds(
            sourceWidth: 300,
            sourceHeight: 200,
            cursorPhysicalX: 1000,
            cursorPhysicalY: 700,
            Primary150,
            borderPhysicalPixels: 1);

        Assert.Equal(1.0, centered.Scale);
        Assert.Equal(new PixelRect(849, 599, 302, 202), centered.WindowPhysicalBounds);

        // 光标贴近负坐标副屏左上角时，必须夹紧到副屏工作区左上边界
        PinPlacementResult clamped = PinWindowMath.ComputeClipboardPinBounds(
            sourceWidth: 300,
            sourceHeight: 200,
            cursorPhysicalX: -1910,
            cursorPhysicalY: 10,
            NegativeSecondary,
            borderPhysicalPixels: 1);

        Assert.Equal(-1920, clamped.WindowPhysicalBounds.Left);
        Assert.Equal(0, clamped.WindowPhysicalBounds.Top);
        Assert.Equal(302, clamped.WindowPhysicalBounds.Width);
        Assert.Equal(202, clamped.WindowPhysicalBounds.Height);
    }

    [Fact]
    public void ComputeClipboardPinBounds_OversizedImage_ScalesDownToFit85PercentWorkArea()
    {
        // 3840x2160 大图贴在 1920x1040 工作区上，必须等比缩小以避免盖满全屏
        PinPlacementResult result = PinWindowMath.ComputeClipboardPinBounds(
            sourceWidth: 3840,
            sourceHeight: 2160,
            cursorPhysicalX: -960,
            cursorPhysicalY: 500,
            NegativeSecondary,
            borderPhysicalPixels: 1);

        Assert.True(result.Scale < 1.0);
        Assert.True(result.WindowPhysicalBounds.Width <= NegativeSecondary.WorkAreaBounds.Width);
        Assert.True(result.WindowPhysicalBounds.Height <= NegativeSecondary.WorkAreaBounds.Height);
        Assert.True(result.WindowPhysicalBounds.Left >= NegativeSecondary.WorkAreaBounds.Left);
        Assert.True(result.WindowPhysicalBounds.Right <= NegativeSecondary.WorkAreaBounds.Right);
    }

    [Fact]
    public void ComputeFittedPinBounds_UltraTallScrollingImage_FitsWorkAreaAndPreservesLowMinScaleOnWheelZoom()
    {
        PinPlacementResult fitted = PinWindowMath.ComputeFittedPinBounds(
            sourceWidth: 1200,
            sourceHeight: 10_000,
            anchorPhysicalX: -960,
            anchorPhysicalY: 500,
            NegativeSecondary,
            borderPhysicalPixels: 1);

        Assert.True(fitted.Scale < PinWindowMath.MinScale);
        Assert.True(fitted.Scale >= PinWindowMath.AbsoluteMinScale);
        Assert.True(fitted.WindowPhysicalBounds.Height <= NegativeSecondary.WorkAreaBounds.Height);
        Assert.True(fitted.WindowPhysicalBounds.Left >= NegativeSecondary.WorkAreaBounds.Left);
        Assert.True(fitted.WindowPhysicalBounds.Right <= NegativeSecondary.WorkAreaBounds.Right);

        // 向下滚动缩小时以初始适配倍率为下限，绝不跳升回 0.20
        double afterZoomOut = PinWindowMath.ComputeNextScale(fitted.Scale, wheelSteps: -1, minScale: fitted.Scale);
        Assert.Equal(fitted.Scale, afterZoomOut, precision: 4);

        double afterZoomIn = PinWindowMath.ComputeNextScale(fitted.Scale, wheelSteps: +1, minScale: fitted.Scale);
        Assert.True(afterZoomIn > fitted.Scale);
    }

    [Fact]
    public void ComputeNextScale_SnapsExactlyToOneAndClampsBounds()
    {
        Assert.Equal(1.1, PinWindowMath.ComputeNextScale(1.0, +1), precision: 4);
        Assert.Equal(0.9, PinWindowMath.ComputeNextScale(1.0, -1), precision: 4);

        // 从非 0.1 整数倍率跨过 1.0 时精准吸附回 1.0
        Assert.Equal(1.0, PinWindowMath.ComputeNextScale(0.95, +1));
        Assert.Equal(1.0, PinWindowMath.ComputeNextScale(1.05, -1));

        // 边界夹紧
        Assert.Equal(PinWindowMath.MinScale, PinWindowMath.ComputeNextScale(0.25, -5));
        Assert.Equal(PinWindowMath.MaxScale, PinWindowMath.ComputeNextScale(4.9, +5));
    }

    [Fact]
    public void ComputeZoomedBounds_PreservesAnchorRatioAndMinimumSize()
    {
        PixelRect initial = new(100, 100, 202, 102); // 200x100 内容 + 1px 边
        // 以窗口中心 (201, 151) 为锚点放大 +5 步 (+50% -> 1.5x)
        PinPlacementResult zoomedIn = PinWindowMath.ComputeZoomedBounds(
            initial,
            sourceWidth: 200,
            sourceHeight: 100,
            currentScale: 1.0,
            wheelSteps: +5,
            anchorPhysicalX: 201,
            anchorPhysicalY: 151,
            borderPhysicalPixels: 1);

        Assert.Equal(1.5, zoomedIn.Scale, precision: 4);
        Assert.Equal(302, zoomedIn.WindowPhysicalBounds.Width);
        Assert.Equal(152, zoomedIn.WindowPhysicalBounds.Height);
        // 锚点仍精确位于缩放后的中心
        Assert.Equal(50, zoomedIn.WindowPhysicalBounds.Left);
        Assert.Equal(75, zoomedIn.WindowPhysicalBounds.Top);

        // 极小图缩小到下限不低于 MinContentPixels
        PinPlacementResult tiny = PinWindowMath.ComputeZoomedBounds(
            new PixelRect(0, 0, 22, 22),
            sourceWidth: 20,
            sourceHeight: 20,
            currentScale: 1.0,
            wheelSteps: -10,
            anchorPhysicalX: 10,
            anchorPhysicalY: 10,
            borderPhysicalPixels: 1);

        Assert.Equal(PinWindowMath.MinContentPixels + 2, tiny.WindowPhysicalBounds.Width);
        Assert.Equal(PinWindowMath.MinContentPixels + 2, tiny.WindowPhysicalBounds.Height);
    }

    [Fact]
    public void ComputeBoundsAtScale_ResetsToExactOriginalSizeCenteredAtAnchorAndClampsOutOfRange()
    {
        // 从 1.5x（302x152，中心 201,151）一键恢复 100% -> 202x102，保持中心点不变
        PixelRect zoomed = new(50, 75, 302, 152);
        PinPlacementResult reset = PinWindowMath.ComputeBoundsAtScale(
            zoomed,
            sourceWidth: 200,
            sourceHeight: 100,
            targetScale: 1.0,
            anchorPhysicalX: 201,
            anchorPhysicalY: 151,
            borderPhysicalPixels: 1);

        Assert.Equal(1.0, reset.Scale);
        Assert.Equal(new PixelRect(100, 100, 202, 102), reset.WindowPhysicalBounds);

        // 负坐标屏幕上的缩小图恢复 100% 时依然保持负坐标中心
        PixelRect negativeZoomed = new(-600, 100, 102, 52);
        PinPlacementResult negativeReset = PinWindowMath.ComputeBoundsAtScale(
            negativeZoomed,
            sourceWidth: 200,
            sourceHeight: 100,
            targetScale: 1.0,
            anchorPhysicalX: -549,
            anchorPhysicalY: 126,
            borderPhysicalPixels: 1);

        Assert.Equal(1.0, negativeReset.Scale);
        Assert.Equal(new PixelRect(-650, 75, 202, 102), negativeReset.WindowPhysicalBounds);

        // 超出上下限的目标倍率必须安全夹紧
        PinPlacementResult clampedMax = PinWindowMath.ComputeBoundsAtScale(
            zoomed,
            sourceWidth: 200,
            sourceHeight: 100,
            targetScale: 9.0,
            anchorPhysicalX: 201,
            anchorPhysicalY: 151,
            borderPhysicalPixels: 1);

        Assert.Equal(PinWindowMath.MaxScale, clampedMax.Scale);
    }
}
