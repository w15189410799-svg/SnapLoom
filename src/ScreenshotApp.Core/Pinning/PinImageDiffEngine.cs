using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 双贴图像素差异热力图计算结果。
/// </summary>
public sealed record PinImageDiffResult(
    CapturedImage HeatmapImage,
    long TotalPixels,
    long ChangedPixels,
    double DiffPercentage,
    PixelRect ChangedBounds,
    bool SameDimensions,
    int Tolerance);

/// <summary>
/// 纯 Core 双贴图像素对比与高清合成引擎（BGRA32 零分配单遍扫描，零 WPF / Win32 依赖）：
/// - 统一以左上角 (0, 0) 对齐，输出画布尺寸为 Max(A.Width, B.Width) × Max(A.Height, B.Height)；
/// - ComputeDiff：生成差异热力图并精确统计差异像素数、差异百分比与差异包围盒；
/// - RenderSplitCurtain：生成原分辨率高清卷帘合成图（支持左右/上下与高对比度分割线）；
/// - RenderOnionSkin：生成原分辨率高清线性叠透合成图。
/// </summary>
public static partial class PinImageDiffEngine
{
    private const byte BackdropR = 0x12;
    private const byte BackdropG = 0x16;
    private const byte BackdropB = 0x1C;

    private const byte OverflowStripeAR = 0xEC;
    private const byte OverflowStripeAG = 0x48;
    private const byte OverflowStripeAB = 0x99;

    private const byte OverflowStripeBR = 0xA8;
    private const byte OverflowStripeBG = 0x55;
    private const byte OverflowStripeBB = 0xF7;

    public static PinImageDiffResult ComputeDiff(CapturedImage imageA, CapturedImage imageB, int tolerance = 0)
    {
        byte[] output = AllocateAlignedOutputBuffer(imageA, imageB, out int width, out int height, out int stride);
        int clampedTolerance = PinCompareMath.ClampDiffTolerance(tolerance);

        ReadOnlySpan<byte> spanA = imageA.GetPixelBytes();
        ReadOnlySpan<byte> spanB = imageB.GetPixelBytes();
        Span<byte> dst = output.AsSpan();

        int aW = imageA.Width;
        int aH = imageA.Height;
        int aStride = imageA.Stride;
        int bW = imageB.Width;
        int bH = imageB.Height;
        int bStride = imageB.Stride;

        long changedPixels = 0;
        int minX = int.MaxValue;
        int minY = int.MaxValue;
        int maxX = -1;
        int maxY = -1;

        for (int y = 0; y < height; y++)
        {
            bool inAY = y < aH;
            bool inBY = y < bH;
            int aRowOffset = inAY ? y * aStride : 0;
            int bRowOffset = inBY ? y * bStride : 0;
            int dstRowOffset = y * stride;

            for (int x = 0; x < width; x++)
            {
                bool hasA = inAY && x < aW;
                bool hasB = inBY && x < bW;
                int dstOffset = dstRowOffset + (x * 4);

                if (hasA && hasB)
                {
                    int aOff = aRowOffset + (x * 4);
                    int bOff = bRowOffset + (x * 4);
                    byte bA = spanA[aOff];
                    byte gA = spanA[aOff + 1];
                    byte rA = spanA[aOff + 2];

                    int deltaB = Math.Abs(bA - spanB[bOff]);
                    int deltaG = Math.Abs(gA - spanB[bOff + 1]);
                    int deltaR = Math.Abs(rA - spanB[bOff + 2]);
                    int maxDelta = Math.Max(deltaB, Math.Max(deltaG, deltaR));

                    if (maxDelta <= clampedTolerance)
                    {
                        dst[dstOffset] = (byte)(((bA * 35) + (BackdropB * 65) + 50) / 100);
                        dst[dstOffset + 1] = (byte)(((gA * 35) + (BackdropG * 65) + 50) / 100);
                        dst[dstOffset + 2] = (byte)(((rA * 35) + (BackdropR * 65) + 50) / 100);
                        dst[dstOffset + 3] = 255;
                    }
                    else
                    {
                        changedPixels++;
                        UpdateBounds(x, y, ref minX, ref minY, ref maxX, ref maxY);
                        WriteHeatColor(dst, dstOffset, maxDelta);
                    }
                }
                else if (hasA || hasB)
                {
                    changedPixels++;
                    UpdateBounds(x, y, ref minX, ref minY, ref maxX, ref maxY);
                    ReadOnlySpan<byte> src = hasA ? spanA : spanB;
                    int srcOff = (hasA ? aRowOffset : bRowOffset) + (x * 4);
                    WriteOverflowColor(dst, dstOffset, src[srcOff], src[srcOff + 1], src[srcOff + 2], x, y);
                }
                else
                {
                    WriteBackdropPixel(dst, dstOffset);
                }
            }
        }

        long totalPixels = (long)width * height;
        double diffPct = totalPixels > 0
            ? Math.Clamp(((double)changedPixels * 100.0) / totalPixels, 0.0, 100.0)
            : 0.0;
        PixelRect changedBounds = changedPixels > 0
            ? new PixelRect(minX, minY, (maxX - minX) + 1, (maxY - minY) + 1)
            : PixelRect.Empty;
        bool sameDimensions = aW == bW && aH == bH;

        CapturedImage heatmap = new(new PixelRect(0, 0, width, height), width, height, stride, output);
        return new PinImageDiffResult(
            heatmap,
            totalPixels,
            changedPixels,
            diffPct,
            changedBounds,
            sameDimensions,
            clampedTolerance);
    }

