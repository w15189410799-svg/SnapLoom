using System.Collections.ObjectModel;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注工具具体子类型（涵盖选择工具及图形、线条、画笔、记号笔、马赛克、文字、橡皮擦 7 大类）。
/// </summary>
public enum AnnotationTool
{
    None,
    Rectangle,
    RoundedRectangle,
    Ellipse,
    Arrow,
    Mosaic,
    Text,
    Line,
    Pen,
    Highlighter,
    Eraser,
    Select,
    StepCounter,
    Spotlight,
    Loupe
}

/// <summary>
/// 主工具条标注大类入口（独立选择工具 + 9 大绘制类）。
/// </summary>
public enum AnnotationToolGroup
{
    None,
    Shape,
    Line,
    Pen,
    Highlighter,
    Mosaic,
    Text,
    Eraser,
    Select,
    StepCounter,
    Spotlight,
    Loupe
}

/// <summary>
/// 图形大类子类型（精简版：矩形 / 圆角矩形 / 椭圆）。
/// </summary>
public enum AnnotationShapeKind
{
    Rectangle,
    RoundedRectangle,
    Ellipse
}

/// <summary>
/// 图形填充模式：空心描边或实心填充。
/// </summary>
public enum AnnotationShapeFillMode
{
    Stroke,
    Fill
}

/// <summary>
/// 线条大类子类型：箭头或直线。
/// </summary>
public enum AnnotationLineKind
{
    Arrow,
    Line
}

/// <summary>
/// 区域涂抹类工具（马赛克 / 记号笔 / 橡皮擦）的绘制模式：自由涂抹或拉矩形框。
/// </summary>
public enum AnnotationRegionDrawMode
{
    Brush,
    Rectangle
}

/// <summary>
/// 橡皮擦子模式：自由涂抹、拉矩形框或对象整擦。
/// </summary>
public enum AnnotationEraserMode
{
    Brush,
    Rectangle,
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "Domain enum name for object-level eraser mode.")]
    Object
}

/// <summary>
/// 标注工具与主工具条大类之间的映射辅助方法。
/// </summary>
public static class AnnotationToolMetadata
{
    public static AnnotationToolGroup GetGroup(AnnotationTool tool)
    {
        return tool switch
        {
            AnnotationTool.Rectangle or AnnotationTool.RoundedRectangle or AnnotationTool.Ellipse => AnnotationToolGroup.Shape,
            AnnotationTool.Arrow or AnnotationTool.Line => AnnotationToolGroup.Line,
            AnnotationTool.Pen => AnnotationToolGroup.Pen,
            AnnotationTool.Highlighter => AnnotationToolGroup.Highlighter,
            AnnotationTool.Mosaic => AnnotationToolGroup.Mosaic,
            AnnotationTool.Text => AnnotationToolGroup.Text,
            AnnotationTool.Eraser => AnnotationToolGroup.Eraser,
            AnnotationTool.Select => AnnotationToolGroup.Select,
            AnnotationTool.StepCounter => AnnotationToolGroup.StepCounter,
            AnnotationTool.Spotlight => AnnotationToolGroup.Spotlight,
            AnnotationTool.Loupe => AnnotationToolGroup.Loupe,
            _ => AnnotationToolGroup.None
        };
    }

    public static AnnotationTool ToAnnotationTool(AnnotationShapeKind shapeKind)
    {
        return shapeKind switch
        {
            AnnotationShapeKind.RoundedRectangle => AnnotationTool.RoundedRectangle,
            AnnotationShapeKind.Ellipse => AnnotationTool.Ellipse,
            _ => AnnotationTool.Rectangle
        };
    }

    public static AnnotationTool ToAnnotationTool(AnnotationLineKind lineKind)
    {
        return lineKind switch
        {
            AnnotationLineKind.Line => AnnotationTool.Line,
            _ => AnnotationTool.Arrow
        };
    }

