using System.Globalization;
using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 步骤序号标号（StepAnnotation）的 SkiaSharp 烘焙实现（partial class）：
/// 渲染柔和投影 + 尖尾三角形 + 1.5px 对比外描边 + 实心圆 + 居中粗体高对比度数字，与 WPF 1:1 匹配。
/// </summary>
public static partial class AnnotationRenderer
{
    private static void DrawStep(SKCanvas canvas, StepAnnotation step, int originX, int originY)
    {
        float radius = MathF.Max(1f, step.Radius);
        float cx = step.Center.X - originX;
        float cy = step.Center.Y - originY;
        float borderW = AnnotationExplainerMath.StepBadgeBorderWidthPixels;

        StepBubbleTailTriangle tail = AnnotationExplainerMath.ComputeStepBubbleTailTriangle(
            step.Center,
            radius,
            step.TailTip);
        using SKPath? tailPath = !tail.IsEmpty ? BuildStepTailPath(tail, originX, originY) : null;

        // 1. 柔和投影
        using (SKPaint shadowPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = new SKColor(0, 0, 0, AnnotationExplainerMath.StepBadgeShadowAlpha)
        })
        {
            canvas.Save();
            canvas.Translate(0f, AnnotationExplainerMath.StepBadgeShadowOffsetYPixels);
            if (tailPath is not null)
            {
                canvas.DrawPath(tailPath, shadowPaint);
            }

            canvas.DrawCircle(cx, cy, radius + borderW, shadowPaint);
            canvas.Restore();
        }

        // 2. 1.5px 统一对比外描边（外扩描边后覆盖实心本体，保证圆与尖尾衔接处零内缝）
        SKColor borderColor = ToSkColor(AnnotationExplainerMath.GetStepBadgeBorderColor(step.Color));
        if (tailPath is not null)
        {
            using SKPaint tailBorderPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = borderW * 2f,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
                Color = borderColor
            };
            canvas.DrawPath(tailPath, tailBorderPaint);
        }

        using (SKPaint circleBorderPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = borderColor
        })
        {
            canvas.DrawCircle(cx, cy, radius + borderW, circleBorderPaint);
        }

        // 3. 尖尾三角形 + 实心圆本体
        using (SKPaint fillPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = ToSkColor(step.Color)
        })
        {
            if (tailPath is not null)
            {
                canvas.DrawPath(tailPath, fillPaint);
            }

            canvas.DrawCircle(cx, cy, radius, fillPaint);
        }

        // 4. 居中粗体数字（复用 TryCreateTextTypeface 确定性释放）
        string label = step.Number.ToString(CultureInfo.InvariantCulture);
        float fontSize = AnnotationStyleMetrics.GetStepBadgeFontSize(radius, step.Number);
        SKTypeface? ownedTypeface = TryCreateTextTypeface(AnnotationStyleMetrics.DefaultTextFontFamily, SKFontStyle.Bold);
        SKTypeface primaryTypeface = ownedTypeface ?? SKTypeface.Default;
        try
        {
            using SKPaint textPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ToSkColor(AnnotationExplainerMath.GetStepBadgeForegroundColor(step.Color)),
                Typeface = primaryTypeface,
                TextSize = fontSize,
                SubpixelText = true,
                LcdRenderText = false
            };

            SKRect textBounds = default;
            _ = textPaint.MeasureText(label, ref textBounds);
            canvas.DrawText(label, cx - textBounds.MidX, cy - textBounds.MidY, textPaint);
        }
        finally
        {
            if (ownedTypeface is not null && !ReferenceEquals(ownedTypeface, SKTypeface.Default))
            {
                ownedTypeface.Dispose();
            }
        }
    }

    private static SKPath BuildStepTailPath(StepBubbleTailTriangle tail, int originX, int originY)
    {
        SKPath path = new();
        path.MoveTo(tail.BaseLeft.X - originX, tail.BaseLeft.Y - originY);
        path.LineTo(tail.Tip.X - originX, tail.Tip.Y - originY);
        path.LineTo(tail.BaseRight.X - originX, tail.BaseRight.Y - originY);
        path.Close();
        return path;
    }
}