    private static byte[] AllocateAlignedOutputBuffer(
        CapturedImage imageA,
        CapturedImage imageB,
        out int width,
        out int height,
        out int stride)
    {
        ArgumentNullException.ThrowIfNull(imageA);
        ArgumentNullException.ThrowIfNull(imageB);

        width = Math.Max(imageA.Width, imageB.Width);
        height = Math.Max(imageA.Height, imageB.Height);
        long stride64 = (long)width * 4L;
        long totalBytes64 = stride64 * height;

        if (stride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(imageA),
                $"Aligned compare canvas ({width}x{height}) exceeds maximum supported BGRA32 buffer size.");
        }

        stride = (int)stride64;
        return new byte[(int)totalBytes64];
    }

    private static void WriteHeatColor(Span<byte> dst, int dstOffset, int maxDelta)
    {
        byte r;
        byte g;
        byte b;

        if (maxDelta <= 48)
        {
            double t = maxDelta / 48.0;
            r = LerpByte(250, 249, t);
            g = LerpByte(204, 115, t);
            b = LerpByte(21, 22, t);
        }
        else if (maxDelta <= 128)
        {
            double t = (maxDelta - 48) / 80.0;
            r = LerpByte(249, 239, t);
            g = LerpByte(115, 68, t);
            b = LerpByte(22, 68, t);
        }
        else
        {
            double t = Math.Min(1.0, (maxDelta - 128) / 127.0);
            r = LerpByte(239, 236, t);
            g = LerpByte(68, 72, t);
            b = LerpByte(68, 153, t);
        }

        dst[dstOffset] = b;
        dst[dstOffset + 1] = g;
        dst[dstOffset + 2] = r;
        dst[dstOffset + 3] = 255;
    }

    private static void WriteOverflowColor(Span<byte> dst, int dstOffset, byte srcB, byte srcG, byte srcR, int x, int y)
    {
        bool stripe = ((x + y) & 4) == 0;
        byte accentR = stripe ? OverflowStripeAR : OverflowStripeBR;
        byte accentG = stripe ? OverflowStripeAG : OverflowStripeBG;
        byte accentB = stripe ? OverflowStripeAB : OverflowStripeBB;

        dst[dstOffset] = (byte)(((srcB * 25) + (accentB * 75) + 50) / 100);
        dst[dstOffset + 1] = (byte)(((srcG * 25) + (accentG * 75) + 50) / 100);
        dst[dstOffset + 2] = (byte)(((srcR * 25) + (accentR * 75) + 50) / 100);
        dst[dstOffset + 3] = 255;
    }

    private static void WriteBackdropPixel(Span<byte> dst, int dstOffset)
    {
        WriteRgbPixel(dst, dstOffset, BackdropR, BackdropG, BackdropB);
    }

    private static void WriteRgbPixel(Span<byte> dst, int dstOffset, byte r, byte g, byte b)
    {
        dst[dstOffset] = b;
        dst[dstOffset + 1] = g;
        dst[dstOffset + 2] = r;
        dst[dstOffset + 3] = 255;
    }

    private static byte LerpByte(byte from, byte to, double t)
    {
        int value = (int)Math.Round(from + ((to - from) * t), MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(value, 0, 255);
    }

    private static void UpdateBounds(int x, int y, ref int minX, ref int minY, ref int maxX, ref int maxY)
    {
        if (x < minX)
        {
            minX = x;
        }

        if (y < minY)
        {
            minY = y;
        }

        if (x > maxX)
        {
            maxX = x;
        }

        if (y > maxY)
        {
            maxY = y;
        }
    }
}
