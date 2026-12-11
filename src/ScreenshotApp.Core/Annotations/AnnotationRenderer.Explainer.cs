using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 聚光灯高亮聚焦（SpotlightAnnotation）的 SkiaSharp 烘焙层序与联合镂空实现（partial class）：
/// 多聚光灯严格采用单一 SKPath(Winding) + SKClipOperation.Difference 联合镂空，外围仅压暗 1 次绝不叠加变黑。
/// </summary>
public static partial class AnnotationRenderer
{
    /// <summary>
    /// 渲染同源的聚光灯底图快照（仅含原始底图 + 可选底层马赛克/擦除 + 单层联合镂空暗幕 + 1px 外缘高光边，不含前景矢量标注）。
    /// 供 WPF 预览层（Overlay 与贴图 E 原地编辑）按需缓存，以单趟 ImageBrush 精确还原前景橡皮擦且彻底消除抗锯齿白线。
    /// </summary>
    public static CapturedImage RenderSpotlightBackdropSnapshot(
        CapturedImage sourceImage,
        IReadOnlyList<AnnotationItem> annotations,
        AnnotationItem? inProgressItem = null,
        PixelRect? originBounds = null,
        bool includeBaseLayerAnnotations = true,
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
            throw new InvalidOperationException("Spotlight backdrop pixel buffer exceeds maximum supported size.");
        }

        PixelRect effectiveOrigin = originBounds ?? (sourceImage.SourceBounds.IsEmpty
            ? new PixelRect(0, 0, width, height)
            : sourceImage.SourceBounds);

        SKImageInfo surfaceInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(surfaceInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for spotlight backdrop rendering.");
        }

        SKCanvas canvas = surface.Canvas;
        SKImageInfo srcInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? baseImage = SKImage.FromPixelCopy(srcInfo, sourceImage.GetPixelBytes(), sourceImage.Stride);
        if (baseImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image from captured pixels.");
        }

        using (SKPaint exactPaint = new()
        {
            IsAntialias = false,
            FilterQuality = SKFilterQuality.None
        })
        {
            canvas.DrawImage(baseImage, 0, 0, exactPaint);
        }

        RenderSpotlightBackdropToCanvas(
            canvas,
            sourceImage,
            baseImage,
            annotations,
            inProgressItem,
            effectiveOrigin,
            width,
            height,
            includeBaseLayerAnnotations,
            excludeAutoRedactedMosaic,
            mosaicSelectionBounds,
            mosaicColorSampler);

        canvas.Flush();

        using SKPixmap? pixmap = surface.PeekPixels();
        if (pixmap is null)
        {
            throw new InvalidOperationException("Failed to read spotlight backdrop pixels from SkiaSharp surface.");
        }

        int stride = (int)stride64;
        byte[] outputPixels = new byte[(int)totalBytes64];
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

