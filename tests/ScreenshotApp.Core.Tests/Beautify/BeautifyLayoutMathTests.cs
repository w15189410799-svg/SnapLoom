using ScreenshotApp.Core.Beautify;
using Xunit;

namespace ScreenshotApp.Core.Tests.Beautify;

public sealed class BeautifyLayoutMathTests
{
    [Theory]
    [InlineData(BeautifyAspectRatio.Ratio16x9, 16.0 / 9.0)]
    [InlineData(BeautifyAspectRatio.Ratio4x3, 4.0 / 3.0)]
    [InlineData(BeautifyAspectRatio.Ratio1x1, 1.0)]
    public void ComputeLayout_FixedAspectRatios_MatchTargetRatioAndCenterCard(
        BeautifyAspectRatio ratio,
        double expectedRatio)
    {
        BeautifyOptions options = BeautifyOptions.Default with
        {
            AspectRatio = ratio,
            Padding = BeautifyPaddingPreset.Balanced
        };

        BeautifyLayoutResult layout = BeautifyLayoutMath.ComputeLayout(640, 400, options);

        Assert.Equal(1.0, layout.ContentScale);
        Assert.Equal(640, layout.ImageRect.Width);
        Assert.Equal(400, layout.ImageRect.Height);
        double actualRatio = (double)layout.CanvasWidth / layout.CanvasHeight;
        Assert.InRange(Math.Abs(actualRatio - expectedRatio), 0.0, 0.01);

        int leftMargin = layout.CardRect.Left;
        int rightMargin = layout.CanvasWidth - layout.CardRect.Right;
        int topMargin = layout.CardRect.Top;
        int bottomMargin = layout.CanvasHeight - layout.CardRect.Bottom;
        Assert.InRange(Math.Abs(leftMargin - rightMargin), 0, 1);
        Assert.InRange(Math.Abs(topMargin - bottomMargin), 0, 1);
    }

    [Fact]
    public void ComputeLayout_PaddingPresets_StrictlyIncreaseCanvasSize()
    {
        BeautifyLayoutResult none = BeautifyLayoutMath.ComputeLayout(
            800, 500, BeautifyOptions.Default with { Padding = BeautifyPaddingPreset.None });
        BeautifyLayoutResult compact = BeautifyLayoutMath.ComputeLayout(
            800, 500, BeautifyOptions.Default with { Padding = BeautifyPaddingPreset.Compact });
        BeautifyLayoutResult balanced = BeautifyLayoutMath.ComputeLayout(
            800, 500, BeautifyOptions.Default with { Padding = BeautifyPaddingPreset.Balanced });
        BeautifyLayoutResult spacious = BeautifyLayoutMath.ComputeLayout(
            800, 500, BeautifyOptions.Default with { Padding = BeautifyPaddingPreset.Spacious });

        Assert.Equal(0, none.PaddingPixels);
        Assert.Equal(800, none.CanvasWidth);
        Assert.Equal(500, none.CanvasHeight);
        Assert.True(none.PaddingPixels < compact.PaddingPixels);
        Assert.True(compact.PaddingPixels < balanced.PaddingPixels);
        Assert.True(balanced.PaddingPixels < spacious.PaddingPixels);
        Assert.Equal(800 + (balanced.PaddingPixels * 2), balanced.CanvasWidth);
        Assert.Equal(500 + (balanced.PaddingPixels * 2), balanced.CanvasHeight);
    }

