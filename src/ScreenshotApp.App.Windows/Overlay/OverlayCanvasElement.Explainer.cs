using System.Windows;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Annotations;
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
        bool usedCleanSnapshot = false;
        bool usedPostSnapshot = false;

        try
        {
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
            if (dimGeometry is not null && dimAlpha > 0)
            {
                SolidColorBrush dimBrush = CreateFrozenBrush(Color.FromArgb(dimAlpha, 0, 0, 0));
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

            // 3. 前景矢量标注按 Z-order 绘制；前景后橡皮擦改由纯 Core 同源聚光灯底图快照 ImageBrush 单趟还原（0 白线、保留 1px 高光边）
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
                        DrawForegroundEraserOverSpotlight(
                            dc,
                            monitor,
                            committed[i],
                            committed,
                            inProgress,
                            i,
                            selectionBounds,
                            scaleX,
                            scaleY,
                            ref usedCleanSnapshot,
                            ref usedPostSnapshot);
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
                        DrawForegroundEraserOverSpotlight(
                            dc,
                            monitor,
                            inProgress,
                            committed,
                            inProgress,
                            eraserCommittedIndex: -1,
                            selectionBounds,
                            scaleX,
                            scaleY,
                            ref usedCleanSnapshot,
                            ref usedPostSnapshot);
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
        finally
        {
            _spotlightEraserCache.PruneUnused(usedCleanSnapshot, usedPostSnapshot);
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
        double scaleX,
        double scaleY,
        ref bool usedCleanSnapshot,
        ref bool usedPostSnapshot)
    {
        bool needsPostMosaic = eraserCommittedIndex >= 0 &&
            AnnotationExplainerMath.HasMosaicAfterIndex(committed, inProgress, eraserCommittedIndex);
        ImageBrush? snapshotBrush = ResolveSpotlightEraserBrush(
            monitor,
            selectionBounds,
            committed,
            inProgress,
            includeBaseLayerAnnotations: needsPostMosaic,
            scaleX,
            scaleY);

        if (snapshotBrush is not null)
        {
            if (needsPostMosaic)
            {
                usedPostSnapshot = true;
            }
            else
            {
                usedCleanSnapshot = true;
            }
        }

        Brush? effectiveBrush = snapshotBrush ?? _eraserBackgroundBrush;
        if (eraserItem is EraserRectAnnotation rectEraser)
        {
            DrawEraserRectAnnotationWithBrush(dc, monitor, rectEraser, effectiveBrush, scaleX, scaleY, isInProgress: false);
        }
        else if (eraserItem is EraserAnnotation brushEraser)
        {
            DrawEraserAnnotationWithBrush(dc, monitor, brushEraser, effectiveBrush, scaleX, scaleY);
        }
    }

    private ImageBrush? ResolveSpotlightEraserBrush(
        MonitorInfo monitor,
        PixelRect selectionBounds,
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        bool includeBaseLayerAnnotations,
        double scaleX,
        double scaleY)
    {
        if (_frame is null)
        {
            return null;
        }

        PixelRect snapshotBounds = SelectionMath.Clamp(
            SelectionMath.Clamp(selectionBounds, monitor.PhysicalBounds),
            _frame.Bounds);
        if (snapshotBounds.IsEmpty)
        {
            return null;
        }

        LogicalRect snapshotLocal = DpiScaleMath.ToLocalLogicalRect(snapshotBounds, monitor.PhysicalBounds, scaleX, scaleY);
        Rect viewport = new(snapshotLocal.X, snapshotLocal.Y, snapshotLocal.Width, snapshotLocal.Height);

        return _spotlightEraserCache.GetOrCreateBrush(
            sourceToken: _frame,
            snapshotBounds: snapshotBounds,
            mosaicSelectionBounds: selectionBounds,
            committed: committed,
            inProgress: inProgress,
            includeBaseLayerAnnotations: includeBaseLayerAnnotations,
            excludeAutoRedactedMosaic: _isAutoRedactionPeekActive,
            brushViewport: viewport,
            scalingMode: BitmapScalingMode.NearestNeighbor,
            dpiX: monitor.DpiX,
            dpiY: monitor.DpiY,
            sourceImageFactory: () => SpotlightEraserBrushCache.CropFrameToCapturedImage(_frame, snapshotBounds),
            mosaicColorSampler: _mosaicColorSampler);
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
