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

        // 1. 底图层先处理所有常规底层马赛克与橡皮擦（确保底层脱敏块参与聚光灯压暗且不被橡皮擦穿孔）。
        for (int i = 0; i < annotations.Count; i++)
        {
            switch (annotations[i])
            {
                case MosaicAnnotation mosaic:
                    DrawMosaic(canvas, sourceImage, mosaic, originBounds);
                    break;

                case MosaicRectAnnotation mosaicRect:
                    DrawMosaicRect(canvas, sourceImage, mosaicRect, originBounds);
                    break;

                case EraserAnnotation eraser:
                    DrawEraser(canvas, baseImage, eraser, originX, originY);
                    break;

                case EraserRectAnnotation eraserRect:
                    DrawEraserRect(canvas, baseImage, eraserRect, originX, originY);
                    break;
            }
        }

        // 2. 聚光灯统一单层联合镂空暗幕与 1px 外缘微亮高光边。
        DrawSpotlightLayer(canvas, annotations, width, height, originX, originY);

        // 3. 按 Z-order 绘制全部前景矢量标注；若前景之后仍存在局部橡皮擦，则基于含暗幕底图快照精准还原。
        bool hasForegroundEraser = HasEraserAfterAnyForeground(annotations);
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
                    DrawSingleForegroundItem(canvas, item, originX, originY);
                    break;
            }
        }
    }

    private static bool HasEraserAfterAnyForeground(IReadOnlyList<AnnotationItem> annotations)
    {
        bool seenForeground = false;
        for (int i = 0; i < annotations.Count; i++)
        {
            AnnotationItem item = annotations[i];
            if (item is MosaicAnnotation or MosaicRectAnnotation or SpotlightAnnotation)
            {
                continue;
            }

            if (AnnotationEraserMath.IsEraserItem(item))
            {
                if (seenForeground)
                {
                    return true;
                }

                continue;
            }

            seenForeground = true;
        }

        return false;
    }

    private static void DrawSingleForegroundItem(SKCanvas canvas, AnnotationItem item, int originX, int originY)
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
        }
    }

    private static void DrawSpotlightLayer(
        SKCanvas canvas,
        IReadOnlyList<AnnotationItem> annotations,
        int width,
        int height,
        int originX,
        int originY)
    {
        byte dimAlpha = AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(annotations);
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
