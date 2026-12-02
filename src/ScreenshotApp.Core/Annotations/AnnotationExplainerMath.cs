using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 步骤序号气泡尖尾三角形的共享物理像素顶点（WPF 实时预览与 SkiaSharp 烘焙 1:1 共用）。
/// </summary>
public readonly record struct StepBubbleTailTriangle(
    FloatPoint BaseLeft,
    FloatPoint Tip,
    FloatPoint BaseRight,
    bool IsEmpty)
{
    public static StepBubbleTailTriangle Empty => new(default, default, default, true);
}

/// <summary>
/// 步骤序号标号与聚光灯高亮聚焦的纯 Core 几何与色彩计算辅助（零 WPF/Win32 依赖）。
/// </summary>
public static class AnnotationExplainerMath
{
    public const float MinTailExtensionPixels = 4f;
    public const float StepBadgeBorderWidthPixels = 1.5f;
    public const float StepBadgeShadowOffsetYPixels = 1.5f;
    public const byte StepBadgeShadowAlpha = 76;
    public const byte SpotlightRimHighlightAlpha = 72;

    private const float MinTailHalfAngleRadians = 0.34f;
    private const float MaxTailHalfAngleRadians = 0.56f;
    private const float TailBaseInsetRatio = 0.90f;
    private const float SpotlightCornerRatio = 0.12f;
    private const float MinSpotlightCornerRadius = 6f;
    private const float MaxSpotlightCornerRadius = 24f;

    public static bool HasVisibleTail(StepAnnotation? step)
    {
        return step is not null && HasVisibleTail(step.Center, step.Radius, step.TailTip);
    }

    public static bool HasVisibleTail(PixelPoint center, float radius, PixelPoint? tailTip)
    {
        if (tailTip is not { } tip || !float.IsFinite(radius) || radius <= 0f)
        {
            return false;
        }

        float dx = tip.X - center.X;
        float dy = tip.Y - center.Y;
        float dist = MathF.Sqrt((dx * dx) + (dy * dy));
        return dist >= radius + MinTailExtensionPixels;
    }

    /// <summary>
    /// 计算序号气泡尖尾切点三角形，确保尖尾平滑贴合圆形气泡且远距拖拽时保持利落比例。
    /// </summary>
    public static StepBubbleTailTriangle ComputeStepBubbleTailTriangle(
        PixelPoint center,
        float radius,
        PixelPoint? tailTip)
    {
        if (tailTip is not { } tip || !float.IsFinite(radius) || radius <= 0f)
        {
            return StepBubbleTailTriangle.Empty;
        }

        float dx = tip.X - center.X;
        float dy = tip.Y - center.Y;
        float dist = MathF.Sqrt((dx * dx) + (dy * dy));
        if (dist < radius + MinTailExtensionPixels)
        {
            return StepBubbleTailTriangle.Empty;
        }

        float ux = dx / dist;
        float uy = dy / dist;
        float px = -uy;
        float py = ux;

        float tangentHalfAngle = MathF.Acos(Math.Clamp(radius / dist, 0f, 1f));
        float halfAngle = Math.Clamp(tangentHalfAngle, MinTailHalfAngleRadians, MaxTailHalfAngleRadians);
        float baseRadius = radius * TailBaseInsetRatio;
        float cosA = MathF.Cos(halfAngle);
        float sinA = MathF.Sin(halfAngle);

        float alongX = center.X + (baseRadius * cosA * ux);
        float alongY = center.Y + (baseRadius * cosA * uy);
        float spreadX = baseRadius * sinA * px;
        float spreadY = baseRadius * sinA * py;

        FloatPoint baseLeft = new(alongX + spreadX, alongY + spreadY);
        FloatPoint baseRight = new(alongX - spreadX, alongY - spreadY);
        return new StepBubbleTailTriangle(baseLeft, new FloatPoint(tip.X, tip.Y), baseRight, IsEmpty: false);
    }

    /// <summary>
    /// 基于气泡背景色感知亮度自动返回高对比度数字前景色：白/亮黄等浅底选深炭 #18181B，其余选纯白 #FFFFFF。
    /// </summary>
    public static AnnotationColor GetStepBadgeForegroundColor(AnnotationColor backgroundColor)
    {
        double perceivedLuminance = (0.299 * backgroundColor.R) + (0.587 * backgroundColor.G) + (0.114 * backgroundColor.B);
        return perceivedLuminance >= 160.0
            ? new AnnotationColor(24, 24, 27, 255)
            : new AnnotationColor(255, 255, 255, 255);
    }

