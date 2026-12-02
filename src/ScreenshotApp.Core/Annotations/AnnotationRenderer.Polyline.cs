using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 连续多点折线与折线箭头的 SkiaSharp 烘焙渲染实现（partial class）。
/// 与 WPF 覆盖层共享 AnnotationPolylineMath 纯几何公式，确保所见即所得 1:1 严格一致。
/// </summary>
public static partial class AnnotationRenderer
{
    private static void DrawPolyline(SKCanvas canvas, LineAnnotation line, int originX, int originY)
    {
        IReadOnlyList<FloatPoint> vertices = AnnotationPolylineMath.CleanPolylineVertices(line.Points);
        if (vertices.Count < 2)
        {
            return;
        }

        float safeStroke = float.IsFinite(line.StrokeWidth) ? MathF.Max(1f, line.StrokeWidth) : 4f;

        using SKPath path = BuildPolylineSkPath(vertices, originX, originY);
        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = safeStroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            BlendMode = SKBlendMode.SrcOver,
            Color = ToSkColor(line.Color)
        };

        canvas.DrawPath(path, paint);
    }

    private static void DrawPolylineArrow(SKCanvas canvas, ArrowAnnotation arrow, int originX, int originY)
    {
        PolylineArrowRenderGeometry geom = AnnotationPolylineMath.ComputePolylineArrowGeometry(
            arrow.Points,
            arrow.StrokeWidth);
        if (geom.IsEmpty)
        {
            return;
        }

        SKColor color = ToSkColor(arrow.Color);

        if (!geom.IsLegacyTwoPointPolygon && geom.ShaftPoints.Count >= 2)
        {
            float safeStroke = float.IsFinite(arrow.StrokeWidth) ? MathF.Max(1.5f, arrow.StrokeWidth) : 4f;
            using SKPath shaftPath = BuildPolylineSkPath(geom.ShaftPoints, originX, originY);
            using SKPaint shaftPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = safeStroke,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                BlendMode = SKBlendMode.SrcOver,
                Color = color
            };

            canvas.DrawPath(shaftPath, shaftPaint);
        }

        if (geom.FillPolygon.Count >= 3)
        {
            using SKPath fillPath = new();
            fillPath.MoveTo(geom.FillPolygon[0].X - originX, geom.FillPolygon[0].Y - originY);
            for (int i = 1; i < geom.FillPolygon.Count; i++)
            {
                fillPath.LineTo(geom.FillPolygon[i].X - originX, geom.FillPolygon[i].Y - originY);
            }

            fillPath.Close();

            using SKPaint fillPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                BlendMode = SKBlendMode.SrcOver,
                Color = color
            };

            canvas.DrawPath(fillPath, fillPaint);
        }
    }

    private static SKPath BuildPolylineSkPath(IReadOnlyList<FloatPoint> vertices, int originX, int originY)
    {
        SKPath path = new();
        path.MoveTo(vertices[0].X - originX, vertices[0].Y - originY);
        for (int i = 1; i < vertices.Count; i++)
        {
            path.LineTo(vertices[i].X - originX, vertices[i].Y - originY);
        }

        return path;
    }
}
