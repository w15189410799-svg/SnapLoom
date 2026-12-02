using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 扩展标注 SkiaSharp 烘焙实现：直线、自由画笔、半透明记号笔与底图还原橡皮擦。
/// 与 WPF 覆盖层共享 AnnotationStrokeMath 几何公式与标准 SrcOver 混合语义，确保 1:1 一致。
/// </summary>
public static partial class AnnotationRenderer
{
    private static void DrawPen(SKCanvas canvas, PenAnnotation pen, int originX, int originY)
    {
        DrawSmoothColorStroke(canvas, pen.Points, pen.Color, pen.StrokeWidth, originX, originY);
    }

    private static void DrawHighlighter(SKCanvas canvas, HighlighterAnnotation highlighter, int originX, int originY)
    {
        DrawSmoothColorStroke(canvas, highlighter.Points, highlighter.Color, highlighter.StrokeWidth, originX, originY);
    }

    private static void DrawSmoothColorStroke(
        SKCanvas canvas,
        IReadOnlyList<PixelPoint> points,
        AnnotationColor color,
        float strokeWidth,
        int originX,
        int originY)
    {
        SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(points);
        if (smooth.IsEmpty)
        {
            return;
        }

        float safeStroke = MathF.Max(1f, strokeWidth);
        SKColor skColor = ToSkColor(color);

        if (smooth.IsSinglePoint)
        {
            using SKPaint fillPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                BlendMode = SKBlendMode.SrcOver,
                Color = skColor
            };

            canvas.DrawCircle(
                smooth.Start.X - originX,
                smooth.Start.Y - originY,
                safeStroke * 0.5f,
                fillPaint);
            return;
        }

        // 单次 DrawPath 描边整条轨迹，保证半透明记号笔内部拐角/折返不会二次混合变深。
        using SKPath path = BuildSmoothSkPath(smooth, originX, originY);
        using SKPaint strokePaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = safeStroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            BlendMode = SKBlendMode.SrcOver,
            Color = skColor
        };

        canvas.DrawPath(path, strokePaint);
    }

    /// <summary>
    /// 橡皮擦通过原始底图着色器（SKShader）沿擦除轨迹 1:1 精确还原被涂抹区域的原始像素，
    /// 可局部擦除任意前置标注并完整兼容 Undo/Redo 与后续叠加标注。
    /// </summary>
    private static void DrawEraser(
        SKCanvas canvas,
        SKImage baseImage,
        EraserAnnotation eraser,
        int originX,
        int originY)
    {
        SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(eraser.Points);
        if (smooth.IsEmpty)
        {
            return;
        }

        float radius = MathF.Max(1f, eraser.BrushRadius);
        using SKShader? baseShader = baseImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        if (baseShader is null)
        {
            return;
        }

        if (smooth.IsSinglePoint)
        {
            using SKPaint fillPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                BlendMode = SKBlendMode.SrcOver,
                Shader = baseShader
            };

            canvas.DrawCircle(
                smooth.Start.X - originX,
                smooth.Start.Y - originY,
                radius,
                fillPaint);
            return;
        }

        using SKPath path = BuildSmoothSkPath(smooth, originX, originY);
        using SKPaint strokePaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = radius * 2f,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            BlendMode = SKBlendMode.SrcOver,
            Shader = baseShader
        };

        canvas.DrawPath(path, strokePaint);
    }

    private static SKPath BuildSmoothSkPath(SmoothStrokePath smooth, int originX, int originY)
    {
        SKPath path = new();
        path.MoveTo(smooth.Start.X - originX, smooth.Start.Y - originY);

        for (int i = 0; i < smooth.Curves.Count; i++)
        {
            SmoothQuadSegment seg = smooth.Curves[i];
            path.QuadTo(
                seg.Control.X - originX,
                seg.Control.Y - originY,
                seg.End.X - originX,
                seg.End.Y - originY);
        }

        if (smooth.FinalLineEnd is { } end)
        {
            path.LineTo(end.X - originX, end.Y - originY);
        }

        return path;
    }
}
