namespace ScreenshotApp.Core.Beautify;

/// <summary>
/// 一键克制出片美化外壳的 8 套精选画布背景预设。
/// </summary>
public enum BeautifyBackgroundPreset
{
    OceanTwilight = 0,
    AuroraMint = 1,
    SunsetCoral = 2,
    VioletMist = 3,
    WarmSand = 4,
    SlateStudio = 5,
    PureWhite = 6,
    PureCharcoal = 7
}

/// <summary>
/// 美化画布外边距档位。
/// </summary>
public enum BeautifyPaddingPreset
{
    None = 0,
    Compact = 1,
    Balanced = 2,
    Spacious = 3
}

/// <summary>
/// 美化卡片圆角半径档位。
/// </summary>
public enum BeautifyCornerRadiusPreset
{
    Sharp = 0,
    Subtle = 1,
    Rounded = 2,
    Large = 3
}

/// <summary>
/// 美化卡片柔和投影档位。
/// </summary>
public enum BeautifyShadowPreset
{
    None = 0,
    Soft = 1,
    Deep = 2
}

/// <summary>
/// 美化画布目标输出纵横比。
/// </summary>
public enum BeautifyAspectRatio
{
    Auto = 0,
    Ratio16x9 = 1,
    Ratio4x3 = 2,
    Ratio1x1 = 3
}

/// <summary>
/// 美化卡片极简窗口装饰顶栏样式。
/// </summary>
public enum BeautifyWindowChromeStyle
{
    None = 0,
    MacDots = 1
}

/// <summary>
/// 与平台无关的 8-bit RGB 颜色值，供 SkiaSharp 与 WPF 预览色卡共享同一事实来源。
/// </summary>
public readonly record struct BeautifyRgb(byte R, byte G, byte B);

/// <summary>
/// 背景预设的纯 Core 静态色值与元数据描述。
/// </summary>
public sealed record BeautifyBackgroundDescriptor(
    BeautifyBackgroundPreset Preset,
    string DisplayName,
    IReadOnlyList<BeautifyRgb> Stops,
    bool IsLightBackground);

/// <summary>
/// 8 套精选背景预设目录（SkiaSharp 渲染器与 WPF 预览色卡共用）。
/// </summary>
public static class BeautifyBackgroundCatalog
{
    public static IReadOnlyList<BeautifyBackgroundDescriptor> All { get; } =
    [
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.OceanTwilight,
            "海洋暮光",
            [new(0x0F, 0x17, 0x2A), new(0x1E, 0x3A, 0x8A), new(0x0E, 0xA5, 0xE9)],
            IsLightBackground: false),
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.AuroraMint,
            "极光薄荷",
            [new(0x06, 0x4E, 0x3B), new(0x0D, 0x94, 0x88), new(0x38, 0xBD, 0xF8)],
            IsLightBackground: false),
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.SunsetCoral,
            "落日珊瑚",
            [new(0x4C, 0x1D, 0x95), new(0xE1, 0x1D, 0x48), new(0xFB, 0x92, 0x3C)],
            IsLightBackground: false),
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.VioletMist,
            "雾紫星云",
            [new(0x1E, 0x1B, 0x4B), new(0x6D, 0x28, 0xD9), new(0xEC, 0x48, 0x99)],
            IsLightBackground: false),
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.WarmSand,
            "暖沙纸感",
            [new(0xF5, 0xF5, 0xF4), new(0xE7, 0xE5, 0xE4)],
            IsLightBackground: true),
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.SlateStudio,
            "曜石工作台",
            [new(0x0B, 0x0F, 0x19), new(0x1E, 0x29, 0x3B)],
            IsLightBackground: false),
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.PureWhite,
            "纯白",
            [new(0xFF, 0xFF, 0xFF)],
            IsLightBackground: true),
        new BeautifyBackgroundDescriptor(
            BeautifyBackgroundPreset.PureCharcoal,
            "纯炭暗",
            [new(0x11, 0x18, 0x27)],
            IsLightBackground: false)
    ];

    public static BeautifyBackgroundDescriptor Get(BeautifyBackgroundPreset preset)
    {
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i].Preset == preset)
            {
                return All[i];
            }
        }

        return All[0];
    }
}

/// <summary>
/// 一键克制出片美化的不可变参数配置（支持 JSON 持久化与非法枚举安全回退）。
/// </summary>
public sealed record BeautifyOptions
{
    public static BeautifyOptions Default { get; } = new();

    public BeautifyBackgroundPreset Background { get; init; } = BeautifyBackgroundPreset.OceanTwilight;

    public BeautifyPaddingPreset Padding { get; init; } = BeautifyPaddingPreset.Balanced;

    public BeautifyCornerRadiusPreset CornerRadius { get; init; } = BeautifyCornerRadiusPreset.Rounded;

    public BeautifyShadowPreset Shadow { get; init; } = BeautifyShadowPreset.Soft;

    public BeautifyAspectRatio AspectRatio { get; init; } = BeautifyAspectRatio.Auto;

    public BeautifyWindowChromeStyle WindowChrome { get; init; } = BeautifyWindowChromeStyle.None;

    public BeautifyOptions Normalize()
    {
        return new BeautifyOptions
        {
            Background = Enum.IsDefined(Background) ? Background : Default.Background,
            Padding = Enum.IsDefined(Padding) ? Padding : Default.Padding,
            CornerRadius = Enum.IsDefined(CornerRadius) ? CornerRadius : Default.CornerRadius,
            Shadow = Enum.IsDefined(Shadow) ? Shadow : Default.Shadow,
            AspectRatio = Enum.IsDefined(AspectRatio) ? AspectRatio : Default.AspectRatio,
            WindowChrome = Enum.IsDefined(WindowChrome) ? WindowChrome : Default.WindowChrome
        };
    }
}
