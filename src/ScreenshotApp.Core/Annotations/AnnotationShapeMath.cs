using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 图形渲染几何框（全局物理像素坐标系）：由 WPF 预览与 SkiaSharp 烘焙共享，确保 1:1 严格一致。
/// </summary>
public readonly record struct ShapeRenderGeometry(
    float Left,
    float Top,
    float Right,
    float Bottom,
    float CornerRadius)
{
    public float Width => MathF.Max(0f, Right - Left);

    public float Height => MathF.Max(0f, Bottom - Top);
}

/// <summary>
/// 矢量图形共享纯几何算法：
/// - 拖拽 Shift 正形锁定（正方形 / 正圆角矩形 / 正圆）与选区边界内保比例钳位（拖出边界不压扁变形）；
/// - 圆角矩形圆角半径合理钳位（防止小尺寸图形产生圆角畸变）；
/// - WPF 覆盖层预览与 SkiaSharp 烘焙共用统一渲染框与内缩偏移。
/// </summary>
public static class AnnotationShapeMath
{
    public const float MaxRoundedRectangleCornerRadius = 24f;
    public const float RoundedRectangleCornerRatio = 0.2f;

    /// <summary>
    /// 按起点、原始光标点（未钳位）与选区边界计算归一化像素包围盒。
    /// 开启 lockAspectRatio（按住 Shift）时，始终保证输出严格等宽高（正方形/正圆角矩形/正圆）且完整落于选区内。
    /// </summary>
    public static PixelRect ComputeShapeBounds(
        PixelPoint start,
        PixelPoint rawEnd,
        PixelRect clipBounds,
        bool lockAspectRatio)
    {
        if (clipBounds.IsEmpty)
        {
            return PixelRect.Empty;
        }

        int startX = Math.Clamp(start.X, clipBounds.Left, clipBounds.Right - 1);
        int startY = Math.Clamp(start.Y, clipBounds.Top, clipBounds.Bottom - 1);
        PixelPoint clampedStart = new(startX, startY);

        if (!lockAspectRatio)
        {
            int endX = Math.Clamp(rawEnd.X, clipBounds.Left, clipBounds.Right - 1);
            int endY = Math.Clamp(rawEnd.Y, clipBounds.Top, clipBounds.Bottom - 1);
            return BuildNormalizedRect(clampedStart, new PixelPoint(endX, endY));
        }

        long dx = (long)rawEnd.X - startX;
        long dy = (long)rawEnd.Y - startY;
        if (dx == 0 && dy == 0)
        {
            return new PixelRect(startX, startY, 1, 1);
        }

        int availRight = (clipBounds.Right - 1) - startX;
        int availLeft = startX - clipBounds.Left;
        int availBottom = (clipBounds.Bottom - 1) - startY;
        int availTop = startY - clipBounds.Top;

        int signX = dx > 0 ? 1 : (dx < 0 ? -1 : (availRight >= availLeft ? 1 : -1));
        int signY = dy > 0 ? 1 : (dy < 0 ? -1 : (availBottom >= availTop ? 1 : -1));

        int maxDeltaX = signX > 0 ? availRight : availLeft;
        int maxDeltaY = signY > 0 ? availBottom : availTop;
        int maxDelta = Math.Max(0, Math.Min(maxDeltaX, maxDeltaY));

        long desiredDelta = Math.Max(Math.Abs(dx), Math.Abs(dy));
        int clampedDelta = (int)Math.Clamp(desiredDelta, 0L, (long)maxDelta);

        PixelPoint squaredEnd = new(
            startX + (signX * clampedDelta),
            startY + (signY * clampedDelta));
        return BuildNormalizedRect(clampedStart, squaredEnd);
    }

    public static PixelRect BuildNormalizedRect(PixelPoint a, PixelPoint b)
    {
        int left = Math.Min(a.X, b.X);
        int top = Math.Min(a.Y, b.Y);
        int right = Math.Max(a.X, b.X) + 1;
        int bottom = Math.Max(a.Y, b.Y) + 1;
        return new PixelRect(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// 按当前渲染框短边比例计算圆角半径，并严格钳位至 [0, minDim * 0.5] 与上限内，防止小尺寸畸变。
    /// </summary>
    public static float ComputeRoundedRectangleCornerRadius(float boxWidth, float boxHeight)
    {
        if (!float.IsFinite(boxWidth) || !float.IsFinite(boxHeight) || boxWidth <= 0f || boxHeight <= 0f)
        {
            return 0f;
        }

        float minDim = MathF.Min(boxWidth, boxHeight);
        float maxSafeRadius = minDim * 0.5f;
        float desired = MathF.Min(MaxRoundedRectangleCornerRadius, minDim * RoundedRectangleCornerRatio);
        return Math.Clamp(desired, 0f, maxSafeRadius);
    }

    /// <summary>
    /// 计算矢量图形在全局物理坐标系下的实际绘制框（描边模式自动内缩半线宽防裁边，填充模式覆盖完整 Bounds）。
    /// </summary>
    public static ShapeRenderGeometry ComputeShapeRenderGeometry(
        PixelRect bounds,
        float strokeWidth,
        AnnotationShapeFillMode fillMode,
        AnnotationShapeKind shapeKind)
    {
        float left = bounds.Left;
        float top = bounds.Top;
        float right = bounds.Right;
        float bottom = bounds.Bottom;

        if (fillMode == AnnotationShapeFillMode.Stroke)
        {
            float stroke = MathF.Max(1f, strokeWidth);
            float half = stroke * 0.5f;
            if (right - left > stroke)
            {
                left += half;
                right -= half;
            }

            if (bottom - top > stroke)
            {
                top += half;
                bottom -= half;
            }
        }

        float cornerRadius = shapeKind == AnnotationShapeKind.RoundedRectangle
            ? ComputeRoundedRectangleCornerRadius(right - left, bottom - top)
            : 0f;

        return new ShapeRenderGeometry(left, top, right, bottom, cornerRadius);
    }
}
