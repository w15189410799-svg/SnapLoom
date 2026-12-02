using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图实时矢量画布的聚光灯单层联合镂空暗幕 1:1 渲染扩展（partial class）：
/// 按真实 displayScaleX/Y 缩放，在任意缩放倍率（40% ~ 400%）与混合 DPI 下与 SkiaSharp 烘焙完全匹配。
/// </summary>
public sealed partial class PinAnnotationCanvasElement
{
    private static readonly SolidColorBrush SpotlightRimBrush =
        CreateFrozenBrush(Color.FromArgb(AnnotationExplainerMath.SpotlightRimHighlightAlpha, 255, 255, 255));

    private void DrawAnnotationsWithSpotlights(
        DrawingContext dc,
        AnnotationSessionState session,
        PixelRect imageBounds,
        double renderWidth,
        double renderHeight)
    {
        IReadOnlyList<AnnotationItem> committed = session.CommittedItems;
        AnnotationItem? inProgress = session.InProgressItem;

        // 1. 底层马赛克与橡皮擦
        for (int i = 0; i < committed.Count; i++)
        {
            if (committed[i] is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
            {
                DrawSingleAnnotation(dc, committed[i], imageBounds, isInProgress: false);
            }
        }

        if (inProgress is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
        {
            DrawSingleAnnotation(dc, inProgress, imageBounds, isInProgress: false);
        }

        // 2. 聚光灯统一单层联合镂空暗幕 + 1px 外缘高光边
        CombinedGeometry? dimGeometry = BuildSpotlightDimMaskGeometry(
            committed,
            inProgress,
            renderWidth,
            renderHeight,
            out byte dimAlpha,
            out List<SpotlightAnnotation> spotlights);
        SolidColorBrush? dimBrush = null;
        if (dimGeometry is not null && dimAlpha > 0)
        {
            dimBrush = CreateFrozenBrush(Color.FromArgb(dimAlpha, 0, 0, 0));
            dc.DrawGeometry(dimBrush, null, dimGeometry);

            dc.PushClip(dimGeometry);
            try
            {
                Pen rimPen = new(SpotlightRimBrush, Math.Max(0.5, 1.0 * UniformDisplayScale));
                rimPen.Freeze();
                for (int i = 0; i < spotlights.Count; i++)
                {
                    DrawSpotlightRimStroke(dc, spotlights[i], rimPen);
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        // 3. 前景矢量标注按 Z-order 绘制
        int hiddenReeditIndex = session.HiddenReeditTextIndex;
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
                    DrawForegroundEraserOverSpotlight(dc, committed[i], committed, inProgress, i, imageBounds, dimGeometry, dimBrush);
                }

                continue;
            }

            seenForeground = true;
            DrawSingleAnnotation(dc, committed[i], imageBounds, isInProgress: false);
        }

        if (inProgress is not null && inProgress is not (MosaicAnnotation or MosaicRectAnnotation or SpotlightAnnotation))
        {
            if (AnnotationEraserMath.IsEraserItem(inProgress))
            {
                if (seenForeground)
                {
                    DrawForegroundEraserOverSpotlight(dc, inProgress, committed, inProgress: null, -1, imageBounds, dimGeometry, dimBrush);
                }
            }
            else
            {
                DrawSingleAnnotation(dc, inProgress, imageBounds, isInProgress: true);
            }
        }

        if (inProgress is EraserRectAnnotation inProgressEraserRect)
        {
            DrawRegionMarqueeOutline(dc, inProgressEraserRect.Bounds, imageBounds);
        }
        else if (inProgress is MosaicRectAnnotation inProgressMosaicRect)
        {
            DrawRegionMarqueeOutline(dc, inProgressMosaicRect.Bounds, imageBounds);
        }
    }

    private void DrawForegroundEraserOverSpotlight(
        DrawingContext dc,
        AnnotationItem eraserItem,
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        int eraserCommittedIndex,
        PixelRect imageBounds,
        Geometry? dimGeometry,
        Brush? dimBrush)
    {
        DrawSingleAnnotation(dc, eraserItem, imageBounds, isInProgress: false);
        ReplaySubsequentBaseLayersInsideEraser(dc, eraserItem, committed, inProgress, eraserCommittedIndex, imageBounds);

        if (dimGeometry is null || dimBrush is null)
        {
            return;
        }

        dc.PushClip(dimGeometry);
        try
        {
            if (eraserItem is EraserRectAnnotation rectEraser)
            {
                PixelRect visible = SelectionMath.Clamp(rectEraser.Bounds, imageBounds);
                if (!visible.IsEmpty)
                {
                    dc.DrawRectangle(dimBrush, null, ToCanvasRect(visible));
                }
            }
            else if (eraserItem is EraserAnnotation brushEraser)
            {
                DrawSmoothDimEraserMask(dc, brushEraser, dimBrush);
            }
        }
        finally
        {
            dc.Pop();
        }
    }

    private CombinedGeometry? BuildSpotlightDimMaskGeometry(
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        double renderWidth,
        double renderHeight,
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
                holeGroup.Children.Add(BuildSpotlightHoleGeometry(spot));
            }
        }

        if (inProgress is SpotlightAnnotation { Bounds.IsEmpty: false } activeSpot)
        {
            spotlights.Add(activeSpot);
            holeGroup.Children.Add(BuildSpotlightHoleGeometry(activeSpot));
        }

        if (spotlights.Count == 0)
        {
            return null;
        }

        holeGroup.Freeze();
        RectangleGeometry fullCanvas = new(new Rect(0, 0, renderWidth, renderHeight));
        fullCanvas.Freeze();
        CombinedGeometry combined = new(GeometryCombineMode.Exclude, fullCanvas, holeGroup);
        combined.Freeze();
        return combined;
    }

    private RectangleGeometry BuildSpotlightHoleGeometry(SpotlightAnnotation spotlight)
    {
        Rect rect = ToCanvasRect(spotlight.Bounds);
        float r = AnnotationExplainerMath.ComputeSpotlightCornerRadius(spotlight.Bounds, spotlight.Shape);
        RectangleGeometry geom = r > 0.5f
            ? new RectangleGeometry(rect, r * _displayScaleX, r * _displayScaleY)
            : new RectangleGeometry(rect);
        geom.Freeze();
        return geom;
    }

    private void DrawSpotlightRimStroke(DrawingContext dc, SpotlightAnnotation spotlight, Pen rimPen)
    {
        double padX = 0.5 * _displayScaleX;
        double padY = 0.5 * _displayScaleY;
        Rect baseRect = ToCanvasRect(spotlight.Bounds);
        Rect rimRect = new(baseRect.X - padX, baseRect.Y - padY, baseRect.Width + (padX * 2.0), baseRect.Height + (padY * 2.0));
        float r = AnnotationExplainerMath.ComputeSpotlightCornerRadius(spotlight.Bounds, spotlight.Shape);
        if (r > 0.5f)
        {
            dc.DrawRoundedRectangle(null, rimPen, rimRect, (r + 0.5) * _displayScaleX, (r + 0.5) * _displayScaleY);
        }
        else
        {
            dc.DrawRectangle(null, rimPen, rimRect);
        }
    }
}
