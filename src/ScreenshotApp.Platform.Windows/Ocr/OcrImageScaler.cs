using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 描述 OCR 输入图像的自适应缩放与紧边同底色填充方案，用于识别后精确反算原始物理像素坐标。
/// </summary>
internal readonly record struct OcrScalePlan(
    int OriginalWidth,
    int OriginalHeight,
    int ScaledWidth,
    int ScaledHeight,
    double ScaleX,
    double ScaleY,
    int PaddingPixels = 0)
{
    public bool NeedsResize => ScaledWidth != OriginalWidth || ScaledHeight != OriginalHeight;

    public int OutputWidth => ScaledWidth + (PaddingPixels * 2);

    public int OutputHeight => ScaledHeight + (PaddingPixels * 2);
}

internal readonly record struct OcrPreparedImage(byte[] GrayPixels, OcrScalePlan Plan);

/// <summary>
/// Windows 离线 OCR 图像的纯托管灰度转换、自适应缩放（超大等比缩小 + 小/中选区 Bilinear 放大）、
/// 紧边同底色 Padding 与精确词框逆映射。全程零 GDI/DIB 句柄分配（LiveDIBs = 0）。
/// </summary>
internal static class OcrImageScaler
{
    private const int TinyDimensionThreshold = 64;
    private const int SmallMaxDimensionThreshold = 520;
    private const int MediumMaxDimensionThreshold = 1400;
    private const double MinEffectiveUpscale = 1.05;

    private const int TightEdgeShortSideThreshold = 300;
    private const int EdgeBandPixels = 8;
    private const int EdgeForegroundContrastThreshold = 48;
    internal const int DefaultTightEdgePaddingPixels = 20;

