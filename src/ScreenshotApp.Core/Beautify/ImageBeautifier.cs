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
        return RenderWithLayout(source, effective, layout, layout.CanvasWidth, layout.CanvasHeight);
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
        BeautifyOptions effective = (options ?? BeautifyOptions.Default).Normalize();
        BeautifyLayoutResult fullLayout = BeautifyLayoutMath.ComputeLayout(source.Width, source.Height, effective);

        int maxCanvasEdge = Math.Max(fullLayout.CanvasWidth, fullLayout.CanvasHeight);
        if (maxCanvasEdge <= effectiveMaxEdge)
        {
            return RenderWithLayout(source, effective, fullLayout, fullLayout.CanvasWidth, fullLayout.CanvasHeight);
        }

        double previewScale = (double)effectiveMaxEdge / maxCanvasEdge;
        int previewW = Math.Clamp((int)Math.Round(fullLayout.CanvasWidth * previewScale, MidpointRounding.AwayFromZero), 1, effectiveMaxEdge);
        int previewH = Math.Clamp((int)Math.Round(fullLayout.CanvasHeight * previewScale, MidpointRounding.AwayFromZero), 1, effectiveMaxEdge);
        return RenderWithLayout(source, effective, fullLayout, previewW, previewH);
    }

    private static CapturedImage RenderWithLayout(
        CapturedImage source,
        BeautifyOptions effective,
        BeautifyLayoutResult layout,
        int outputWidth,
        int outputHeight)
    {
        BeautifyBackgroundDescriptor bg = BeautifyBackgroundCatalog.Get(effective.Background);

        SKImageInfo surfaceInfo = new(outputWidth, outputHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(surfaceInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for beautified image.");
        }

        SKCanvas canvas = surface.Canvas;
        bool isScaledOutput = outputWidth != layout.CanvasWidth || outputHeight != layout.CanvasHeight;
        if (isScaledOutput)
        {
            canvas.Scale((float)outputWidth / layout.CanvasWidth, (float)outputHeight / layout.CanvasHeight);
        }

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

        DrawSourceImage(canvas, source, layout.ImageRect, isScaledOutput);
        canvas.Restore();

        DrawCardInnerBorder(canvas, cardRect, radius, bg.IsLightBackground);
        canvas.Flush();

        return ReadOpaqueBgraImage(surface, outputWidth, outputHeight);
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
