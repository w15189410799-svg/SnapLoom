using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 扩展标注的 WPF 覆盖层实时预览渲染（直线、自由画笔、半透明记号笔、底图还原橡皮擦与橡皮擦光标环）。
/// 与 Core SkiaSharp 烘焙共享 AnnotationStrokeMath 几何路径与 SrcOver 混合语义，保证所见即所得 1:1 匹配。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static readonly SolidColorBrush EraserRingOuterBrush = CreateFrozenBrush(Color.FromArgb(190, 15, 23, 42));
    private static readonly SolidColorBrush EraserRingInnerBrush = CreateFrozenBrush(Color.FromArgb(235, 255, 255, 255));

    private static void DrawPenAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        PenAnnotation penAnnotation,
        double scaleX,
        double scaleY)
    {
        DrawSmoothColorStroke(dc, monitor, penAnnotation.Points, penAnnotation.Color, penAnnotation.StrokeWidth, scaleX, scaleY);
    }

    private static void DrawHighlighterAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        HighlighterAnnotation highlighter,
        double scaleX,
        double scaleY)
    {
        DrawSmoothColorStroke(dc, monitor, highlighter.Points, highlighter.Color, highlighter.StrokeWidth, scaleX, scaleY);
    }

    private static void DrawSmoothColorStroke(
        DrawingContext dc,
        MonitorInfo monitor,
        IReadOnlyList<PixelPoint> points,
        AnnotationColor color,
        float strokeWidth,
        double scaleX,
        double scaleY)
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
            dc.DrawEllipse(
                brush,
                null,
                ToLocalPoint(smooth.Start.X, smooth.Start.Y, monitor, scaleX, scaleY),
                radius / scaleX,
                radius / scaleY);
            return;
        }

        // 单次 DrawGeometry 描边整条轨迹，防止半透明记号笔内部折返出现自叠加变深。
        StreamGeometry geometry = BuildSmoothWpfGeometry(smooth, monitor, scaleX, scaleY);
        Pen pen = new(brush, safeStroke / scaleX)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        dc.DrawGeometry(null, pen, geometry);
    }

    private void DrawEraserAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        EraserAnnotation eraser,
        double scaleX,
        double scaleY)
    {
        DrawEraserAnnotationWithBrush(dc, monitor, eraser, _eraserBackgroundBrush, scaleX, scaleY);
    }

    private static void DrawEraserAnnotationWithBrush(
        DrawingContext dc,
        MonitorInfo monitor,
        EraserAnnotation eraser,
        Brush? eraserBrush,
        double scaleX,
        double scaleY)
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
            dc.DrawEllipse(
                eraserBrush,
                null,
                ToLocalPoint(smooth.Start.X, smooth.Start.Y, monitor, scaleX, scaleY),
                radius / scaleX,
                radius / scaleY);
            return;
        }

        StreamGeometry geometry = BuildSmoothWpfGeometry(smooth, monitor, scaleX, scaleY);
        Pen pen = new(eraserBrush, (radius * 2.0) / scaleX)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        dc.DrawGeometry(null, pen, geometry);
    }

    private static void DrawEraserCursorPreview(
        DrawingContext dc,
        MonitorInfo monitor,
        SelectionSessionState session,
        AnnotationSessionState annotations,
        LogicalRect localClipRect,
        double scaleX,
        double scaleY)
    {
        float radius = AnnotationStyleMetrics.GetEraserBrushRadius(annotations.SizePreset, scaleX);
        Point center = ToLocalPoint(session.CursorX, session.CursorY, monitor, scaleX, scaleY);
        double rx = radius / scaleX;
        double ry = radius / scaleY;

        Pen outerPen = new(EraserRingOuterBrush, 2.5 / scaleX);
        outerPen.Freeze();
        Pen innerPen = new(EraserRingInnerBrush, 1.25 / scaleX);
        innerPen.Freeze();

        dc.PushClip(new RectangleGeometry(new Rect(localClipRect.X, localClipRect.Y, localClipRect.Width, localClipRect.Height)));
        try
        {
            dc.DrawEllipse(null, outerPen, center, rx, ry);
            dc.DrawEllipse(null, innerPen, center, rx, ry);
        }
        finally
        {
            dc.Pop();
        }
    }

    private static StreamGeometry BuildSmoothWpfGeometry(
        SmoothStrokePath smooth,
        MonitorInfo monitor,
        double scaleX,
        double scaleY)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(
                ToLocalPoint(smooth.Start.X, smooth.Start.Y, monitor, scaleX, scaleY),
                isFilled: false,
                isClosed: false);

            for (int i = 0; i < smooth.Curves.Count; i++)
            {
                SmoothQuadSegment seg = smooth.Curves[i];
                ctx.QuadraticBezierTo(
                    ToLocalPoint(seg.Control.X, seg.Control.Y, monitor, scaleX, scaleY),
                    ToLocalPoint(seg.End.X, seg.End.Y, monitor, scaleX, scaleY),
                    isStroked: true,
                    isSmoothJoin: true);
            }

            if (smooth.FinalLineEnd is { } end)
            {
                ctx.LineTo(
                    ToLocalPoint(end.X, end.Y, monitor, scaleX, scaleY),
                    isStroked: true,
                    isSmoothJoin: true);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point ToLocalPoint(float physicalX, float physicalY, MonitorInfo monitor, double scaleX, double scaleY)
    {
        return new Point(
            (physicalX - monitor.PhysicalBounds.Left) / scaleX,
            (physicalY - monitor.PhysicalBounds.Top) / scaleY);
    }
}