    public static OcrScalePlan ComputePlan(
        int originalWidth,
        int originalHeight,
        int maxImageDimension,
        int paddingPixels = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(originalWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(originalHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxImageDimension);
        ArgumentOutOfRangeException.ThrowIfNegative(paddingPixels);

        int maxAllowedPad = maxImageDimension <= 2
            ? 0
            : Math.Max(0, (maxImageDimension - Math.Max(1, maxImageDimension / 2)) / 2);
        int effectivePadding = Math.Min(paddingPixels, maxAllowedPad);
        int contentMaxDimension = Math.Max(1, maxImageDimension - (effectivePadding * 2));

        if (originalWidth > contentMaxDimension || originalHeight > contentMaxDimension)
        {
            double downScale = Math.Min(
                (double)contentMaxDimension / originalWidth,
                (double)contentMaxDimension / originalHeight);
            int downW = Math.Clamp((int)Math.Floor(originalWidth * downScale), 1, contentMaxDimension);
            int downH = Math.Clamp((int)Math.Floor(originalHeight * downScale), 1, contentMaxDimension);
            return new OcrScalePlan(
                originalWidth,
                originalHeight,
                downW,
                downH,
                (double)downW / originalWidth,
                (double)downH / originalHeight,
                effectivePadding);
        }

        int minDim = Math.Min(originalWidth, originalHeight);
        int maxDim = Math.Max(originalWidth, originalHeight);
        double targetUpscale = minDim < TinyDimensionThreshold || maxDim < SmallMaxDimensionThreshold
            ? 2.0
            : maxDim < MediumMaxDimensionThreshold
                ? 1.5
                : 1.0;

        if (targetUpscale > 1.0)
        {
            double maxAllowedScale = Math.Min(
                (double)contentMaxDimension / originalWidth,
                (double)contentMaxDimension / originalHeight);
            double effectiveScale = Math.Min(targetUpscale, maxAllowedScale);
            if (effectiveScale >= MinEffectiveUpscale)
            {
                int upW = Math.Clamp(
                    (int)Math.Round(originalWidth * effectiveScale, MidpointRounding.AwayFromZero),
                    1,
                    contentMaxDimension);
                int upH = Math.Clamp(
                    (int)Math.Round(originalHeight * effectiveScale, MidpointRounding.AwayFromZero),
                    1,
                    contentMaxDimension);
                return new OcrScalePlan(
                    originalWidth,
                    originalHeight,
                    upW,
                    upH,
                    (double)upW / originalWidth,
                    (double)upH / originalHeight,
                    effectivePadding);
            }
        }

        return new OcrScalePlan(
            originalWidth,
            originalHeight,
            originalWidth,
            originalHeight,
            1.0,
            1.0,
            effectivePadding);
    }

    public static OcrPreparedImage PrepareGray8ForOcr(
        OcrImageInput input,
        int maxImageDimension,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        byte[] sourceGray = ConvertBgraToGray8(input, cancellationToken);
        bool shouldPad = ShouldApplyTightEdgePadding(sourceGray, input.Width, input.Height, out byte backgroundGray);
        OcrScalePlan plan = ComputePlan(
            input.Width,
            input.Height,
            maxImageDimension,
            shouldPad ? DefaultTightEdgePaddingPixels : 0);

        byte[] processed = ScaleAndPadGray8(sourceGray, plan, backgroundGray, cancellationToken);
        return new OcrPreparedImage(processed, plan);
    }

    public static byte[] ConvertAndScaleToGray8(
        OcrImageInput input,
        OcrScalePlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        byte[] sourceGray = ConvertBgraToGray8(input, cancellationToken);
        byte backgroundGray = plan.PaddingPixels > 0
            ? ComputeCornerBackgroundMedian(sourceGray, plan.OriginalWidth, plan.OriginalHeight)
            : (byte)0;

        return ScaleAndPadGray8(sourceGray, plan, backgroundGray, cancellationToken);
    }

    /// <summary>
    /// 紧边同底色 Padding 触发判定：短边小于 300px 或边缘 8px 内存在高对比度前景像素时返回 true，
    /// 同时输出四角背景中位数灰度供四周填充，修复极紧裁边截字问题且避免对留白充足大图引入冗余拷贝。
    /// </summary>
    internal static bool ShouldApplyTightEdgePadding(
        ReadOnlySpan<byte> grayPixels,
        int width,
        int height,
        out byte backgroundGray)
    {
        if (grayPixels.IsEmpty || width <= 0 || height <= 0 || grayPixels.Length < width * height)
        {
            backgroundGray = 0;
            return false;
        }

        backgroundGray = ComputeCornerBackgroundMedian(grayPixels, width, height);
        if (Math.Min(width, height) < TightEdgeShortSideThreshold)
        {
            return true;
        }

        int band = Math.Min(EdgeBandPixels, Math.Min(width, height));

        for (int y = 0; y < band; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                if (Math.Abs(grayPixels[row + x] - backgroundGray) >= EdgeForegroundContrastThreshold)
                {
                    return true;
                }
            }
        }

        for (int y = height - band; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                if (Math.Abs(grayPixels[row + x] - backgroundGray) >= EdgeForegroundContrastThreshold)
                {
                    return true;
                }
            }
        }

