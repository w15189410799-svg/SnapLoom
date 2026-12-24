using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Text;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图实时矢量画布的全 13 种标注图元 DrawingContext 渲染实现（partial class）：
/// 共享 Core 的 AnnotationShapeMath / AnnotationPolylineMath / AnnotationStrokeMath / AnnotationGeometryMath，
/// 保证在任意缩放倍率（如 40% 长截图或 250% 放大）下预览与 SkiaSharp 烘焙 1:1 严格一致。
/// </summary>
public sealed partial class PinAnnotationCanvasElement
{
    private void DrawSingleAnnotation(
        DrawingContext dc,
        AnnotationItem item,
        PixelRect imageBounds,
        bool isInProgress)
    {
        switch (item)
        {
            case MosaicAnnotation mosaic:
                DrawMosaicAnnotation(dc, mosaic, imageBounds);
                break;

            case MosaicRectAnnotation mosaicRect:
                DrawMosaicRectAnnotation(dc, mosaicRect, imageBounds, isInProgress);
                break;

            case ShapeAnnotation shape:
                DrawShapeAnnotation(dc, shape);
                break;

            case ArrowAnnotation arrow:
                DrawPolylineArrowAnnotation(dc, arrow);
                break;

            case TextAnnotation text:
                DrawTextAnnotation(dc, text);
                break;

            case LineAnnotation line:
                DrawPolylineAnnotation(dc, line);
                break;

            case PenAnnotation pen:
                DrawSmoothColorStroke(dc, pen.Points, pen.Color, pen.StrokeWidth);
                break;

            case HighlighterAnnotation highlighter:
                DrawSmoothColorStroke(dc, highlighter.Points, highlighter.Color, highlighter.StrokeWidth);
                break;

            case HighlighterRectAnnotation highlighterRect:
                DrawHighlighterRectAnnotation(dc, highlighterRect, imageBounds, isInProgress);
                break;

            case EraserAnnotation eraser:
                DrawEraserAnnotation(dc, eraser);
                break;

            case EraserRectAnnotation eraserRect:
                DrawEraserRectAnnotation(dc, eraserRect, imageBounds, isInProgress);
                break;

            case StepAnnotation step:
                DrawStepAnnotation(dc, step);
                break;

            case LoupeAnnotation loupe:
                DrawLoupeAnnotation(dc, loupe, imageBounds);
                break;
        }
    }

    private void DrawShapeAnnotation(DrawingContext dc, ShapeAnnotation shape)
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

