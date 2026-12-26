using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图实时矢量画布的交互辅助叠加层渲染（partial class）：
/// 活跃矢量标注控制锚点、多点折线拐点标、橡皮擦光标环、区域拉框虚线轮廓与自动脱敏块悬停/Alt 透视覆盖层。
/// </summary>
public sealed partial class PinAnnotationCanvasElement
{
    private void DrawActiveAnnotationOverlay(DrawingContext dc, AnnotationSessionState session)
    {
        if (session.IsClickPlacingLine && session.InProgressItem is PolylineAnnotation)
        {
            IReadOnlyList<PixelPoint> fixedPoints = session.ClickPlacingFixedPoints;
            for (int i = 0; i < fixedPoints.Count; i++)
            {
                DrawCircularHandle(dc, fixedPoints[i], radiusLogical: i == 0 ? 4.5 : 3.5);
            }

            return;
        }

        if (session.ActiveAnnotation is not { } active)
        {
            return;
        }

        switch (active)
        {
            case PolylineAnnotation polyline:
                for (int i = 0; i < polyline.Points.Count; i++)
                {
                    DrawCircularHandle(dc, polyline.Points[i], radiusLogical: 4.5);
                }

                break;

            case ShapeAnnotation shape when !shape.Bounds.IsEmpty:
                if (shape.ShapeKind is AnnotationShapeKind.Ellipse or AnnotationShapeKind.RoundedRectangle)
                {
                    DrawDashedBoundsRect(dc, ToCanvasRect(shape.Bounds));
                }

                (AnnotationEditHandle Handle, PixelPoint Position)[] handles = AnnotationEditMath.GetShapeHandlePoints(shape.Bounds);
                for (int i = 0; i < handles.Length; i++)
                {
                    DrawCircularHandle(dc, handles[i].Position, radiusLogical: 4.0);
                }

                break;

            case TextAnnotation text:
                double textHitDpiScale = ComputeTextHitDpiScale();
                PixelRect textFrame = AnnotationEditMath.GetTextFrameBounds(text, textHitDpiScale);
                DrawDashedBoundsRect(dc, ToCanvasRect(textFrame));
                (AnnotationEditHandle Handle, PixelPoint Position)[] textHandles = AnnotationEditMath.GetTextCornerHandlePoints(textFrame);
                for (int i = 0; i < textHandles.Length; i++)
                {
                    DrawCircularHandle(dc, textHandles[i].Position, radiusLogical: 4.0);
                }

                break;

            case StepAnnotation step:
                Point stepCenter = ToCanvasPoint(step.Center.X, step.Center.Y);
                double haloPx = Math.Max(1.0, step.Radius) + AnnotationExplainerMath.StepBadgeBorderWidthPixels + 3.0;
                Pen haloUnderlay = new(ActiveDashUnderlayBrush, 1.5);
                haloUnderlay.Freeze();
                Pen haloDash = new(ActiveDashForegroundBrush, 1.1) { DashStyle = ActiveFrameDashStyle };
                haloDash.Freeze();
                dc.DrawEllipse(null, haloUnderlay, stepCenter, haloPx * _displayScaleX, haloPx * _displayScaleY);
                dc.DrawEllipse(null, haloDash, stepCenter, haloPx * _displayScaleX, haloPx * _displayScaleY);

                if (AnnotationExplainerMath.HasVisibleTail(step) && step.TailTip is { } tip)
                {
                    DrawCircularHandle(dc, tip, radiusLogical: 4.5);
                }

                break;

            case SpotlightAnnotation spotlight when !spotlight.Bounds.IsEmpty:
                DrawDashedBoundsRect(dc, ToCanvasRect(spotlight.Bounds));
                (AnnotationEditHandle Handle, PixelPoint Position)[] spotHandles = AnnotationEditMath.GetShapeHandlePoints(spotlight.Bounds);
                for (int i = 0; i < spotHandles.Length; i++)
                {
                    DrawCircularHandle(dc, spotHandles[i].Position, radiusLogical: 4.0);
                }

                break;

            case LoupeAnnotation loupe:
                (AnnotationEditHandle Handle, PixelPoint Position)[] loupeHandles = AnnotationLoupeMath.GetResizeHandlePoints(loupe);
                for (int i = 0; i < loupeHandles.Length; i++)
                {
                    DrawCircularHandle(dc, loupeHandles[i].Position, radiusLogical: 4.0);
                }

                DrawLoupeSourceReticleHandle(dc, loupe.SourceCenter);
                break;
        }
    }

