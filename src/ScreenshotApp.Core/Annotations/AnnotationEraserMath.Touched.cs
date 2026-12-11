using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 橡皮擦局部擦损精确触碰判定（partial class）：
/// 用于选择工具锁定已被上层橡皮擦擦损的矢量图元，防止选中残片后拖出复活，同时严防误伤空心框内部擦除。
/// </summary>
public static partial class AnnotationEraserMath
{
    public static bool IsEditableItemTouchedByAnyEraserAbove(
        IReadOnlyList<AnnotationItem> committedItems,
        int candidateIndex)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        if (candidateIndex < 0 || candidateIndex >= committedItems.Count)
        {
            return false;
        }

        AnnotationItem candidate = committedItems[candidateIndex];
        if (!AnnotationEditMath.SupportsActiveEdit(candidate) || candidate is SpotlightAnnotation)
        {
            return false;
        }

        PixelRect candidateBox = GetAnnotationBoundingBox(candidate);
        if (candidateBox.IsEmpty)
        {
            return false;
        }

        for (int j = candidateIndex + 1; j < committedItems.Count; j++)
        {
            AnnotationItem upper = committedItems[j];
            if (!IsEraserItem(upper))
            {
                continue;
            }

            if (!BoundsIntersect(candidateBox, GetAnnotationBoundingBox(upper)))
            {
                continue;
            }

            if (IsEditableItemTouchedByEraser(candidate, upper))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEditableItemTouchedByEraser(AnnotationItem item, AnnotationItem eraser)
    {
        return item switch
        {
            ShapeAnnotation shape => IsShapeTouchedByEraser(shape, eraser),
            PolylineAnnotation polyline => IsPolylineTouchedByEraser(polyline, eraser),
            TextAnnotation text => IsTextTouchedByEraser(text, eraser),
            StepAnnotation step => IsStepTouchedByEraser(step, eraser),
            LoupeAnnotation loupe => IsLoupeTouchedByEraser(loupe, eraser),
            _ => false
        };
    }

    private static bool IsShapeTouchedByEraser(ShapeAnnotation shape, AnnotationItem eraser)
    {
        if (shape.Bounds.IsEmpty)
        {
            return false;
        }

        ShapeRenderGeometry geom = AnnotationShapeMath.ComputeShapeRenderGeometry(shape.Bounds, shape.StrokeWidth, shape.FillMode, shape.ShapeKind);
        bool isFilled = shape.FillMode == AnnotationShapeFillMode.Fill;
        float margin = isFilled ? 0f : MathF.Max(0.5f, shape.StrokeWidth * 0.5f);

        if (shape.ShapeKind == AnnotationShapeKind.Ellipse)
        {
            return IsEllipseOutlineTouched(geom, eraser, margin) || (isFilled && IsEraserAnchorInsideEllipse(geom, eraser));
        }

        float r = shape.ShapeKind == AnnotationShapeKind.RoundedRectangle ? geom.CornerRadius : 0f;
        if (isFilled && r <= 0.5f && eraser is EraserRectAnnotation rectEraser)
        {
            return BoundsIntersect(shape.Bounds, rectEraser.Bounds);
        }

        bool outlineTouched = r <= 0.5f
            ? IsSegmentTouchingEraser(geom.Left, geom.Top, geom.Right, geom.Top, eraser, margin) ||
              IsSegmentTouchingEraser(geom.Right, geom.Top, geom.Right, geom.Bottom, eraser, margin) ||
              IsSegmentTouchingEraser(geom.Right, geom.Bottom, geom.Left, geom.Bottom, eraser, margin) ||
              IsSegmentTouchingEraser(geom.Left, geom.Bottom, geom.Left, geom.Top, eraser, margin)
            : IsRoundedRectOutlineTouched(geom, r, eraser, margin);

        return outlineTouched || (isFilled && IsEraserAnchorInsideRoundedRect(geom, r, eraser));
    }

    private static bool IsRoundedRectOutlineTouched(ShapeRenderGeometry geom, float r, AnnotationItem eraser, float margin)
    {
        return IsSegmentTouchingEraser(geom.Left + r, geom.Top, geom.Right - r, geom.Top, eraser, margin) ||
               IsSegmentTouchingEraser(geom.Right, geom.Top + r, geom.Right, geom.Bottom - r, eraser, margin) ||
               IsSegmentTouchingEraser(geom.Right - r, geom.Bottom, geom.Left + r, geom.Bottom, eraser, margin) ||
               IsSegmentTouchingEraser(geom.Left, geom.Bottom - r, geom.Left, geom.Top + r, eraser, margin) ||
               IsArcTouched(geom.Right - r, geom.Top + r, r, -MathF.PI * 0.5f, 0f, eraser, margin) ||
               IsArcTouched(geom.Right - r, geom.Bottom - r, r, 0f, MathF.PI * 0.5f, eraser, margin) ||
               IsArcTouched(geom.Left + r, geom.Bottom - r, r, MathF.PI * 0.5f, MathF.PI, eraser, margin) ||
               IsArcTouched(geom.Left + r, geom.Top + r, r, MathF.PI, MathF.PI * 1.5f, eraser, margin);
    }

    private static bool IsEllipseOutlineTouched(ShapeRenderGeometry geom, AnnotationItem eraser, float margin)
    {
        float cx = (geom.Left + geom.Right) * 0.5f;
        float cy = (geom.Top + geom.Bottom) * 0.5f;
        float rx = MathF.Max(0.5f, geom.Width * 0.5f);
        float ry = MathF.Max(0.5f, geom.Height * 0.5f);
        int samples = Math.Clamp((int)MathF.Ceiling(MathF.PI * (rx + ry) / 2.5f), 32, 240);

        float prevX = cx + rx;
        float prevY = cy;
        for (int i = 1; i <= samples; i++)
        {
            float angle = i == samples ? 0f : (2f * MathF.PI * i) / samples;
            float currX = cx + (rx * MathF.Cos(angle));
            float currY = cy + (ry * MathF.Sin(angle));
            if (IsSegmentTouchingEraser(prevX, prevY, currX, currY, eraser, margin))
            {
                return true;
            }

            prevX = currX;
            prevY = currY;
        }

        return false;
    }

    private static bool IsPolylineTouchedByEraser(PolylineAnnotation polyline, AnnotationItem eraser)
    {
        IReadOnlyList<PixelPoint> points = polyline.Points;
        float margin = MathF.Max(0.5f, polyline.StrokeWidth * 0.5f);
        for (int i = 0; i < points.Count - 1; i++)
        {
            if (IsSegmentTouchingEraser(points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y, eraser, margin))
            {
                return true;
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
                    if (IsSegmentTouchingEraser(a.X, a.Y, b.X, b.Y, eraser, 0.5f))
                    {
                        return true;
                    }
                }

                if (TryGetEraserAnchorPoint(eraser, out float ex, out float ey) && IsPointInPolygon(ex, ey, poly))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsTextTouchedByEraser(TextAnnotation text, AnnotationItem eraser)
    {
        PixelRect bounds = AnnotationTextMetrics.MeasureTextBounds(text);
        if (bounds.IsEmpty)
        {
            return false;
        }

        if (eraser is EraserRectAnnotation rect)
        {
            return BoundsIntersect(bounds, rect.Bounds);
        }

        float left = bounds.Left;
        float top = bounds.Top;
        float right = bounds.Right - 1;
        float bottom = bounds.Bottom - 1;

        if (TryGetEraserAnchorPoint(eraser, out float ex, out float ey) &&
            ex >= left && ex <= right && ey >= top && ey <= bottom)
        {
            return true;
        }

        return IsSegmentTouchingEraser(left, top, right, top, eraser, 0f) ||
               IsSegmentTouchingEraser(right, top, right, bottom, eraser, 0f) ||
               IsSegmentTouchingEraser(right, bottom, left, bottom, eraser, 0f) ||
               IsSegmentTouchingEraser(left, bottom, left, top, eraser, 0f);
    }
}