    /// <summary>
    /// 返回序号气泡外缘 1.5px 对比描边色，确保白底白泡与暗底黑泡均清晰利落。
    /// </summary>
    public static AnnotationColor GetStepBadgeBorderColor(AnnotationColor backgroundColor)
    {
        double perceivedLuminance = (0.299 * backgroundColor.R) + (0.587 * backgroundColor.G) + (0.114 * backgroundColor.B);
        return perceivedLuminance >= 210.0
            ? new AnnotationColor(24, 24, 27, 210)
            : new AnnotationColor(255, 255, 255, 242);
    }

    public static PixelRect ComputeStepAnnotationBounds(StepAnnotation step)
    {
        ArgumentNullException.ThrowIfNull(step);

        int pad = (int)MathF.Ceiling(MathF.Max(1f, step.Radius) + StepBadgeBorderWidthPixels) + 2;
        int minX = step.Center.X - pad;
        int maxX = step.Center.X + pad;
        int minY = step.Center.Y - pad;
        int maxY = step.Center.Y + pad;

        if (HasVisibleTail(step) && step.TailTip is { } tip)
        {
            const int tipPad = 3;
            minX = Math.Min(minX, tip.X - tipPad);
            maxX = Math.Max(maxX, tip.X + tipPad);
            minY = Math.Min(minY, tip.Y - tipPad);
            maxY = Math.Max(maxY, tip.Y + tipPad);
        }

        return new PixelRect(minX, minY, (maxX - minX) + 1, (maxY - minY) + 1);
    }

    public static float ComputeSpotlightCornerRadius(PixelRect bounds, AnnotationSpotlightShape shape)
    {
        if (shape != AnnotationSpotlightShape.RoundedRectangle || bounds.IsEmpty)
        {
            return 0f;
        }

        float minDim = MathF.Min(bounds.Width, bounds.Height);
        if (minDim <= 0f)
        {
            return 0f;
        }

        float maxSafeRadius = minDim * 0.5f;
        float desired = Math.Clamp(minDim * SpotlightCornerRatio, MinSpotlightCornerRadius, MaxSpotlightCornerRadius);
        return MathF.Min(desired, maxSafeRadius);
    }

    /// <summary>
    /// 解析多聚光灯生效时的统一外围暗幕 Alpha：优先取正在绘制的聚光灯，其次取最顶层已提交聚光灯。
    /// </summary>
    public static byte ResolveEffectiveSpotlightDimAlpha(
        IReadOnlyList<AnnotationItem> committedItems,
        AnnotationItem? inProgressItem = null)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        if (inProgressItem is SpotlightAnnotation inProgress && inProgress.DimAlpha > 0)
        {
            return inProgress.DimAlpha;
        }

        for (int i = committedItems.Count - 1; i >= 0; i--)
        {
            if (committedItems[i] is SpotlightAnnotation spotlight && spotlight.DimAlpha > 0)
            {
                return spotlight.DimAlpha;
            }
        }

        return 0;
    }

    public static bool HasAnySpotlight(
        IReadOnlyList<AnnotationItem> committedItems,
        AnnotationItem? inProgressItem = null)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        if (inProgressItem is SpotlightAnnotation { Bounds.IsEmpty: false })
        {
            return true;
        }

        for (int i = 0; i < committedItems.Count; i++)
        {
            if (committedItems[i] is SpotlightAnnotation { Bounds.IsEmpty: false })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 判断在任意前景矢量标注之后是否仍存在橡皮擦（自由涂抹或矩形拉框）。
    /// </summary>
    public static bool HasEraserAfterAnyForeground(
        IReadOnlyList<AnnotationItem> committedItems,
        AnnotationItem? inProgressItem = null,
        int hiddenReeditIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        bool seenForeground = false;
        for (int i = 0; i < committedItems.Count; i++)
        {
            if (i == hiddenReeditIndex)
            {
                continue;
            }

            AnnotationItem item = committedItems[i];
            if (item is MosaicAnnotation or MosaicRectAnnotation or SpotlightAnnotation)
            {
                continue;
            }

            if (AnnotationEraserMath.IsEraserItem(item))
            {
                if (seenForeground)
                {
                    return true;
                }

                continue;
            }

            seenForeground = true;
        }

        if (seenForeground && inProgressItem is not null && AnnotationEraserMath.IsEraserItem(inProgressItem))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 判断在指定已提交橡皮擦索引之后，是否还存在后续补打的马赛克（已提交或正在绘制）。
    /// </summary>
    public static bool HasMosaicAfterIndex(
        IReadOnlyList<AnnotationItem> committedItems,
        AnnotationItem? inProgressItem,
        int eraserCommittedIndex)
    {
        ArgumentNullException.ThrowIfNull(committedItems);

        if (eraserCommittedIndex < 0)
        {
            return false;
        }

        for (int j = eraserCommittedIndex + 1; j < committedItems.Count; j++)
        {
            if (committedItems[j] is MosaicAnnotation or MosaicRectAnnotation)
            {
                return true;
            }
        }

        return inProgressItem is MosaicAnnotation or MosaicRectAnnotation;
    }
}
