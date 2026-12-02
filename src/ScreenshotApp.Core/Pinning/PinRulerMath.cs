using System.Globalization;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 贴图内像素取色单点采样结果。
/// </summary>
public readonly record struct PinPixelSample(
    int PixelX,
    int PixelY,
    byte R,
    byte G,
    byte B,
    string HexText,
    string RgbText);

/// <summary>
/// 贴图内像素测距结果（SpanWidth / SpanHeight 包含起止像素的真实像素跨度）。
/// </summary>
public readonly record struct PinRulerMeasurement(
    PixelPoint Start,
    PixelPoint End,
    int DeltaX,
    int DeltaY,
    int SpanWidth,
    int SpanHeight,
    double DiagonalLength);

/// <summary>
/// 贴图内像素测距与 BGRA32 取色纯 Core 数学工具（零 WPF / Win32 依赖）。
/// </summary>
public static class PinRulerMath
{
    /// <summary>
    /// 按严格 BGRA32 字节序采样原图指定像素坐标的颜色值；越界安全返回 false。
    /// </summary>
    public static bool TrySamplePixel(CapturedImage? image, int pixelX, int pixelY, out PinPixelSample sample)
    {
        if (image is null ||
            pixelX < 0 || pixelX >= image.Width ||
            pixelY < 0 || pixelY >= image.Height)
        {
            sample = default;
            return false;
        }

        long offsetLong = ((long)pixelY * image.Stride) + ((long)pixelX * 4L);
        ReadOnlySpan<byte> bytes = image.GetPixelBytes();
        if (offsetLong < 0 || offsetLong + 2 >= bytes.Length)
        {
            sample = default;
            return false;
        }

        int offset = (int)offsetLong;
        byte b = bytes[offset];
        byte g = bytes[offset + 1];
        byte r = bytes[offset + 2];

        string hex = SelectionSessionState.FormatColor(r, g, b, ColorFormatMode.Hex);
        string rgb = SelectionSessionState.FormatColor(r, g, b, ColorFormatMode.Rgb);
        sample = new PinPixelSample(pixelX, pixelY, r, g, b, hex, rgb);
        return true;
    }

    /// <summary>
    /// 计算起止像素点之间的真实像素跨度（含两端）、坐标差与欧氏斜距。
    /// </summary>
    public static PinRulerMeasurement ComputeMeasurement(PixelPoint start, PixelPoint end)
    {
        int deltaX = Math.Abs(end.X - start.X);
        int deltaY = Math.Abs(end.Y - start.Y);
        int spanWidth = deltaX + 1;
        int spanHeight = deltaY + 1;
        double diagonal = Math.Sqrt(((double)deltaX * deltaX) + ((double)deltaY * deltaY));

        return new PinRulerMeasurement(
            start,
            end,
            deltaX,
            deltaY,
            spanWidth,
            spanHeight,
            diagonal);
    }

    public static string FormatColorValue(PinPixelSample sample, ColorFormatMode mode)
    {
        return mode == ColorFormatMode.Hex ? sample.HexText : sample.RgbText;
    }

    public static string FormatMeasurementBadge(PinRulerMeasurement measurement)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} × {1} px · Δ({2}, {3}) · D {4:F1}",
            measurement.SpanWidth,
            measurement.SpanHeight,
            measurement.DeltaX,
            measurement.DeltaY,
            measurement.DiagonalLength);
    }

    /// <summary>
    /// 将贴图内容区逻辑坐标按像素格 [k * scale, (k + 1) * scale) 向下取整映射到原图像素索引，
    /// 避免在放大倍率与非整数 DPI 下落在像素中心或右下内侧时错位偏移到相邻像素。
    /// </summary>
    public static PixelPoint LogicalToPixelCell(
        double logicalX,
        double logicalY,
        double contentLogicalWidth,
        double contentLogicalHeight,
        int imageWidth,
        int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 ||
            !double.IsFinite(contentLogicalWidth) || contentLogicalWidth <= 0d ||
            !double.IsFinite(contentLogicalHeight) || contentLogicalHeight <= 0d)
        {
            return new PixelPoint(0, 0);
        }

        int px = ConvertAxisToPixelCell(logicalX, contentLogicalWidth, imageWidth);
        int py = ConvertAxisToPixelCell(logicalY, contentLogicalHeight, imageHeight);
        return new PixelPoint(px, py);
    }

    private static int ConvertAxisToPixelCell(double logicalCoord, double contentLogicalLength, int imageLength)
    {
        int maxIndex = imageLength - 1;
        if (double.IsNaN(logicalCoord) || double.IsNegativeInfinity(logicalCoord))
        {
            return 0;
        }

        if (double.IsPositiveInfinity(logicalCoord))
        {
            return maxIndex;
        }

        double scaled = (logicalCoord / contentLogicalLength) * imageLength;
        if (scaled <= 0d)
        {
            return 0;
        }

        if (scaled >= imageLength)
        {
            return maxIndex;
        }

        return Math.Clamp((int)Math.Floor(scaled), 0, maxIndex);
    }
}
