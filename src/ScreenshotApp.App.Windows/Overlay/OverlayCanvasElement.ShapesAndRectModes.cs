using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 扩展矢量图形（矩形 / 圆角矩形 / 椭圆 × 空心/实心填充）与三类矩形拉框区域工具（马赛克 / 记号笔 / 橡皮擦）WPF 实时预览渲染。
/// 与 Core SkiaSharp 烘焙共享 AnnotationShapeMath 与 AnnotationGeometryMath，保证所见即所得 1:1 匹配。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static void DrawShapeAnnotation(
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

        ShapeRenderGeometry geom = AnnotationShapeMath.ComputeShapeRenderGeometry(
            shape.Bounds,
            shape.StrokeWidth,
            shape.FillMode,
            shape.ShapeKind);

        double left = (geom.Left - monitor.PhysicalBounds.Left) / scaleX;
        double top = (geom.Top - monitor.PhysicalBounds.Top) / scaleY;
        double right = (geom.Right - monitor.PhysicalBounds.Left) / scaleX;
        double bottom = (geom.Bottom - monitor.PhysicalBounds.Top) / scaleY;
        double width = Math.Max(0.5 / scaleX, right - left);
        double height = Math.Max(0.5 / scaleY, bottom - top);

        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(shape.Color));
        Brush? fillBrush = shape.FillMode == AnnotationShapeFillMode.Fill ? brush : null;
        Pen? strokePen = null;
        if (shape.FillMode == AnnotationShapeFillMode.Stroke)
        {
            strokePen = new Pen(brush, Math.Max(1.0, shape.StrokeWidth) / scaleX)
            {
                LineJoin = PenLineJoin.Miter
            };
            strokePen.Freeze();
        }

        Rect localRect = new(left, top, width, height);
        switch (shape.ShapeKind)
        {
            case AnnotationShapeKind.Rectangle:
                dc.DrawRectangle(fillBrush, strokePen, localRect);
                break;

            case AnnotationShapeKind.RoundedRectangle:
                dc.DrawRoundedRectangle(
                    fillBrush,
                    strokePen,
                    localRect,
                    geom.CornerRadius / scaleX,
                    geom.CornerRadius / scaleY);
                break;

            case AnnotationShapeKind.Ellipse:
                Point center = new(left + (width * 0.5), top + (height * 0.5));
                dc.DrawEllipse(fillBrush, strokePen, center, width * 0.5, height * 0.5);
                break;
        }
    }

    private static readonly DashStyle RegionMarqueeDashStyle = CreateFrozenDashStyle(4.0, 3.0);

    private void DrawMosaicRectAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        MosaicRectAnnotation mosaicRect,
        PixelRect selectionBounds,
        double scaleX,
        double scaleY,
        bool isInProgress)
    {
        if (!isInProgress && mosaicRect.IsAutoRedacted && _isAutoRedactionPeekActive)
        {
            DrawAutoRedactedPeekPlaceholder(dc, monitor, mosaicRect.Bounds, selectionBounds, scaleX, scaleY);
            return;
        }

        IReadOnlyList<MosaicCell> cells = AnnotationGeometryMath.ComputeMosaicCellsForRect(
            mosaicRect.Bounds,
            mosaicRect.BlockSize,
            selectionBounds);
        DrawMosaicCells(dc, monitor, cells, mosaicRect.BlockSize, scaleX, scaleY);
        PixelRect visibleInSelection = SelectionMath.Clamp(
            SelectionMath.Clamp(mosaicRect.Bounds, selectionBounds),
            monitor.PhysicalBounds);
        if (!visibleInSelection.IsEmpty)
        {
            LastRenderedSolidMosaicBlockCount++;
        }

        if (isInProgress)
        {
            DrawRegionMarqueeOutline(dc, monitor, mosaicRect.Bounds, scaleX, scaleY);
        }
    }

    private static void DrawHighlighterRectAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        HighlighterRectAnnotation highlighterRect,
        double scaleX,
        double scaleY,
        bool isInProgress)
    {
        PixelRect visible = SelectionMath.Clamp(highlighterRect.Bounds, monitor.PhysicalBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(highlighterRect.Color));
        LogicalRect local = DpiScaleMath.ToLocalLogicalRect(visible, monitor.PhysicalBounds, scaleX, scaleY);
        dc.DrawRectangle(brush, null, new Rect(local.X, local.Y, local.Width, local.Height));

        if (isInProgress)
        {
            DrawRegionMarqueeOutline(dc, monitor, highlighterRect.Bounds, scaleX, scaleY);
        }
    }

    private void DrawEraserRectAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        EraserRectAnnotation eraserRect,
        double scaleX,
        double scaleY,
        bool isInProgress)
    {
        DrawEraserRectAnnotationWithBrush(dc, monitor, eraserRect, _eraserBackgroundBrush, scaleX, scaleY, isInProgress);
    }

    private static void DrawEraserRectAnnotationWithBrush(
        DrawingContext dc,
        MonitorInfo monitor,
        EraserRectAnnotation eraserRect,
        Brush? eraserBrush,
        double scaleX,
        double scaleY,
        bool isInProgress)
    {
        if (eraserBrush is null)
        {
            return;
        }

        PixelRect visible = SelectionMath.Clamp(eraserRect.Bounds, monitor.PhysicalBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        LogicalRect local = DpiScaleMath.ToLocalLogicalRect(visible, monitor.PhysicalBounds, scaleX, scaleY);
        Rect localRect = new(local.X, local.Y, local.Width, local.Height);
        dc.DrawRectangle(eraserBrush, null, localRect);

        if (isInProgress)
        {
            DrawRegionMarqueeOutline(dc, monitor, eraserRect.Bounds, scaleX, scaleY);
        }
    }

    /// <summary>
    /// 绘制区域拉框工具（马赛克 / 记号笔 / 橡皮擦）在拖拽拉框期间的双层高对比虚线矩形轮廓。
    /// 仅在 WPF 预览态 isInProgress=true 时可见，松手固化后立即消失且严禁进入 SkiaSharp 导出烘焙。
    /// </summary>
    private static void DrawRegionMarqueeOutline(
        DrawingContext dc,
        MonitorInfo monitor,
        PixelRect bounds,
        double scaleX,
        double scaleY)
    {
        if (bounds.IsEmpty || SelectionMath.Clamp(bounds, monitor.PhysicalBounds).IsEmpty)
        {
            return;
        }

        LogicalRect fullLocal = DpiScaleMath.ToLocalLogicalRect(bounds, monitor.PhysicalBounds, scaleX, scaleY);
        double outerThickness = 2.0 / scaleX;
        double insetX = 1.0 / scaleX;
        double insetY = 1.0 / scaleY;

        Rect marqueeRect = fullLocal.Width > insetX * 2.0 && fullLocal.Height > insetY * 2.0
            ? new Rect(
                fullLocal.X + insetX,
                fullLocal.Y + insetY,
                fullLocal.Width - (insetX * 2.0),
                fullLocal.Height - (insetY * 2.0))
            : new Rect(fullLocal.X, fullLocal.Y, fullLocal.Width, fullLocal.Height);

        Pen outerPen = new(EraserRingOuterBrush, outerThickness);
        outerPen.Freeze();
        Pen innerPen = new(EraserRingInnerBrush, 1.0 / scaleX)
        {
            DashStyle = RegionMarqueeDashStyle
        };
        innerPen.Freeze();

        dc.DrawRectangle(null, outerPen, marqueeRect);
        dc.DrawRectangle(null, innerPen, marqueeRect);
    }
}
