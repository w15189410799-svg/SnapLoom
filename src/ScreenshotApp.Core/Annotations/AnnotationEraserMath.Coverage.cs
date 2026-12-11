using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 橡皮擦全擦净密集采样覆盖判定算法（partial class）。
/// </summary>
public static partial class AnnotationEraserMath
{
    /// <summary>
    /// 判定可编辑矢量图元（图形 / 折线箭头 / 文字）的可见主体是否已被上层全部橡皮擦联合完全擦净。
    /// </summary>
    public static bool IsEditableItemFullyErased(
        AnnotationItem item,
        IReadOnlyList<AnnotationItem> erasersAbove)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(erasersAbove);

        if (!AnnotationEditMath.SupportsActiveEdit(item) || erasersAbove.Count == 0)
        {
            return false;
        }

        return item switch
        {
            ShapeAnnotation shape => IsShapeFullyErased(shape, erasersAbove),
            PolylineAnnotation polyline => IsPolylineFullyErased(polyline, erasersAbove),
            TextAnnotation text => IsTextFullyErased(text, erasersAbove),
            StepAnnotation step => IsStepFullyErased(step, erasersAbove),
            SpotlightAnnotation => false,
            LoupeAnnotation loupe => IsLoupeFullyErased(loupe, erasersAbove),
            _ => false
        };
    }

    private static bool IsShapeFullyErased(ShapeAnnotation shape, IReadOnlyList<AnnotationItem> erasers)
    {
        if (shape.Bounds.IsEmpty)
        {
            return true;
        }

        ShapeRenderGeometry geom = AnnotationShapeMath.ComputeShapeRenderGeometry(
            shape.Bounds,
            shape.StrokeWidth,
            shape.FillMode,
            shape.ShapeKind);

        if (shape.ShapeKind == AnnotationShapeKind.Ellipse)
        {
            return IsEllipseFullyErased(shape.Bounds, geom, shape.FillMode == AnnotationShapeFillMode.Fill, erasers);
        }

        float r = shape.ShapeKind == AnnotationShapeKind.RoundedRectangle ? geom.CornerRadius : 0f;
        if (r <= 0.5f)
        {
            if (!IsSegmentCovered(geom.Left, geom.Top, geom.Right, geom.Top, shape.Bounds, erasers) ||
                !IsSegmentCovered(geom.Right, geom.Top, geom.Right, geom.Bottom, shape.Bounds, erasers) ||
                !IsSegmentCovered(geom.Right, geom.Bottom, geom.Left, geom.Bottom, shape.Bounds, erasers) ||
                !IsSegmentCovered(geom.Left, geom.Bottom, geom.Left, geom.Top, shape.Bounds, erasers))
            {
                return false;
            }
        }
        else if (!IsRoundedRectOutlineCovered(shape.Bounds, geom, r, erasers))
        {
            return false;
        }

        if (shape.FillMode != AnnotationShapeFillMode.Fill)
        {
            return true;
        }

        float stepX = MathF.Max(4f, geom.Width / 24f);
        float stepY = MathF.Max(4f, geom.Height / 24f);
        for (float y = geom.Top; y <= geom.Bottom; y += stepY)
        {
            for (float x = geom.Left; x <= geom.Right; x += stepX)
            {
                if (r > 0.5f && !IsInsideRoundedRect(x, y, geom, r))
                {
                    continue;
                }

                if (!IsSampleCovered(x, y, shape.Bounds, erasers))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsRoundedRectOutlineCovered(
        PixelRect bounds,
        ShapeRenderGeometry geom,
        float r,
        IReadOnlyList<AnnotationItem> erasers)
    {
        return IsSegmentCovered(geom.Left + r, geom.Top, geom.Right - r, geom.Top, bounds, erasers) &&
               IsSegmentCovered(geom.Right, geom.Top + r, geom.Right, geom.Bottom - r, bounds, erasers) &&
               IsSegmentCovered(geom.Right - r, geom.Bottom, geom.Left + r, geom.Bottom, bounds, erasers) &&
               IsSegmentCovered(geom.Left, geom.Bottom - r, geom.Left, geom.Top + r, bounds, erasers) &&
               IsArcCovered(geom.Right - r, geom.Top + r, r, -MathF.PI * 0.5f, 0f, bounds, erasers) &&
               IsArcCovered(geom.Right - r, geom.Bottom - r, r, 0f, MathF.PI * 0.5f, bounds, erasers) &&
               IsArcCovered(geom.Left + r, geom.Bottom - r, r, MathF.PI * 0.5f, MathF.PI, bounds, erasers) &&
               IsArcCovered(geom.Left + r, geom.Top + r, r, MathF.PI, MathF.PI * 1.5f, bounds, erasers);
    }

    private static bool IsEllipseFullyErased(
        PixelRect bounds,
        ShapeRenderGeometry geom,
        bool isFilled,
        IReadOnlyList<AnnotationItem> erasers)
    {
        float cx = (geom.Left + geom.Right) * 0.5f;
        float cy = (geom.Top + geom.Bottom) * 0.5f;
        float rx = MathF.Max(0.5f, geom.Width * 0.5f);
        float ry = MathF.Max(0.5f, geom.Height * 0.5f);

        int samples = Math.Clamp((int)MathF.Ceiling(MathF.PI * (rx + ry) / 5f), 20, 144);
        for (int i = 0; i < samples; i++)
        {
            float angle = (2f * MathF.PI * i) / samples;
            if (!IsSampleCovered(cx + (rx * MathF.Cos(angle)), cy + (ry * MathF.Sin(angle)), bounds, erasers))
            {
                return false;
            }
        }

        if (!isFilled)
        {
            return true;
        }

        float stepX = MathF.Max(4f, geom.Width / 24f);
        float stepY = MathF.Max(4f, geom.Height / 24f);
        for (float y = geom.Top; y <= geom.Bottom; y += stepY)
        {
            float ny = (y - cy) / ry;
            float nySq = ny * ny;
            for (float x = geom.Left; x <= geom.Right; x += stepX)
            {
                float nx = (x - cx) / rx;
                if ((nx * nx) + nySq <= 1.0f && !IsSampleCovered(x, y, bounds, erasers))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsPolylineFullyErased(PolylineAnnotation polyline, IReadOnlyList<AnnotationItem> erasers)
    {
        IReadOnlyList<PixelPoint> points = polyline.Points;
        for (int i = 0; i < points.Count - 1; i++)
        {
            if (!IsSegmentCovered(points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y, null, erasers))
            {
                return false;
            }
        }

        if (polyline is ArrowAnnotation)
        {
            PolylineArrowRenderGeometry arrowGeom = AnnotationPolylineMath.ComputePolylineArrowGeometry(points, polyline.StrokeWidth);
            if (!arrowGeom.IsEmpty && arrowGeom.FillPolygon.Count >= 3)
            {
                IReadOnlyList<FloatPoint> poly = arrowGeom.FillPolygon;
                for (int i = 0; i < poly.Count; i++)
                {
                    FloatPoint a = poly[i];
                    FloatPoint b = poly[(i + 1) % poly.Count];
                    if (!IsSegmentCovered(a.X, a.Y, b.X, b.Y, null, erasers))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool IsTextFullyErased(TextAnnotation text, IReadOnlyList<AnnotationItem> erasers)
    {
        PixelRect bounds = AnnotationTextMetrics.MeasureTextBounds(text);
        if (bounds.IsEmpty)
        {
            return true;
        }

        float left = bounds.Left;
        float top = bounds.Top;
        float right = bounds.Right - 1;
        float bottom = bounds.Bottom - 1;

        if (!IsSegmentCovered(left, top, right, top, bounds, erasers) ||
            !IsSegmentCovered(right, top, right, bottom, bounds, erasers) ||
            !IsSegmentCovered(right, bottom, left, bottom, bounds, erasers) ||
            !IsSegmentCovered(left, bottom, left, top, bounds, erasers))
        {
            return false;
        }

        float stepX = MathF.Max(5f, bounds.Width / 20f);
        float stepY = MathF.Max(5f, bounds.Height / 20f);
        for (float y = top; y <= bottom; y += stepY)
        {
            for (float x = left; x <= right; x += stepX)
            {
                if (!IsSampleCovered(x, y, bounds, erasers))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsSegmentCovered(
        float ax,
        float ay,
        float bx,
        float by,
        PixelRect? clampBounds,
        IReadOnlyList<AnnotationItem> erasers)
    {
        float dx = bx - ax;
        float dy = by - ay;
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt((dx * dx) + (dy * dy)) / 5f), 1, 200);
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            if (!IsSampleCovered(ax + (dx * t), ay + (dy * t), clampBounds, erasers))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsArcCovered(
        float cx,
        float cy,
        float radius,
        float startRad,
        float endRad,
        PixelRect clampBounds,
        IReadOnlyList<AnnotationItem> erasers)
    {
        const int steps = 5;
        for (int i = 0; i <= steps; i++)
        {
            float a = startRad + (((endRad - startRad) * i) / steps);
            if (!IsSampleCovered(cx + (radius * MathF.Cos(a)), cy + (radius * MathF.Sin(a)), clampBounds, erasers))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsInsideRoundedRect(float x, float y, ShapeRenderGeometry geom, float r)
    {
        float cx = (geom.Left + geom.Right) * 0.5f;
        float cy = (geom.Top + geom.Bottom) * 0.5f;
        float qx = MathF.Abs(x - cx) - ((geom.Width * 0.5f) - r);
        float qy = MathF.Abs(y - cy) - ((geom.Height * 0.5f) - r);
        return qx <= 0f || qy <= 0f || ((qx * qx) + (qy * qy)) <= (r * r) + 0.5f;
    }

    private static bool IsSampleCovered(float x, float y, PixelRect? clampBounds, IReadOnlyList<AnnotationItem> erasers)
    {
        int px = (int)MathF.Round(x);
        int py = (int)MathF.Round(y);
        if (clampBounds is { IsEmpty: false } b)
        {
            px = Math.Clamp(px, b.Left, b.Right - 1);
            py = Math.Clamp(py, b.Top, b.Bottom - 1);
        }

        for (int i = 0; i < erasers.Count; i++)
        {
            if (IsPointCoveredByEraser(erasers[i], px, py))
            {
                return true;
            }
        }

        return false;
    }
}
