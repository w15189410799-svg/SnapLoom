using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图实时矢量画布的平滑笔触、马赛克、记号笔与底图还原橡皮擦渲染扩展（partial class）。
/// </summary>
public sealed partial class PinAnnotationCanvasElement
{
    private void DrawSmoothColorStroke(
        DrawingContext dc,
        IReadOnlyList<PixelPoint> points,
        AnnotationColor color,
        float strokeWidth)
    {
        SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(points);
        if (smooth.IsEmpty)
        {
            return;
        }

        double safeStroke = Math.Max(1.0, strokeWidth);
        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(color));

        if (smooth.IsSinglePoint)
        {
            double radius = safeStroke * 0.5;
            dc.DrawEllipse(brush, null, ToCanvasPoint(smooth.Start.X, smooth.Start.Y), radius * _displayScaleX, radius * _displayScaleY);
            return;
        }

        Pen pen = new(brush, Math.Max(0.75, safeStroke * UniformDisplayScale))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, BuildSmoothGeometry(smooth));
    }

    private void DrawMosaicAnnotation(DrawingContext dc, MosaicAnnotation mosaic, PixelRect imageBounds)
    {
        IReadOnlyList<MosaicCell> cells = AnnotationGeometryMath.ComputeMosaicCells(
            mosaic.Points,
            mosaic.BrushRadius,
            mosaic.BlockSize,
            imageBounds);
        DrawMosaicCells(dc, cells, mosaic.BlockSize);
    }

    private void DrawMosaicRectAnnotation(
        DrawingContext dc,
        MosaicRectAnnotation mosaicRect,
        PixelRect imageBounds,
        bool isInProgress)
    {
        if (!isInProgress && mosaicRect.IsAutoRedacted && _isAutoRedactionPeekActive)
        {
            DrawAutoRedactedPeekPlaceholder(dc, mosaicRect.Bounds, imageBounds);
            return;
        }

        IReadOnlyList<MosaicCell> cells = AnnotationGeometryMath.ComputeMosaicCellsForRect(
            mosaicRect.Bounds,
            mosaicRect.BlockSize,
            imageBounds);
        DrawMosaicCells(dc, cells, mosaicRect.BlockSize);
        if (!SelectionMath.Clamp(mosaicRect.Bounds, imageBounds).IsEmpty)
        {
            LastRenderedSolidMosaicBlockCount++;
        }

        if (isInProgress)
        {
            DrawRegionMarqueeOutline(dc, mosaicRect.Bounds, imageBounds);
        }
    }

    private void DrawMosaicCells(DrawingContext dc, IReadOnlyList<MosaicCell> cells, int blockSize)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            PixelRect bounds = cells[i].PhysicalBounds;
            if (bounds.IsEmpty)
            {
                continue;
            }

            AnnotationColor avg = ResolveMosaicCellColor(blockSize, bounds);
            SolidColorBrush brush = CreateFrozenBrush(Color.FromArgb(255, avg.R, avg.G, avg.B));
            dc.DrawRectangle(brush, null, ToCanvasRect(bounds));
        }
    }

    private void DrawHighlighterRectAnnotation(
        DrawingContext dc,
        HighlighterRectAnnotation highlighterRect,
        PixelRect imageBounds,
        bool isInProgress)
    {
        PixelRect visible = SelectionMath.Clamp(highlighterRect.Bounds, imageBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        dc.DrawRectangle(CreateFrozenBrush(ToWpfColor(highlighterRect.Color)), null, ToCanvasRect(visible));
        if (isInProgress)
        {
            DrawRegionMarqueeOutline(dc, visible, imageBounds);
        }
    }

    private void DrawEraserAnnotation(DrawingContext dc, EraserAnnotation eraser)
    {
        DrawEraserAnnotationWithBrush(dc, eraser, _eraserBackgroundBrush);
    }

    private void DrawEraserAnnotationWithBrush(DrawingContext dc, EraserAnnotation eraser, Brush? eraserBrush)
    {
        if (eraserBrush is null)
        {
            return;
        }

        SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(eraser.Points);
        if (smooth.IsEmpty)
        {
            return;
        }

        double radius = Math.Max(1.0, eraser.BrushRadius);
        if (smooth.IsSinglePoint)
        {
            dc.DrawEllipse(eraserBrush, null, ToCanvasPoint(smooth.Start.X, smooth.Start.Y), radius * _displayScaleX, radius * _displayScaleY);
            return;
        }

        Pen pen = new(eraserBrush, Math.Max(1.0, radius * 2.0 * UniformDisplayScale))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, BuildSmoothGeometry(smooth));
    }

    private void DrawEraserRectAnnotation(
        DrawingContext dc,
        EraserRectAnnotation eraserRect,
        PixelRect imageBounds,
        bool isInProgress)
    {
        DrawEraserRectAnnotationWithBrush(dc, eraserRect, imageBounds, _eraserBackgroundBrush, isInProgress);
    }

    private void DrawEraserRectAnnotationWithBrush(
        DrawingContext dc,
        EraserRectAnnotation eraserRect,
        PixelRect imageBounds,
        Brush? eraserBrush,
        bool isInProgress)
    {
        if (eraserBrush is null)
        {
            return;
        }

        PixelRect visible = SelectionMath.Clamp(eraserRect.Bounds, imageBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        dc.DrawRectangle(eraserBrush, null, ToCanvasRect(visible));
        if (isInProgress)
        {
            DrawRegionMarqueeOutline(dc, visible, imageBounds);
        }
    }

    private StreamGeometry BuildSmoothGeometry(SmoothStrokePath smooth)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(ToCanvasPoint(smooth.Start.X, smooth.Start.Y), isFilled: false, isClosed: false);
            for (int i = 0; i < smooth.Curves.Count; i++)
            {
                SmoothQuadSegment seg = smooth.Curves[i];
                ctx.QuadraticBezierTo(
                    ToCanvasPoint(seg.Control.X, seg.Control.Y),
                    ToCanvasPoint(seg.End.X, seg.End.Y),
                    isStroked: true,
                    isSmoothJoin: true);
            }

            if (smooth.FinalLineEnd is { } end)
            {
                ctx.LineTo(ToCanvasPoint(end.X, end.Y), isStroked: true, isSmoothJoin: true);
            }
        }

        geometry.Freeze();
        return geometry;
    }
}
