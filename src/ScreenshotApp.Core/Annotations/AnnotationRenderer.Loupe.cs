using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 局部放大镜（LoupeAnnotation）的 SkiaSharp 烘焙渲染与隐私安全像素采样层（partial class）：
/// 放大镜永远采样「原始底图 + 底层马赛克及对应底图擦除」干净快照，绝不绕过马赛克泄密，也不受聚光灯暗幕或前景套娃干扰。
/// </summary>
public static partial class AnnotationRenderer
{
    public static bool HasAnyVisibleMosaic(
        IReadOnlyList<AnnotationItem> annotations,
        AnnotationItem? inProgressItem = null,
        bool excludeAutoRedactedMosaic = false)
    {
        ArgumentNullException.ThrowIfNull(annotations);

        if (inProgressItem is not null && IsVisibleMosaicItem(inProgressItem, excludeAutoRedactedMosaic))
        {
            return true;
        }

        for (int i = 0; i < annotations.Count; i++)
        {
            if (IsVisibleMosaicItem(annotations[i], excludeAutoRedactedMosaic))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 渲染同源的放大镜安全采样底图快照（仅含原始底图 + 底层马赛克与对应底图擦除，不含聚光灯暗幕与前景矢量）。
    /// 供 WPF 预览层（Overlay 与贴图 E 原地编辑）按需缓存复用，确保隐私语义 100% 同构。
    /// </summary>
    public static CapturedImage RenderLoupeSafeSampleSnapshot(
        CapturedImage sourceImage,
        IReadOnlyList<AnnotationItem> annotations,
        AnnotationItem? inProgressItem = null,
        PixelRect? originBounds = null,
        bool excludeAutoRedactedMosaic = false,
        PixelRect? mosaicSelectionBounds = null,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler = null)
    {
        ArgumentNullException.ThrowIfNull(sourceImage);
        ArgumentNullException.ThrowIfNull(annotations);

        int width = sourceImage.Width;
        int height = sourceImage.Height;
        long stride64 = (long)width * 4L;
        long totalBytes64 = stride64 * height;
        if (stride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new InvalidOperationException("Loupe safe sample pixel buffer exceeds maximum supported size.");
        }

        PixelRect effectiveOrigin = originBounds ?? (sourceImage.SourceBounds.IsEmpty
            ? new PixelRect(0, 0, width, height)
            : sourceImage.SourceBounds);

        SKImageInfo surfaceInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(surfaceInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for loupe safe sample rendering.");
        }

        SKCanvas canvas = surface.Canvas;
        SKImageInfo srcInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? baseImage = SKImage.FromPixelCopy(srcInfo, sourceImage.GetPixelBytes(), sourceImage.Stride);
        if (baseImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image from captured pixels.");
        }

        using (SKPaint exactPaint = new() { IsAntialias = false, FilterQuality = SKFilterQuality.None })
        {
            canvas.DrawImage(baseImage, 0, 0, exactPaint);
        }

        DrawBaseMosaicAndEraserLayer(
            canvas,
            sourceImage,
            baseImage,
            annotations,
            inProgressItem,
            effectiveOrigin,
            excludeAutoRedactedMosaic,
            mosaicSelectionBounds,
            mosaicColorSampler);

        canvas.Flush();

        using SKPixmap? pixmap = surface.PeekPixels();
        if (pixmap is null)
        {
            throw new InvalidOperationException("Failed to read loupe safe sample pixels from SkiaSharp surface.");
        }

        int stride = (int)stride64;
        byte[] outputPixels = new byte[(int)totalBytes64];
        ReadOnlySpan<byte> srcSpan = pixmap.GetPixelSpan();
        int srcRowBytes = pixmap.RowBytes;
        for (int row = 0; row < height; row++)
        {
            srcSpan.Slice(row * srcRowBytes, stride).CopyTo(outputPixels.AsSpan(row * stride, stride));
        }

        for (int alphaIdx = 3; alphaIdx < outputPixels.Length; alphaIdx += 4)
        {
            outputPixels[alphaIdx] = 255;
        }

        return new CapturedImage(effectiveOrigin, width, height, stride, outputPixels);
    }

    private static bool IsVisibleMosaicItem(AnnotationItem item, bool excludeAutoRedactedMosaic)
    {
        return item switch
        {
            MosaicAnnotation { Points.Count: > 0 } => true,
            MosaicRectAnnotation { Bounds.IsEmpty: false } rect => !excludeAutoRedactedMosaic || !rect.IsAutoRedacted,
            _ => false
        };
    }

    private static SKImage? BuildLoupeSafeSampleImage(
        CapturedImage sourceImage,
        SKImage baseImage,
        IReadOnlyList<AnnotationItem> annotations,
        PixelRect originBounds,
        int width,
        int height)
    {
        SKImageInfo surfaceInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? sampleSurface = SKSurface.Create(surfaceInfo);
        if (sampleSurface is null)
        {
            return null;
        }

        SKCanvas sampleCanvas = sampleSurface.Canvas;
        using (SKPaint exactPaint = new() { IsAntialias = false, FilterQuality = SKFilterQuality.None })
        {
            sampleCanvas.DrawImage(baseImage, 0, 0, exactPaint);
        }

        DrawBaseMosaicAndEraserLayer(
            sampleCanvas,
            sourceImage,
            baseImage,
            annotations,
            inProgressItem: null,
            originBounds,
            excludeAutoRedactedMosaic: false,
            mosaicSelectionBounds: null,
            mosaicColorSampler: null);
        sampleCanvas.Flush();
        return sampleSurface.Snapshot();
    }

    private static void DrawLoupe(
        SKCanvas canvas,
        SKImage sampleImage,
        LoupeAnnotation loupe,
        int originX,
        int originY,
        int imageWidth,
        int imageHeight)
    {
        float cx = loupe.LensCenter.X - originX;
        float cy = loupe.LensCenter.Y - originY;
        float sx = loupe.SourceCenter.X - originX;
        float sy = loupe.SourceCenter.Y - originY;
        float radius = loupe.Radius;
        float borderW = loupe.BorderWidth;
        SKColor borderColor = ToSkColor(loupe.BorderColor);

        // 0. 错位态：先绘源取样细圆环与外缘切线引导线（在镜面主体之下，绝不穿透镜面或源圆内部）
        if (AnnotationLoupeMath.IsOffsetCallout(loupe))
        {
            float sourceRadius = AnnotationLoupeMath.ComputeSourceRadius(radius, loupe.ZoomFactor);
            SKColor underlayColor = ToSkColor(AnnotationLoupeMath.CalloutUnderlayColor);

            using SKPaint srcUnderlayPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = AnnotationLoupeMath.SourceRingStrokeWidthPixels + 1.2f,
                Color = underlayColor
            };
            using SKPaint srcRingPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = AnnotationLoupeMath.SourceRingStrokeWidthPixels,
                Color = borderColor
            };
            canvas.DrawCircle(sx, sy, sourceRadius, srcUnderlayPaint);
            canvas.DrawCircle(sx, sy, sourceRadius, srcRingPaint);

            LoupeCalloutLine callout = AnnotationLoupeMath.ComputeCalloutLine(loupe);
            if (callout.IsVisible)
            {
                float x1 = callout.SourceEdge.X - originX;
                float y1 = callout.SourceEdge.Y - originY;
                float x2 = callout.LensEdge.X - originX;
                float y2 = callout.LensEdge.Y - originY;

                using SKPaint lineUnderlayPaint = new()
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = AnnotationLoupeMath.CalloutLineStrokeWidthPixels + 1.2f,
                    StrokeCap = SKStrokeCap.Round,
                    Color = underlayColor
                };
                using SKPaint linePaint = new()
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = AnnotationLoupeMath.CalloutLineStrokeWidthPixels,
                    StrokeCap = SKStrokeCap.Round,
                    Color = borderColor
                };
                canvas.DrawLine(x1, y1, x2, y2, lineUnderlayPaint);
                canvas.DrawLine(x1, y1, x2, y2, linePaint);
            }
        }

        // 1. 克制轻量外阴影（半透明双层叠圆，与 StepBadge 风格一致，零高斯模糊开销）
        float outerRingRadius = radius + (borderW * 0.5f);
        using (SKPaint outerShadowPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0, 0, 0, 28) })
        using (SKPaint innerShadowPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0, 0, 0, 52) })
        {
            canvas.DrawCircle(cx, cy + 2.5f, outerRingRadius + 2.5f, outerShadowPaint);
            canvas.DrawCircle(cx, cy + 1.5f, outerRingRadius + 1.0f, innerShadowPaint);
        }

        // 2. 圆形裁剪区内先填深炭保护底色，再绘裁剪后的有效放大像素
        using SKPath lensClipPath = new();
        lensClipPath.AddCircle(cx, cy, radius);
        canvas.Save();
        try
        {
            canvas.ClipPath(lensClipPath, SKClipOperation.Intersect, antialias: true);
            using (SKPaint bgPaint = new() { IsAntialias = false, Style = SKPaintStyle.Fill, Color = ToSkColor(AnnotationLoupeMath.OutOfBoundsFillColor) })
            {
                canvas.DrawCircle(cx, cy, radius + 1f, bgPaint);
            }

            LoupeMagnifiedRects rects = AnnotationLoupeMath.ComputeMagnifiedDrawRects(
                cx,
                cy,
                sx,
                sy,
                radius,
                loupe.ZoomFactor,
                validSrcMinX: 0f,
                validSrcMinY: 0f,
                validSrcMaxX: imageWidth,
                validSrcMaxY: imageHeight);
            if (rects.HasPixels)
            {
                SKRect srcRect = new(rects.SrcLeft, rects.SrcTop, rects.SrcRight, rects.SrcBottom);
                SKRect dstRect = new(rects.DstLeft, rects.DstTop, rects.DstRight, rects.DstBottom);
                using SKPaint samplePaint = new()
                {
                    IsAntialias = true,
                    FilterQuality = SKFilterQuality.Medium
                };
                canvas.DrawImage(sampleImage, srcRect, dstRect, samplePaint);
            }
        }
        finally
        {
            canvas.Restore();
        }

        // 3. 1px 半透明内高光环 + 用户自选色外环 + 浅色防白底隐身柔和深灰细描边
        using (SKPaint innerHighlightPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = ToSkColor(AnnotationLoupeMath.InnerHighlightColor)
        })
        {
            canvas.DrawCircle(cx, cy, MathF.Max(1f, radius - 0.5f), innerHighlightPaint);
        }

        using (SKPaint borderPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = borderW,
            Color = borderColor
        })
        {
            canvas.DrawCircle(cx, cy, radius, borderPaint);
        }

        if (AnnotationLoupeMath.NeedsContrastOutline(loupe.BorderColor))
        {
            using SKPaint contrastPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                Color = ToSkColor(AnnotationLoupeMath.ContrastOutlineColor)
            };
            canvas.DrawCircle(cx, cy, outerRingRadius + 0.5f, contrastPaint);
        }
    }
}