    internal double ComputeTextHitDpiScale()
    {
        return PinAnnotationMath.ComputeSelectHitDpiScale(
            _monitorDpiScaleX,
            _displayScaleX * _monitorDpiScaleX);
    }

    private void DrawLoupeSourceReticleHandle(DrawingContext dc, PixelPoint sourceCenter)
    {
        Point center = ToCanvasPoint(sourceCenter.X, sourceCenter.Y);
        const double ringR = 6.5;
        const double arm = 9.5;

        Pen haloPen = new(ActiveHandleOuterHaloBrush, 2.6);
        haloPen.Freeze();
        Pen accentPen = new(ActiveHandleAccentBrush, 1.4);
        accentPen.Freeze();

        dc.DrawLine(haloPen, new Point(center.X - arm, center.Y), new Point(center.X + arm, center.Y));
        dc.DrawLine(haloPen, new Point(center.X, center.Y - arm), new Point(center.X, center.Y + arm));
        dc.DrawEllipse(null, haloPen, center, ringR, ringR);

        dc.DrawLine(accentPen, new Point(center.X - arm, center.Y), new Point(center.X + arm, center.Y));
        dc.DrawLine(accentPen, new Point(center.X, center.Y - arm), new Point(center.X, center.Y + arm));
        dc.DrawEllipse(null, accentPen, center, ringR, ringR);
        dc.DrawEllipse(ActiveHandleFillBrush, accentPen, center, 2.4, 2.4);
    }

    private void DrawEraserCursorPreview(DrawingContext dc, AnnotationSessionState session, PixelPoint cursorImagePoint)
    {
        float radiusPx = AnnotationStyleMetrics.GetEraserBrushRadius(session.SizePreset, _monitorDpiScaleX);
        Point center = ToCanvasPoint(cursorImagePoint.X, cursorImagePoint.Y);
        double rx = Math.Max(3.0, radiusPx * _displayScaleX);
        double ry = Math.Max(3.0, radiusPx * _displayScaleY);

        Pen outerPen = new(EraserRingOuterBrush, 2.0);
        outerPen.Freeze();
        Pen innerPen = new(EraserRingInnerBrush, 1.1);
        innerPen.Freeze();

        dc.DrawEllipse(null, outerPen, center, rx, ry);
        dc.DrawEllipse(null, innerPen, center, rx, ry);
    }