    public static bool SupportsRegionDrawMode(AnnotationTool tool)
    {
        return tool is AnnotationTool.Mosaic or AnnotationTool.Highlighter or AnnotationTool.Eraser;
    }
}

/// <summary>
/// 标注粗细 / 笔刷 / 字号三档预设。
/// </summary>
public enum AnnotationSizePreset
{
    Small,
    Medium,
    Large
}

/// <summary>
/// 虚拟桌面物理像素坐标点（以物理像素为单一事实来源，完整支持负坐标副屏）。
/// </summary>
public readonly record struct PixelPoint(int X, int Y);

/// <summary>
/// 浮点几何顶点（供箭头多边形在 WPF 预览与 SkiaSharp 烘焙之间共享完全一致的坐标）。
/// </summary>
public readonly record struct FloatPoint(float X, float Y);

/// <summary>
/// 平台无关的 RGBA 标注颜色值（不依赖 WPF 或 System.Drawing）。
/// </summary>
public readonly record struct AnnotationColor(byte R, byte G, byte B, byte A = 255)
{
    public static AnnotationColor Red => new(239, 68, 68, 255);

    public static AnnotationColor Amber => new(245, 158, 11, 255);

    public static AnnotationColor Green => new(34, 197, 94, 255);

    public static AnnotationColor Blue => new(0, 168, 255, 255);

    public static AnnotationColor White => new(255, 255, 255, 255);

    public static AnnotationColor Black => new(24, 24, 27, 255);

    public static IReadOnlyList<AnnotationColor> DefaultPalette { get; } =
    [
        Red,
        Amber,
        Green,
        Blue,
        White,
        Black
    ];
}

/// <summary>
/// 将逻辑预设按显示器 DPI 缩放换算为物理像素参数，确保 100%/150%/200% DPI 观感一致且预览与导出 1:1 匹配。
/// </summary>
public static class AnnotationStyleMetrics
{
    public const string DefaultTextFontFamily = "Microsoft YaHei UI";

    public const float MinLogicalFontSize = 10f;

    public const float MaxLogicalFontSize = 144f;

    public const float DefaultLogicalFontSize = 20f;

    public const float DefaultFontSizeStep = 2f;

    public const int MaxFontFamilyNameLength = 128;

    public static IReadOnlyList<int> CommonLogicalFontSizes { get; } =
    [
        12, 14, 16, 18, 20, 24, 28, 32, 36, 48, 64, 72
    ];

    /// <summary>
    /// 记号笔统一半透明 Alpha（约 40% 不透明度）：亮/暗主题均清晰可读且 WPF 预览与 SkiaSharp 烘焙 1:1 一致。
    /// </summary>
    public const byte HighlighterAlpha = 102;

    public static float GetStrokeWidth(AnnotationSizePreset preset, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        float baseWidth = preset switch
        {
            AnnotationSizePreset.Small => 2f,
            AnnotationSizePreset.Medium => 4f,
            AnnotationSizePreset.Large => 6f,
            _ => 4f
        };

        return (float)Math.Max(1.5, Math.Round(baseWidth * scale, 1));
    }

    public static float GetHighlighterStrokeWidth(AnnotationSizePreset preset, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        float baseWidth = preset switch
        {
            AnnotationSizePreset.Small => 14f,
            AnnotationSizePreset.Medium => 22f,
            AnnotationSizePreset.Large => 32f,
            _ => 22f
        };

        return (float)Math.Max(8.0, Math.Round(baseWidth * scale, 1));
    }

    public static float GetEraserBrushRadius(AnnotationSizePreset preset, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        float baseRadius = preset switch
        {
            AnnotationSizePreset.Small => 10f,
            AnnotationSizePreset.Medium => 18f,
            AnnotationSizePreset.Large => 28f,
            _ => 18f
        };

        return (float)Math.Max(6.0, Math.Round(baseRadius * scale, 1));
    }

    public static AnnotationColor WithHighlighterAlpha(AnnotationColor color)
    {
        return color with { A = HighlighterAlpha };
    }

