using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinAnnotationMathTests
{
    private static readonly MonitorInfo Primary100 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        96,
        96,
        IsPrimary: true);

    private static readonly MonitorInfo NegativeLeft150 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-2560, 0, 2560, 1440),
        new PixelRect(-2560, 0, 2560, 1380),
        144,
        144,
        IsPrimary: false);

    [Theory]
    [InlineData(0.4, 1.0, 500, 1000, 250, 700)]
    [InlineData(1.0, 1.0, 400, 300, 123, 217)]
    [InlineData(2.5, 1.0, 200, 150, 88, 99)]
    [InlineData(0.4, 1.5, 600, 1200, 300, 900)]
    [InlineData(1.0, 1.5, 300, 240, 3, 17)]
    [InlineData(2.5, 2.0, 320, 200, 160, 100)]
    public void LogicalAndImagePixel_BidirectionalRoundTrip_MatchesAcrossZoomAndMixedDpi(
        double pinScale,
        double dpiScale,
        int imageWidth,
        int imageHeight,
        int sampleX,
        int sampleY)
    {
        double contentLogicalW = (imageWidth * pinScale) / dpiScale;
        double contentLogicalH = (imageHeight * pinScale) / dpiScale;

        (double scaleX, double scaleY) = PinAnnotationMath.ComputeDisplayScale(contentLogicalW, contentLogicalH, imageWidth, imageHeight);
        (double logicalX, double logicalY) = PinAnnotationMath.ImagePixelToLogical(sampleX, sampleY, scaleX, scaleY);
        PixelPoint roundTripped = PinAnnotationMath.LogicalToImagePixel(logicalX, logicalY, contentLogicalW, contentLogicalH, imageWidth, imageHeight);

        Assert.Equal(new PixelPoint(sampleX, sampleY), roundTripped);
    }

    [Fact]
    public void LogicalToImagePixel_ClampsOutOfRangeAndGuardsInvalidInputs()
    {
        Assert.Equal(new PixelPoint(0, 0), PinAnnotationMath.LogicalToImagePixel(-50, -10, 200, 100, 400, 200));
        Assert.Equal(new PixelPoint(399, 199), PinAnnotationMath.LogicalToImagePixel(250, 150, 200, 100, 400, 200));
        Assert.Equal(new PixelPoint(0, 0), PinAnnotationMath.LogicalToImagePixel(double.NaN, double.NegativeInfinity, 200, 100, 400, 200));
        Assert.Equal(new PixelPoint(399, 199), PinAnnotationMath.LogicalToImagePixel(double.PositiveInfinity, double.PositiveInfinity, 200, 100, 400, 200));
        Assert.Equal(new PixelPoint(0, 0), PinAnnotationMath.LogicalToImagePixel(10, 10, 0, 100, 400, 200));
        Assert.Equal(new PixelPoint(0, 0), PinAnnotationMath.LogicalToImagePixel(10, 10, 200, 100, 0, 200));
        Assert.Equal((1.0, 1.0), PinAnnotationMath.ComputeDisplayScale(0, 100, 400, 200));
    }

    [Fact]
    public void ComputeSelectHitDpiScale_WidensToleranceWhenZoomedOutAndCapsAtMinPinScale()
    {
        Assert.Equal(1.5, PinAnnotationMath.ComputeSelectHitDpiScale(1.5, 1.0), precision: 4);
        Assert.Equal(1.5, PinAnnotationMath.ComputeSelectHitDpiScale(1.5, 2.5), precision: 4);
        Assert.Equal(2.5, PinAnnotationMath.ComputeSelectHitDpiScale(1.0, 0.4), precision: 4);
        Assert.Equal(4.0, PinAnnotationMath.ComputeSelectHitDpiScale(1.0, 0.15), precision: 4);
        Assert.Equal(6.0, PinAnnotationMath.ComputeSelectHitDpiScale(1.5, 0.2), precision: 4);
    }

    [Fact]
    public void ComputeToolbarBounds_PrefersBelowPin_AndClampsHorizontally()
    {
        PixelRect pinBounds = new(200, 120, 400, 300);
        PixelRect toolbar = PinAnnotationMath.ComputeToolbarBounds(pinBounds, 420, 72, Primary100, gapPhysicalPixels: 6);

        Assert.Equal(200, toolbar.Left);
        Assert.Equal(pinBounds.Bottom + 6, toolbar.Top);
        Assert.Equal(420, toolbar.Width);
        Assert.Equal(72, toolbar.Height);
    }

    [Fact]
    public void ComputeToolbarBounds_FlipsAbovePin_WhenBottomSpaceInsufficient()
    {
        PixelRect pinNearBottom = new(300, 720, 400, 300);
        PixelRect toolbar = PinAnnotationMath.ComputeToolbarBounds(pinNearBottom, 420, 72, Primary100, gapPhysicalPixels: 6);

        Assert.Equal(300, toolbar.Left);
        Assert.Equal(pinNearBottom.Top - 6 - 72, toolbar.Top);
    }

    [Fact]
    public void ComputeToolbarBounds_InsetsNearWorkAreaBottom_WhenBothAboveAndBelowInsufficient()
    {
        // 模拟贴近全屏高度的滚动长截图贴图
        PixelRect tallScrollingPin = new(1650, 10, 240, 1020);
        PixelRect toolbar = PinAnnotationMath.ComputeToolbarBounds(tallScrollingPin, 420, 72, Primary100, gapPhysicalPixels: 6);

        Assert.Equal(Primary100.WorkAreaBounds.Right - 420, toolbar.Left);
        Assert.True(toolbar.Top >= Primary100.WorkAreaBounds.Top);
        Assert.True(toolbar.Bottom < Primary100.WorkAreaBounds.Bottom);
        Assert.Equal(Primary100.WorkAreaBounds.Bottom - 72 - 8, toolbar.Top);
    }

    [Fact]
    public void ComputeToolbarBounds_NegativeSecondaryMonitor_ClampsInsideNegativeWorkArea()
    {
        PixelRect secondaryPin = new(-250, 200, 220, 300);
        PixelRect toolbar = PinAnnotationMath.ComputeToolbarBounds(secondaryPin, 500, 80, NegativeLeft150, gapPhysicalPixels: 8);

        Assert.True(toolbar.Left >= NegativeLeft150.WorkAreaBounds.Left);
        Assert.True(toolbar.Right <= NegativeLeft150.WorkAreaBounds.Right);
        Assert.Equal(-500, toolbar.Left);
        Assert.Equal(secondaryPin.Bottom + 8, toolbar.Top);
    }
}