    private void DrawRegionMarqueeOutline(DrawingContext dc, PixelRect bounds, PixelRect imageBounds)
    {
        PixelRect visible = SelectionMath.Clamp(bounds, imageBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        Rect rect = ToCanvasRect(visible);
        Pen outerPen = new(EraserRingOuterBrush, 1.8);
        outerPen.Freeze();
        Pen innerPen = new(EraserRingInnerBrush, 1.0)
        {
            DashStyle = RegionMarqueeDashStyle
        };
        innerPen.Freeze();

        dc.DrawRectangle(null, outerPen, rect);
        dc.DrawRectangle(null, innerPen, rect);
    }

    private void DrawAutoRedactedPeekPlaceholder(DrawingContext dc, PixelRect bounds, PixelRect imageBounds)
    {
        PixelRect visible = SelectionMath.Clamp(bounds, imageBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        Rect blockRect = ToCanvasRect(visible);
        dc.DrawRectangle(AutoRedactionPeekFillBrush, null, blockRect);
        DrawDashedOutline(dc, blockRect, AutoRedactionPeekOuterBrush, AutoRedactionPeekInnerBrush);
        LastRenderedPeekBlockCount++;
    }

    private void DrawAutoRedactionHoverOverlay(
        DrawingContext dc,
        AnnotationSessionState session,
        PixelRect imageBounds,
        double canvasWidth,
        double canvasHeight)
    {
        if (_hoveredAutoRedactedIndex < 0 ||
            _hoveredAutoRedactedIndex >= session.CommittedItems.Count ||
            session.CommittedItems[_hoveredAutoRedactedIndex] is not MosaicRectAnnotation { IsAutoRedacted: true } hovered ||
            hovered.Bounds.IsEmpty)
        {
            return;
        }

        PixelRect visible = SelectionMath.Clamp(hovered.Bounds, imageBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        Rect blockRect = ToCanvasRect(visible);
        DrawDashedOutline(dc, blockRect, AutoRedactionHoverOuterBrush, AutoRedactionHoverInnerBrush);

        string hintText = SensitiveRedactionSummaryFormatter.FormatAutoRedactionHoverHint(hovered.AutoRedactionLabel);
        FormattedText formatted = new(
            hintText,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            10.5,
            TextPrimaryBrush,
            _monitorDpiScaleX);

        const double padX = 7.0;
        const double padY = 3.0;
        const double gap = 5.0;
        const double edgeMargin = 4.0;

        double pillWidth = formatted.Width + (padX * 2.0);
        double pillHeight = formatted.Height + (padY * 2.0);
        double maxX = Math.Max(edgeMargin, canvasWidth - pillWidth - edgeMargin);
        double x = Math.Clamp(blockRect.X + ((blockRect.Width - pillWidth) * 0.5), edgeMargin, maxX);

        double aboveY = blockRect.Top - pillHeight - gap;
        double belowY = blockRect.Bottom + gap;
        double y = aboveY >= edgeMargin
            ? aboveY
            : (belowY + pillHeight + edgeMargin <= canvasHeight
                ? belowY
                : Math.Clamp(aboveY, edgeMargin, Math.Max(edgeMargin, canvasHeight - pillHeight - edgeMargin)));

        Rect pillRect = new(x, y, pillWidth, pillHeight);
        LastAutoRedactionHoverPillText = hintText;

        Pen borderPen = new(_isAutoRedactionPeekActive ? AutoRedactionPillPeekBorderBrush : AutoRedactionPillBorderBrush, 1.0);
        borderPen.Freeze();

        dc.DrawRoundedRectangle(AutoRedactionPillBackgroundBrush, borderPen, pillRect, 4.0, 4.0);
        dc.DrawText(formatted, new Point(pillRect.X + padX, pillRect.Y + padY));
    }

    private void DrawCircularHandle(DrawingContext dc, PixelPoint imagePoint, double radiusLogical)
    {
        Point center = ToCanvasPoint(imagePoint.X, imagePoint.Y);
        Pen haloPen = new(ActiveHandleOuterHaloBrush, 2.4);
        haloPen.Freeze();
        Pen accentPen = new(ActiveHandleAccentBrush, 1.4);
        accentPen.Freeze();

        dc.DrawEllipse(null, haloPen, center, radiusLogical, radiusLogical);
        dc.DrawEllipse(ActiveHandleFillBrush, accentPen, center, radiusLogical, radiusLogical);
    }

    private static void DrawDashedBoundsRect(DrawingContext dc, Rect frameRect)
    {
        Pen underlayPen = new(ActiveDashUnderlayBrush, 1.4);
        underlayPen.Freeze();
        Pen dashPen = new(ActiveDashForegroundBrush, 1.1)
        {
            DashStyle = ActiveFrameDashStyle
        };
        dashPen.Freeze();

        dc.DrawRectangle(null, underlayPen, frameRect);
        dc.DrawRectangle(null, dashPen, frameRect);
    }

    private static void DrawDashedOutline(
        DrawingContext dc,
        Rect bounds,
        SolidColorBrush outerBrush,
        SolidColorBrush innerBrush)
    {
        Rect rect = bounds.Width > 2.0 && bounds.Height > 2.0
            ? new Rect(bounds.X + 0.75, bounds.Y + 0.75, bounds.Width - 1.5, bounds.Height - 1.5)
            : bounds;

        Pen outerPen = new(outerBrush, 1.8);
        outerPen.Freeze();
        Pen innerPen = new(innerBrush, 1.1)
        {
            DashStyle = AutoRedactionDashStyle
        };
        innerPen.Freeze();

        dc.DrawRectangle(null, outerPen, rect);
        dc.DrawRectangle(null, innerPen, rect);
    }
}
