using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图实时矢量画布的步骤序号标号（StepAnnotation）1:1 缩放渲染扩展（partial class）。
/// </summary>
public sealed partial class PinAnnotationCanvasElement
{
    private static readonly SolidColorBrush StepBadgeShadowBrush =
        CreateFrozenBrush(Color.FromArgb(AnnotationExplainerMath.StepBadgeShadowAlpha, 0, 0, 0));
    private static readonly Typeface StepBadgeTypeface =
        new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private void DrawStepAnnotation(DrawingContext dc, StepAnnotation step)
    {
        double radiusPx = Math.Max(1.0, step.Radius);
        double borderPx = AnnotationExplainerMath.StepBadgeBorderWidthPixels;
        Point center = ToCanvasPoint(step.Center.X, step.Center.Y);
        double rx = radiusPx * _displayScaleX;
        double ry = radiusPx * _displayScaleY;
        double borderX = borderPx * _displayScaleX;
        double borderY = borderPx * _displayScaleY;
        double shadowOffsetY = AnnotationExplainerMath.StepBadgeShadowOffsetYPixels * _displayScaleY;

        StepBubbleTailTriangle tail = AnnotationExplainerMath.ComputeStepBubbleTailTriangle(step.Center, step.Radius, step.TailTip);
        StreamGeometry? tailGeom = !tail.IsEmpty ? BuildStepTailGeometry(tail, 0.0) : null;

        if (!tail.IsEmpty)
        {
            dc.DrawGeometry(StepBadgeShadowBrush, null, BuildStepTailGeometry(tail, shadowOffsetY));
        }

        dc.DrawEllipse(StepBadgeShadowBrush, null, new Point(center.X, center.Y + shadowOffsetY), rx + borderX, ry + borderY);

        SolidColorBrush borderBrush = CreateFrozenBrush(ToWpfColor(AnnotationExplainerMath.GetStepBadgeBorderColor(step.Color)));
        if (tailGeom is not null)
        {
            Pen tailBorderPen = new(borderBrush, Math.Max(0.75, borderPx * 2.0 * UniformDisplayScale))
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
        double logicalFontSize = Math.Max(1.0, AnnotationStyleMetrics.GetStepBadgeFontSize(step.Radius, step.Number) * _displayScaleY);
        SolidColorBrush fgBrush = CreateFrozenBrush(ToWpfColor(AnnotationExplainerMath.GetStepBadgeForegroundColor(step.Color)));
        FormattedText ft = new(
            label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            StepBadgeTypeface,
            logicalFontSize,
            fgBrush,
            _monitorDpiScaleX);
        dc.DrawText(ft, new Point(center.X - (ft.Width * 0.5), center.Y - (ft.Height * 0.5)));
    }

    private StreamGeometry BuildStepTailGeometry(StepBubbleTailTriangle tail, double offsetLogicalY)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            Point p0 = ToCanvasPoint(tail.BaseLeft.X, tail.BaseLeft.Y);
            Point p1 = ToCanvasPoint(tail.Tip.X, tail.Tip.Y);
            Point p2 = ToCanvasPoint(tail.BaseRight.X, tail.BaseRight.Y);
            ctx.BeginFigure(new Point(p0.X, p0.Y + offsetLogicalY), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(p1.X, p1.Y + offsetLogicalY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(p2.X, p2.Y + offsetLogicalY), isStroked: true, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private void DrawSmoothDimEraserMask(DrawingContext dc, EraserAnnotation brushEraser, Brush dimBrush)
    {
        SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(brushEraser.Points);
        if (smooth.IsEmpty)
        {
            return;
        }

        double radius = Math.Max(1.0, brushEraser.BrushRadius);
        if (smooth.IsSinglePoint)
        {
            dc.DrawEllipse(dimBrush, null, ToCanvasPoint(smooth.Start.X, smooth.Start.Y), radius * _displayScaleX, radius * _displayScaleY);
            return;
        }

        Pen pen = new(dimBrush, Math.Max(1.0, radius * 2.0 * UniformDisplayScale))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, BuildSmoothGeometry(smooth));
    }

    private void ReplaySubsequentBaseLayersInsideEraser(
        DrawingContext dc,
        AnnotationItem eraserItem,
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        int eraserCommittedIndex,
        PixelRect imageBounds)
    {
        if (eraserCommittedIndex < 0 || !HasMosaicAfterIndex(committed, inProgress, eraserCommittedIndex))
        {
            return;
        }

        Geometry? eraserClip = BuildEraserClipGeometry(eraserItem, imageBounds);
        if (eraserClip is null)
        {
            return;
        }

        int savedSolidCount = LastRenderedSolidMosaicBlockCount;
        int savedPeekCount = LastRenderedPeekBlockCount;
        dc.PushClip(eraserClip);
        try
        {
            for (int j = eraserCommittedIndex + 1; j < committed.Count; j++)
            {
                if (committed[j] is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
                {
                    DrawSingleAnnotation(dc, committed[j], imageBounds, isInProgress: false);
                }
            }

            if (inProgress is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
            {
                DrawSingleAnnotation(dc, inProgress, imageBounds, isInProgress: false);
            }
        }
        finally
        {
            dc.Pop();
            LastRenderedSolidMosaicBlockCount = savedSolidCount;
            LastRenderedPeekBlockCount = savedPeekCount;
        }
    }

    private static bool HasMosaicAfterIndex(IReadOnlyList<AnnotationItem> committed, AnnotationItem? inProgress, int eraserCommittedIndex)
    {
        for (int j = eraserCommittedIndex + 1; j < committed.Count; j++)
        {
            if (committed[j] is MosaicAnnotation or MosaicRectAnnotation)
            {
                return true;
            }
        }

        return inProgress is MosaicAnnotation or MosaicRectAnnotation;
    }

    private Geometry? BuildEraserClipGeometry(AnnotationItem eraserItem, PixelRect imageBounds)
    {
        if (eraserItem is EraserRectAnnotation rectEraser)
        {
            PixelRect visible = SelectionMath.Clamp(rectEraser.Bounds, imageBounds);
            if (visible.IsEmpty)
            {
                return null;
            }

            RectangleGeometry rectGeom = new(ToCanvasRect(visible));
            rectGeom.Freeze();
            return rectGeom;
        }

        if (eraserItem is EraserAnnotation brushEraser)
        {
            SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(brushEraser.Points);
            if (smooth.IsEmpty)
            {
                return null;
            }

            double radius = Math.Max(1.0, brushEraser.BrushRadius);
            if (smooth.IsSinglePoint)
            {
                EllipseGeometry circle = new(ToCanvasPoint(smooth.Start.X, smooth.Start.Y), radius * _displayScaleX, radius * _displayScaleY);
                circle.Freeze();
                return circle;
            }

            StreamGeometry strokePath = BuildSmoothGeometry(smooth);
            Pen widenPen = new(Brushes.Black, Math.Max(1.0, radius * 2.0 * UniformDisplayScale))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            widenPen.Freeze();
            PathGeometry widened = strokePath.GetWidenedPathGeometry(widenPen);
            widened.Freeze();
            return widened;
        }

        return null;
    }
}
