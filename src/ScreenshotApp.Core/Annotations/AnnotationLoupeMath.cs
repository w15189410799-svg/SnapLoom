using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 错位放大镜外缘切线引导线端点（从源取样圆外缘连向镜面外缘，绝不穿透镜面或源圆内部）。
/// </summary>
public readonly record struct LoupeCalloutLine(
    FloatPoint SourceEdge,
    FloatPoint LensEdge,
    bool IsVisible)
{
    public static LoupeCalloutLine Empty => new(default, default, false);
}

/// <summary>
/// 放大镜采样源矩形与目标绘制矩形（均位于图像本地浮点坐标系，已做越界安全裁剪）。
/// </summary>
public readonly record struct LoupeMagnifiedRects(
    float SrcLeft,
    float SrcTop,
    float SrcRight,
    float SrcBottom,
    float DstLeft,
    float DstTop,
    float DstRight,
    float DstBottom,
    bool HasPixels)
{
    public static LoupeMagnifiedRects Empty => new(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, false);
}

/// <summary>
/// 局部放大镜标注的纯 Core 几何、吸附、边界、色彩与采样裁剪算法（零 WPF/Win32 依赖）。
/// </summary>
public static class AnnotationLoupeMath
{
    public const float OffsetCalloutThresholdPixels = 4f;
    public const float SourceSnapToCenterThresholdPixels = 12f;
    public const float ClickPlaceDragThresholdPixels = 6f;
    public const float MinCalloutLineLengthPixels = 2f;
    public const float SourceRingStrokeWidthPixels = 1.6f;
    public const float CalloutLineStrokeWidthPixels = 1.8f;

    public static AnnotationColor OutOfBoundsFillColor => new(24, 24, 27, 255);

    public static AnnotationColor InnerHighlightColor => new(255, 255, 255, 110);

    public static AnnotationColor ContrastOutlineColor => new(24, 24, 27, 175);

    public static AnnotationColor CalloutUnderlayColor => new(15, 23, 42, 140);

    public static float NormalizeZoomFactor(float zoomFactor)
    {
        if (!float.IsFinite(zoomFactor) || zoomFactor <= 0f)
        {
            return LoupeAnnotation.DefaultZoomFactor;
        }

        return Math.Clamp(zoomFactor, LoupeAnnotation.MinZoomFactor, LoupeAnnotation.MaxZoomFactor);
    }

    public static float NormalizeZoomPreset(float zoomFactor)
    {
        if (!float.IsFinite(zoomFactor) || zoomFactor <= 0f)
        {
            return LoupeAnnotation.DefaultZoomFactor;
        }

        if (zoomFactor <= 1.75f)
        {
            return 1.5f;
        }

        return zoomFactor >= 2.5f ? 3.0f : 2.0f;
    }

    public static float ComputeSourceRadius(float lensRadius, float zoomFactor)
    {
        float safeRadius = float.IsFinite(lensRadius)
            ? Math.Clamp(lensRadius, LoupeAnnotation.MinRadius, LoupeAnnotation.MaxRadius)
            : LoupeAnnotation.DefaultRadius;
        float safeZoom = NormalizeZoomFactor(zoomFactor);
        return safeRadius / safeZoom;
    }

    public static float ComputeDefaultClickRadius(PixelRect selectionBounds, double dpiScale = 1.0)
    {
        double safeScale = double.IsFinite(dpiScale) && dpiScale > 0d
            ? Math.Clamp(dpiScale, 0.75, 4.0)
            : 1.0;
        float baseDefault = (float)Math.Round(LoupeAnnotation.DefaultRadius * safeScale, 1);
        float target = baseDefault;
        if (!selectionBounds.IsEmpty)
        {
            float maxForSelection = MathF.Min(selectionBounds.Width, selectionBounds.Height) * 0.42f;
            target = MathF.Min(target, maxForSelection);
        }

        return Math.Clamp(target, LoupeAnnotation.MinRadius, LoupeAnnotation.MaxRadius);
    }

    public static bool IsOffsetCallout(LoupeAnnotation? loupe)
    {
        return loupe is not null && IsOffsetCallout(loupe.LensCenter, loupe.SourceCenter);
    }

    public static bool IsOffsetCallout(PixelPoint lensCenter, PixelPoint sourceCenter)
    {
        float dx = lensCenter.X - sourceCenter.X;
        float dy = lensCenter.Y - sourceCenter.Y;
        return ((dx * dx) + (dy * dy)) > (OffsetCalloutThresholdPixels * OffsetCalloutThresholdPixels);
    }

    public static bool ShouldSnapSourceToLensCenter(PixelPoint lensCenter, PixelPoint candidateSource)
    {
        float dx = candidateSource.X - lensCenter.X;
        float dy = candidateSource.Y - lensCenter.Y;
        return ((dx * dx) + (dy * dy)) <= (SourceSnapToCenterThresholdPixels * SourceSnapToCenterThresholdPixels);
    }

