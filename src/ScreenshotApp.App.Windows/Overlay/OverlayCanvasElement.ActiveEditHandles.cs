using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 活跃矢量标注与单点定位线条的控制锚点、虚线边界框可视化渲染（partial class）。
/// 在选区亮框之后无裁切绘制，确保紧贴选区边缘的圆形控制锚点完整清晰且在深/浅底图均具高对比度。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static readonly SolidColorBrush ActiveHandleOuterHaloBrush = CreateFrozenBrush(Color.FromArgb(195, 15, 23, 42));
    private static readonly SolidColorBrush ActiveHandleAccentBrush = CreateFrozenBrush(Color.FromRgb(0, 168, 255));
    private static readonly SolidColorBrush ActiveHandleFillBrush = CreateFrozenBrush(Colors.White);
    private static readonly SolidColorBrush ActiveDashUnderlayBrush = CreateFrozenBrush(Color.FromArgb(150, 15, 23, 42));
    private static readonly SolidColorBrush ActiveDashForegroundBrush = CreateFrozenBrush(Color.FromArgb(240, 56, 189, 248));
    private static readonly DashStyle ActiveFrameDashStyle = CreateFrozenDashStyle(4.0, 3.0);

    private static void DrawActiveAnnotationOverlay(
        DrawingContext dc,
        MonitorInfo monitor,
        AnnotationSessionState annotations,
        double scaleX,
        double scaleY)
    {
        if (annotations.IsClickPlacingLine && annotations.InProgressItem is PolylineAnnotation)
        {
            DrawClickPlacingPolylineMarkers(dc, monitor, annotations, scaleX, scaleY);
            return;
        }

        if (annotations.ActiveAnnotation is not { } active)
        {
            return;
        }

        switch (active)
        {
            case PolylineAnnotation polyline:
                DrawActivePolylineHandles(dc, monitor, polyline, scaleX, scaleY);
                break;

            case ShapeAnnotation shape:
                DrawActiveShapeHandles(dc, monitor, shape, scaleX, scaleY);
                break;

            case TextAnnotation text:
                DrawActiveTextDashedFrame(dc, monitor, text, scaleX, scaleY);
                break;

            case StepAnnotation step:
                DrawActiveStepOverlay(dc, monitor, step, scaleX, scaleY);
                break;

            case SpotlightAnnotation spotlight:
                DrawActiveSpotlightHandles(dc, monitor, spotlight, scaleX, scaleY);
                break;

            case LoupeAnnotation loupe:
                DrawActiveLoupeHandles(dc, monitor, loupe, scaleX, scaleY);
                break;
        }
    }

    private static void DrawActiveLoupeHandles(
        DrawingContext dc,
        MonitorInfo monitor,
        LoupeAnnotation loupe,
        double scaleX,
        double scaleY)
    {
        (AnnotationEditHandle Handle, PixelPoint Position)[] resizeHandles = AnnotationLoupeMath.GetResizeHandlePoints(loupe);
        for (int i = 0; i < resizeHandles.Length; i++)
        {
            DrawCircularHandle(dc, monitor, resizeHandles[i].Position, radiusLogical: 4.0, scaleX, scaleY);
        }

        DrawLoupeSourceReticleHandle(dc, monitor, loupe.SourceCenter, scaleX, scaleY);
    }

    private static void DrawLoupeSourceReticleHandle(
        DrawingContext dc,
        MonitorInfo monitor,
        PixelPoint sourceCenter,
        double scaleX,
        double scaleY)
    {
        PixelRect monBounds = monitor.PhysicalBounds;
        if (sourceCenter.X < monBounds.Left - 16 || sourceCenter.X > monBounds.Right + 16 ||
            sourceCenter.Y < monBounds.Top - 16 || sourceCenter.Y > monBounds.Bottom + 16)
        {
            return;
        }

        Point center = ToLocalPoint(sourceCenter.X, sourceCenter.Y, monitor, scaleX, scaleY);
        double ringRx = 6.5;
        double ringRy = 6.5 * (scaleX / scaleY);
        double armX = 9.5;
        double armY = 9.5 * (scaleX / scaleY);

        Pen haloPen = new(ActiveHandleOuterHaloBrush, 3.0 / scaleX);
        haloPen.Freeze();
        Pen accentPen = new(ActiveHandleAccentBrush, 1.5 / scaleX);
        accentPen.Freeze();

        dc.DrawLine(haloPen, new Point(center.X - armX, center.Y), new Point(center.X + armX, center.Y));
        dc.DrawLine(haloPen, new Point(center.X, center.Y - armY), new Point(center.X, center.Y + armY));
        dc.DrawEllipse(null, haloPen, center, ringRx, ringRy);

        dc.DrawLine(accentPen, new Point(center.X - armX, center.Y), new Point(center.X + armX, center.Y));
        dc.DrawLine(accentPen, new Point(center.X, center.Y - armY), new Point(center.X, center.Y + armY));
        dc.DrawEllipse(null, accentPen, center, ringRx, ringRy);
        dc.DrawEllipse(ActiveHandleFillBrush, accentPen, center, 2.4, 2.4 * (scaleX / scaleY));
    }

    private static void DrawActiveStepOverlay(
        DrawingContext dc,
        MonitorInfo monitor,
        StepAnnotation step,
        double scaleX,
        double scaleY)
    {
        Point center = ToLocalPoint(step.Center.X, step.Center.Y, monitor, scaleX, scaleY);
        double haloRadiusPx = Math.Max(1.0, step.Radius) + AnnotationExplainerMath.StepBadgeBorderWidthPixels + 3.0;
        double rx = haloRadiusPx / scaleX;
        double ry = haloRadiusPx / scaleY;

        Pen underlayPen = new(ActiveDashUnderlayBrush, 1.6 / scaleX);
        underlayPen.Freeze();
        Pen dashPen = new(ActiveDashForegroundBrush, 1.25 / scaleX) { DashStyle = ActiveFrameDashStyle };
        dashPen.Freeze();

        dc.DrawEllipse(null, underlayPen, center, rx, ry);
        dc.DrawEllipse(null, dashPen, center, rx, ry);

        if (AnnotationExplainerMath.HasVisibleTail(step) && step.TailTip is { } tip)
        {
            DrawCircularHandle(dc, monitor, tip, radiusLogical: 4.5, scaleX, scaleY);
        }
    }

    private static void DrawActiveSpotlightHandles(
        DrawingContext dc,
        MonitorInfo monitor,
        SpotlightAnnotation spotlight,
        double scaleX,
        double scaleY)
    {
        if (spotlight.Bounds.IsEmpty)
        {
            return;
        }

        DrawDashedBoundsRect(dc, monitor, spotlight.Bounds, padPhysicalX: 0, padPhysicalY: 0, scaleX, scaleY);
        (AnnotationEditHandle Handle, PixelPoint Position)[] handles = AnnotationEditMath.GetShapeHandlePoints(spotlight.Bounds);
        for (int i = 0; i < handles.Length; i++)
        {
            DrawCircularHandle(dc, monitor, handles[i].Position, radiusLogical: 4.0, scaleX, scaleY);
        }
    }

    private static void DrawActiveShapeHandles(
        DrawingContext dc,
        MonitorInfo monitor,
        ShapeAnnotation shape,
        double scaleX,
        double scaleY)
    {
        if (shape.Bounds.IsEmpty)
        {
            return;
        }

        // 椭圆与圆角矩形补充细虚线外接框，使 8 个角/边控制锚点空间归属一目了然。
        if (shape.ShapeKind is AnnotationShapeKind.Ellipse or AnnotationShapeKind.RoundedRectangle)
        {
            DrawDashedBoundsRect(dc, monitor, shape.Bounds, padPhysicalX: 0, padPhysicalY: 0, scaleX, scaleY);
        }

        (AnnotationEditHandle Handle, PixelPoint Position)[] handles = AnnotationEditMath.GetShapeHandlePoints(shape.Bounds);
        for (int i = 0; i < handles.Length; i++)
        {
            DrawCircularHandle(dc, monitor, handles[i].Position, radiusLogical: 4.0, scaleX, scaleY);
        }
    }

    private static void DrawActiveTextDashedFrame(
        DrawingContext dc,
        MonitorInfo monitor,
        TextAnnotation text,
        double scaleX,
        double scaleY)
    {
        PixelRect textFrame = AnnotationEditMath.GetTextFrameBounds(text, scaleX);
        DrawDashedBoundsRect(dc, monitor, textFrame, padPhysicalX: 0, padPhysicalY: 0, scaleX, scaleY);

        (AnnotationEditHandle Handle, PixelPoint Position)[] corners = AnnotationEditMath.GetTextCornerHandlePoints(textFrame);
        for (int i = 0; i < corners.Length; i++)
        {
            DrawCircularHandle(dc, monitor, corners[i].Position, radiusLogical: 4.0, scaleX, scaleY);
        }
    }

    private static void DrawDashedBoundsRect(
        DrawingContext dc,
        MonitorInfo monitor,
        PixelRect physicalBounds,
        int padPhysicalX,
        int padPhysicalY,
        double scaleX,
        double scaleY)
    {
        PixelRect monBounds = monitor.PhysicalBounds;
        int leftPx = physicalBounds.Left - padPhysicalX;
        int topPx = physicalBounds.Top - padPhysicalY;
        int rightPx = physicalBounds.Right + padPhysicalX;
        int bottomPx = physicalBounds.Bottom + padPhysicalY;

        if (rightPx < monBounds.Left || leftPx > monBounds.Right ||
            bottomPx < monBounds.Top || topPx > monBounds.Bottom)
        {
            return;
        }

        double left = (leftPx - monBounds.Left) / scaleX;
        double top = (topPx - monBounds.Top) / scaleY;
        double width = Math.Max(1.0 / scaleX, (rightPx - leftPx) / scaleX);
        double height = Math.Max(1.0 / scaleY, (bottomPx - topPx) / scaleY);
        Rect frameRect = new(left, top, width, height);

        Pen underlayPen = new(ActiveDashUnderlayBrush, 1.5 / scaleX);
        underlayPen.Freeze();
        Pen dashPen = new(ActiveDashForegroundBrush, 1.25 / scaleX)
        {
            DashStyle = ActiveFrameDashStyle
        };
        dashPen.Freeze();

        dc.DrawRectangle(null, underlayPen, frameRect);
        dc.DrawRectangle(null, dashPen, frameRect);
    }

    private static void DrawCircularHandle(
        DrawingContext dc,
        MonitorInfo monitor,
        PixelPoint physicalPoint,
        double radiusLogical,
        double scaleX,
        double scaleY)
    {
        PixelRect monBounds = monitor.PhysicalBounds;
        if (physicalPoint.X < monBounds.Left - 12 || physicalPoint.X > monBounds.Right + 12 ||
            physicalPoint.Y < monBounds.Top - 12 || physicalPoint.Y > monBounds.Bottom + 12)
        {
            return;
        }

        Point center = ToLocalPoint(physicalPoint.X, physicalPoint.Y, monitor, scaleX, scaleY);
        double rx = radiusLogical;
        double ry = radiusLogical * (scaleX / scaleY);

        Pen haloPen = new(ActiveHandleOuterHaloBrush, 3.0 / scaleX);
        haloPen.Freeze();
        Pen accentPen = new(ActiveHandleAccentBrush, 1.6 / scaleX);
        accentPen.Freeze();

        dc.DrawEllipse(null, haloPen, center, rx, ry);
        dc.DrawEllipse(ActiveHandleFillBrush, accentPen, center, rx, ry);
    }

    private static DashStyle CreateFrozenDashStyle(double dash, double gap)
    {
        DashStyle style = new([dash, gap], 0.0);
        style.Freeze();
        return style;
    }
}
