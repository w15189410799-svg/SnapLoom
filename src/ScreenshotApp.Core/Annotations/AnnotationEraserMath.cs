using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 纯 Core 橡皮擦遮罩几何、全擦净判定与对象整擦命中引擎（零 WPF/Win32 依赖，完整支持负坐标副屏与混合 DPI）。
/// </summary>
public static partial class AnnotationEraserMath
{
    public static bool IsEraserItem(AnnotationItem? item)
    {
        return item is EraserAnnotation or EraserRectAnnotation;
    }

    public static bool IsPointCoveredByEraser(AnnotationItem? eraserItem, int physicalX, int physicalY)
    {
        return eraserItem switch
        {
            EraserRectAnnotation rect => ContainsPoint(rect.Bounds, physicalX, physicalY),
            EraserAnnotation brush => brush.BrushRadius > 0f &&
                                      HitTestStrokePoints(brush.Points, brush.BrushRadius, physicalX, physicalY),
            _ => false
        };
    }

    public static bool IsPointCoveredByAnyEraserAbove(
        IReadOnlyList<AnnotationItem> committedItems,
        int candidateIndex,
        int physicalX,
        int physicalY)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        int start = Math.Max(0, candidateIndex + 1);
        for (int j = start; j < committedItems.Count; j++)
        {
            if (IsEraserItem(committedItems[j]) &&
                IsPointCoveredByEraser(committedItems[j], physicalX, physicalY))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 对象整擦命中测试：逆序（顶层优先）命中任意非橡皮擦标注图元，遇上层橡皮擦覆盖像素立即阻断防穿透。
    /// </summary>
    public static int HitTestAnyAnnotationForObjectEraser(
        IReadOnlyList<AnnotationItem> committedItems,
        int physicalX,
        int physicalY,
        double dpiScale = 1.0)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        float bodyTol = AnnotationEditMath.GetBodyHitTolerance(dpiScale);
        int firstHitSpotlightIndex = -1;
        bool foregroundBlockedByEraser = false;

        for (int i = committedItems.Count - 1; i >= 0; i--)
        {
            AnnotationItem candidate = committedItems[i];
            if (IsEraserItem(candidate))
            {
                if (IsPointCoveredByEraser(candidate, physicalX, physicalY))
                {
                    foregroundBlockedByEraser = true;
                }

                continue;
            }

            if (candidate is SpotlightAnnotation)
            {
                if (firstHitSpotlightIndex < 0 &&
                    AnnotationEditMath.HitTestBody(candidate, physicalX, physicalY, dpiScale))
                {
                    firstHitSpotlightIndex = i;
                }

                continue;
            }

            if (foregroundBlockedByEraser)
            {
                continue;
            }

            bool hit = candidate switch
            {
                ShapeAnnotation or PolylineAnnotation or TextAnnotation or StepAnnotation or LoupeAnnotation =>
                    AnnotationEditMath.HitTestBody(candidate, physicalX, physicalY, dpiScale),
                PenAnnotation pen =>
                    HitTestStrokePoints(pen.Points, MathF.Max(bodyTol, (pen.StrokeWidth * 0.5f) + 3f), physicalX, physicalY),
                HighlighterAnnotation hl =>
                    HitTestStrokePoints(hl.Points, MathF.Max(bodyTol, (hl.StrokeWidth * 0.5f) + 2f), physicalX, physicalY),
                HighlighterRectAnnotation hlRect => ContainsPoint(hlRect.Bounds, physicalX, physicalY),
                MosaicAnnotation mosaic =>
                    HitTestStrokePoints(mosaic.Points, MathF.Max(mosaic.BrushRadius, mosaic.BlockSize * 0.55f), physicalX, physicalY),
                MosaicRectAnnotation mosaicRect => ContainsPoint(mosaicRect.Bounds, physicalX, physicalY),
                _ => false
            };

            if (hit)
            {
                return i;
            }
        }

        return firstHitSpotlightIndex;
    }