    public static float GetMosaicBrushRadius(AnnotationSizePreset preset, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        float baseRadius = preset switch
        {
            AnnotationSizePreset.Small => 10f,
            AnnotationSizePreset.Medium => 18f,
            AnnotationSizePreset.Large => 28f,
            _ => 18f
        };

        return (float)Math.Max(6.0, Math.Round(baseRadius * scale, 1));
    }

    public static int GetMosaicBlockSize(AnnotationSizePreset preset, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        int baseBlock = preset switch
        {
            AnnotationSizePreset.Small => 8,
            AnnotationSizePreset.Medium => 12,
            AnnotationSizePreset.Large => 18,
            _ => 12
        };

        return Math.Max(4, (int)Math.Round(baseBlock * scale, MidpointRounding.AwayFromZero));
    }

    public static float GetFontSize(AnnotationSizePreset preset, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        float baseFont = preset switch
        {
            AnnotationSizePreset.Small => 16f,
            AnnotationSizePreset.Medium => 22f,
            AnnotationSizePreset.Large => 32f,
            _ => 22f
        };

        return (float)Math.Max(12.0, Math.Round(baseFont * scale, 1));
    }

    public static float GetLogicalFontSizeFromLegacyPreset(AnnotationSizePreset preset)
    {
        return preset switch
        {
            AnnotationSizePreset.Small => 14f,
            AnnotationSizePreset.Medium => DefaultLogicalFontSize,
            AnnotationSizePreset.Large => 30f,
            _ => DefaultLogicalFontSize
        };
    }

    public static float ClampLogicalFontSize(float logicalSize)
    {
        if (!float.IsFinite(logicalSize))
        {
            return DefaultLogicalFontSize;
        }

        float rounded = (float)Math.Round(logicalSize, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, MinLogicalFontSize, MaxLogicalFontSize);
    }

    public static float GetPhysicalFontSize(float logicalFontSize, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        float clampedLogical = ClampLogicalFontSize(logicalFontSize);
        return (float)Math.Round(clampedLogical * scale, 1);
    }

    public static float GetLogicalFontSize(float physicalFontSize, double dpiScale = 1.0)
    {
        if (!float.IsFinite(physicalFontSize) || physicalFontSize <= 0f)
        {
            return DefaultLogicalFontSize;
        }

        double scale = NormalizeScale(dpiScale);
        return ClampLogicalFontSize((float)(physicalFontSize / scale));
    }

    public static float StepLogicalFontSize(float currentLogicalSize, int deltaSteps)
    {
        return StepLogicalFontSize(currentLogicalSize, deltaSteps, DefaultFontSizeStep);
    }

    public static float StepLogicalFontSize(float currentLogicalSize, int deltaSteps, float stepPixels)
    {
        float baseSize = ClampLogicalFontSize(currentLogicalSize);
        if (deltaSteps == 0)
        {
            return baseSize;
        }

        float safeStep = float.IsFinite(stepPixels) && stepPixels > 0f
            ? stepPixels
            : DefaultFontSizeStep;
        return ClampLogicalFontSize(baseSize + (deltaSteps * safeStep));
    }

    public static string NormalizeFontFamily(string? fontFamily)
    {
        if (string.IsNullOrWhiteSpace(fontFamily))
        {
            return DefaultTextFontFamily;
        }

        Span<char> buffer = stackalloc char[MaxFontFamilyNameLength];
        int written = 0;
        for (int i = 0; i < fontFamily.Length && written < MaxFontFamilyNameLength; i++)
        {
            char ch = fontFamily[i];
            if (char.IsControl(ch))
            {
                continue;
            }

            if (written == 0 && char.IsWhiteSpace(ch))
            {
                continue;
            }

            buffer[written++] = ch;
        }

        ReadOnlySpan<char> trimmed = buffer[..written].TrimEnd();
        return trimmed.IsEmpty ? DefaultTextFontFamily : trimmed.ToString();
    }

