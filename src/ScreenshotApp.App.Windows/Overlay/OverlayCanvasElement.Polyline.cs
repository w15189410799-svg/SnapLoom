using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Models;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 连续多点折线、折线箭头及多顶点锚点的 WPF 覆盖层实时预览渲染（partial class）。
/// 与 Core SkiaSharp 烘焙共享 AnnotationPolylineMath 纯几何公式，确保所见即所得 1:1 一致。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static void DrawPolylineAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        LineAnnotation line,
        double scaleX,
        double scaleY)
    {
        IReadOnlyList<FloatPoint> vertices = AnnotationPolylineMath.CleanPolylineVertices(line.Points);
        if (vertices.Count < 2)
        {
            return;
        }

        double safeStroke = float.IsFinite(line.StrokeWidth) ? Math.Max(1.0, line.StrokeWidth) : 4.0;
        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(line.Color));
        Pen pen = new(brush, safeStroke / scaleX)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        StreamGeometry geometry = BuildPolylineWpfGeometry(vertices, monitor, scaleX, scaleY);
        dc.DrawGeometry(null, pen, geometry);
    }

    private static void DrawPolylineArrowAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        ArrowAnnotation arrow,
        double scaleX,
        double scaleY)
    {
        PolylineArrowRenderGeometry geom = AnnotationPolylineMath.ComputePolylineArrowGeometry(
            arrow.Points,
            arrow.StrokeWidth);
        if (geom.IsEmpty)
        {
            return;
        }

        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(arrow.Color));

        if (!geom.IsLegacyTwoPointPolygon && geom.ShaftPoints.Count >= 2)
        {
            double safeStroke = float.IsFinite(arrow.StrokeWidth) ? Math.Max(1.5, arrow.StrokeWidth) : 4.0;
            Pen shaftPen = new(brush, safeStroke / scaleX)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            shaftPen.Freeze();

            StreamGeometry shaftGeometry = BuildPolylineWpfGeometry(geom.ShaftPoints, monitor, scaleX, scaleY);
            dc.DrawGeometry(null, shaftPen, shaftGeometry);
        }

        if (geom.FillPolygon.Count >= 3)
        {
            StreamGeometry fillGeometry = new();
            using (StreamGeometryContext ctx = fillGeometry.Open())
            {
                ctx.BeginFigure(
                    ToLocalPoint(geom.FillPolygon[0].X, geom.FillPolygon[0].Y, monitor, scaleX, scaleY),
                    isFilled: true,
                    isClosed: true);

                for (int i = 1; i < geom.FillPolygon.Count; i++)
                {
                    ctx.LineTo(
                        ToLocalPoint(geom.FillPolygon[i].X, geom.FillPolygon[i].Y, monitor, scaleX, scaleY),
                        isStroked: false,
                        isSmoothJoin: false);
                }
            }

            fillGeometry.Freeze();
            dc.DrawGeometry(brush, null, fillGeometry);
        }
    }

    private static void DrawClickPlacingPolylineMarkers(
        DrawingContext dc,
        MonitorInfo monitor,
        AnnotationSessionState annotations,
        double scaleX,
        double scaleY)
    {
        IReadOnlyList<PixelPoint> fixedPoints = annotations.ClickPlacingFixedPoints;
        for (int i = 0; i < fixedPoints.Count; i++)
        {
            double radiusLogical = i == 0 ? 4.5 : 3.5;
            DrawCircularHandle(dc, monitor, fixedPoints[i], radiusLogical, scaleX, scaleY);
        }
    }

    private static void DrawActivePolylineHandles(
        DrawingContext dc,
        MonitorInfo monitor,
        PolylineAnnotation polyline,
        double scaleX,
        double scaleY)
    {
        IReadOnlyList<PixelPoint> points = polyline.Points;
        for (int i = 0; i < points.Count; i++)
        {
            DrawCircularHandle(dc, monitor, points[i], radiusLogical: 4.5, scaleX, scaleY);
        }
    }

    private static StreamGeometry BuildPolylineWpfGeometry(
        IReadOnlyList<FloatPoint> vertices,
        MonitorInfo monitor,
        double scaleX,
        double scaleY)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(
                ToLocalPoint(vertices[0].X, vertices[0].Y, monitor, scaleX, scaleY),
                isFilled: false,
                isClosed: false);

            for (int i = 1; i < vertices.Count; i++)
            {
                ctx.LineTo(
                    ToLocalPoint(vertices[i].X, vertices[i].Y, monitor, scaleX, scaleY),
                    isStroked: true,
                    isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        return geometry;
    }
}
