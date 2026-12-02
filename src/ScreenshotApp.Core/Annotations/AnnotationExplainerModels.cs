using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 聚光灯亮区形状：直角矩形或圆角矩形。
/// </summary>
public enum AnnotationSpotlightShape
{
    Rectangle,
    RoundedRectangle
}

/// <summary>
/// 步骤序号气泡标注（支持纯圆圈原地标号，以及拖出平滑尖尾指向气泡）。
/// 全部坐标为物理像素，编号严格钳位在 [1, 99]。
/// </summary>
public sealed record StepAnnotation : AnnotationItem
{
    public const int MinStepNumber = 1;
    public const int MaxStepNumber = 99;

    private readonly int _number;

    public StepAnnotation(
        PixelPoint Center,
        int Number,
        AnnotationColor Color,
        float Radius,
        PixelPoint? TailTip = null)
        : base(AnnotationTool.StepCounter)
    {
        this.Center = Center;
        this.Number = Number;
        this.Color = Color;
        this.Radius = Radius;
        this.TailTip = TailTip;
    }

    public PixelPoint Center { get; init; }

    public int Number
    {
        get => _number;
        init => _number = Math.Clamp(value, MinStepNumber, MaxStepNumber);
    }

    public AnnotationColor Color { get; init; }

    public float Radius { get; init; }

    public PixelPoint? TailTip { get; init; }
}

/// <summary>
/// 聚光灯高亮聚焦区域（与同画布其余聚光灯联合镂空，外围仅压暗一次绝不叠加变黑）。
/// </summary>
public sealed record SpotlightAnnotation(
    PixelRect Bounds,
    AnnotationSpotlightShape Shape,
    byte DimAlpha) : AnnotationItem(AnnotationTool.Spotlight);
