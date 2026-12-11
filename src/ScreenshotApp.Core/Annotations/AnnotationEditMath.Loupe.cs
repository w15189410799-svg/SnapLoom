using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 局部放大镜（LoupeAnnotation）的选中态命中、原地/错位双态平移、源点吸附与 4 向等圆缩放算法（partial class）。
/// </summary>
public static partial class AnnotationEditMath
{
    public static (PixelPoint LensCenter, PixelPoint SourceCenter) TranslateLoupeBodyClamped(
        LoupeAnnotation initialLoupe,
        int deltaX,
        int deltaY,
        PixelRect clipBounds)
    {
        ArgumentNullException.ThrowIfNull(initialLoupe);

        if (clipBounds.IsEmpty)
        {
            return (initialLoupe.LensCenter, initialLoupe.SourceCenter);
        }

        PixelPoint nextLens = ClampPoint(initialLoupe.LensCenter.X + deltaX, initialLoupe.LensCenter.Y + deltaY, clipBounds);
        if (!AnnotationLoupeMath.IsOffsetCallout(initialLoupe))
        {
            return (nextLens, nextLens);
        }

        return (nextLens, initialLoupe.SourceCenter);
    }

    public static PixelPoint MoveLoupeSourceClamped(
        LoupeAnnotation initialLoupe,
        int deltaX,
        int deltaY,
        PixelRect clipBounds)
    {
        ArgumentNullException.ThrowIfNull(initialLoupe);

        PixelPoint candidate = clipBounds.IsEmpty
            ? new PixelPoint(initialLoupe.SourceCenter.X + deltaX, initialLoupe.SourceCenter.Y + deltaY)
            : ClampPoint(initialLoupe.SourceCenter.X + deltaX, initialLoupe.SourceCenter.Y + deltaY, clipBounds);

        return AnnotationLoupeMath.ShouldSnapSourceToLensCenter(initialLoupe.LensCenter, candidate)
            ? initialLoupe.LensCenter
            : candidate;
    }

    public static float ResizeLoupeRadius(
        LoupeAnnotation initialLoupe,
        AnnotationEditHandle handle,
        PixelPoint rawCursor)
    {
        ArgumentNullException.ThrowIfNull(initialLoupe);

        float candidate = handle switch
        {
            AnnotationEditHandle.Top => initialLoupe.LensCenter.Y - rawCursor.Y,
            AnnotationEditHandle.Bottom => rawCursor.Y - initialLoupe.LensCenter.Y,
            AnnotationEditHandle.Left => initialLoupe.LensCenter.X - rawCursor.X,
            AnnotationEditHandle.Right => rawCursor.X - initialLoupe.LensCenter.X,
            _ => initialLoupe.Radius
        };

        return Math.Clamp(candidate, LoupeAnnotation.MinRadius, LoupeAnnotation.MaxRadius);
    }

    private static AnnotationEditHandle HitTestLoupe(
        LoupeAnnotation loupe,
        int px,
        int py,
        float handleRadius,
        float bodyTolerance)
    {
        float handleRadiusSq = handleRadius * handleRadius;

        // 1. 优先命中 4 向镜缘正交缩放手柄
        (AnnotationEditHandle Handle, PixelPoint Position)[] resizeHandles = AnnotationLoupeMath.GetResizeHandlePoints(loupe);
        AnnotationEditHandle resizeHit = FindClosestHandle(resizeHandles, 0, resizeHandles.Length, px, py, handleRadiusSq);
        if (resizeHit != AnnotationEditHandle.None)
        {
            return resizeHit;
        }

        // 2. 命中取样源靶点手柄（原地态避开主体外圈留出拖动空间；错位态允许点源靶点或源取样圆拉动源点）
        bool isOffset = AnnotationLoupeMath.IsOffsetCallout(loupe);
        float sourceHitRadius = isOffset
            ? MathF.Max(handleRadius, AnnotationLoupeMath.ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor) + 2f)
            : MathF.Min(handleRadius, MathF.Max(6f, loupe.Radius * 0.42f));
        if (DistanceSquared(px, py, loupe.SourceCenter.X, loupe.SourceCenter.Y) <= sourceHitRadius * sourceHitRadius)
        {
            return AnnotationEditHandle.LoupeSource;
        }

        // 3. 命中镜面主体
        float lensHitRadius = loupe.Radius + (loupe.BorderWidth * 0.5f) + MathF.Max(3f, bodyTolerance * 0.5f);
        if (DistanceSquared(px, py, loupe.LensCenter.X, loupe.LensCenter.Y) <= lensHitRadius * lensHitRadius)
        {
            return AnnotationEditHandle.Body;
        }

        return AnnotationEditHandle.None;
    }

    private static bool HitTestLoupeBody(LoupeAnnotation loupe, int px, int py, float bodyTolerance)
    {
        float extra = MathF.Max(3f, bodyTolerance * 0.5f);
        float lensHitRadius = loupe.Radius + (loupe.BorderWidth * 0.5f) + extra;
        if (DistanceSquared(px, py, loupe.LensCenter.X, loupe.LensCenter.Y) <= lensHitRadius * lensHitRadius)
        {
            return true;
        }

        if (!AnnotationLoupeMath.IsOffsetCallout(loupe))
        {
            return false;
        }

        float sourceHitRadius = AnnotationLoupeMath.ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor) + extra;
        if (DistanceSquared(px, py, loupe.SourceCenter.X, loupe.SourceCenter.Y) <= sourceHitRadius * sourceHitRadius)
        {
            return true;
        }

        LoupeCalloutLine callout = AnnotationLoupeMath.ComputeCalloutLine(loupe);
        if (!callout.IsVisible)
        {
            return false;
        }

        float tolSq = bodyTolerance * bodyTolerance;
        return DistanceSquaredToSegment(
            px,
            py,
            callout.SourceEdge.X,
            callout.SourceEdge.Y,
            callout.LensEdge.X,
            callout.LensEdge.Y) <= tolSq;
    }
}
