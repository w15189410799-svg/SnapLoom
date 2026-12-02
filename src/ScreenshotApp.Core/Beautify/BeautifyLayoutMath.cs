using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Beautify;

/// <summary>
/// 美化出片的纯几何布局结果（画布尺寸、卡片区域、顶栏高度、源图落位与防 OOM 缩放比）。
/// </summary>
public sealed record BeautifyLayoutResult(
    int CanvasWidth,
    int CanvasHeight,
    double ContentScale,
    PixelRect CardRect,
    int ChromeHeaderHeight,
    PixelRect ImageRect,
    int CornerRadiusPixels,
    int PaddingPixels);

/// <summary>
/// 纯 Core 美化布局数学引擎：计算留白、圆角、极简顶栏、固定画幅居中对齐与防 OOM 安全上限缩放。
/// </summary>
public static class BeautifyLayoutMath
{
    public const int MaxOutputDimensionPixels = 8192;
    public const long MaxOutputTotalPixels = 36_000_000L;

    public static BeautifyLayoutResult ComputeLayout(
        int sourceWidth,
        int sourceHeight,
        BeautifyOptions? options = null)
    {
        if (sourceWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), sourceWidth, "Source width must be positive.");
        if (sourceHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceHeight), sourceHeight, "Source height must be positive.");

        BeautifyOptions effective = (options ?? BeautifyOptions.Default).Normalize();
        int padding = ResolvePaddingPixels(sourceWidth, sourceHeight, effective.Padding);
        int chromeHeight = ResolveChromeHeaderHeight(sourceWidth, sourceHeight, effective.WindowChrome);
        int rawCornerRadius = ResolveCornerRadiusPixels(effective.CornerRadius);

        long rawCardW = sourceWidth;
        long rawCardH = (long)sourceHeight + chromeHeight;
        long minCanvasW = rawCardW + ((long)padding * 2L);
        long minCanvasH = rawCardH + ((long)padding * 2L);

        double? targetRatio = ResolveAspectRatioValue(effective.AspectRatio);
        long rawCanvasW = minCanvasW;
        long rawCanvasH = minCanvasH;
        if (targetRatio is { } ratio)
        {
            double currentRatio = (double)minCanvasW / minCanvasH;
            if (currentRatio < ratio)
            {
                rawCanvasW = Math.Max(minCanvasW, (long)Math.Ceiling(minCanvasH * ratio));
            }
            else if (currentRatio > ratio)
            {
                rawCanvasH = Math.Max(minCanvasH, (long)Math.Ceiling(minCanvasW / ratio));
            }
        }

        bool exceedsBounds = rawCanvasW > MaxOutputDimensionPixels ||
                             rawCanvasH > MaxOutputDimensionPixels ||
                             rawCanvasW > MaxOutputTotalPixels / Math.Max(1L, rawCanvasH);

        if (!exceedsBounds)
        {
            int canvasW = (int)rawCanvasW;
            int canvasH = (int)rawCanvasH;
            int cardH = sourceHeight + chromeHeight;
            int cardX = (canvasW - sourceWidth) / 2;
            int cardY = (canvasH - cardH) / 2;
            int corner = Math.Min(rawCornerRadius, Math.Min(sourceWidth, cardH) / 2);

            return new BeautifyLayoutResult(
                canvasW,
                canvasH,
                1.0,
                new PixelRect(cardX, cardY, sourceWidth, cardH),
                chromeHeight,
                new PixelRect(cardX, cardY + chromeHeight, sourceWidth, sourceHeight),
                corner,
                padding);
        }

        return ComputeClampedLayout(
            sourceWidth, sourceHeight, padding, chromeHeight, rawCornerRadius, rawCanvasW, rawCanvasH, targetRatio);
    }

    public static int ResolvePaddingPixels(int sourceWidth, int sourceHeight, BeautifyPaddingPreset preset)
    {
        if (preset == BeautifyPaddingPreset.None)
        {
            return 0;
        }

        int baseEdge = Math.Clamp(Math.Min(sourceWidth, sourceHeight), 160, 1200);
        return preset switch
        {
            BeautifyPaddingPreset.Compact => Math.Clamp((int)Math.Round(baseEdge * 0.06, MidpointRounding.AwayFromZero), 16, 44),
            BeautifyPaddingPreset.Balanced => Math.Clamp((int)Math.Round(baseEdge * 0.10, MidpointRounding.AwayFromZero), 28, 72),
            BeautifyPaddingPreset.Spacious => Math.Clamp((int)Math.Round(baseEdge * 0.16, MidpointRounding.AwayFromZero), 48, 112),
            _ => Math.Clamp((int)Math.Round(baseEdge * 0.10, MidpointRounding.AwayFromZero), 28, 72)
        };
    }

    public static int ResolveChromeHeaderHeight(int sourceWidth, int sourceHeight, BeautifyWindowChromeStyle chrome)
    {
        if (chrome != BeautifyWindowChromeStyle.MacDots)
        {
            return 0;
        }

        int minEdge = Math.Min(sourceWidth, sourceHeight);
        return Math.Clamp((int)Math.Round(minEdge * 0.055, MidpointRounding.AwayFromZero), 28, 38);
    }

    public static int ResolveCornerRadiusPixels(BeautifyCornerRadiusPreset preset)
    {
        return preset switch
        {
            BeautifyCornerRadiusPreset.Sharp => 0,
            BeautifyCornerRadiusPreset.Subtle => 10,
            BeautifyCornerRadiusPreset.Rounded => 16,
            BeautifyCornerRadiusPreset.Large => 24,
            _ => 16
        };
    }

    public static double? ResolveAspectRatioValue(BeautifyAspectRatio aspectRatio)
    {
        return aspectRatio switch
        {
            BeautifyAspectRatio.Ratio16x9 => 16.0 / 9.0,
            BeautifyAspectRatio.Ratio4x3 => 4.0 / 3.0,
            BeautifyAspectRatio.Ratio1x1 => 1.0,
            _ => null
        };
    }

    private static BeautifyLayoutResult ComputeClampedLayout(
        int sourceWidth,
        int sourceHeight,
        int padding,
        int chromeHeight,
        int rawCornerRadius,
        long rawCanvasW,
        long rawCanvasH,
        double? targetRatio)
    {
        double scaleByDim = Math.Min(
            (double)MaxOutputDimensionPixels / rawCanvasW,
            (double)MaxOutputDimensionPixels / rawCanvasH);
        double scaleByPixels = Math.Sqrt((double)MaxOutputTotalPixels / ((double)rawCanvasW * rawCanvasH));
        double rawScale = Math.Min(1.0, Math.Min(scaleByDim, scaleByPixels));

        int canvasW;
        int canvasH;
        if (targetRatio is { } ratio)
        {
            int maxW = Math.Min(MaxOutputDimensionPixels, Math.Max(1, (int)Math.Floor(Math.Sqrt(MaxOutputTotalPixels * ratio))));
            int maxH = Math.Min(MaxOutputDimensionPixels, Math.Max(1, (int)Math.Floor(Math.Sqrt(MaxOutputTotalPixels / ratio))));
            canvasW = Math.Clamp((int)Math.Floor(rawCanvasW * rawScale), 1, maxW);
            canvasH = Math.Clamp((int)Math.Round(canvasW / ratio, MidpointRounding.AwayFromZero), 1, maxH);
            if ((long)canvasW * canvasH > MaxOutputTotalPixels)
            {
                canvasH = Math.Max(1, (int)(MaxOutputTotalPixels / canvasW));
                canvasW = Math.Clamp((int)Math.Floor(canvasH * ratio), 1, maxW);
            }
        }
        else
        {
            canvasW = Math.Clamp((int)Math.Floor(rawCanvasW * rawScale), 1, MaxOutputDimensionPixels);
            canvasH = Math.Clamp((int)Math.Floor(rawCanvasH * rawScale), 1, MaxOutputDimensionPixels);
            if ((long)canvasW * canvasH > MaxOutputTotalPixels)
            {
                double shrink = Math.Sqrt((double)MaxOutputTotalPixels / ((double)canvasW * canvasH));
                canvasW = Math.Max(1, (int)Math.Floor(canvasW * shrink));
                canvasH = Math.Max(1, (int)Math.Floor(canvasH * shrink));
            }
        }

        double effectiveScale = Math.Min((double)canvasW / rawCanvasW, (double)canvasH / rawCanvasH);
        int scaledPadding = padding > 0 ? Math.Max(1, (int)Math.Floor(padding * effectiveScale)) : 0;
        int maxAllowedPadding = Math.Max(0, (Math.Min(canvasW, canvasH) - 2) / 2);
        scaledPadding = Math.Min(scaledPadding, maxAllowedPadding);

        int availW = Math.Max(1, canvasW - (scaledPadding * 2));
        int availH = Math.Max(1, canvasH - (scaledPadding * 2));
        int scaledChrome = chromeHeight > 0 && availH > 1
            ? Math.Clamp((int)Math.Round(chromeHeight * effectiveScale, MidpointRounding.AwayFromZero), 1, availH - 1)
            : 0;
        int availImgH = Math.Max(1, availH - scaledChrome);

        double imgScale = Math.Min(
            effectiveScale,
            Math.Min((double)availW / sourceWidth, (double)availImgH / sourceHeight));
        int imgW = Math.Clamp((int)Math.Round(sourceWidth * imgScale, MidpointRounding.AwayFromZero), 1, availW);
        int imgH = Math.Clamp((int)Math.Round(sourceHeight * imgScale, MidpointRounding.AwayFromZero), 1, availImgH);

        int cardW = imgW;
        int cardH = imgH + scaledChrome;
        int cardX = (canvasW - cardW) / 2;
        int cardY = (canvasH - cardH) / 2;
        int corner = Math.Min(
            (int)Math.Round(rawCornerRadius * effectiveScale, MidpointRounding.AwayFromZero),
            Math.Min(cardW, cardH) / 2);
        double contentScale = Math.Min((double)imgW / sourceWidth, (double)imgH / sourceHeight);

        return new BeautifyLayoutResult(
            canvasW,
            canvasH,
            contentScale,
            new PixelRect(cardX, cardY, cardW, cardH),
            scaledChrome,
            new PixelRect(cardX, cardY + scaledChrome, imgW, imgH),
            corner,
            scaledPadding);
    }
}
