using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Geometry;

public sealed class DpiScaleMathTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    [InlineData(2.25)]
    [InlineData(2.5)]
    [InlineData(3.0)]
    public void ToLogicalLength_AllCommonScalesAndResolutions_NeverTruncatesShortByOnePixel(double scale)
    {
        for (int physical = 1; physical <= 4096; physical++)
        {
            double logical = DpiScaleMath.ToLogicalLength(physical, scale);

            int floored = (int)Math.Floor(logical * scale);
            int rounded = DpiScaleMath.ToPhysicalPixel(logical, scale);

            Assert.Equal(physical, floored);
            Assert.Equal(physical, rounded);
        }
    }

    [Theory]
    [InlineData(1000, 1.5)]
    [InlineData(1366, 1.5)]
    [InlineData(1600, 1.5)]
    [InlineData(2560, 1.5)]
    [InlineData(3840, 1.5)]
    public void ToLogicalLength_150PercentDpi_StrictlyGreaterThanOrEqualRawDivisionAndExactInPhysicalPixels(
        int physicalLength,
        double scale)
    {
        double raw = physicalLength / scale;
        double adjusted = DpiScaleMath.ToLogicalLength(physicalLength, scale);

        Assert.True(adjusted > raw);
        Assert.Equal(physicalLength, (int)(adjusted * scale));
        Assert.Equal(physicalLength, DpiScaleMath.ToPhysicalPixel(adjusted, scale));
    }

    [Fact]
    public void ToLogicalLength_At150Percent_EliminatesNegativeExactResidualWithBitIncrement()
    {
        // IEEE-754 FMA 精确残差证明：1000.0 / 1.5 的真实值略小于 2000/3，精确乘回 1.5 会严格小于 1000（残差 < 0）
        double raw1000 = 1000.0 / 1.5;
        double rawResidual = Math.FusedMultiplyAdd(raw1000, 1.5, -1000.0);
        Assert.True(rawResidual < 0d);

        // 经过 Math.BitIncrement 修正后，精确残差严格 > 0（不发生少 1px 截断），且往返物理像素保持精确 1000
        double fixed1000 = DpiScaleMath.ToLogicalLength(1000, 1.5);
        double fixedResidual = Math.FusedMultiplyAdd(fixed1000, 1.5, -1000.0);
        Assert.Equal(Math.BitIncrement(raw1000), fixed1000);
        Assert.True(fixedResidual > 0d);
        Assert.Equal(1000, (int)Math.Floor(fixed1000 * 1.5));
        Assert.Equal(1000, DpiScaleMath.ToPhysicalPixel(fixed1000, 1.5));
    }

    [Fact]
    public void ToLocalLogicalRect_NegativeCoordinateSecondaryMonitorAt150Percent_MapsExactly()
    {
        PixelRect monitor = new(-2560, -100, 2560, 1600);
        PixelRect selection = new(-2560, -100, 2560, 1600);

        LogicalRect logical = DpiScaleMath.ToLocalLogicalRect(selection, monitor, scaleX: 1.5, scaleY: 1.5);

        Assert.Equal(0d, logical.X);
        Assert.Equal(0d, logical.Y);
        Assert.Equal(2560, (int)(logical.Width * 1.5));
        Assert.Equal(1600, (int)(logical.Height * 1.5));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ToLogicalLength_InvalidScale_Throws(double scale)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DpiScaleMath.ToLogicalLength(100, scale));
    }
}