    public static LoupeCalloutLine ComputeCalloutLine(LoupeAnnotation? loupe)
    {
        if (loupe is null || !IsOffsetCallout(loupe))
        {
            return LoupeCalloutLine.Empty;
        }

        float dx = loupe.LensCenter.X - loupe.SourceCenter.X;
        float dy = loupe.LensCenter.Y - loupe.SourceCenter.Y;
        float dist = MathF.Sqrt((dx * dx) + (dy * dy));
        if (dist <= 1e-3f)
        {
            return LoupeCalloutLine.Empty;
        }

        float sourceOuterR = ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor) + (SourceRingStrokeWidthPixels * 0.5f);
        float lensOuterR = loupe.Radius + (loupe.BorderWidth * 0.5f);
        float gap = dist - sourceOuterR - lensOuterR;
        if (gap < MinCalloutLineLengthPixels)
        {
            return LoupeCalloutLine.Empty;
        }

        float ux = dx / dist;
        float uy = dy / dist;
        FloatPoint srcEdge = new(loupe.SourceCenter.X + (ux * sourceOuterR), loupe.SourceCenter.Y + (uy * sourceOuterR));
        FloatPoint lensEdge = new(loupe.LensCenter.X - (ux * lensOuterR), loupe.LensCenter.Y - (uy * lensOuterR));
        return new LoupeCalloutLine(srcEdge, lensEdge, IsVisible: true);
    }

    public static PixelRect ComputeLoupeBounds(LoupeAnnotation loupe)
    {
        ArgumentNullException.ThrowIfNull(loupe);

        int lensPad = (int)MathF.Ceiling(loupe.Radius + loupe.BorderWidth + 3f);
        int minX = loupe.LensCenter.X - lensPad;
        int maxX = loupe.LensCenter.X + lensPad;
        int minY = loupe.LensCenter.Y - lensPad;
        int maxY = loupe.LensCenter.Y + lensPad;

        if (IsOffsetCallout(loupe))
        {
            float sourceRadius = ComputeSourceRadius(loupe.Radius, loupe.ZoomFactor);
            int sourcePad = (int)MathF.Ceiling(sourceRadius + SourceRingStrokeWidthPixels + 2f);
            minX = Math.Min(minX, loupe.SourceCenter.X - sourcePad);
            maxX = Math.Max(maxX, loupe.SourceCenter.X + sourcePad);
            minY = Math.Min(minY, loupe.SourceCenter.Y - sourcePad);
            maxY = Math.Max(maxY, loupe.SourceCenter.Y + sourcePad);
        }

        return new PixelRect(minX, minY, (maxX - minX) + 1, (maxY - minY) + 1);
    }

    public static LoupeMagnifiedRects ComputeMagnifiedDrawRects(
        float localLensX,
        float localLensY,
        float localSourceX,
        float localSourceY,
        float lensRadius,
        float zoomFactor,
        float validSrcMinX,
        float validSrcMinY,
        float validSrcMaxX,
        float validSrcMaxY)
    {
        float safeRadius = Math.Clamp(lensRadius, LoupeAnnotation.MinRadius, LoupeAnnotation.MaxRadius);
        float safeZoom = NormalizeZoomFactor(zoomFactor);
        float sourceRadius = safeRadius / safeZoom;

        float srcLeft = MathF.Max(validSrcMinX, localSourceX - sourceRadius);
        float srcTop = MathF.Max(validSrcMinY, localSourceY - sourceRadius);
        float srcRight = MathF.Min(validSrcMaxX, localSourceX + sourceRadius);
        float srcBottom = MathF.Min(validSrcMaxY, localSourceY + sourceRadius);

        if (srcRight <= srcLeft || srcBottom <= srcTop)
        {
            return LoupeMagnifiedRects.Empty;
        }

        float dstLeft = localLensX + ((srcLeft - localSourceX) * safeZoom);
        float dstTop = localLensY + ((srcTop - localSourceY) * safeZoom);
        float dstRight = localLensX + ((srcRight - localSourceX) * safeZoom);
        float dstBottom = localLensY + ((srcBottom - localSourceY) * safeZoom);
        return new LoupeMagnifiedRects(srcLeft, srcTop, srcRight, srcBottom, dstLeft, dstTop, dstRight, dstBottom, HasPixels: true);
    }

    public static bool NeedsContrastOutline(AnnotationColor borderColor)
    {
        double perceivedLuminance = (0.299 * borderColor.R) + (0.587 * borderColor.G) + (0.114 * borderColor.B);
        return perceivedLuminance >= 210.0;
    }

    public static (AnnotationEditHandle Handle, PixelPoint Position)[] GetResizeHandlePoints(LoupeAnnotation loupe)
    {
        ArgumentNullException.ThrowIfNull(loupe);

        int r = (int)MathF.Round(loupe.Radius);
        int cx = loupe.LensCenter.X;
        int cy = loupe.LensCenter.Y;
        return
        [
            (AnnotationEditHandle.Top, new PixelPoint(cx, cy - r)),
            (AnnotationEditHandle.Right, new PixelPoint(cx + r, cy)),
            (AnnotationEditHandle.Bottom, new PixelPoint(cx, cy + r)),
            (AnnotationEditHandle.Left, new PixelPoint(cx - r, cy))
        ];
    }

    public static bool HasAnyLoupe(
        IReadOnlyList<AnnotationItem> committedItems,
        AnnotationItem? inProgressItem = null)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        if (inProgressItem is LoupeAnnotation)
        {
            return true;
        }

        for (int i = 0; i < committedItems.Count; i++)
        {
            if (committedItems[i] is LoupeAnnotation)
            {
                return true;
            }
        }

        return false;
    }
}
