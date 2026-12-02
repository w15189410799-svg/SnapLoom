using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 双贴图高清卷帘与线性叠透合成实现（partial class）。
/// </summary>
public static partial class PinImageDiffEngine
{
    private const byte DividerPrimaryR = 0x38;
    private const byte DividerPrimaryG = 0xBD;
    private const byte DividerPrimaryB = 0xF8;

    private const byte DividerOutlineR = 0x0F;
    private const byte DividerOutlineG = 0x17;
    private const byte DividerOutlineB = 0x2A;

    public static CapturedImage RenderSplitCurtain(
        CapturedImage imageA,
        CapturedImage imageB,
        double splitRatio,
        PinCurtainOrientation orientation = PinCurtainOrientation.Vertical,
        bool drawDividerLine = true)
    {
        byte[] output = AllocateAlignedOutputBuffer(imageA, imageB, out int width, out int height, out int stride);
        double clampedRatio = PinCompareMath.ClampSplitRatio(splitRatio);

        ReadOnlySpan<byte> spanA = imageA.GetPixelBytes();
        ReadOnlySpan<byte> spanB = imageB.GetPixelBytes();
        Span<byte> dst = output.AsSpan();

        int aW = imageA.Width;
        int aH = imageA.Height;
        int aStride = imageA.Stride;
        int bW = imageB.Width;
        int bH = imageB.Height;
        int bStride = imageB.Stride;

        bool isVertical = orientation == PinCurtainOrientation.Vertical;
        int splitCoord = isVertical
            ? Math.Clamp((int)Math.Round(width * clampedRatio, MidpointRounding.AwayFromZero), 0, width)
            : Math.Clamp((int)Math.Round(height * clampedRatio, MidpointRounding.AwayFromZero), 0, height);

        for (int y = 0; y < height; y++)
        {
            bool inAY = y < aH;
            bool inBY = y < bH;
            int aRowOffset = inAY ? y * aStride : 0;
            int bRowOffset = inBY ? y * bStride : 0;
            int dstRowOffset = y * stride;

            for (int x = 0; x < width; x++)
            {
                bool takeA = isVertical ? x < splitCoord : y < splitCoord;
                int dstOffset = dstRowOffset + (x * 4);

                if (takeA)
                {
                    if (inAY && x < aW)
                    {
                        int aOff = aRowOffset + (x * 4);
                        dst[dstOffset] = spanA[aOff];
                        dst[dstOffset + 1] = spanA[aOff + 1];
                        dst[dstOffset + 2] = spanA[aOff + 2];
                        dst[dstOffset + 3] = 255;
                    }
                    else
                    {
                        WriteBackdropPixel(dst, dstOffset);
                    }
                }
                else
                {
                    if (inBY && x < bW)
                    {
                        int bOff = bRowOffset + (x * 4);
                        dst[dstOffset] = spanB[bOff];
                        dst[dstOffset + 1] = spanB[bOff + 1];
                        dst[dstOffset + 2] = spanB[bOff + 2];
                        dst[dstOffset + 3] = 255;
                    }
                    else
                    {
                        WriteBackdropPixel(dst, dstOffset);
                    }
                }
            }
        }

        if (drawDividerLine && clampedRatio > 0.0 && clampedRatio < 1.0)
        {
            DrawCurtainDividerLine(dst, width, height, stride, isVertical, splitCoord);
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, output);
    }

    public static CapturedImage RenderOnionSkin(CapturedImage imageA, CapturedImage imageB, double blendAlpha = 0.5)
    {
        byte[] output = AllocateAlignedOutputBuffer(imageA, imageB, out int width, out int height, out int stride);
        double alpha = PinCompareMath.ClampBlendAlpha(blendAlpha);
        double invAlpha = 1.0 - alpha;

        ReadOnlySpan<byte> spanA = imageA.GetPixelBytes();
        ReadOnlySpan<byte> spanB = imageB.GetPixelBytes();
        Span<byte> dst = output.AsSpan();

        int aW = imageA.Width;
        int aH = imageA.Height;
        int aStride = imageA.Stride;
        int bW = imageB.Width;
        int bH = imageB.Height;
        int bStride = imageB.Stride;

        for (int y = 0; y < height; y++)
        {
            bool inAY = y < aH;
            bool inBY = y < bH;
            int aRowOffset = inAY ? y * aStride : 0;
            int bRowOffset = inBY ? y * bStride : 0;
            int dstRowOffset = y * stride;

            for (int x = 0; x < width; x++)
            {
                byte bA = BackdropB;
                byte gA = BackdropG;
                byte rA = BackdropR;
                if (inAY && x < aW)
                {
                    int aOff = aRowOffset + (x * 4);
                    bA = spanA[aOff];
                    gA = spanA[aOff + 1];
                    rA = spanA[aOff + 2];
                }

                byte bB = BackdropB;
                byte gB = BackdropG;
                byte rB = BackdropR;
                if (inBY && x < bW)
                {
                    int bOff = bRowOffset + (x * 4);
                    bB = spanB[bOff];
                    gB = spanB[bOff + 1];
                    rB = spanB[bOff + 2];
                }

                int dstOffset = dstRowOffset + (x * 4);
                dst[dstOffset] = BlendChannel(bA, bB, invAlpha, alpha);
                dst[dstOffset + 1] = BlendChannel(gA, gB, invAlpha, alpha);
                dst[dstOffset + 2] = BlendChannel(rA, rB, invAlpha, alpha);
                dst[dstOffset + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, output);
    }

    private static void DrawCurtainDividerLine(Span<byte> dst, int width, int height, int stride, bool isVertical, int splitCoord)
    {
        if (isVertical)
        {
            int primaryX = Math.Clamp(splitCoord, 0, width - 1);
            int outlineX = primaryX > 0 ? primaryX - 1 : -1;
            for (int y = 0; y < height; y++)
            {
                int row = y * stride;
                if (outlineX >= 0)
                {
                    WriteRgbPixel(dst, row + (outlineX * 4), DividerOutlineR, DividerOutlineG, DividerOutlineB);
                }

                WriteRgbPixel(dst, row + (primaryX * 4), DividerPrimaryR, DividerPrimaryG, DividerPrimaryB);
            }
        }
        else
        {
            int primaryY = Math.Clamp(splitCoord, 0, height - 1);
            int outlineY = primaryY > 0 ? primaryY - 1 : -1;
            int primaryRow = primaryY * stride;
            int outlineRow = outlineY >= 0 ? outlineY * stride : -1;

            for (int x = 0; x < width; x++)
            {
                int col = x * 4;
                if (outlineRow >= 0)
                {
                    WriteRgbPixel(dst, outlineRow + col, DividerOutlineR, DividerOutlineG, DividerOutlineB);
                }

                WriteRgbPixel(dst, primaryRow + col, DividerPrimaryR, DividerPrimaryG, DividerPrimaryB);
            }
        }
    }

    private static byte BlendChannel(byte a, byte b, double invAlpha, double alpha)
    {
        int blended = (int)Math.Round((a * invAlpha) + (b * alpha), MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(blended, 0, 255);
    }
}
