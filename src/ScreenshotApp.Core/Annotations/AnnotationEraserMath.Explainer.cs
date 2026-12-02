using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 步骤序号气泡（StepAnnotation）的橡皮擦全擦净判定与局部擦损触碰判定扩展（partial class）。
/// SpotlightAnnotation 属于全局暗幕镂空层，不被局部像素橡皮擦切碎，仅响应对象整擦。
/// </summary>
public static partial class AnnotationEraserMath
{
    private static bool IsStepFullyErased(StepAnnotation step, IReadOnlyList<AnnotationItem> erasers)
    {
        float radius = MathF.Max(1f, step.Radius);
        float cx = step.Center.X;
        float cy = step.Center.Y;

        int ringSamples = Math.Clamp((int)MathF.Ceiling(2f * MathF.PI * radius / 4.5f), 16, 96);
        for (int i = 0; i < ringSamples; i++)
        {
            float angle = (2f * MathF.PI * i) / ringSamples;
            if (!IsSampleCovered(cx + (radius * MathF.Cos(angle)), cy + (radius * MathF.Sin(angle)), null, erasers))
            {
                return false;
            }
        }

        float stepGrid = MathF.Max(4f, radius / 4f);
        float radiusSq = radius * radius;
        for (float dy = -radius; dy <= radius; dy += stepGrid)
        {
            for (float dx = -radius; dx <= radius; dx += stepGrid)
            {
                if (((dx * dx) + (dy * dy)) <= radiusSq && !IsSampleCovered(cx + dx, cy + dy, null, erasers))
                {
                    return false;
                }
            }
        }

        StepBubbleTailTriangle tail = AnnotationExplainerMath.ComputeStepBubbleTailTriangle(
            step.Center,
            radius,
            step.TailTip);
        if (!tail.IsEmpty)
        {
            if (!IsSegmentCovered(tail.BaseLeft.X, tail.BaseLeft.Y, tail.Tip.X, tail.Tip.Y, null, erasers) ||
                !IsSegmentCovered(tail.Tip.X, tail.Tip.Y, tail.BaseRight.X, tail.BaseRight.Y, null, erasers))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsStepTouchedByEraser(StepAnnotation step, AnnotationItem eraser)
    {
        float radius = MathF.Max(1f, step.Radius) + AnnotationExplainerMath.StepBadgeBorderWidthPixels;
        float cx = step.Center.X;
        float cy = step.Center.Y;

        if (TryGetEraserAnchorPoint(eraser, out float ex, out float ey))
        {
            float dx = ex - cx;
            float dy = ey - cy;
            if (((dx * dx) + (dy * dy)) <= radius * radius)
            {
                return true;
            }
        }

        int ringSamples = Math.Clamp((int)MathF.Ceiling(2f * MathF.PI * radius / 3f), 24, 128);
        float prevX = cx + radius;
        float prevY = cy;
        for (int i = 1; i <= ringSamples; i++)
        {
            float angle = i == ringSamples ? 0f : (2f * MathF.PI * i) / ringSamples;
            float currX = cx + (radius * MathF.Cos(angle));
            float currY = cy + (radius * MathF.Sin(angle));
            if (IsSegmentTouchingEraser(prevX, prevY, currX, currY, eraser, 0.5f))
            {
                return true;
            }

            prevX = currX;
            prevY = currY;
        }

        StepBubbleTailTriangle tail = AnnotationExplainerMath.ComputeStepBubbleTailTriangle(
            step.Center,
            MathF.Max(1f, step.Radius),
            step.TailTip);
        if (!tail.IsEmpty)
        {
            if (IsSegmentTouchingEraser(tail.BaseLeft.X, tail.BaseLeft.Y, tail.Tip.X, tail.Tip.Y, eraser, 1.0f) ||
                IsSegmentTouchingEraser(tail.Tip.X, tail.Tip.Y, tail.BaseRight.X, tail.BaseRight.Y, eraser, 1.0f))
            {
                return true;
            }

            if (TryGetEraserAnchorPoint(eraser, out float anchorX, out float anchorY))
            {
                FloatPoint[] tri = [tail.BaseLeft, tail.Tip, tail.BaseRight];
                if (IsPointInPolygon(anchorX, anchorY, tri))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
