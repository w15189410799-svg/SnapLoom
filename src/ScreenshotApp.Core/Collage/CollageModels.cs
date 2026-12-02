using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Collage;

public enum CollageLayout
{
    Vertical,
    Horizontal,
    GridTwoColumn
}

public enum CollageAlignment
{
    Start,
    Center,
    End
}

/// <summary>
/// 平台无关的 RGBA 颜色值（不依赖 WPF 或 System.Drawing）。
/// </summary>
public readonly record struct CollageColor(byte R, byte G, byte B, byte A = 255)
{
    public static CollageColor White => new(255, 255, 255, 255);

    public static CollageColor SoftCanvas => new(244, 246, 248, 255);

    public static CollageColor TileBorder => new(216, 222, 230, 255);

    public static CollageColor BadgeAccent => new(37, 99, 235, 255);

    public static CollageColor BadgeDark => new(24, 24, 27, 255);
}

/// <summary>
/// 待拼接子图的原始像素尺寸。
/// </summary>
public readonly record struct CollageTileSize
{
    public CollageTileSize(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Tile width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Tile height must be positive.");
        }

        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }
}

/// <summary>
/// 智能拼图渲染选项：支持纵向拼接、横向对比、2 列网格，以及可选步骤角标与简洁留白。
/// </summary>
public sealed class CollageOptions
{
    public const int DefaultPadding = 16;
    public const int DefaultSpacing = 12;
    public const int DefaultMaxCanvasDimension = 8192;
    public const long DefaultMaxCanvasPixels = 64_000_000L;

    private int _padding = DefaultPadding;
    private int _spacing = DefaultSpacing;
    private int _maxCanvasDimension = DefaultMaxCanvasDimension;
    private long _maxCanvasPixels = DefaultMaxCanvasPixels;

    public CollageLayout Layout { get; set; } = CollageLayout.Vertical;

    public bool ShowStepBadges { get; set; } = true;

    public CollageAlignment CrossAxisAlignment { get; set; } = CollageAlignment.Center;

    public int Padding
    {
        get => _padding;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Padding must be non-negative.");
            }

            _padding = value;
        }
    }

    public int Spacing
    {
        get => _spacing;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Spacing must be non-negative.");
            }

            _spacing = value;
        }
    }

    public CollageColor BackgroundColor { get; set; } = CollageColor.SoftCanvas;

    public bool DrawTileBorder { get; set; } = true;

    public CollageColor BorderColor { get; set; } = CollageColor.TileBorder;

    public CollageColor BadgeBackgroundColor { get; set; } = CollageColor.BadgeAccent;

    public CollageColor BadgeTextColor { get; set; } = CollageColor.White;

    public CollageColor BadgeBorderColor { get; set; } = CollageColor.White;

    public int MaxCanvasDimension
    {
        get => _maxCanvasDimension;
        set
        {
            if (value < 64)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxCanvasDimension must be at least 64 pixels.");
            }

            _maxCanvasDimension = value;
        }
    }

    public long MaxCanvasPixels
    {
        get => _maxCanvasPixels;
        set
        {
            if (value < 4096)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxCanvasPixels must be at least 4096 pixels.");
            }

            _maxCanvasPixels = value;
        }
    }
}

/// <summary>
/// 单个子图在最终拼图画布中的确定性几何布局结果。
/// </summary>
public sealed record CollageTilePlacement(
    int StepNumber,
    int Row,
    int Column,
    PixelRect CellBounds,
    PixelRect ImageBounds,
    PixelRect BadgeBounds);

/// <summary>
/// 智能拼图完整布局计划（纯物理像素坐标，无平台/渲染依赖）。
/// </summary>
public sealed record CollageLayoutPlan(
    CollageLayout Layout,
    int CanvasWidth,
    int CanvasHeight,
    double ScaleFactor,
    IReadOnlyList<CollageTilePlacement> Placements);

/// <summary>
/// 智能拼图最终渲染输出（BGRA32 图像 + PNG 字节流 + 布局计划）。
/// </summary>
public sealed record CollageRenderResult(
    CapturedImage Image,
    byte[] PngBytes,
    CollageLayoutPlan LayoutPlan);
