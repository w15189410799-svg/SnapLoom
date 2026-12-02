using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 步骤序号气泡（StepAnnotation）与聚光灯高亮区（SpotlightAnnotation）的命中测试与边界钳位平移算法（partial class）。
/// </summary>
public static partial class AnnotationEditMath
{
    public static (PixelPoint Center, PixelPoint? TailTip) TranslateStepClamped(
        StepAnnotation initialStep,
        int deltaX,
        int deltaY,
        PixelRect clipBounds)
    {
        ArgumentNullException.ThrowIfNull(initialStep);

        if (clipBounds.IsEmpty)
        {
            return (initialStep.Center, initialStep.TailTip);
        }

        if (initialStep.TailTip is { } tip && AnnotationExplainerMath.HasVisibleTail(initialStep))
        {
            (PixelPoint nextCenter, PixelPoint nextTip) = TranslateLineClamped(
                initialStep.Center,
                tip,
                deltaX,
                deltaY,
                clipBounds);
            return (nextCenter, nextTip);
        }

        PixelPoint movedCenter = ClampPoint(initialStep.Center.X + deltaX, initialStep.Center.Y + deltaY, clipBounds);
        return (movedCenter, null);
    }

    private static AnnotationEditHandle HitTestStep(
        StepAnnotation step,
        int px,
        int py,
        float handleRadius,
        float bodyTolerance)
    {
        if (AnnotationExplainerMath.HasVisibleTail(step) && step.TailTip is { } tip)
        {
            float handleRadiusSq = handleRadius * handleRadius;
            if (DistanceSquared(px, py, tip.X, tip.Y) <= handleRadiusSq)
            {
                return AnnotationEditHandle.LineEnd;
            }
        }

        return HitTestStepBody(step, px, py, bodyTolerance)
            ? AnnotationEditHandle.Body
            : AnnotationEditHandle.None;
    }

    private static bool HitTestStepBody(StepAnnotation step, int px, int py, float bodyTolerance)
    {
        float radius = MathF.Max(1f, step.Radius);
        float circleHitRadius = radius + MathF.Max(3f, bodyTolerance * 0.5f);
        if (DistanceSquared(px, py, step.Center.X, step.Center.Y) <= circleHitRadius * circleHitRadius)
        {
            return true;
        }

        StepBubbleTailTriangle tail = AnnotationExplainerMath.ComputeStepBubbleTailTriangle(
            step.Center,
            radius,
            step.TailTip);
        if (tail.IsEmpty)
        {
            return false;
        }

        if (IsPointInsideTriangle(px, py, tail.BaseLeft, tail.Tip, tail.BaseRight))
        {
            return true;
        }

        float tolSq = bodyTolerance * bodyTolerance;
        return DistanceSquaredToSegment(px, py, tail.BaseLeft.X, tail.BaseLeft.Y, tail.Tip.X, tail.Tip.Y) <= tolSq ||
               DistanceSquaredToSegment(px, py, tail.Tip.X, tail.Tip.Y, tail.BaseRight.X, tail.BaseRight.Y) <= tolSq;
    }

    private static AnnotationEditHandle HitTestSpotlight(
        SpotlightAnnotation spotlight,
        int px,
        int py,
        float handleRadius,
        float bodyTolerance)
    {
        if (spotlight.Bounds.IsEmpty)
        {
            return AnnotationEditHandle.None;
        }

        (AnnotationEditHandle Handle, PixelPoint Position)[] handles = GetShapeHandlePoints(spotlight.Bounds);
        float handleRadiusSq = handleRadius * handleRadius;

        AnnotationEditHandle bestHandle = FindClosestHandle(handles, 0, 4, px, py, handleRadiusSq);
        if (bestHandle != AnnotationEditHandle.None)
        {
            return bestHandle;
        }

        bestHandle = FindClosestHandle(handles, 4, 4, px, py, handleRadiusSq);
        if (bestHandle != AnnotationEditHandle.None)
        {
            return bestHandle;
        }

        return HitTestSpotlightBody(spotlight, px, py, bodyTolerance)
            ? AnnotationEditHandle.Body
            : AnnotationEditHandle.None;
    }

    private static bool HitTestSpotlightBody(SpotlightAnnotation spotlight, int px, int py, float bodyTolerance)
    {
        if (spotlight.Bounds.IsEmpty)
        {
            return false;
        }

        if (spotlight.Shape == AnnotationSpotlightShape.RoundedRectangle)
        {
            float cornerRadius = AnnotationExplainerMath.ComputeSpotlightCornerRadius(spotlight.Bounds, spotlight.Shape);
            ShapeRenderGeometry geom = new(
                spotlight.Bounds.Left,
                spotlight.Bounds.Top,
                spotlight.Bounds.Right,
                spotlight.Bounds.Bottom,
                cornerRadius);
            return SignedDistanceToRoundedRect(px, py, geom) <= bodyTolerance;
        }

        return px >= spotlight.Bounds.Left - bodyTolerance &&
               px <= spotlight.Bounds.Right + bodyTolerance &&
               py >= spotlight.Bounds.Top - bodyTolerance &&
               py <= spotlight.Bounds.Bottom + bodyTolerance;
    }

    private static bool IsPointInsideTriangle(
        float px,
        float py,
        FloatPoint a,
        FloatPoint b,
        FloatPoint c)
    {
        float d1 = Cross(px, py, a.X, a.Y, b.X, b.Y);
        float d2 = Cross(px, py, b.X, b.Y, c.X, c.Y);
        float d3 = Cross(px, py, c.X, c.Y, a.X, a.Y);

        bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
        bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(hasNeg && hasPos);

        static float Cross(float x1, float y1, float x2, float y2, float x3, float y3)
        {
            return ((x1 - x3) * (y2 - y3)) - ((x2 - x3) * (y1 - y3));
        }
    }
}