        for (int y = band; y < height - band; y++)
        {
            int row = y * width;
            for (int x = 0; x < band; x++)
            {
                if (Math.Abs(grayPixels[row + x] - backgroundGray) >= EdgeForegroundContrastThreshold)
                {
                    return true;
                }
            }

            for (int x = width - band; x < width; x++)
            {
                if (Math.Abs(grayPixels[row + x] - backgroundGray) >= EdgeForegroundContrastThreshold)
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static byte ComputeCornerBackgroundMedian(ReadOnlySpan<byte> grayPixels, int width, int height)
    {
        if (grayPixels.IsEmpty || width <= 0 || height <= 0)
        {
            return 0;
        }

        int patchW = Math.Min(4, width);
        int patchH = Math.Min(4, height);
        Span<byte> samples = stackalloc byte[64];
        int count = 0;

        int rightStart = width - patchW;
        int bottomStart = height - patchH;

        for (int y = 0; y < patchH; y++)
        {
            int row = y * width;
            for (int x = 0; x < patchW; x++)
            {
                samples[count++] = grayPixels[row + x];
            }

            for (int x = rightStart; x < width; x++)
            {
                samples[count++] = grayPixels[row + x];
            }
        }

        for (int y = bottomStart; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < patchW; x++)
            {
                samples[count++] = grayPixels[row + x];
            }

            for (int x = rightStart; x < width; x++)
            {
                samples[count++] = grayPixels[row + x];
            }
        }

        Span<byte> used = samples[..count];
        used.Sort();
        return used[count >> 1];
    }

    private static byte[] ScaleAndPadGray8(
        byte[] sourceGray,
        OcrScalePlan plan,
        byte backgroundGray,
        CancellationToken cancellationToken)
    {
        byte[] scaled;
        if (!plan.NeedsResize)
        {
            scaled = sourceGray;
        }
        else if (plan.ScaledWidth < plan.OriginalWidth || plan.ScaledHeight < plan.OriginalHeight)
        {
            scaled = DownscaleBoxFilter(
                sourceGray,
                plan.OriginalWidth,
                plan.OriginalHeight,
                plan.ScaledWidth,
                plan.ScaledHeight,
                cancellationToken);
        }
        else
        {
            scaled = UpscaleBilinear(
                sourceGray,
                plan.OriginalWidth,
                plan.OriginalHeight,
                plan.ScaledWidth,
                plan.ScaledHeight,
                cancellationToken);
        }

        if (plan.PaddingPixels <= 0)
        {
            return scaled;
        }

        return PadGray8(
            scaled,
            plan.ScaledWidth,
            plan.ScaledHeight,
            plan.PaddingPixels,
            backgroundGray,
            cancellationToken);
    }

    private static byte[] PadGray8(
        byte[] src,
        int srcWidth,
        int srcHeight,
        int paddingPixels,
        byte fillValue,
        CancellationToken cancellationToken)
    {
        int dstWidth = srcWidth + (paddingPixels * 2);
        int dstHeight = srcHeight + (paddingPixels * 2);
        byte[] dst = new byte[dstWidth * dstHeight];
        Array.Fill(dst, fillValue);

        for (int y = 0; y < srcHeight; y++)
        {
            if ((y & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            Buffer.BlockCopy(src, y * srcWidth, dst, ((y + paddingPixels) * dstWidth) + paddingPixels, srcWidth);
        }

        return dst;
    }

    public static PixelRect MapRectToOriginal(
        double scaledX,
        double scaledY,
        double scaledWidth,
        double scaledHeight,
        OcrScalePlan plan)
    {
        if (scaledWidth <= 0d ||
            scaledHeight <= 0d ||
            !double.IsFinite(scaledX) ||
            !double.IsFinite(scaledY) ||
            !double.IsFinite(scaledWidth) ||
            !double.IsFinite(scaledHeight))
        {
            return PixelRect.Empty;
        }

        double rawLeft = (scaledX - plan.PaddingPixels) / plan.ScaleX;
        double rawTop = (scaledY - plan.PaddingPixels) / plan.ScaleY;
        double rawRight = (scaledX + scaledWidth - plan.PaddingPixels) / plan.ScaleX;
        double rawBottom = (scaledY + scaledHeight - plan.PaddingPixels) / plan.ScaleY;

        if (rawRight <= 0d || rawBottom <= 0d || rawLeft >= plan.OriginalWidth || rawTop >= plan.OriginalHeight)
        {
            return PixelRect.Empty;
        }

        int left = Math.Clamp((int)Math.Floor(rawLeft), 0, plan.OriginalWidth - 1);
        int top = Math.Clamp((int)Math.Floor(rawTop), 0, plan.OriginalHeight - 1);
        int right = Math.Clamp((int)Math.Ceiling(rawRight), left + 1, plan.OriginalWidth);
        int bottom = Math.Clamp((int)Math.Ceiling(rawBottom), top + 1, plan.OriginalHeight);

        return new PixelRect(left, top, right - left, bottom - top);
    }

    private static byte[] ConvertBgraToGray8(OcrImageInput input, CancellationToken cancellationToken)
    {
        int width = input.Width;
        int height = input.Height;
        int stride = input.Stride;
        byte[] src = input.BgraPixels;
        byte[] dst = new byte[width * height];

        for (int y = 0; y < height; y++)
        {
            if ((y & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int srcRow = y * stride;
            int dstRow = y * width;
            for (int x = 0; x < width; x++)
            {
                int offset = srcRow + (x * 4);
                int b = src[offset];
                int g = src[offset + 1];
                int r = src[offset + 2];
                dst[dstRow + x] = (byte)(((77 * r) + (150 * g) + (29 * b) + 128) >> 8);
            }
        }

        return dst;
    }

    private static byte[] UpscaleBilinear(
        byte[] src,
        int srcW,
        int srcH,
        int dstW,
        int dstH,
        CancellationToken cancellationToken)
    {
        byte[] dst = new byte[dstW * dstH];
        double scaleX = (double)srcW / dstW;
        double scaleY = (double)srcH / dstH;

        for (int y = 0; y < dstH; y++)
        {
            if ((y & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            double fy = ((y + 0.5) * scaleY) - 0.5;
            double clampedY = Math.Clamp(fy, 0d, srcH - 1);
            int y0 = (int)Math.Floor(clampedY);
            int y1 = Math.Min(y0 + 1, srcH - 1);
            double wy = clampedY - y0;
            double wy0 = 1.0 - wy;

            int srcRow0 = y0 * srcW;
            int srcRow1 = y1 * srcW;
            int dstRow = y * dstW;

            for (int x = 0; x < dstW; x++)
            {
                double fx = ((x + 0.5) * scaleX) - 0.5;
                double clampedX = Math.Clamp(fx, 0d, srcW - 1);
                int x0 = (int)Math.Floor(clampedX);
                int x1 = Math.Min(x0 + 1, srcW - 1);
                double wx = clampedX - x0;
                double wx0 = 1.0 - wx;

                double topVal = (src[srcRow0 + x0] * wx0) + (src[srcRow0 + x1] * wx);
                double bottomVal = (src[srcRow1 + x0] * wx0) + (src[srcRow1 + x1] * wx);
                int pixel = (int)Math.Round((topVal * wy0) + (bottomVal * wy), MidpointRounding.AwayFromZero);
                dst[dstRow + x] = (byte)Math.Clamp(pixel, 0, 255);
            }
        }

        return dst;
    }

    private static byte[] DownscaleBoxFilter(
        byte[] src,
        int srcW,
        int srcH,
        int dstW,
        int dstH,
        CancellationToken cancellationToken)
    {
        byte[] dst = new byte[dstW * dstH];
        double stepX = (double)srcW / dstW;
        double stepY = (double)srcH / dstH;

        for (int y = 0; y < dstH; y++)
        {
            if ((y & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int syStart = Math.Clamp((int)Math.Floor(y * stepY), 0, srcH - 1);
            int syEnd = Math.Clamp((int)Math.Ceiling((y + 1) * stepY), syStart + 1, srcH);
            int dstRow = y * dstW;

            for (int x = 0; x < dstW; x++)
            {
                int sxStart = Math.Clamp((int)Math.Floor(x * stepX), 0, srcW - 1);
                int sxEnd = Math.Clamp((int)Math.Ceiling((x + 1) * stepX), sxStart + 1, srcW);

                int sum = 0;
                int count = 0;
                for (int sy = syStart; sy < syEnd; sy++)
                {
                    int srcRow = sy * srcW;
                    for (int sx = sxStart; sx < sxEnd; sx++)
                    {
                        sum += src[srcRow + sx];
                        count++;
                    }
                }

                dst[dstRow + x] = (byte)((sum + (count >> 1)) / count);
            }
        }

        return dst;
    }
}
