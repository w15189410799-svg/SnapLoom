using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 扩展矢量图形（矩形 / 圆角矩形 / 椭圆 × 空心描边 / 实心填充）与三类矩形区域工具（马赛克 / 记号笔 / 橡皮擦拉框）SkiaSharp 烘焙实现。
/// 与 WPF 覆盖层共享 AnnotationShapeMath 与 AnnotationGeometryMath，保证预览与导出 1:1 一致。
/// </summary>
public static partial class AnnotationRenderer
{
    private static void DrawShape(SKCanvas canvas, ShapeAnnotation shape, int originX, int originY)
    {
        if (shape.Bounds.IsEmpty)
        {
            return;
        }

        ShapeRenderGeometry geom = AnnotationShapeMath.ComputeShapeRenderGeometry(
            shape.Bounds,
            shape.StrokeWidth,
            shape.FillMode,
            shape.ShapeKind);

        SKRect localRect = new(
            geom.Left - originX,
            geom.Top - originY,
            geom.Right - originX,
            geom.Bottom - originY);

        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = shape.FillMode == AnnotationShapeFillMode.Fill ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
            StrokeWidth = MathF.Max(1f, shape.StrokeWidth),
            StrokeJoin = SKStrokeJoin.Miter,
            BlendMode = SKBlendMode.SrcOver,
            Color = ToSkColor(shape.Color)
        };

        switch (shape.ShapeKind)
        {
            case AnnotationShapeKind.Rectangle:
                canvas.DrawRect(localRect, paint);
                break;

            case AnnotationShapeKind.RoundedRectangle:
                canvas.DrawRoundRect(localRect, geom.CornerRadius, geom.CornerRadius, paint);
                break;

            case AnnotationShapeKind.Ellipse:
                canvas.DrawOval(localRect, paint);
                break;
        }
    }

    private static void DrawMosaicRect(
        SKCanvas canvas,
        CapturedImage sourceImage,
        MosaicRectAnnotation mosaicRect,
        PixelRect originBounds,
        PixelRect? mosaicSelectionBounds = null,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler = null)
    {
        PixelRect effectiveSelectionBounds = mosaicSelectionBounds ?? originBounds;
        IReadOnlyList<MosaicCell> cells = AnnotationGeometryMath.ComputeMosaicCellsForRect(
            mosaicRect.Bounds,
            mosaicRect.BlockSize,
            effectiveSelectionBounds);
        DrawMosaicCells(canvas, sourceImage, cells, originBounds, mosaicColorSampler);
    }

    private static void DrawMosaicCells(
        SKCanvas canvas,
        CapturedImage sourceImage,
        IReadOnlyList<MosaicCell> cells,
        PixelRect originBounds,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler = null)
    {
        if (cells.Count == 0)
        {
            return;
        }

        ReadOnlySpan<byte> pixels = sourceImage.GetPixelBytes();
        int imgW = sourceImage.Width;
        int imgH = sourceImage.Height;
        int rowBytes = sourceImage.Stride;

        using SKPaint fillPaint = new()
        {
            IsAntialias = false,
            Style = SKPaintStyle.Fill
        };

        for (int i = 0; i < cells.Count; i++)
        {
            PixelRect phys = cells[i].PhysicalBounds;
            PixelRect visiblePhys = SelectionMath.Clamp(phys, originBounds);
            if (visiblePhys.IsEmpty)
            {
                continue;
            }

            PixelRect localDraw = new(
                visiblePhys.Left - originBounds.Left,
                visiblePhys.Top - originBounds.Top,
                visiblePhys.Width,
                visiblePhys.Height);
            AnnotationColor avg = mosaicColorSampler is not null
                ? mosaicColorSampler(phys)
                : AnnotationGeometryMath.SampleAverageBgra(pixels, imgW, imgH, rowBytes, localDraw);
            fillPaint.Color = ToSkColor(avg);
            canvas.DrawRect(localDraw.Left, localDraw.Top, localDraw.Width, localDraw.Height, fillPaint);
        }
    }

    private static void DrawHighlighterRect(
        SKCanvas canvas,
        HighlighterRectAnnotation highlighterRect,
        int originX,
        int originY)
    {
        if (highlighterRect.Bounds.IsEmpty)
        {
            return;
        }

        float left = highlighterRect.Bounds.Left - originX;
        float top = highlighterRect.Bounds.Top - originY;
        float width = highlighterRect.Bounds.Width;
        float height = highlighterRect.Bounds.Height;

        using SKPaint fillPaint = new()
        {
            IsAntialias = false,
            Style = SKPaintStyle.Fill,
            BlendMode = SKBlendMode.SrcOver,
            Color = ToSkColor(highlighterRect.Color)
        };

        canvas.DrawRect(left, top, width, height, fillPaint);
    }

    private static void DrawEraserRect(
        SKCanvas canvas,
        SKImage baseImage,
        EraserRectAnnotation eraserRect,
        int originX,
        int originY)
    {
        if (eraserRect.Bounds.IsEmpty)
        {
            return;
        }

        int left = Math.Clamp(eraserRect.Bounds.Left - originX, 0, baseImage.Width);
        int top = Math.Clamp(eraserRect.Bounds.Top - originY, 0, baseImage.Height);
        int right = Math.Clamp(eraserRect.Bounds.Right - originX, 0, baseImage.Width);
        int bottom = Math.Clamp(eraserRect.Bounds.Bottom - originY, 0, baseImage.Height);
        if (right <= left || bottom <= top)
        {
            return;
        }

        SKRect rect = new(left, top, right, bottom);
        using SKPaint exactPaint = new()
        {
            IsAntialias = false,
            FilterQuality = SKFilterQuality.None,
            BlendMode = SKBlendMode.SrcOver
        };

        canvas.DrawImage(baseImage, rect, rect, exactPaint);
    }
}
