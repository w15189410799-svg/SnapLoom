using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Beautify;

/// <summary>
/// 纯 Core + SkiaSharp 一键克制出片美化渲染器（零 WPF / Win32 依赖，所有非托管资源确定性 using 释放）。
/// </summary>
public static partial class ImageBeautifier
{
    public const int DefaultMaxPreviewEdge = 1200;

    public static CapturedImage Render(CapturedImage source, BeautifyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        BeautifyOptions effective = (options ?? BeautifyOptions.Default).Normalize();
        BeautifyLayoutResult layout = BeautifyLayoutMath.ComputeLayout(source.Width, source.Height, effective);
        BeautifyBackgroundDescriptor bg = BeautifyBackgroundCatalog.Get(effective.Background);

        SKImageInfo surfaceInfo = new(layout.CanvasWidth, layout.CanvasHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(surfaceInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for beautified image.");
        }

        SKCanvas canvas = surface.Canvas;
        DrawBackground(canvas, layout.CanvasWidth, layout.CanvasHeight, bg);

        SKRect cardRect = ToSkRect(layout.CardRect);
        float radius = layout.CornerRadiusPixels;
        using SKRoundRect cardRoundRect = new(cardRect, radius, radius);

        bool hasOuterSpace = layout.CardRect.Left > 0 ||
                             layout.CardRect.Top > 0 ||
                             layout.CardRect.Right < layout.CanvasWidth ||
                             layout.CardRect.Bottom < layout.CanvasHeight;
        if (hasOuterSpace && effective.Shadow != BeautifyShadowPreset.None)
        {
            int maxOuterMargin = Math.Max(
                Math.Max(layout.CardRect.Left, layout.CardRect.Top),
                Math.Max(layout.CanvasWidth - layout.CardRect.Right, layout.CanvasHeight - layout.CardRect.Bottom));
            DrawSoftShadow(canvas, cardRoundRect, effective.Shadow, layout.ContentScale, maxOuterMargin, bg.IsLightBackground);
        }

        canvas.Save();
        if (radius > 0f)
        {
            canvas.ClipRoundRect(cardRoundRect, SKClipOperation.Intersect, antialias: true);
        }
        else
        {
            canvas.ClipRect(cardRect, SKClipOperation.Intersect, antialias: false);
        }

        if (layout.ChromeHeaderHeight > 0)
        {
            bool useDarkHeader = IsDarkTopEdge(source);
            DrawMacDotsHeader(canvas, layout.CardRect, layout.ChromeHeaderHeight, useDarkHeader);
        }

        DrawSourceImage(canvas, source, layout.ImageRect);
        canvas.Restore();

        DrawCardInnerBorder(canvas, cardRect, radius, bg.IsLightBackground);
        canvas.Flush();

        return ReadOpaqueBgraImage(surface, layout.CanvasWidth, layout.CanvasHeight);
    }

    public static CapturedImage RenderPreview(
        CapturedImage source,
        BeautifyOptions? options = null,
        int maxPreviewEdge = DefaultMaxPreviewEdge)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (maxPreviewEdge <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPreviewEdge), maxPreviewEdge, "Max preview edge must be positive.");
        }

        int effectiveMaxEdge = Math.Max(64, maxPreviewEdge);
        if (source.Width <= effectiveMaxEdge && source.Height <= effectiveMaxEdge)
        {
            return Render(source, options);
        }

        double scale = Math.Min((double)effectiveMaxEdge / source.Width, (double)effectiveMaxEdge / source.Height);
        int targetW = Math.Max(1, (int)Math.Round(source.Width * scale, MidpointRounding.AwayFromZero));
        int targetH = Math.Max(1, (int)Math.Round(source.Height * scale, MidpointRounding.AwayFromZero));
        CapturedImage downsampled = DownsampleSource(source, targetW, targetH);
        return Render(downsampled, options);
    }

    internal static bool IsDarkTopEdge(CapturedImage source)
    {
        ReadOnlySpan<byte> pixels = source.GetPixelBytes();
        int sampleRows = Math.Min(2, source.Height);
        int stepX = Math.Max(1, source.Width / 128);
        double luminanceSum = 0.0;
        int sampleCount = 0;

        for (int y = 0; y < sampleRows; y++)
        {
            int rowOffset = y * source.Stride;
            for (int x = 0; x < source.Width; x += stepX)
            {
                int idx = rowOffset + (x * 4);
                byte b = pixels[idx];
                byte g = pixels[idx + 1];
                byte r = pixels[idx + 2];
                luminanceSum += (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
                sampleCount++;
            }
        }

        return sampleCount > 0 && (luminanceSum / sampleCount) < 128.0;
    }

    private static CapturedImage DownsampleSource(CapturedImage source, int targetWidth, int targetHeight)
    {
        SKImageInfo srcInfo = new(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? srcImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
        if (srcImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp source image for preview downsampling.");
        }

        SKImageInfo dstInfo = new(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(dstInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for preview downsampling.");
        }

        using SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawImage(srcImage, new SKRect(0, 0, targetWidth, targetHeight), paint);
        surface.Canvas.Flush();
        return ReadOpaqueBgraImage(surface, targetWidth, targetHeight);
    }

    private static CapturedImage ReadOpaqueBgraImage(SKSurface surface, int width, int height)
    {
        using SKPixmap? pixmap = surface.PeekPixels();
        if (pixmap is null)
        {
            throw new InvalidOperationException("Failed to read pixels from SkiaSharp beautify surface.");
        }

        int stride = width * 4;
        byte[] outputPixels = new byte[stride * height];
        ReadOnlySpan<byte> srcSpan = pixmap.GetPixelSpan();
        int srcRowBytes = pixmap.RowBytes;

        for (int row = 0; row < height; row++)
        {
            srcSpan.Slice(row * srcRowBytes, stride)
                .CopyTo(outputPixels.AsSpan(row * stride, stride));
        }

        for (int alphaIdx = 3; alphaIdx < outputPixels.Length; alphaIdx += 4)
        {
            outputPixels[alphaIdx] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, outputPixels);
    }

    private static SKRect ToSkRect(PixelRect rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);

    private static SKColor ToSkColor(BeautifyRgb rgb) => new(rgb.R, rgb.G, rgb.B, 255);
}