    public static float GetLineHeight(float physicalFontSize)
    {
        return (float)Math.Ceiling(Math.Max(10f, physicalFontSize) * 1.28f);
    }

    public static AnnotationSizePreset InferStrokeSizePreset(float strokeWidth, double dpiScale = 1.0)
    {
        return InferNearestPreset(
            strokeWidth,
            GetStrokeWidth(AnnotationSizePreset.Small, dpiScale),
            GetStrokeWidth(AnnotationSizePreset.Medium, dpiScale),
            GetStrokeWidth(AnnotationSizePreset.Large, dpiScale));
    }

    public static AnnotationSizePreset InferFontSizePreset(float fontSize, double dpiScale = 1.0)
    {
        return InferNearestPreset(
            fontSize,
            GetFontSize(AnnotationSizePreset.Small, dpiScale),
            GetFontSize(AnnotationSizePreset.Medium, dpiScale),
            GetFontSize(AnnotationSizePreset.Large, dpiScale));
    }

    public static float GetStepBadgeRadius(AnnotationSizePreset preset, double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        float baseRadius = preset switch
        {
            AnnotationSizePreset.Small => 12f,
            AnnotationSizePreset.Medium => 16f,
            AnnotationSizePreset.Large => 22f,
            _ => 16f
        };

        return (float)Math.Max(8.0, Math.Round(baseRadius * scale, 1));
    }

    public static float GetStepBadgeFontSize(float radius)
    {
        return GetStepBadgeFontSize(radius, number: 1);
    }

    public static float GetStepBadgeFontSize(float radius, int number)
    {
        float safeRadius = float.IsFinite(radius) && radius > 0f ? radius : 16f;
        float ratio = number >= 10 ? 0.96f : 1.18f;
        return (float)Math.Max(9.0, Math.Round(safeRadius * ratio, 1));
    }

    public static AnnotationSizePreset InferStepBadgeSizePreset(float radius, double dpiScale = 1.0)
    {
        return InferNearestPreset(
            radius,
            GetStepBadgeRadius(AnnotationSizePreset.Small, dpiScale),
            GetStepBadgeRadius(AnnotationSizePreset.Medium, dpiScale),
            GetStepBadgeRadius(AnnotationSizePreset.Large, dpiScale));
    }

    public static byte GetSpotlightDimAlpha(AnnotationSizePreset preset)
    {
        return preset switch
        {
            AnnotationSizePreset.Small => 96,
            AnnotationSizePreset.Medium => 148,
            AnnotationSizePreset.Large => 196,
            _ => 148
        };
    }

    public static AnnotationSizePreset InferSpotlightSizePreset(byte dimAlpha)
    {
        return InferNearestPreset(
            dimAlpha,
            GetSpotlightDimAlpha(AnnotationSizePreset.Small),
            GetSpotlightDimAlpha(AnnotationSizePreset.Medium),
            GetSpotlightDimAlpha(AnnotationSizePreset.Large));
    }

    public static float GetLoupeBorderWidth(double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        return Math.Clamp((float)Math.Round(2.5 * scale, 1), 2.5f, 4.0f);
    }

    private static AnnotationSizePreset InferNearestPreset(float actual, float small, float medium, float large)
    {
        if (!float.IsFinite(actual))
        {
            return AnnotationSizePreset.Medium;
        }

        float dSmall = MathF.Abs(actual - small);
        float dMedium = MathF.Abs(actual - medium);
        float dLarge = MathF.Abs(actual - large);

        if (dSmall <= dMedium && dSmall <= dLarge)
        {
            return AnnotationSizePreset.Small;
        }

        return dLarge < dMedium ? AnnotationSizePreset.Large : AnnotationSizePreset.Medium;
    }

    private static double NormalizeScale(double dpiScale)
    {
        if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0d)
        {
            return 1.0;
        }

        return Math.Clamp(dpiScale, 0.75, 4.0);
    }
}

