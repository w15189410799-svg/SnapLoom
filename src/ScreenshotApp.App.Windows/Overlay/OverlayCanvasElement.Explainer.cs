using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 聚光灯高亮聚焦（SpotlightAnnotation）的 WPF 覆盖层单层联合镂空暗幕 1:1 实时预览渲染（partial class）。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static readonly SolidColorBrush SpotlightRimBrush =
        CreateFrozenBrush(Color.FromArgb(AnnotationExplainerMath.SpotlightRimHighlightAlpha, 255, 255, 255));

    private void DrawAnnotationsWithSpotlights(
        DrawingContext dc,
        MonitorInfo monitor,
        AnnotationSessionState annotations,
        PixelRect selectionBounds,
        LogicalRect localClipRect,
        double scaleX,
        double scaleY)
    {
        IReadOnlyList<AnnotationItem> committed = annotations.CommittedItems;
        AnnotationItem? inProgress = annotations.InProgressItem;

        // 1. 底层马赛克与橡皮擦
        for (int i = 0; i < committed.Count; i++)
        {
            if (committed[i] is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
            {
                DrawSingleAnnotation(dc, monitor, committed[i], selectionBounds, scaleX, scaleY, isInProgress: false);
            }
        }

        if (inProgress is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
        {
            DrawSingleAnnotation(dc, monitor, inProgress, selectionBounds, scaleX, scaleY, isInProgress: false);
        }

        // 2. 聚光灯统一单层联合镂空暗幕（CombinedGeometry Exclude，绝不双重叠加）+ 1px 外缘高光
        CombinedGeometry? dimGeometry = BuildSpotlightDimMaskGeometry(monitor, committed, inProgress, localClipRect, scaleX, scaleY, out byte dimAlpha, out List<SpotlightAnnotation> spotlights);
        SolidColorBrush? dimBrush = null;
        if (dimGeometry is not null && dimAlpha > 0)
        {
            dimBrush = CreateFrozenBrush(Color.FromArgb(dimAlpha, 0, 0, 0));
            dc.DrawGeometry(dimBrush, null, dimGeometry);

            dc.PushClip(dimGeometry);
            try
            {
                Pen rimPen = new(SpotlightRimBrush, 1.0 / scaleX);
                rimPen.Freeze();
                for (int i = 0; i < spotlights.Count; i++)
                {
                    DrawSpotlightRimStroke(dc, monitor, spotlights[i], rimPen, scaleX, scaleY);
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        // 3. 前景矢量标注按 Z-order 绘制
        int hiddenReeditIndex = annotations.HiddenReeditTextIndex;
        bool seenForeground = false;
        for (int i = 0; i < committed.Count; i++)
        {
            if (i == hiddenReeditIndex || committed[i] is MosaicAnnotation or MosaicRectAnnotation or SpotlightAnnotation)
            {
                continue;
            }

            if (AnnotationEraserMath.IsEraserItem(committed[i]))
            {
                if (seenForeground)
                {
                    DrawForegroundEraserOverSpotlight(dc, monitor, committed[i], committed, inProgress, i, selectionBounds, dimGeometry, dimBrush, scaleX, scaleY);
                }

                continue;
            }

            seenForeground = true;
            DrawSingleAnnotation(dc, monitor, committed[i], selectionBounds, scaleX, scaleY, isInProgress: false);
        }

        if (inProgress is not null && inProgress is not (MosaicAnnotation or MosaicRectAnnotation or SpotlightAnnotation))
        {
            if (AnnotationEraserMath.IsEraserItem(inProgress))
            {
                if (seenForeground)
                {
                    DrawForegroundEraserOverSpotlight(dc, monitor, inProgress, committed, inProgress: null, -1, selectionBounds, dimGeometry, dimBrush, scaleX, scaleY);
                }
            }
            else
            {
                DrawSingleAnnotation(dc, monitor, inProgress, selectionBounds, scaleX, scaleY, isInProgress: true);
            }
        }

        if (inProgress is EraserRectAnnotation inProgressEraserRect)
        {
            DrawRegionMarqueeOutline(dc, monitor, inProgressEraserRect.Bounds, scaleX, scaleY);
        }
        else if (inProgress is MosaicRectAnnotation inProgressMosaicRect)
        {
            DrawRegionMarqueeOutline(dc, monitor, inProgressMosaicRect.Bounds, scaleX, scaleY);
        }
    }

    private void DrawForegroundEraserOverSpotlight(
        DrawingContext dc,
        MonitorInfo monitor,
        AnnotationItem eraserItem,
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        int eraserCommittedIndex,
        PixelRect selectionBounds,
        Geometry? dimGeometry,
        Brush? dimBrush,
        double scaleX,
        double scaleY)
    {
        DrawSingleAnnotation(dc, monitor, eraserItem, selectionBounds, scaleX, scaleY, isInProgress: false);
        ReplaySubsequentBaseLayersInsideEraser(dc, monitor, eraserItem, committed, inProgress, eraserCommittedIndex, selectionBounds, scaleX, scaleY);

        if (dimGeometry is null || dimBrush is null)
        {
            return;
        }

        dc.PushClip(dimGeometry);
        try
        {
            if (eraserItem is EraserRectAnnotation rectEraser && !rectEraser.Bounds.IsEmpty)
            {
                LogicalRect local = DpiScaleMath.ToLocalLogicalRect(rectEraser.Bounds, monitor.PhysicalBounds, scaleX, scaleY);
                dc.DrawRectangle(dimBrush, null, new Rect(local.X, local.Y, local.Width, local.Height));
            }
            else if (eraserItem is EraserAnnotation brushEraser)
            {
                DrawSmoothDimEraserMask(dc, monitor, brushEraser, dimBrush, scaleX, scaleY);
            }
        }
        finally
        {
            dc.Pop();
        }
    }

    private static CombinedGeometry? BuildSpotlightDimMaskGeometry(
        MonitorInfo monitor,
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        LogicalRect localClipRect,
        double scaleX,
        double scaleY,
        out byte dimAlpha,
        out List<SpotlightAnnotation> spotlights)
    {
        dimAlpha = AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(committed, inProgress);
        spotlights = [];
        if (dimAlpha == 0)
        {
            return null;
        }

        GeometryGroup holeGroup = new() { FillRule = FillRule.Nonzero };
        for (int i = 0; i < committed.Count; i++)
        {
            if (committed[i] is SpotlightAnnotation { Bounds.IsEmpty: false } spot)
            {
                spotlights.Add(spot);
                holeGroup.Children.Add(BuildSpotlightHoleGeometry(monitor, spot, scaleX, scaleY));
            }
        }

        if (inProgress is SpotlightAnnotation { Bounds.IsEmpty: false } activeSpot)
        {
            spotlights.Add(activeSpot);
            holeGroup.Children.Add(BuildSpotlightHoleGeometry(monitor, activeSpot, scaleX, scaleY));
        }

        if (spotlights.Count == 0)
        {
            return null;
        }

        holeGroup.Freeze();
        RectangleGeometry fullSelection = new(new Rect(localClipRect.X, localClipRect.Y, localClipRect.Width, localClipRect.Height));
        fullSelection.Freeze();
        CombinedGeometry combined = new(GeometryCombineMode.Exclude, fullSelection, holeGroup);
        combined.Freeze();
        return combined;
    }

    private static RectangleGeometry BuildSpotlightHoleGeometry(MonitorInfo monitor, SpotlightAnnotation spotlight, double scaleX, double scaleY)
    {
        Rect rect = new(
            (spotlight.Bounds.Left - monitor.PhysicalBounds.Left) / scaleX,
            (spotlight.Bounds.Top - monitor.PhysicalBounds.Top) / scaleY,
            spotlight.Bounds.Width / scaleX,
            spotlight.Bounds.Height / scaleY);
        float r = AnnotationExplainerMath.ComputeSpotlightCornerRadius(spotlight.Bounds, spotlight.Shape);
        RectangleGeometry geom = r > 0.5f ? new(rect, r / scaleX, r / scaleY) : new(rect);
        geom.Freeze();
        return geom;
    }

    private static void DrawSpotlightRimStroke(DrawingContext dc, MonitorInfo monitor, SpotlightAnnotation spotlight, Pen rimPen, double scaleX, double scaleY)
    {
        Rect rimRect = new(
            ((spotlight.Bounds.Left - monitor.PhysicalBounds.Left) - 0.5) / scaleX,
            ((spotlight.Bounds.Top - monitor.PhysicalBounds.Top) - 0.5) / scaleY,
            (spotlight.Bounds.Width + 1.0) / scaleX,
            (spotlight.Bounds.Height + 1.0) / scaleY);
        float r = AnnotationExplainerMath.ComputeSpotlightCornerRadius(spotlight.Bounds, spotlight.Shape);
        if (r > 0.5f)
        {
            dc.DrawRoundedRectangle(null, rimPen, rimRect, (r + 0.5) / scaleX, (r + 0.5) / scaleY);
        }
        else
        {
            dc.DrawRectangle(null, rimPen, rimRect);
        }
    }
}
