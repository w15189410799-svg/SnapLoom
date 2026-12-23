using System.Windows.Media;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 活贴图与收纳抽屉/大图预览共用的轻量标记色板与展示元数据（全冻结画刷，零重复分配）。
/// </summary>
internal static class PinMarkerVisuals
{
    public static readonly IReadOnlyList<PinMarkerColor> PaletteColors =
    [
        PinMarkerColor.Blue,
        PinMarkerColor.Green,
        PinMarkerColor.Amber,
        PinMarkerColor.Red,
        PinMarkerColor.Purple,
        PinMarkerColor.Cyan
    ];

    public static readonly Color BlueColor = Color.FromRgb(0x3B, 0x82, 0xF6);
    public static readonly Color GreenColor = Color.FromRgb(0x22, 0xC5, 0x5E);
    public static readonly Color AmberColor = Color.FromRgb(0xF5, 0x9E, 0x0B);
    public static readonly Color RedColor = Color.FromRgb(0xEF, 0x44, 0x44);
    public static readonly Color PurpleColor = Color.FromRgb(0xA8, 0x55, 0xF7);
    public static readonly Color CyanColor = Color.FromRgb(0x06, 0xB6, 0xD4);

    private static readonly SolidColorBrush NeutralBorderBrush = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush BlueBrush = CreateFrozenBrush(BlueColor);
    private static readonly SolidColorBrush GreenBrush = CreateFrozenBrush(GreenColor);
    private static readonly SolidColorBrush AmberBrush = CreateFrozenBrush(AmberColor);
    private static readonly SolidColorBrush RedBrush = CreateFrozenBrush(RedColor);
    private static readonly SolidColorBrush PurpleBrush = CreateFrozenBrush(PurpleColor);
    private static readonly SolidColorBrush CyanBrush = CreateFrozenBrush(CyanColor);

    private static readonly SolidColorBrush BlueBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0x3B, 0x82, 0xF6));
    private static readonly SolidColorBrush GreenBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush AmberBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush RedBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush PurpleBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0xA8, 0x55, 0xF7));
    private static readonly SolidColorBrush CyanBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0x06, 0xB6, 0xD4));

    public static SolidColorBrush GetAccentBrush(PinMarkerColor color)
    {
        return color switch
        {
            PinMarkerColor.Blue => BlueBrush,
            PinMarkerColor.Green => GreenBrush,
            PinMarkerColor.Amber => AmberBrush,
            PinMarkerColor.Red => RedBrush,
            PinMarkerColor.Purple => PurpleBrush,
            PinMarkerColor.Cyan => CyanBrush,
            _ => NeutralBorderBrush
        };
    }

    public static SolidColorBrush GetBadgeBorderBrush(PinMarkerColor color)
    {
        return color switch
        {
            PinMarkerColor.Blue => BlueBadgeBorderBrush,
            PinMarkerColor.Green => GreenBadgeBorderBrush,
            PinMarkerColor.Amber => AmberBadgeBorderBrush,
            PinMarkerColor.Red => RedBadgeBorderBrush,
            PinMarkerColor.Purple => PurpleBadgeBorderBrush,
            PinMarkerColor.Cyan => CyanBadgeBorderBrush,
            _ => NeutralBorderBrush
        };
    }

    public static string GetDisplayName(PinMarkerColor color)
    {
        return color switch
        {
            PinMarkerColor.Blue => "蓝色",
            PinMarkerColor.Green => "绿色",
            PinMarkerColor.Amber => "琥珀",
            PinMarkerColor.Red => "红色",
            PinMarkerColor.Purple => "紫色",
            PinMarkerColor.Cyan => "青色",
            _ => "无色标"
        };
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