        return new CapturedImage(effectiveOrigin, width, height, stride, outputPixels);
    }

    private static void RenderWithSpotlights(
        SKSurface surface,
        SKCanvas canvas,
        CapturedImage sourceImage,
        SKImage baseImage,
        IReadOnlyList<AnnotationItem> annotations,
        PixelRect originBounds,
        int width,
        int height)
    {
        int originX = originBounds.Left;
        int originY = originBounds.Top;

        // 1. 底层马赛克与对应底图擦除；若存在放大镜且有马赛克，在绘制聚光灯暗幕前拍取一次干净安全快照供所有放大镜共享。
        DrawBaseMosaicAndEraserLayer(
            canvas,
            sourceImage,
            baseImage,
            annotations,
            inProgressItem: null,
            originBounds,
            excludeAutoRedactedMosaic: false,
            mosaicSelectionBounds: null,
            mosaicColorSampler: null);

        bool needsLoupeSafeSnapshot = AnnotationLoupeMath.HasAnyLoupe(annotations) &&
                                      HasAnyVisibleMosaic(annotations);
        using SKImage? loupeSafeSnapshot = needsLoupeSafeSnapshot ? surface.Snapshot() : null;
        SKImage loupeSampleImage = loupeSafeSnapshot ?? baseImage;

        // 2. 聚光灯统一单层联合镂空暗幕与 1px 外缘微亮高光边（与预览底图快照 100% 同源）。
        DrawSpotlightLayer(canvas, annotations, inProgressItem: null, width, height, originX, originY);

        // 3. 按 Z-order 绘制全部前景矢量标注；若前景之后仍存在局部橡皮擦，则基于含暗幕底图快照精准还原。
        bool hasForegroundEraser = AnnotationExplainerMath.HasEraserAfterAnyForeground(annotations);
        using SKImage? postSpotlightImage = hasForegroundEraser ? surface.Snapshot() : null;
        bool seenForeground = false;

        for (int i = 0; i < annotations.Count; i++)
        {
            AnnotationItem item = annotations[i];
            switch (item)
            {
                case MosaicAnnotation:
                case MosaicRectAnnotation:
                case SpotlightAnnotation:
                    break;

                case EraserAnnotation eraser:
                    if (seenForeground && postSpotlightImage is not null)
                    {
                        DrawEraser(canvas, postSpotlightImage, eraser, originX, originY);
                    }

                    break;

                case EraserRectAnnotation eraserRect:
                    if (seenForeground && postSpotlightImage is not null)
                    {
                        DrawEraserRect(canvas, postSpotlightImage, eraserRect, originX, originY);
                    }

                    break;

                default:
                    seenForeground = true;
                    DrawSingleForegroundItem(canvas, item, loupeSampleImage, originX, originY, width, height);
                    break;
            }
        }
    }

    private static void RenderSpotlightBackdropToCanvas(
        SKCanvas canvas,
        CapturedImage sourceImage,
        SKImage baseImage,
        IReadOnlyList<AnnotationItem> annotations,
        AnnotationItem? inProgressItem,
        PixelRect originBounds,
        int width,
        int height,
        bool includeBaseLayerAnnotations,
        bool excludeAutoRedactedMosaic,
        PixelRect? mosaicSelectionBounds,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler)
    {
        if (includeBaseLayerAnnotations)
        {
            DrawBaseMosaicAndEraserLayer(
                canvas,
                sourceImage,
                baseImage,
                annotations,
                inProgressItem,
                originBounds,
                excludeAutoRedactedMosaic,
                mosaicSelectionBounds,
                mosaicColorSampler);
        }

        DrawSpotlightLayer(canvas, annotations, inProgressItem, width, height, originBounds.Left, originBounds.Top);
    }

    private static void DrawBaseMosaicAndEraserLayer(
        SKCanvas canvas,
        CapturedImage sourceImage,
        SKImage baseImage,
        IReadOnlyList<AnnotationItem> annotations,
        AnnotationItem? inProgressItem,
        PixelRect originBounds,
        bool excludeAutoRedactedMosaic,
        PixelRect? mosaicSelectionBounds,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler)
    {
        for (int i = 0; i < annotations.Count; i++)
        {
            DrawSingleSpotlightBaseLayerItem(
                canvas,
                sourceImage,
                baseImage,
                annotations[i],
                originBounds,
                excludeAutoRedactedMosaic,
                mosaicSelectionBounds,
                mosaicColorSampler);
        }

        if (inProgressItem is not null)
        {
            DrawSingleSpotlightBaseLayerItem(
                canvas,
                sourceImage,
                baseImage,
                inProgressItem,
                originBounds,
                excludeAutoRedactedMosaic,
                mosaicSelectionBounds,
                mosaicColorSampler);
        }
    }

    private static void DrawSingleSpotlightBaseLayerItem(
        SKCanvas canvas,
        CapturedImage sourceImage,
        SKImage baseImage,
        AnnotationItem item,
        PixelRect originBounds,
        bool excludeAutoRedactedMosaic,
        PixelRect? mosaicSelectionBounds,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler)
    {
        switch (item)
        {
            case MosaicAnnotation mosaic:
                DrawMosaic(canvas, sourceImage, mosaic, originBounds, mosaicSelectionBounds, mosaicColorSampler);
                break;

            case MosaicRectAnnotation mosaicRect:
                if (!excludeAutoRedactedMosaic || !mosaicRect.IsAutoRedacted)
                {
                    DrawMosaicRect(canvas, sourceImage, mosaicRect, originBounds, mosaicSelectionBounds, mosaicColorSampler);
                }

                break;

            case EraserAnnotation eraser:
                DrawEraser(canvas, baseImage, eraser, originBounds.Left, originBounds.Top);
                break;

            case EraserRectAnnotation eraserRect:
                DrawEraserRect(canvas, baseImage, eraserRect, originBounds.Left, originBounds.Top);
                break;
        }
    }

    private static void DrawSingleForegroundItem(
        SKCanvas canvas,
        AnnotationItem item,
        SKImage loupeSampleImage,
        int originX,
        int originY,
        int imageWidth,
        int imageHeight)
    {
        switch (item)
        {
            case ShapeAnnotation shape: DrawShape(canvas, shape, originX, originY); break;
            case ArrowAnnotation arrow: DrawPolylineArrow(canvas, arrow, originX, originY); break;
            case TextAnnotation text: DrawText(canvas, text, originX, originY); break;
            case LineAnnotation line: DrawPolyline(canvas, line, originX, originY); break;
            case PenAnnotation pen: DrawPen(canvas, pen, originX, originY); break;
            case HighlighterAnnotation highlighter: DrawHighlighter(canvas, highlighter, originX, originY); break;
            case HighlighterRectAnnotation highlighterRect: DrawHighlighterRect(canvas, highlighterRect, originX, originY); break;
            case StepAnnotation step: DrawStep(canvas, step, originX, originY); break;
            case LoupeAnnotation loupe: DrawLoupe(canvas, loupeSampleImage, loupe, originX, originY, imageWidth, imageHeight); break;
        }
    }

    private static void DrawSpotlightLayer(
        SKCanvas canvas,
        IReadOnlyList<AnnotationItem> annotations,
        AnnotationItem? inProgressItem,
        int width,
        int height,
        int originX,
        int originY)
    {
        byte dimAlpha = AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(annotations, inProgressItem);
        if (dimAlpha == 0)
        {
            return;
        }

        List<SpotlightAnnotation> spotlights = [];
        for (int i = 0; i < annotations.Count; i++)
        {
            if (annotations[i] is SpotlightAnnotation { Bounds.IsEmpty: false } spot)
            {
                spotlights.Add(spot);
            }
        }

        if (inProgressItem is SpotlightAnnotation { Bounds.IsEmpty: false } activeSpot)
        {
            spotlights.Add(activeSpot);
        }

        if (spotlights.Count == 0)
        {
            return;
        }

        using SKPath unionPath = new() { FillType = SKPathFillType.Winding };
        for (int i = 0; i < spotlights.Count; i++)
        {
            SpotlightAnnotation spot = spotlights[i];
            SKRect rect = new(
                spot.Bounds.Left - originX,
                spot.Bounds.Top - originY,
                spot.Bounds.Right - originX,
                spot.Bounds.Bottom - originY);
            float cornerRadius = AnnotationExplainerMath.ComputeSpotlightCornerRadius(spot.Bounds, spot.Shape);
            if (cornerRadius > 0.5f)
            {
                unionPath.AddRoundRect(rect, cornerRadius, cornerRadius);
            }
            else
            {
                unionPath.AddRect(rect);
            }
        }

        canvas.Save();
        try
        {
            canvas.ClipPath(unionPath, SKClipOperation.Difference, antialias: true);

            using SKPaint dimPaint = new() { IsAntialias = false, Style = SKPaintStyle.Fill, BlendMode = SKBlendMode.SrcOver, Color = new SKColor(0, 0, 0, dimAlpha) };
            canvas.DrawRect(new SKRect(0, 0, width, height), dimPaint);

            using SKPaint rimPaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, BlendMode = SKBlendMode.SrcOver, Color = new SKColor(255, 255, 255, AnnotationExplainerMath.SpotlightRimHighlightAlpha) };
            for (int i = 0; i < spotlights.Count; i++)
            {
                SpotlightAnnotation spot = spotlights[i];
                SKRect rimRect = new((spot.Bounds.Left - originX) - 0.5f, (spot.Bounds.Top - originY) - 0.5f, (spot.Bounds.Right - originX) + 0.5f, (spot.Bounds.Bottom - originY) + 0.5f);
                float cornerRadius = AnnotationExplainerMath.ComputeSpotlightCornerRadius(spot.Bounds, spot.Shape);
                if (cornerRadius > 0.5f)
                {
                    canvas.DrawRoundRect(rimRect, cornerRadius + 0.5f, cornerRadius + 0.5f, rimPaint);
                }
                else
                {
                    canvas.DrawRect(rimRect, rimPaint);
                }
            }
        }
        finally
        {
            canvas.Restore();
        }
    }
}
