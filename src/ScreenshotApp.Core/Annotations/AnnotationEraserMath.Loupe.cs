using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 局部放大镜（LoupeAnnotation）的橡皮擦全擦净判定与局部擦损精确触碰判定扩展（partial class）：
/// 仅精确判定镜面圆、错位时的源取样圆环与可见引导线，严禁拿包围盒判交误伤四角空白。
/// </summary>
public static partial class AnnotationEraserMath
{
    private static bool IsLoupeFullyErased(LoupeAnnotation loupe, IReadOnlyList<AnnotationItem> erasers)
    {
        float radius = MathF.Max(LoupeAnnotation.MinRadius, loupe.Radius);
        float cx = loupe.LensCenter.X;
        float cy = loupe.LensCenter.Y;

        // 1. 镜面圆周与内部网格密集采样
        int ringSamples = Math.Clamp((int)MathF.Ceiling(2f * MathF.PI * radius / 5f), 20, 128);
        for (int i = 0; i < ringSamples; i++)
        {
            float angle = (2f * MathF.PI * i) / ringSamples;
            if (!IsSampleCovered(cx + (radius * MathF.Cos(angle)), cy + (radius * MathF.Sin(angle)), null, erasers))
            {
                return false;
            }
        }

        float stepGrid = MathF.Max(5f, radius / 6f);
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

        // 2. 错位态：源取样圆环与可见引导线亦需全部被擦除
        if (AnnotationLoupeMath.IsOffsetCallout(loupe))
        {
            float sourceR = AnnotationLoupeMath.ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor);
            float sx = loupe.SourceCenter.X;
            float sy = loupe.SourceCenter.Y;
            int srcSamples = Math.Clamp((int)MathF.Ceiling(2f * MathF.PI * sourceR / 5f), 16, 96);
            for (int i = 0; i < srcSamples; i++)
            {
                float angle = (2f * MathF.PI * i) / srcSamples;
                if (!IsSampleCovered(sx + (sourceR * MathF.Cos(angle)), sy + (sourceR * MathF.Sin(angle)), null, erasers))
                {
                    return false;
                }
            }

            LoupeCalloutLine callout = AnnotationLoupeMath.ComputeCalloutLine(loupe);
            if (callout.IsVisible &&
                !IsSegmentCovered(callout.SourceEdge.X, callout.SourceEdge.Y, callout.LensEdge.X, callout.LensEdge.Y, null, erasers))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLoupeTouchedByEraser(LoupeAnnotation loupe, AnnotationItem eraser)
    {
        float lensOuterR = loupe.Radius + (loupe.BorderWidth * 0.5f);
        float cx = loupe.LensCenter.X;
        float cy = loupe.LensCenter.Y;

        // 1. 镜面实心圆精确判触（橡皮擦锚点落入镜内，或橡皮擦路径/矩形触及镜面外缘）
        if (TryGetEraserAnchorPoint(eraser, out float ex, out float ey))
        {
            float dx = ex - cx;
            float dy = ey - cy;
            if (((dx * dx) + (dy * dy)) <= lensOuterR * lensOuterR)
            {
                return true;
            }
        }

        if (IsCircleOutlineTouchedByEraser(cx, cy, lensOuterR, eraser, margin: 0.5f))
        {
            return true;
        }

        if (!AnnotationLoupeMath.IsOffsetCallout(loupe))
        {
            return false;
        }

        // 2. 错位态源取样空心圆环精确判触
        float sourceR = AnnotationLoupeMath.ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor);
        if (IsCircleOutlineTouchedByEraser(
                loupe.SourceCenter.X,
                loupe.SourceCenter.Y,
                sourceR,
                eraser,
                margin: AnnotationLoupeMath.SourceRingStrokeWidthPixels * 0.5f + 0.5f))
        {
            return true;
        }

        // 3. 可见外缘引导线精确判触
        LoupeCalloutLine callout = AnnotationLoupeMath.ComputeCalloutLine(loupe);
        if (callout.IsVisible &&
            IsSegmentTouchingEraser(
                callout.SourceEdge.X,
                callout.SourceEdge.Y,
                callout.LensEdge.X,
                callout.LensEdge.Y,
                eraser,
                margin: AnnotationLoupeMath.CalloutLineStrokeWidthPixels * 0.5f + 0.5f))
        {
            return true;
        }

        return false;
    }

    private static bool IsCircleOutlineTouchedByEraser(
        float cx,
        float cy,
        float radius,
        AnnotationItem eraser,
        float margin)
    {
        float safeRadius = MathF.Max(1f, radius);
        int samples = Math.Clamp((int)MathF.Ceiling(2f * MathF.PI * safeRadius / 3f), 24, 160);
        float prevX = cx + safeRadius;
        float prevY = cy;
        for (int i = 1; i <= samples; i++)
        {
            float angle = i == samples ? 0f : (2f * MathF.PI * i) / samples;
            float currX = cx + (safeRadius * MathF.Cos(angle));
            float currY = cy + (safeRadius * MathF.Sin(angle));
            if (IsSegmentTouchingEraser(prevX, prevY, currX, currY, eraser, margin))
            {
                return true;
            }

            prevX = currX;
            prevY = currY;
        }

        return false;
    }
}