    public static PixelRect GetAnnotationBoundingBox(AnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return item switch
        {
            ShapeAnnotation shape => InflateRect(shape.Bounds, (int)MathF.Ceiling(shape.StrokeWidth * 0.5f) + 2),
            ArrowAnnotation arrow => ComputePointsBounds(arrow.Points, Math.Max(20, (int)MathF.Ceiling(arrow.StrokeWidth * 4.5f))),
            PolylineAnnotation line => ComputePointsBounds(line.Points, (int)MathF.Ceiling(line.StrokeWidth * 0.5f) + 2),
            TextAnnotation text => AnnotationTextMetrics.MeasureTextBounds(text),
            StepAnnotation step => AnnotationExplainerMath.ComputeStepAnnotationBounds(step),
            SpotlightAnnotation spotlight => spotlight.Bounds,
            LoupeAnnotation loupe => AnnotationLoupeMath.ComputeLoupeBounds(loupe),
            PenAnnotation pen => ComputePointsBounds(pen.Points, (int)MathF.Ceiling(pen.StrokeWidth * 0.5f) + 2),
            HighlighterAnnotation hl => ComputePointsBounds(hl.Points, (int)MathF.Ceiling(hl.StrokeWidth * 0.5f) + 2),
            HighlighterRectAnnotation hlRect => hlRect.Bounds,
            MosaicAnnotation mosaic => ComputePointsBounds(
                mosaic.Points,
                (int)MathF.Ceiling(MathF.Max(mosaic.BrushRadius, mosaic.BlockSize * 0.55f)) + Math.Max(1, mosaic.BlockSize)),
            MosaicRectAnnotation mosaicRect => mosaicRect.Bounds,
            EraserAnnotation eraser => ComputePointsBounds(eraser.Points, (int)MathF.Ceiling(eraser.BrushRadius) + 1),
            EraserRectAnnotation eraserRect => eraserRect.Bounds,
            _ => PixelRect.Empty
        };
    }

    public static bool BoundsIntersect(PixelRect a, PixelRect b)
    {
        if (a.IsEmpty || b.IsEmpty)
        {
            return false;
        }

        return a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;
    }

    private static bool HitTestStrokePoints(IReadOnlyList<PixelPoint> points, float radius, int px, int py)
    {
        if (points.Count == 0 || radius <= 0f)
        {
            return false;
        }

        float radiusSq = radius * radius;
        if (points.Count == 1)
        {
            float dx = px - points[0].X;
            float dy = py - points[0].Y;
            return ((dx * dx) + (dy * dy)) <= radiusSq;
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            if (DistanceSquaredToSegment(px, py, points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y) <= radiusSq)
            {
                return true;
            }
        }

        return false;
    }

    private static float DistanceSquaredToSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float abx = bx - ax;
        float aby = by - ay;
        float abLenSq = (abx * abx) + (aby * aby);
        if (abLenSq <= 1e-6f)
        {
            float dx = px - ax;
            float dy = py - ay;
            return (dx * dx) + (dy * dy);
        }

        float t = Math.Clamp((((px - ax) * abx) + ((py - ay) * aby)) / abLenSq, 0f, 1f);
        float projX = ax + (t * abx);
        float projY = ay + (t * aby);
        float ddx = px - projX;
        float ddy = py - projY;
        return (ddx * ddx) + (ddy * ddy);
    }

    private static PixelRect ComputePointsBounds(IReadOnlyList<PixelPoint> points, int pad)
    {
        if (points.Count == 0)
        {
            return PixelRect.Empty;
        }

        int minX = points[0].X;
        int maxX = points[0].X;
        int minY = points[0].Y;
        int maxY = points[0].Y;

        for (int i = 1; i < points.Count; i++)
        {
            PixelPoint pt = points[i];
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        int safePad = Math.Max(0, pad);
        return new PixelRect(minX - safePad, minY - safePad, (maxX - minX) + (safePad * 2) + 1, (maxY - minY) + (safePad * 2) + 1);
    }

    private static PixelRect InflateRect(PixelRect rect, int pad)
    {
        if (rect.IsEmpty)
        {
            return PixelRect.Empty;
        }

        int safePad = Math.Max(0, pad);
        return new PixelRect(rect.Left - safePad, rect.Top - safePad, rect.Width + (safePad * 2), rect.Height + (safePad * 2));
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return !rect.IsEmpty && x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }
}
