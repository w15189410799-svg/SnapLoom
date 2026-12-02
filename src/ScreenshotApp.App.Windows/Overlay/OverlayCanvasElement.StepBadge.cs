using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Models;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 步骤序号标号（StepAnnotation）的 WPF 覆盖层 1:1 实时预览渲染（partial class）。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static readonly SolidColorBrush StepBadgeShadowBrush =
        CreateFrozenBrush(Color.FromArgb(AnnotationExplainerMath.StepBadgeShadowAlpha, 0, 0, 0));
    private static readonly Typeface StepBadgeTypeface =
        new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static void DrawStepAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        StepAnnotation step,
        double scaleX,
        double scaleY)
    {
        double radiusPx = Math.Max(1.0, step.Radius);
        double borderPx = AnnotationExplainerMath.StepBadgeBorderWidthPixels;
        Point center = ToLocalPoint(step.Center.X, step.Center.Y, monitor, scaleX, scaleY);
        double rx = radiusPx / scaleX;
        double ry = radiusPx / scaleY;
        double borderX = borderPx / scaleX;
        double borderY = borderPx / scaleY;
        double shadowOffsetY = AnnotationExplainerMath.StepBadgeShadowOffsetYPixels / scaleY;

        StepBubbleTailTriangle tail = AnnotationExplainerMath.ComputeStepBubbleTailTriangle(step.Center, step.Radius, step.TailTip);
        StreamGeometry? tailGeom = !tail.IsEmpty ? BuildStepTailGeometry(tail, monitor, scaleX, scaleY, 0.0) : null;

        if (!tail.IsEmpty)
        {
            dc.DrawGeometry(StepBadgeShadowBrush, null, BuildStepTailGeometry(tail, monitor, scaleX, scaleY, shadowOffsetY));
        }

        dc.DrawEllipse(StepBadgeShadowBrush, null, new Point(center.X, center.Y + shadowOffsetY), rx + borderX, ry + borderY);

        SolidColorBrush borderBrush = CreateFrozenBrush(ToWpfColor(AnnotationExplainerMath.GetStepBadgeBorderColor(step.Color)));
        if (tailGeom is not null)
        {
            Pen tailBorderPen = new(borderBrush, borderX * 2.0)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            tailBorderPen.Freeze();
            dc.DrawGeometry(null, tailBorderPen, tailGeom);
        }

        dc.DrawEllipse(borderBrush, null, center, rx + borderX, ry + borderY);

        SolidColorBrush fillBrush = CreateFrozenBrush(ToWpfColor(step.Color));
        if (tailGeom is not null)
        {
            dc.DrawGeometry(fillBrush, null, tailGeom);
        }

        dc.DrawEllipse(fillBrush, null, center, rx, ry);

        string label = step.Number.ToString(CultureInfo.InvariantCulture);
        double logicalFontSize = AnnotationStyleMetrics.GetStepBadgeFontSize(step.Radius, step.Number) / scaleY;
        SolidColorBrush fgBrush = CreateFrozenBrush(ToWpfColor(AnnotationExplainerMath.GetStepBadgeForegroundColor(step.Color)));
        FormattedText ft = new(
            label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            StepBadgeTypeface,
            logicalFontSize,
            fgBrush,
            scaleX);
        dc.DrawText(ft, new Point(center.X - (ft.Width * 0.5), center.Y - (ft.Height * 0.5)));
    }

    private static StreamGeometry BuildStepTailGeometry(
        StepBubbleTailTriangle tail,
        MonitorInfo monitor,
        double scaleX,
        double scaleY,
        double offsetLogicalY)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            Point p0 = ToLocalPoint(tail.BaseLeft.X, tail.BaseLeft.Y, monitor, scaleX, scaleY);
            Point p1 = ToLocalPoint(tail.Tip.X, tail.Tip.Y, monitor, scaleX, scaleY);
            Point p2 = ToLocalPoint(tail.BaseRight.X, tail.BaseRight.Y, monitor, scaleX, scaleY);
            ctx.BeginFigure(new Point(p0.X, p0.Y + offsetLogicalY), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(p1.X, p1.Y + offsetLogicalY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(p2.X, p2.Y + offsetLogicalY), isStroked: true, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static void DrawSmoothDimEraserMask(
        DrawingContext dc,
        MonitorInfo monitor,
        EraserAnnotation brushEraser,
        Brush dimBrush,
        double scaleX,
        double scaleY)
    {
        SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(brushEraser.Points);
        if (smooth.IsEmpty)
        {
            return;
        }

        double radius = Math.Max(1.0, brushEraser.BrushRadius);
        if (smooth.IsSinglePoint)
        {
            dc.DrawEllipse(dimBrush, null, ToLocalPoint(smooth.Start.X, smooth.Start.Y, monitor, scaleX, scaleY), radius / scaleX, radius / scaleY);
            return;
        }

        StreamGeometry geom = BuildSmoothWpfGeometry(smooth, monitor, scaleX, scaleY);
        Pen pen = new(dimBrush, (radius * 2.0) / scaleX)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geom);
    }
}
