using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinRulerMathTests
{
    [Fact]
    public void TrySamplePixel_ReadsBgra32OrderAccuratelyAndRespectsStride()
    {
        // 构造含额外行对齐填充的 3x2 图像（stride = 16 > 3 * 4）
        const int width = 3;
        const int height = 2;
        const int stride = 16;
        byte[] pixels = new byte[stride * height];

        // 像素 (2, 1): R=240 (0xF0), G=128 (0x80), B=16 (0x10) => BGRA 顺序 [0x10, 0x80, 0xF0, 0xFF]
        int offset = (1 * stride) + (2 * 4);
        pixels[offset] = 0x10;
        pixels[offset + 1] = 0x80;
        pixels[offset + 2] = 0xF0;
        pixels[offset + 3] = 0xFF;

        CapturedImage image = new(new PixelRect(0, 0, width, height), width, height, stride, pixels);

        Assert.True(PinRulerMath.TrySamplePixel(image, 2, 1, out PinPixelSample sample));
        Assert.Equal(2, sample.PixelX);
        Assert.Equal(1, sample.PixelY);
        Assert.Equal((byte)240, sample.R);
        Assert.Equal((byte)128, sample.G);
        Assert.Equal((byte)16, sample.B);
        Assert.Equal("#F08010", sample.HexText);
        Assert.Equal("RGB(240, 128, 16)", sample.RgbText);
        Assert.Equal("#F08010", PinRulerMath.FormatColorValue(sample, ColorFormatMode.Hex));
        Assert.Equal("RGB(240, 128, 16)", PinRulerMath.FormatColorValue(sample, ColorFormatMode.Rgb));
    }

    [Fact]
    public void TrySamplePixel_ReturnsFalseForNullOrOutOfBoundsCoordinates()
    {
        byte[] pixels = new byte[4 * 4 * 4];
        CapturedImage image = new(new PixelRect(0, 0, 4, 4), 4, 4, 16, pixels);

        Assert.False(PinRulerMath.TrySamplePixel(null, 0, 0, out _));
        Assert.False(PinRulerMath.TrySamplePixel(image, -1, 0, out _));
        Assert.False(PinRulerMath.TrySamplePixel(image, 0, -1, out _));
        Assert.False(PinRulerMath.TrySamplePixel(image, 4, 0, out _));
        Assert.False(PinRulerMath.TrySamplePixel(image, 0, 4, out _));
    }

    [Fact]
    public void ComputeMeasurement_ComputesSingleHorizontalVerticalAndDiagonalSpans()
    {
        PinRulerMeasurement single = PinRulerMath.ComputeMeasurement(new PixelPoint(5, 8), new PixelPoint(5, 8));
        Assert.Equal(0, single.DeltaX);
        Assert.Equal(0, single.DeltaY);
        Assert.Equal(1, single.SpanWidth);
        Assert.Equal(1, single.SpanHeight);
        Assert.Equal(0.0, single.DiagonalLength, precision: 6);

        PinRulerMeasurement horizontal = PinRulerMath.ComputeMeasurement(new PixelPoint(10, 5), new PixelPoint(19, 5));
        Assert.Equal(9, horizontal.DeltaX);
        Assert.Equal(0, horizontal.DeltaY);
        Assert.Equal(10, horizontal.SpanWidth);
        Assert.Equal(1, horizontal.SpanHeight);
        Assert.Equal(9.0, horizontal.DiagonalLength, precision: 6);

        PinRulerMeasurement vertical = PinRulerMath.ComputeMeasurement(new PixelPoint(4, 20), new PixelPoint(4, 10));
        Assert.Equal(0, vertical.DeltaX);
        Assert.Equal(10, vertical.DeltaY);
        Assert.Equal(1, vertical.SpanWidth);
        Assert.Equal(11, vertical.SpanHeight);
        Assert.Equal(10.0, vertical.DiagonalLength, precision: 6);

        // 反向斜向 3-4-5 勾股验证
        PinRulerMeasurement diagonal = PinRulerMath.ComputeMeasurement(new PixelPoint(8, 10), new PixelPoint(5, 6));
        Assert.Equal(3, diagonal.DeltaX);
        Assert.Equal(4, diagonal.DeltaY);
        Assert.Equal(4, diagonal.SpanWidth);
        Assert.Equal(5, diagonal.SpanHeight);
        Assert.Equal(5.0, diagonal.DiagonalLength, precision: 6);
        Assert.Equal("4 × 5 px · Δ(3, 4) · D 5.0", PinRulerMath.FormatMeasurementBadge(diagonal));
    }

    [Fact]
    public void LogicalToPixelCell_FloorsWithinPixelCellAcrossZoomAndFractionalDpiAndClampsEdges()
    {
        // 400% 缩放：100x80 原图 -> 400x320 逻辑画布，每像素占 [4k, 4k+4)
        Assert.Equal(new PixelPoint(10, 5), PinRulerMath.LogicalToPixelCell(40.0, 20.0, 400.0, 320.0, 100, 80));
        Assert.Equal(new PixelPoint(10, 5), PinRulerMath.LogicalToPixelCell(42.0, 22.0, 400.0, 320.0, 100, 80));
        Assert.Equal(new PixelPoint(10, 5), PinRulerMath.LogicalToPixelCell(43.96, 23.96, 400.0, 320.0, 100, 80));
        Assert.Equal(new PixelPoint(11, 6), PinRulerMath.LogicalToPixelCell(44.0, 24.0, 400.0, 320.0, 100, 80));

        // 150% DPI 100% 缩放：像素中心 (k + 0.5) / 1.5 不应因 Round 进位到 k + 1
        double logicalW = 100.0 / 1.5;
        double logicalH = 80.0 / 1.5;
        Assert.Equal(new PixelPoint(10, 5), PinRulerMath.LogicalToPixelCell(10.5 / 1.5, 5.5 / 1.5, logicalW, logicalH, 100, 80));
        Assert.Equal(new PixelPoint(10, 5), PinRulerMath.LogicalToPixelCell(10.9 / 1.5, 5.9 / 1.5, logicalW, logicalH, 100, 80));

        // 越界与非有限值安全夹紧
        Assert.Equal(new PixelPoint(0, 0), PinRulerMath.LogicalToPixelCell(-5.0, double.NaN, 400.0, 320.0, 100, 80));
        Assert.Equal(new PixelPoint(99, 79), PinRulerMath.LogicalToPixelCell(400.0, double.PositiveInfinity, 400.0, 320.0, 100, 80));
        Assert.Equal(new PixelPoint(0, 0), PinRulerMath.LogicalToPixelCell(double.NegativeInfinity, 10.0, 0.0, 320.0, 100, 80));
    }
}
