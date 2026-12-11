using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 矢量标注图元坐标系平移转换器（零平台依赖）：
/// 支持将截屏虚拟桌面物理坐标系的全部 13 种标注无损平移为贴图本地 (0, 0) 坐标系或任意目标偏移。
/// </summary>
public static class AnnotationCoordinateTransform
{
    public static AnnotationItem Translate(AnnotationItem item, int deltaX, int deltaY)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (deltaX == 0 && deltaY == 0)
        {
            return item;
        }

        return item switch
        {
            RectangleAnnotation rect => rect with { Bounds = TranslateRect(rect.Bounds, deltaX, deltaY) },
            RoundedRectangleAnnotation rounded => rounded with { Bounds = TranslateRect(rounded.Bounds, deltaX, deltaY) },
            EllipseAnnotation ellipse => ellipse with { Bounds = TranslateRect(ellipse.Bounds, deltaX, deltaY) },
            ArrowAnnotation arrow => arrow with { Points = TranslatePoints(arrow.Points, deltaX, deltaY) },
            LineAnnotation line => line with { Points = TranslatePoints(line.Points, deltaX, deltaY) },
            PenAnnotation pen => pen with { Points = TranslatePoints(pen.Points, deltaX, deltaY) },
            HighlighterAnnotation highlighter => highlighter with { Points = TranslatePoints(highlighter.Points, deltaX, deltaY) },
            HighlighterRectAnnotation highlighterRect => highlighterRect with { Bounds = TranslateRect(highlighterRect.Bounds, deltaX, deltaY) },
            MosaicAnnotation mosaic => mosaic with { Points = TranslatePoints(mosaic.Points, deltaX, deltaY) },
            MosaicRectAnnotation mosaicRect => mosaicRect with { Bounds = TranslateRect(mosaicRect.Bounds, deltaX, deltaY) },
            TextAnnotation text => text with { Anchor = TranslatePoint(text.Anchor, deltaX, deltaY) },
            StepAnnotation step => step with
            {
                Center = TranslatePoint(step.Center, deltaX, deltaY),
                TailTip = step.TailTip is { } tip ? TranslatePoint(tip, deltaX, deltaY) : null
            },
            SpotlightAnnotation spotlight => spotlight with { Bounds = TranslateRect(spotlight.Bounds, deltaX, deltaY) },
            LoupeAnnotation loupe => loupe with
            {
                LensCenter = TranslatePoint(loupe.LensCenter, deltaX, deltaY),
                SourceCenter = TranslatePoint(loupe.SourceCenter, deltaX, deltaY)
            },
            EraserAnnotation eraser => eraser with { Points = TranslatePoints(eraser.Points, deltaX, deltaY) },
            EraserRectAnnotation eraserRect => eraserRect with { Bounds = TranslateRect(eraserRect.Bounds, deltaX, deltaY) },
            _ => throw new NotSupportedException($"Unsupported annotation item type '{item.GetType().Name}'.")
        };
    }

    public static IReadOnlyList<AnnotationItem> TranslateAll(
        IReadOnlyList<AnnotationItem>? items,
        int deltaX,
        int deltaY)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        List<AnnotationItem> translated = new(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is { } item)
            {
                translated.Add(Translate(item, deltaX, deltaY));
            }
        }

        return translated.Count == 0 ? [] : translated.ToArray();
    }

    private static PixelRect TranslateRect(PixelRect rect, int deltaX, int deltaY)
    {
        return new PixelRect(rect.X + deltaX, rect.Y + deltaY, rect.Width, rect.Height);
    }

    private static PixelPoint TranslatePoint(PixelPoint point, int deltaX, int deltaY)
    {
        return new PixelPoint(point.X + deltaX, point.Y + deltaY);
    }

    private static PixelPoint[] TranslatePoints(IReadOnlyList<PixelPoint> points, int deltaX, int deltaY)
    {
        PixelPoint[] translated = new PixelPoint[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            PixelPoint pt = points[i];
            translated[i] = new PixelPoint(pt.X + deltaX, pt.Y + deltaY);
        }

        return translated;
    }
}