        double left = geom.Left * _displayScaleX;
        double top = geom.Top * _displayScaleY;
        double right = geom.Right * _displayScaleX;
        double bottom = geom.Bottom * _displayScaleY;
        double width = Math.Max(0.5, right - left);
        double height = Math.Max(0.5, bottom - top);

        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(shape.Color));
        Brush? fillBrush = shape.FillMode == AnnotationShapeFillMode.Fill ? brush : null;
        Pen? strokePen = null;
        if (shape.FillMode == AnnotationShapeFillMode.Stroke)
        {
            strokePen = new Pen(brush, Math.Max(0.75, Math.Max(1.0, shape.StrokeWidth) * UniformDisplayScale))
            {
                LineJoin = PenLineJoin.Miter
            };
            strokePen.Freeze();
        }

        Rect rect = new(left, top, width, height);
        switch (shape.ShapeKind)
        {
            case AnnotationShapeKind.Rectangle:
                dc.DrawRectangle(fillBrush, strokePen, rect);
                break;

            case AnnotationShapeKind.RoundedRectangle:
                dc.DrawRoundedRectangle(fillBrush, strokePen, rect, geom.CornerRadius * _displayScaleX, geom.CornerRadius * _displayScaleY);
                break;

            case AnnotationShapeKind.Ellipse:
                dc.DrawEllipse(fillBrush, strokePen, new Point(left + (width * 0.5), top + (height * 0.5)), width * 0.5, height * 0.5);
                break;
        }
    }

    private void DrawPolylineAnnotation(DrawingContext dc, LineAnnotation line)
    {
        IReadOnlyList<FloatPoint> vertices = AnnotationPolylineMath.CleanPolylineVertices(line.Points);
        if (vertices.Count < 2)
        {
            return;
        }

        double safeStroke = float.IsFinite(line.StrokeWidth) ? Math.Max(1.0, line.StrokeWidth) : 4.0;
        Pen pen = new(CreateFrozenBrush(ToWpfColor(line.Color)), Math.Max(0.75, safeStroke * UniformDisplayScale))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        dc.DrawGeometry(null, pen, BuildPolylineGeometry(vertices));
    }

    private void DrawPolylineArrowAnnotation(DrawingContext dc, ArrowAnnotation arrow)
    {
        PolylineArrowRenderGeometry geom = AnnotationPolylineMath.ComputePolylineArrowGeometry(arrow.Points, arrow.StrokeWidth);
        if (geom.IsEmpty)
        {
            return;
        }

        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(arrow.Color));

        if (!geom.IsLegacyTwoPointPolygon && geom.ShaftPoints.Count >= 2)
        {
            double safeStroke = float.IsFinite(arrow.StrokeWidth) ? Math.Max(1.5, arrow.StrokeWidth) : 4.0;
            Pen shaftPen = new(brush, Math.Max(0.75, safeStroke * UniformDisplayScale))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            shaftPen.Freeze();
            dc.DrawGeometry(null, shaftPen, BuildPolylineGeometry(geom.ShaftPoints));
        }

        if (geom.FillPolygon.Count >= 3)
        {
            StreamGeometry fillGeometry = new();
            using (StreamGeometryContext ctx = fillGeometry.Open())
            {
                ctx.BeginFigure(ToCanvasPoint(geom.FillPolygon[0].X, geom.FillPolygon[0].Y), isFilled: true, isClosed: true);
                for (int i = 1; i < geom.FillPolygon.Count; i++)
                {
                    ctx.LineTo(ToCanvasPoint(geom.FillPolygon[i].X, geom.FillPolygon[i].Y), isStroked: false, isSmoothJoin: false);
                }
            }

            fillGeometry.Freeze();
            dc.DrawGeometry(brush, null, fillGeometry);
        }
    }

    private void DrawTextAnnotation(DrawingContext dc, TextAnnotation textAnnotation)
    {
        if (string.IsNullOrEmpty(textAnnotation.Text))
        {
            return;
        }

        double logicalFontSize = Math.Max(1.0, Math.Max(10.0, textAnnotation.FontSize) * _displayScaleY);
        double logicalLineHeight = AnnotationStyleMetrics.GetLineHeight(textAnnotation.FontSize) * _displayScaleY;
        double startX = textAnnotation.Anchor.X * _displayScaleX;
        double startY = textAnnotation.Anchor.Y * _displayScaleY;
        double shadowOffsetX = Math.Max(0.5, _displayScaleX);
        double shadowOffsetY = Math.Max(0.5, _displayScaleY);

        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(textAnnotation.Color));
        Typeface textTypeface = SystemFontCatalog.ResolveAnnotationTypeface(textAnnotation.FontFamily);
        string[] lines = textAnnotation.Text.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            double y = startY + (i * logicalLineHeight);
            FormattedText shadowFt = new(
                line,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                textTypeface,
                logicalFontSize,
                AnnotationShadowBrush,
                _monitorDpiScaleX);
            dc.DrawText(shadowFt, new Point(startX + shadowOffsetX, y + shadowOffsetY));

            FormattedText textFt = new(
                line,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                textTypeface,
                logicalFontSize,
                brush,
                _monitorDpiScaleX);
            dc.DrawText(textFt, new Point(startX, y));
        }
    }

    private StreamGeometry BuildPolylineGeometry(IReadOnlyList<FloatPoint> vertices)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(ToCanvasPoint(vertices[0].X, vertices[0].Y), isFilled: false, isClosed: false);
            for (int i = 1; i < vertices.Count; i++)
            {
                ctx.LineTo(ToCanvasPoint(vertices[i].X, vertices[i].Y), isStroked: true, isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        return geometry;
    }
}
