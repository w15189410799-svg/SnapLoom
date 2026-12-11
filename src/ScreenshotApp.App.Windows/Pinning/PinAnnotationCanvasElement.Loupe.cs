using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图实时矢量画布的局部放大镜（LoupeAnnotation）1:1 渲染扩展（partial class）：
/// 无马赛克时零额外分配直接采样 _baseBitmap，有马赛克时通过 LoupeSafeSampleCache 复用纯 Core 同源安全快照。
/// </summary>
public sealed partial class PinAnnotationCanvasElement
{
    private static readonly SolidColorBrush LoupeOutOfBoundsBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.OutOfBoundsFillColor));
    private static readonly SolidColorBrush LoupeInnerHighlightBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.InnerHighlightColor));
    private static readonly SolidColorBrush LoupeContrastOutlineBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.ContrastOutlineColor));
    private static readonly SolidColorBrush LoupeCalloutUnderlayBrush = CreateFrozenBrush(ToWpfColor(AnnotationLoupeMath.CalloutUnderlayColor));
    private static readonly SolidColorBrush LoupeOuterShadowBrush = CreateFrozenBrush(Color.FromArgb(28, 0, 0, 0));
    private static readonly SolidColorBrush LoupeInnerShadowBrush = CreateFrozenBrush(Color.FromArgb(52, 0, 0, 0));

    private void DrawLoupeAnnotation(DrawingContext dc, LoupeAnnotation loupe, PixelRect imageBounds)
    {
        Point lensCenter = ToCanvasPoint(loupe.LensCenter.X, loupe.LensCenter.Y);
        double rx = loupe.Radius * _displayScaleX;
        double ry = loupe.Radius * _displayScaleY;
        double scale = UniformDisplayScale;
        double borderW = Math.Max(0.75, loupe.BorderWidth * scale);
        SolidColorBrush borderBrush = CreateFrozenBrush(ToWpfColor(loupe.BorderColor));

        // 0. 错位态：先绘源取样细圆环与外缘切线引导线
        if (AnnotationLoupeMath.IsOffsetCallout(loupe))
        {
            Point sourceCenter = ToCanvasPoint(loupe.SourceCenter.X, loupe.SourceCenter.Y);
            float sourceRadiusPx = AnnotationLoupeMath.ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor);
            double srcRx = sourceRadiusPx * _displayScaleX;
            double srcRy = sourceRadiusPx * _displayScaleY;

            Pen srcUnderlayPen = new(LoupeCalloutUnderlayBrush, Math.Max(1.0, (AnnotationLoupeMath.SourceRingStrokeWidthPixels + 1.2) * scale));
            srcUnderlayPen.Freeze();
            Pen srcRingPen = new(borderBrush, Math.Max(0.75, AnnotationLoupeMath.SourceRingStrokeWidthPixels * scale));
            srcRingPen.Freeze();
            dc.DrawEllipse(null, srcUnderlayPen, sourceCenter, srcRx, srcRy);
            dc.DrawEllipse(null, srcRingPen, sourceCenter, srcRx, srcRy);

            LoupeCalloutLine callout = AnnotationLoupeMath.ComputeCalloutLine(loupe);
            if (callout.IsVisible)
            {
                Point p1 = ToCanvasPoint(callout.SourceEdge.X, callout.SourceEdge.Y);
                Point p2 = ToCanvasPoint(callout.LensEdge.X, callout.LensEdge.Y);

                Pen lineUnderlayPen = new(LoupeCalloutUnderlayBrush, Math.Max(1.0, (AnnotationLoupeMath.CalloutLineStrokeWidthPixels + 1.2) * scale))
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                lineUnderlayPen.Freeze();
                Pen linePen = new(borderBrush, Math.Max(0.75, AnnotationLoupeMath.CalloutLineStrokeWidthPixels * scale))
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                linePen.Freeze();
                dc.DrawLine(lineUnderlayPen, p1, p2);
                dc.DrawLine(linePen, p1, p2);
            }
        }

        // 1. 轻量双层半透明外阴影
        double outerRingRx = (loupe.Radius + (loupe.BorderWidth * 0.5)) * _displayScaleX;
        double outerRingRy = (loupe.Radius + (loupe.BorderWidth * 0.5)) * _displayScaleY;
        dc.DrawEllipse(
            LoupeOuterShadowBrush,
            null,
            new Point(lensCenter.X, lensCenter.Y + (2.5 * _displayScaleY)),
            outerRingRx + (2.5 * _displayScaleX),
            outerRingRy + (2.5 * _displayScaleY));
        dc.DrawEllipse(
            LoupeInnerShadowBrush,
            null,
            new Point(lensCenter.X, lensCenter.Y + (1.5 * _displayScaleY)),
            outerRingRx + (1.0 * _displayScaleX),
            outerRingRy + (1.0 * _displayScaleY));

        // 2. 圆形裁剪区：深炭保护底色 + 安全采样放大像素
        EllipseGeometry lensClip = new(lensCenter, rx, ry);
        lensClip.Freeze();
        dc.PushClip(lensClip);
        try
        {
            dc.DrawEllipse(LoupeOutOfBoundsBrush, null, lensCenter, rx + _displayScaleX, ry + _displayScaleY);
            DrawLoupeMagnifiedPixels(dc, loupe, imageBounds);
        }
        finally
        {
            dc.Pop();
        }

        // 3. 1px 内高光环 + 镜环外描边 + 极浅色柔和深灰防白底隐身细描边
        Pen innerHighlightPen = new(LoupeInnerHighlightBrush, Math.Max(0.5, 1.0 * scale));
        innerHighlightPen.Freeze();
        dc.DrawEllipse(
            null,
            innerHighlightPen,
            lensCenter,
            Math.Max(0.5, rx - (0.5 * _displayScaleX)),
            Math.Max(0.5, ry - (0.5 * _displayScaleY)));

        Pen borderPen = new(borderBrush, borderW);
        borderPen.Freeze();
        dc.DrawEllipse(null, borderPen, lensCenter, rx, ry);

        if (AnnotationLoupeMath.NeedsContrastOutline(loupe.BorderColor))
        {
            Pen contrastPen = new(LoupeContrastOutlineBrush, Math.Max(0.5, 1.0 * scale));
            contrastPen.Freeze();
            dc.DrawEllipse(
                null,
                contrastPen,
                lensCenter,
                outerRingRx + (0.5 * _displayScaleX),
                outerRingRy + (0.5 * _displayScaleY));
        }
    }

    private void DrawLoupeMagnifiedPixels(DrawingContext dc, LoupeAnnotation loupe, PixelRect imageBounds)
    {
        if (_baseImage is null || _session is null || imageBounds.IsEmpty)
        {
            return;
        }

        ImageSource? safeMosaicSnapshot = _loupeSampleCache.GetOrCreateSnapshot(
            sourceToken: _baseImage,
            snapshotBounds: imageBounds,
            mosaicSelectionBounds: imageBounds,
            committed: _session.CommittedItems,
            inProgress: _session.InProgressItem,
            excludeAutoRedactedMosaic: _isAutoRedactionPeekActive,
            dpiX: 96.0,
            dpiY: 96.0,
            sourceImageFactory: () => _baseImage,
            mosaicColorSampler: null);

        ImageSource? sampleSource = safeMosaicSnapshot ?? _baseBitmap;
        if (sampleSource is null)
        {
            return;
        }

        LoupeMagnifiedRects rects = AnnotationLoupeMath.ComputeMagnifiedDrawRects(
            localLensX: loupe.LensCenter.X,
            localLensY: loupe.LensCenter.Y,
            localSourceX: loupe.SourceCenter.X,
            localSourceY: loupe.SourceCenter.Y,
            lensRadius: loupe.Radius,
            zoomFactor: loupe.ZoomFactor,
            validSrcMinX: 0f,
            validSrcMinY: 0f,
            validSrcMaxX: imageBounds.Width,
            validSrcMaxY: imageBounds.Height);

        if (!rects.HasPixels)
        {
            return;
        }

        Rect viewbox = new(
            rects.SrcLeft / imageBounds.Width,
            rects.SrcTop / imageBounds.Height,
            (rects.SrcRight - rects.SrcLeft) / imageBounds.Width,
            (rects.SrcBottom - rects.SrcTop) / imageBounds.Height);
        Rect viewport = new(
            rects.DstLeft * _displayScaleX,
            rects.DstTop * _displayScaleY,
            (rects.DstRight - rects.DstLeft) * _displayScaleX,
            (rects.DstBottom - rects.DstTop) * _displayScaleY);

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