/// <summary>
/// 不可变标注图元基类（全部坐标为虚拟桌面物理像素坐标）。
/// </summary>
public abstract record AnnotationItem(AnnotationTool Tool);

/// <summary>
/// 矢量图形标注基类（矩形 / 圆角矩形 / 椭圆共用统一包围盒、颜色、线宽与空心/实心填充属性，便于后续二次微调扩展）。
/// </summary>
public abstract record ShapeAnnotation(AnnotationTool Tool) : AnnotationItem(Tool)
{
    public PixelRect Bounds { get; init; }

    public AnnotationColor Color { get; init; }

    public float StrokeWidth { get; init; }

    public AnnotationShapeFillMode FillMode { get; init; } = AnnotationShapeFillMode.Stroke;

    public abstract AnnotationShapeKind ShapeKind { get; }
}

public sealed record RectangleAnnotation : ShapeAnnotation
{
    public RectangleAnnotation(
        PixelRect Bounds,
        AnnotationColor Color,
        float StrokeWidth,
        AnnotationShapeFillMode FillMode = AnnotationShapeFillMode.Stroke)
        : base(AnnotationTool.Rectangle)
    {
        this.Bounds = Bounds;
        this.Color = Color;
        this.StrokeWidth = StrokeWidth;
        this.FillMode = FillMode;
    }

    public override AnnotationShapeKind ShapeKind => AnnotationShapeKind.Rectangle;
}

public sealed record RoundedRectangleAnnotation : ShapeAnnotation
{
    public RoundedRectangleAnnotation(
        PixelRect Bounds,
        AnnotationColor Color,
        float StrokeWidth,
        AnnotationShapeFillMode FillMode = AnnotationShapeFillMode.Stroke)
        : base(AnnotationTool.RoundedRectangle)
    {
        this.Bounds = Bounds;
        this.Color = Color;
        this.StrokeWidth = StrokeWidth;
        this.FillMode = FillMode;
    }

    public override AnnotationShapeKind ShapeKind => AnnotationShapeKind.RoundedRectangle;
}

public sealed record EllipseAnnotation : ShapeAnnotation
{
    public EllipseAnnotation(
        PixelRect Bounds,
        AnnotationColor Color,
        float StrokeWidth,
        AnnotationShapeFillMode FillMode = AnnotationShapeFillMode.Stroke)
        : base(AnnotationTool.Ellipse)
    {
        this.Bounds = Bounds;
        this.Color = Color;
        this.StrokeWidth = StrokeWidth;
        this.FillMode = FillMode;
    }

    public override AnnotationShapeKind ShapeKind => AnnotationShapeKind.Ellipse;
}

/// <summary>
/// 矢量折线/折线箭头标注基类（直线与箭头统一多顶点模型，严格维护 Points.Count >= 2 不变量）。
/// </summary>
public abstract record PolylineAnnotation : AnnotationItem
{
    private readonly ReadOnlyCollection<PixelPoint> _points = null!;

    protected PolylineAnnotation(
        AnnotationTool tool,
        IReadOnlyList<PixelPoint> points,
        AnnotationColor color,
        float strokeWidth)
        : base(tool)
    {
        Points = points;
        Color = color;
        StrokeWidth = strokeWidth;
    }

    public IReadOnlyList<PixelPoint> Points
    {
        get => _points;
        init => _points = NormalizePoints(value);
    }

    public PixelPoint Start => _points[0];

    public PixelPoint End => _points[^1];

    public AnnotationColor Color { get; init; }

    public float StrokeWidth { get; init; }

    public abstract AnnotationLineKind LineKind { get; }

    public virtual bool Equals(PolylineAnnotation? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || EqualityContract != other.EqualityContract)
        {
            return false;
        }

        if (Tool != other.Tool ||
            Color != other.Color ||
            !StrokeWidth.Equals(other.StrokeWidth) ||
            _points.Count != other._points.Count)
        {
            return false;
        }

