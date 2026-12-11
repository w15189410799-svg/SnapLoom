using System.Windows;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Annotations;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 局部放大镜（LoupeAnnotation）的 WPF 覆盖层 1:1 实时预览渲染（partial class）：
/// 无马赛克时直接基于冻结帧零额外像素分配渲染，有马赛克时复用 LoupeSafeSampleCache 纯托管同源安全快照。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static readonly SolidColorBrush LoupeOutOfBoundsBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.OutOfBoundsFillColor));
    private static readonly SolidColorBrush LoupeInnerHighlightBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.InnerHighlightColor));
    private static readonly SolidColorBrush LoupeContrastOutlineBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.ContrastOutlineColor));
    private static readonly SolidColorBrush LoupeCalloutUnderlayBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.CalloutUnderlayColor));
    private static readonly SolidColorBrush LoupeOuterShadowBrush = CreateFrozenBrush(Color.FromArgb(28, 0, 0, 0));
    private static readonly SolidColorBrush LoupeInnerShadowBrush = CreateFrozenBrush(Color.FromArgb(52, 0, 0, 0));

    private void DrawLoupeAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        LoupeAnnotation loupe,
        PixelRect selectionBounds,
        double scaleX,
        double scaleY)
    {
        Point lensCenter = ToLocalPoint(loupe.LensCenter.X, loupe.LensCenter.Y, monitor, scaleX, scaleY);
        double rx = loupe.Radius / scaleX;
        double ry = loupe.Radius / scaleY;
        double borderW = loupe.BorderWidth / scaleX;
        SolidColorBrush borderBrush = CreateFrozenBrush(ToWpfColor(loupe.BorderColor));

        // 0. 错位态：先绘源取样细圆环与外缘切线引导线
        if (AnnotationLoupeMath.IsOffsetCallout(loupe))
        {
            Point sourceCenter = ToLocalPoint(loupe.SourceCenter.X, loupe.SourceCenter.Y, monitor, scaleX, scaleY);
            float sourceRadiusPx = AnnotationLoupeMath.ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor);
            double srcRx = sourceRadiusPx / scaleX;
            double srcRy = sourceRadiusPx / scaleY;

            Pen srcUnderlayPen = new(LoupeCalloutUnderlayBrush, (AnnotationLoupeMath.SourceRingStrokeWidthPixels + 1.2) / scaleX);
            srcUnderlayPen.Freeze();
            Pen srcRingPen = new(borderBrush, AnnotationLoupeMath.SourceRingStrokeWidthPixels / scaleX);
            srcRingPen.Freeze();
            dc.DrawEllipse(null, srcUnderlayPen, sourceCenter, srcRx, srcRy);
            dc.DrawEllipse(null, srcRingPen, sourceCenter, srcRx, srcRy);

            LoupeCalloutLine callout = AnnotationLoupeMath.ComputeCalloutLine(loupe);
            if (callout.IsVisible)
            {
                Point p1 = ToLocalPoint(callout.SourceEdge.X, callout.SourceEdge.Y, monitor, scaleX, scaleY);
                Point p2 = ToLocalPoint(callout.LensEdge.X, callout.LensEdge.Y, monitor, scaleX, scaleY);

                Pen lineUnderlayPen = new(LoupeCalloutUnderlayBrush, (AnnotationLoupeMath.CalloutLineStrokeWidthPixels + 1.2) / scaleX)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                lineUnderlayPen.Freeze();
                Pen linePen = new(borderBrush, AnnotationLoupeMath.CalloutLineStrokeWidthPixels / scaleX)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                linePen.Freeze();
                dc.DrawLine(lineUnderlayPen, p1, p2);
                dc.DrawLine(linePen, p1, p2);
            }
        }

        // 1. 轻量双层半透明外阴影（与 SkiaSharp 1:1 匹配）
        double outerRingRx = (loupe.Radius + (loupe.BorderWidth * 0.5)) / scaleX;
        double outerRingRy = (loupe.Radius + (loupe.BorderWidth * 0.5)) / scaleY;
        dc.DrawEllipse(
            LoupeOuterShadowBrush,
            null,
            new Point(lensCenter.X, lensCenter.Y + (2.5 / scaleY)),
            outerRingRx + (2.5 / scaleX),
            outerRingRy + (2.5 / scaleY));
        dc.DrawEllipse(
            LoupeInnerShadowBrush,
            null,
            new Point(lensCenter.X, lensCenter.Y + (1.5 / scaleY)),
            outerRingRx + (1.0 / scaleX),
            outerRingRy + (1.0 / scaleY));

        // 2. 圆形裁剪区：深炭保护底色 + 安全采样放大像素
        EllipseGeometry lensClip = new(lensCenter, rx, ry);
        lensClip.Freeze();
        dc.PushClip(lensClip);
        try
        {
            dc.DrawEllipse(LoupeOutOfBoundsBrush, null, lensCenter, rx + (1.0 / scaleX), ry + (1.0 / scaleY));
            DrawLoupeMagnifiedPixels(dc, monitor, loupe, selectionBounds, scaleX, scaleY);
        }
        finally
        {
            dc.Pop();
        }

        // 3. 1px 内高光环 + 镜环外描边 + 极浅色柔和深灰防白底隐身细描边
        Pen innerHighlightPen = new(LoupeInnerHighlightBrush, 1.0 / scaleX);
        innerHighlightPen.Freeze();
        dc.DrawEllipse(
            null,
            innerHighlightPen,
            lensCenter,
            Math.Max(0.5, rx - (0.5 / scaleX)),
            Math.Max(0.5, ry - (0.5 / scaleY)));

        Pen borderPen = new(borderBrush, borderW);
        borderPen.Freeze();
        dc.DrawEllipse(null, borderPen, lensCenter, rx, ry);

        if (AnnotationLoupeMath.NeedsContrastOutline(loupe.BorderColor))
        {
            Pen contrastPen = new(LoupeContrastOutlineBrush, 1.0 / scaleX);
            contrastPen.Freeze();
            dc.DrawEllipse(
                null,
                contrastPen,
                lensCenter,
                outerRingRx + (0.5 / scaleX),
                outerRingRy + (0.5 / scaleY));
        }
    }

    private void DrawLoupeMagnifiedPixels(
        DrawingContext dc,
        MonitorInfo monitor,
        LoupeAnnotation loupe,
        PixelRect selectionBounds,
        double scaleX,
        double scaleY)
    {
        if (_frame is null || _annotations is null)
        {
            return;
        }

        PixelRect effectiveSampleBounds = SelectionMath.Clamp(
            SelectionMath.Clamp(selectionBounds, monitor.PhysicalBounds),
            _frame.Bounds);
        if (effectiveSampleBounds.IsEmpty)
        {
            return;
        }

        ImageSource? sampleSource;
        PixelRect bitmapOriginBounds;

        ImageSource? safeMosaicSnapshot = _loupeSampleCache.GetOrCreateSnapshot(
            sourceToken: _frame,
            snapshotBounds: effectiveSampleBounds,
            mosaicSelectionBounds: selectionBounds,
            committed: _annotations.CommittedItems,
            inProgress: _annotations.InProgressItem,
            excludeAutoRedactedMosaic: _isAutoRedactionPeekActive,
            dpiX: monitor.DpiX,
            dpiY: monitor.DpiY,
            sourceImageFactory: () => SpotlightEraserBrushCache.CropFrameToCapturedImage(_frame, effectiveSampleBounds),
            mosaicColorSampler: _mosaicColorSampler);

        if (safeMosaicSnapshot is not null)
        {
            sampleSource = safeMosaicSnapshot;
            bitmapOriginBounds = effectiveSampleBounds;
        }
        else
        {
            sampleSource = _backgroundBitmap;
            bitmapOriginBounds = _frame.Bounds;
        }

        if (sampleSource is null || bitmapOriginBounds.IsEmpty)
        {
            return;
        }

        LoupeMagnifiedRects rects = AnnotationLoupeMath.ComputeMagnifiedDrawRects(
            localLensX: loupe.LensCenter.X - bitmapOriginBounds.Left,
            localLensY: loupe.LensCenter.Y - bitmapOriginBounds.Top,
            localSourceX: loupe.SourceCenter.X - bitmapOriginBounds.Left,
            localSourceY: loupe.SourceCenter.Y - bitmapOriginBounds.Top,
            lensRadius: loupe.Radius,
            zoomFactor: loupe.ZoomFactor,
            validSrcMinX: effectiveSampleBounds.Left - bitmapOriginBounds.Left,
            validSrcMinY: effectiveSampleBounds.Top - bitmapOriginBounds.Top,
            validSrcMaxX: effectiveSampleBounds.Right - bitmapOriginBounds.Left,
            validSrcMaxY: effectiveSampleBounds.Bottom - bitmapOriginBounds.Top);

        if (!rects.HasPixels)
        {
            return;
        }

        Rect viewbox = new(
            rects.SrcLeft / bitmapOriginBounds.Width,
            rects.SrcTop / bitmapOriginBounds.Height,
            (rects.SrcRight - rects.SrcLeft) / bitmapOriginBounds.Width,
            (rects.SrcBottom - rects.SrcTop) / bitmapOriginBounds.Height);
        Rect viewport = new(
            ((bitmapOriginBounds.Left + rects.DstLeft) - monitor.PhysicalBounds.Left) / scaleX,
            ((bitmapOriginBounds.Top + rects.DstTop) - monitor.PhysicalBounds.Top) / scaleY,
            (rects.DstRight - rects.DstLeft) / scaleX,
            (rects.DstBottom - rects.DstTop) / scaleY);

        if (viewbox.Width <= 0 || viewbox.Height <= 0 || viewport.Width <= 0 || viewport.Height <= 0)
        {
            return;
        }

        ImageBrush brush = new(sampleSource)
        {
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = viewbox,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = viewport,
            TileMode = TileMode.None,
            Stretch = Stretch.Fill
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
        brush.Freeze();
        dc.DrawRectangle(brush, null, viewport);
    }
}
