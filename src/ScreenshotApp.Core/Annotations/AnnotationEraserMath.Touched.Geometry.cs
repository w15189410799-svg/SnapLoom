using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 橡皮擦局部擦损精确触碰判定所需的线段/多边形/实心内部几何原语（partial class）。
/// </summary>
public static partial class AnnotationEraserMath
{
    private static bool IsArcTouched(float cx, float cy, float radius, float startRad, float endRad, AnnotationItem eraser, float margin)
    {
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Abs(endRad - startRad) * radius / 2.5f), 6, 32);
        float prevX = cx + (radius * MathF.Cos(startRad));
        float prevY = cy + (radius * MathF.Sin(startRad));
        for (int i = 1; i <= steps; i++)
        {
            float angle = startRad + (((endRad - startRad) * i) / steps);
            float currX = cx + (radius * MathF.Cos(angle));
            float currY = cy + (radius * MathF.Sin(angle));
            if (IsSegmentTouchingEraser(prevX, prevY, currX, currY, eraser, margin))
            {
                return true;
            }

            prevX = currX;
            prevY = currY;
        }

        return false;
    }

    private static bool IsSegmentTouchingEraser(
        float ax,
        float ay,
        float bx,
        float by,
        AnnotationItem eraser,
        float margin)
    {
        if (eraser is EraserRectAnnotation rect)
        {
            if (rect.Bounds.IsEmpty)
            {
                return false;
            }

            // 统一采用 Skia 连续半开像素域 [Left, Right) × [Top, Bottom)，
            // 与中心线带（半宽 margin）存在正面积重叠 <=> 线段穿过膨胀后的严格开矩形。
            return SegmentIntersectsOpenRect(
                ax,
                ay,
                bx,
                by,
                rect.Bounds.Left - margin,
                rect.Bounds.Top - margin,
                rect.Bounds.Right + margin,
                rect.Bounds.Bottom + margin);
        }

        if (eraser is EraserAnnotation brush && brush.BrushRadius > 0f && brush.Points.Count > 0)
        {
            float effectiveRadius = brush.BrushRadius + margin;
            float rSq = effectiveRadius * effectiveRadius;
            if (brush.Points.Count == 1)
            {
                return DistanceSquaredToSegment(brush.Points[0].X, brush.Points[0].Y, ax, ay, bx, by) <= rSq;
            }

            for (int i = 0; i < brush.Points.Count - 1; i++)
            {
                PixelPoint p0 = brush.Points[i];
                PixelPoint p1 = brush.Points[i + 1];
                if (SegmentDistanceSquaredToSegment(ax, ay, bx, by, p0.X, p0.Y, p1.X, p1.Y) <= rSq)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetEraserAnchorPoint(AnnotationItem eraser, out float x, out float y)
    {
        if (eraser is EraserRectAnnotation rect && !rect.Bounds.IsEmpty)
        {
            x = (rect.Bounds.Left + rect.Bounds.Right) * 0.5f;
            y = (rect.Bounds.Top + rect.Bounds.Bottom) * 0.5f;
            return true;
        }

        if (eraser is EraserAnnotation brush && brush.BrushRadius > 0f && brush.Points.Count > 0)
        {
            x = brush.Points[0].X;
            y = brush.Points[0].Y;
            return true;
        }

        x = 0f;
        y = 0f;
        return false;
    }

    private static bool IsEraserAnchorInsideRoundedRect(ShapeRenderGeometry geom, float r, AnnotationItem eraser)
    {
        if (!TryGetEraserAnchorPoint(eraser, out float ex, out float ey))
        {
            return false;
        }

        if (ex < geom.Left || ex > geom.Right || ey < geom.Top || ey > geom.Bottom)
        {
            return false;
        }

        return r <= 0.5f || IsInsideRoundedRect(ex, ey, geom, r);
    }

    private static bool IsEraserAnchorInsideEllipse(ShapeRenderGeometry geom, AnnotationItem eraser)
    {
        if (!TryGetEraserAnchorPoint(eraser, out float ex, out float ey))
        {
            return false;
        }

        float cx = (geom.Left + geom.Right) * 0.5f;
        float cy = (geom.Top + geom.Bottom) * 0.5f;
        float rx = MathF.Max(0.5f, geom.Width * 0.5f);
        float ry = MathF.Max(0.5f, geom.Height * 0.5f);
        float nx = (ex - cx) / rx;
        float ny = (ey - cy) / ry;
        return ((nx * nx) + (ny * ny)) <= 1.0f;
    }

    private static bool SegmentIntersectsOpenRect(
        float ax,
        float ay,
        float bx,
        float by,
        float minX,
        float minY,
        float maxX,
        float maxY)
    {
        float t0 = 0f;
        float t1 = 1f;
        float dx = bx - ax;
        float dy = by - ay;

        if (!ClipOpenSlab(ax, dx, minX, maxX, ref t0, ref t1) ||
            !ClipOpenSlab(ay, dy, minY, maxY, ref t0, ref t1))
        {
            return false;
        }

        return t0 < t1;
    }

    private static bool ClipOpenSlab(float origin, float delta, float min, float max, ref float t0, ref float t1)
    {
        if (MathF.Abs(delta) < 1e-6f)
        {
            return origin > min && origin < max;
        }

        float inv = 1f / delta;
        float enter = (min - origin) * inv;
        float exit = (max - origin) * inv;
        if (enter > exit)
        {
            (enter, exit) = (exit, enter);
        }

        if (enter > t0) t0 = enter;
        if (exit < t1) t1 = exit;
        return t0 < t1;
    }

    private static float SegmentDistanceSquaredToSegment(
        float ax,
        float ay,
        float bx,
        float by,
        float cx,
        float cy,
        float dx,
        float dy)
    {
        float o1 = Cross2D(ax, ay, bx, by, cx, cy);
        float o2 = Cross2D(ax, ay, bx, by, dx, dy);
        float o3 = Cross2D(cx, cy, dx, dy, ax, ay);
        float o4 = Cross2D(cx, cy, dx, dy, bx, by);

        if (((o1 > 0f && o2 < 0f) || (o1 < 0f && o2 > 0f)) &&
            ((o3 > 0f && o4 < 0f) || (o3 < 0f && o4 > 0f)))
        {
            return 0f;
        }

        float d1 = DistanceSquaredToSegment(ax, ay, cx, cy, dx, dy);
        float d2 = DistanceSquaredToSegment(bx, by, cx, cy, dx, dy);
        float d3 = DistanceSquaredToSegment(cx, cy, ax, ay, bx, by);
        float d4 = DistanceSquaredToSegment(dx, dy, ax, ay, bx, by);
        return MathF.Min(MathF.Min(d1, d2), MathF.Min(d3, d4));
    }

    private static float Cross2D(float ax, float ay, float bx, float by, float px, float py)
    {
        return ((bx - ax) * (py - ay)) - ((by - ay) * (px - ax));
    }

    private static bool IsPointInPolygon(float px, float py, IReadOnlyList<FloatPoint> polygon)
    {
        bool inside = false;
        int j = polygon.Count - 1;
        for (int i = 0; i < polygon.Count; i++)
        {
            float xi = polygon[i].X;
            float yi = polygon[i].Y;
            float xj = polygon[j].X;
            float yj = polygon[j].Y;

            bool straddles = (yi > py) != (yj > py);
            if (straddles && px < (((xj - xi) * (py - yi)) / (yj - yi)) + xi)
            {
                inside = !inside;
            }

            j = i;
        }

        return inside;
    }
}