    [Fact]
    public void ComputeLayout_WindowChromeMacDots_ReservesAdaptiveHeaderWithin28To38Pixels()
    {
        BeautifyLayoutResult withoutChrome = BeautifyLayoutMath.ComputeLayout(
            800, 600, BeautifyOptions.Default with { WindowChrome = BeautifyWindowChromeStyle.None });
        BeautifyLayoutResult smallWithChrome = BeautifyLayoutMath.ComputeLayout(
            200, 160, BeautifyOptions.Default with { WindowChrome = BeautifyWindowChromeStyle.MacDots });
        BeautifyLayoutResult largeWithChrome = BeautifyLayoutMath.ComputeLayout(
            1600, 1200, BeautifyOptions.Default with { WindowChrome = BeautifyWindowChromeStyle.MacDots });

        Assert.Equal(0, withoutChrome.ChromeHeaderHeight);
        Assert.Equal(withoutChrome.CardRect, withoutChrome.ImageRect);

        Assert.InRange(smallWithChrome.ChromeHeaderHeight, 28, 38);
        Assert.InRange(largeWithChrome.ChromeHeaderHeight, 28, 38);
        Assert.Equal(largeWithChrome.CardRect.Top + largeWithChrome.ChromeHeaderHeight, largeWithChrome.ImageRect.Top);
        Assert.Equal(1200 + largeWithChrome.ChromeHeaderHeight, largeWithChrome.CardRect.Height);
    }

    [Theory]
    [InlineData(1200, 18000, BeautifyAspectRatio.Ratio16x9, 16.0 / 9.0)]
    [InlineData(1200, 18000, BeautifyAspectRatio.Ratio4x3, 4.0 / 3.0)]
    [InlineData(1200, 18000, BeautifyAspectRatio.Ratio1x1, 1.0)]
    [InlineData(9600, 6400, BeautifyAspectRatio.Auto, 0.0)]
    public void ComputeLayout_OversizedOrLongScrollingImage_ScalesSafelyWithinOomLimits(
        int sourceWidth,
        int sourceHeight,
        BeautifyAspectRatio aspectRatio,
        double expectedRatio)
    {
        BeautifyOptions options = BeautifyOptions.Default with
        {
            AspectRatio = aspectRatio,
            Padding = BeautifyPaddingPreset.Spacious,
            WindowChrome = BeautifyWindowChromeStyle.MacDots
        };

        BeautifyLayoutResult layout = BeautifyLayoutMath.ComputeLayout(sourceWidth, sourceHeight, options);

        Assert.InRange(layout.CanvasWidth, 1, BeautifyLayoutMath.MaxOutputDimensionPixels);
        Assert.InRange(layout.CanvasHeight, 1, BeautifyLayoutMath.MaxOutputDimensionPixels);
        Assert.True((long)layout.CanvasWidth * layout.CanvasHeight <= BeautifyLayoutMath.MaxOutputTotalPixels);
        Assert.True(layout.ContentScale > 0.0 && layout.ContentScale < 1.0);
        Assert.True(layout.CardRect.Left >= 0 && layout.CardRect.Top >= 0);
        Assert.True(layout.CardRect.Right <= layout.CanvasWidth && layout.CardRect.Bottom <= layout.CanvasHeight);

        if (expectedRatio > 0.0)
        {
            double actualRatio = (double)layout.CanvasWidth / layout.CanvasHeight;
            Assert.InRange(Math.Abs(actualRatio - expectedRatio), 0.0, 0.015);
        }
    }

    [Fact]
    public void ComputeLayout_CornerRadiusAndInvalidInputs_AreClampedAndValidated()
    {
        BeautifyLayoutResult tiny = BeautifyLayoutMath.ComputeLayout(
            12, 10, BeautifyOptions.Default with { CornerRadius = BeautifyCornerRadiusPreset.Large });
        Assert.Equal(5, tiny.CornerRadiusPixels);

        BeautifyOptions invalid = new()
        {
            Background = (BeautifyBackgroundPreset)999,
            Padding = (BeautifyPaddingPreset)999,
            CornerRadius = (BeautifyCornerRadiusPreset)999,
            Shadow = (BeautifyShadowPreset)999,
            AspectRatio = (BeautifyAspectRatio)999,
            WindowChrome = (BeautifyWindowChromeStyle)999
        };
        Assert.Equal(BeautifyOptions.Default, invalid.Normalize());

        Assert.Throws<ArgumentOutOfRangeException>(() => BeautifyLayoutMath.ComputeLayout(0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => BeautifyLayoutMath.ComputeLayout(100, -5));
    }
}