        for (int i = 0; i < _points.Count; i++)
        {
            if (_points[i] != other._points[i])
            {
                return false;
            }
        }

        return true;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(EqualityContract);
        hash.Add(Tool);
        hash.Add(Color);
        hash.Add(StrokeWidth);
        for (int i = 0; i < _points.Count; i++)
        {
            hash.Add(_points[i]);
        }

        return hash.ToHashCode();
    }

    private static ReadOnlyCollection<PixelPoint> NormalizePoints(IReadOnlyList<PixelPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 2)
        {
            throw new ArgumentException("Polyline annotation requires at least 2 vertices.", nameof(points));
        }

        PixelPoint[] copy = new PixelPoint[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            copy[i] = points[i];
        }

        return Array.AsReadOnly(copy);
    }
}

public sealed record ArrowAnnotation : PolylineAnnotation
{
    public ArrowAnnotation(
        IReadOnlyList<PixelPoint> Points,
        AnnotationColor Color,
        float StrokeWidth)
        : base(AnnotationTool.Arrow, Points, Color, StrokeWidth)
    {
    }

    public ArrowAnnotation(
        PixelPoint Start,
        PixelPoint End,
        AnnotationColor Color,
        float StrokeWidth)
        : base(AnnotationTool.Arrow, [Start, End], Color, StrokeWidth)
    {
    }

    public override AnnotationLineKind LineKind => AnnotationLineKind.Arrow;
}

public sealed record MosaicAnnotation(
    IReadOnlyList<PixelPoint> Points,
    float BrushRadius,
    int BlockSize) : AnnotationItem(AnnotationTool.Mosaic);

public sealed record MosaicRectAnnotation(
    PixelRect Bounds,
    int BlockSize,
    bool IsAutoRedacted = false,
    string? AutoRedactionLabel = null) : AnnotationItem(AnnotationTool.Mosaic);

public sealed record TextAnnotation(
    PixelPoint Anchor,
    string Text,
    AnnotationColor Color,
    float FontSize,
    string FontFamily = AnnotationStyleMetrics.DefaultTextFontFamily) : AnnotationItem(AnnotationTool.Text);

public sealed record LineAnnotation : PolylineAnnotation
{
    public LineAnnotation(
        IReadOnlyList<PixelPoint> Points,
        AnnotationColor Color,
        float StrokeWidth)
        : base(AnnotationTool.Line, Points, Color, StrokeWidth)
    {
    }

    public LineAnnotation(
        PixelPoint Start,
        PixelPoint End,
        AnnotationColor Color,
        float StrokeWidth)
        : base(AnnotationTool.Line, [Start, End], Color, StrokeWidth)
    {
    }

    public override AnnotationLineKind LineKind => AnnotationLineKind.Line;
}

public sealed record PenAnnotation(
    IReadOnlyList<PixelPoint> Points,
    AnnotationColor Color,
    float StrokeWidth) : AnnotationItem(AnnotationTool.Pen);

public sealed record HighlighterAnnotation(
    IReadOnlyList<PixelPoint> Points,
    AnnotationColor Color,
    float StrokeWidth) : AnnotationItem(AnnotationTool.Highlighter);

public sealed record HighlighterRectAnnotation(
    PixelRect Bounds,
    AnnotationColor Color) : AnnotationItem(AnnotationTool.Highlighter);

public sealed record EraserAnnotation(
    IReadOnlyList<PixelPoint> Points,
    float BrushRadius) : AnnotationItem(AnnotationTool.Eraser);

public sealed record EraserRectAnnotation(
    PixelRect Bounds) : AnnotationItem(AnnotationTool.Eraser);

/// <summary>
/// 当前正在编辑中的内联文字标注草稿。
/// </summary>
public sealed record TextAnnotationDraft(
    PixelPoint Anchor,
    string Text,
    AnnotationColor Color,
    float FontSize,
    string FontFamily = AnnotationStyleMetrics.DefaultTextFontFamily);
