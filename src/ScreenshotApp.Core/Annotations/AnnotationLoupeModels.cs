using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 局部放大镜标注（全物理像素坐标）：
/// 支持原地放大（SourceCenter == LensCenter）与带引导线的错位放大（SourceCenter != LensCenter）双态合一。
/// </summary>
public sealed record LoupeAnnotation : AnnotationItem
{
    public const float MinRadius = 24f;
    public const float MaxRadius = 360f;
    public const float DefaultRadius = 56f;

    public const float MinZoomFactor = 1.5f;
    public const float DefaultZoomFactor = 2.0f;
    public const float MaxZoomFactor = 3.0f;

    public const float MinBorderWidth = 1.0f;
    public const float DefaultBorderWidth = 3.0f;
    public const float MaxBorderWidth = 12.0f;

    public static IReadOnlyList<float> SupportedZoomFactors { get; } = [1.5f, 2.0f, 3.0f];

    private readonly float _radius;
    private readonly float _zoomFactor;
    private readonly float _borderWidth;

    public LoupeAnnotation(
        PixelPoint LensCenter,
        PixelPoint SourceCenter,
        float Radius,
        float ZoomFactor,
        AnnotationColor BorderColor,
        float BorderWidth = DefaultBorderWidth)
        : base(AnnotationTool.Loupe)
    {
        this.LensCenter = LensCenter;
        this.SourceCenter = SourceCenter;
        this.Radius = Radius;
        this.ZoomFactor = ZoomFactor;
        this.BorderColor = BorderColor;
        this.BorderWidth = BorderWidth;
    }

    public PixelPoint LensCenter { get; init; }

    public PixelPoint SourceCenter { get; init; }

    public float Radius
    {
        get => _radius;
        init => _radius = float.IsFinite(value)
            ? Math.Clamp(value, MinRadius, MaxRadius)
            : DefaultRadius;
    }

    public float ZoomFactor
    {
        get => _zoomFactor;
        init => _zoomFactor = float.IsFinite(value) && value > 0f
            ? Math.Clamp(value, MinZoomFactor, MaxZoomFactor)
            : DefaultZoomFactor;
    }

    public AnnotationColor BorderColor { get; init; }

    public float BorderWidth
    {
        get => _borderWidth;
        init => _borderWidth = float.IsFinite(value) && value > 0f
            ? Math.Clamp(value, MinBorderWidth, MaxBorderWidth)
            : DefaultBorderWidth;
    }
}
