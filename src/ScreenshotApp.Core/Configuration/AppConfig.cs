using System.Globalization;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 全局截屏热键的 JSON 持久化模型。
/// </summary>
public sealed record HotkeyConfig
{
    private const HotkeyModifiers ValidModifierMask =
        HotkeyModifiers.Alt | HotkeyModifiers.Control | HotkeyModifiers.Shift | HotkeyModifiers.Win;

    public HotkeyModifiers Modifiers { get; init; } = HotkeyModifiers.None;

    public int VirtualKey { get; init; } = HotkeyBinding.VirtualKeyF1;

    public string DisplayName { get; init; } = string.Empty;

    public static HotkeyConfig FromHotkeyBinding(HotkeyBinding binding)
    {
        return new HotkeyConfig
        {
            Modifiers = binding.Modifiers,
            VirtualKey = binding.VirtualKey,
            DisplayName = binding.DisplayName
        }.Normalize();
    }

    public HotkeyBinding ToHotkeyBinding()
    {
        HotkeyConfig normalized = Normalize();
        return new HotkeyBinding(normalized.Modifiers, normalized.VirtualKey, normalized.DisplayName);
    }

    public HotkeyConfig Normalize()
    {
        HotkeyModifiers sanitizedModifiers = Modifiers & ValidModifierMask;
        if (sanitizedModifiers != Modifiers || VirtualKey < 0x01 || VirtualKey > 0xFE)
        {
            return new HotkeyConfig
            {
                Modifiers = HotkeyBinding.DefaultF1.Modifiers,
                VirtualKey = HotkeyBinding.DefaultF1.VirtualKey,
                DisplayName = HotkeyBinding.DefaultF1.DisplayName
            };
        }

        string displayName = !string.IsNullOrWhiteSpace(DisplayName)
            ? DisplayName.Trim()
            : ResolveDisplayName(sanitizedModifiers, VirtualKey);

        return new HotkeyConfig
        {
            Modifiers = sanitizedModifiers,
            VirtualKey = VirtualKey,
            DisplayName = displayName
        };
    }

    private static string ResolveDisplayName(HotkeyModifiers modifiers, int virtualKey)
    {
        if (modifiers == HotkeyBinding.DefaultF1.Modifiers && virtualKey == HotkeyBinding.DefaultF1.VirtualKey)
        {
            return HotkeyBinding.DefaultF1.DisplayName;
        }

        if (modifiers == HotkeyBinding.AltA.Modifiers && virtualKey == HotkeyBinding.AltA.VirtualKey)
        {
            return HotkeyBinding.AltA.DisplayName;
        }

        if (modifiers == HotkeyBinding.CtrlShiftA.Modifiers && virtualKey == HotkeyBinding.CtrlShiftA.VirtualKey)
        {
            return HotkeyBinding.CtrlShiftA.DisplayName;
        }

        if (modifiers == HotkeyBinding.PrintScreen.Modifiers && virtualKey == HotkeyBinding.PrintScreen.VirtualKey)
        {
            return HotkeyBinding.PrintScreen.DisplayName;
        }

        List<string> parts = [];
        if (modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (modifiers.HasFlag(HotkeyModifiers.Win))
        {
            parts.Add("Win");
        }

        parts.Add(FormatVirtualKeyName(virtualKey));
        return string.Join('+', parts);
    }

    private static string FormatVirtualKeyName(int virtualKey)
    {
        return virtualKey switch
        {
            0x09 => "Tab",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            HotkeyBinding.VirtualKeyPrintScreen => "PrintScreen",
            0x2D => "Insert",
            >= 0x70 and <= 0x87 => string.Create(CultureInfo.InvariantCulture, $"F{virtualKey - 0x6F}"),
            >= 0x30 and <= 0x39 => ((char)virtualKey).ToString(),
            >= 0x41 and <= 0x5A => ((char)virtualKey).ToString(),
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "~",
            0xDB => "[",
            0xDC => @"\",
            0xDD => "]",
            0xDE => "'",
            0xDF => "OEM8",
            _ => string.Create(CultureInfo.InvariantCulture, $"0x{virtualKey:X2}")
        };
    }
}

/// <summary>
/// 连拍暂存队列交付偏好设置。
/// </summary>
public sealed record QueuePreferences
{
    public CollageLayout CollageLayout { get; init; } = CollageLayout.Vertical;

    public bool ShowCollageStepBadges { get; init; } = true;

    public AiPathFormatMode PathFormatMode { get; init; } = AiPathFormatMode.NewLineList;

    public bool ClearQueueAfterDelivery { get; init; }

    public bool ApplyBeautifyToCollage { get; init; }

    public QueuePreferences Normalize()
    {
        return new QueuePreferences
        {
            CollageLayout = Enum.IsDefined(CollageLayout) ? CollageLayout : CollageLayout.Vertical,
            ShowCollageStepBadges = ShowCollageStepBadges,
            PathFormatMode = Enum.IsDefined(PathFormatMode) ? PathFormatMode : AiPathFormatMode.NewLineList,
            ClearQueueAfterDelivery = ClearQueueAfterDelivery,
            ApplyBeautifyToCollage = ApplyBeautifyToCollage
        };
    }
}

/// <summary>
/// 标注工具与取色器偏好设置。
/// </summary>
public sealed record AnnotationPreferences
{
    public static readonly string DefaultColorHex = FormatColorHex(AnnotationColor.Red);

    public string ColorHex { get; init; } = DefaultColorHex;

    public AnnotationSizePreset SizePreset { get; init; } = AnnotationSizePreset.Medium;

    public ColorFormatMode PickerColorFormat { get; init; } = ColorFormatMode.Hex;

    public AnnotationShapeKind ShapeKind { get; init; } = AnnotationShapeKind.Rectangle;

    public AnnotationShapeFillMode ShapeFillMode { get; init; } = AnnotationShapeFillMode.Stroke;

    public AnnotationLineKind LineKind { get; init; } = AnnotationLineKind.Arrow;

    public AnnotationRegionDrawMode MosaicDrawMode { get; init; } = AnnotationRegionDrawMode.Brush;

    public AnnotationRegionDrawMode HighlighterDrawMode { get; init; } = AnnotationRegionDrawMode.Brush;

    public AnnotationRegionDrawMode EraserDrawMode { get; init; } = AnnotationRegionDrawMode.Brush;

    public AnnotationEraserMode? EraserMode { get; init; }

    public AnnotationSpotlightShape SpotlightShape { get; init; } = AnnotationSpotlightShape.RoundedRectangle;

    public float LoupeZoomFactor { get; init; } = LoupeAnnotation.DefaultZoomFactor;

    public float? TextFontSize { get; init; }

    public string? TextFontFamily { get; init; }

    public AnnotationToolStylesPreferences? ToolStyles { get; init; }

    public float GetEffectiveTextFontSize()
    {
        if (TextFontSize is { } explicitSize && float.IsFinite(explicitSize) && explicitSize > 0f)
        {
            return AnnotationStyleMetrics.ClampLogicalFontSize(explicitSize);
        }

        AnnotationSizePreset legacyTextPreset = GetEffectiveToolStyles().GetSizePreset(AnnotationToolGroup.Text);
        return AnnotationStyleMetrics.GetLogicalFontSizeFromLegacyPreset(legacyTextPreset);
    }

    public string GetEffectiveTextFontFamily()
    {
        return AnnotationStyleMetrics.NormalizeFontFamily(TextFontFamily);
    }

    public AnnotationEraserMode GetEffectiveEraserMode()
    {
        if (EraserMode is { } explicitMode && Enum.IsDefined(explicitMode))
        {
            return explicitMode;
        }

        return EraserDrawMode == AnnotationRegionDrawMode.Rectangle
            ? AnnotationEraserMode.Rectangle
            : AnnotationEraserMode.Brush;
    }

    public AnnotationColor GetColor()
    {
        return TryParseColorHex(ColorHex, out AnnotationColor color)
            ? color
            : AnnotationColor.Red;
    }

    public AnnotationToolStylesPreferences GetEffectiveToolStyles()
    {
        AnnotationColor legacyColor = GetColor();
        AnnotationSizePreset legacySize = Enum.IsDefined(SizePreset)
            ? SizePreset
            : AnnotationSizePreset.Medium;

        return ToolStyles is null
            ? AnnotationToolStylesPreferences.CreateFromLegacy(legacyColor, legacySize)
            : ToolStyles.Normalize();
    }

    public AnnotationPreferences Normalize()
    {
        AnnotationColor color = GetColor();
        AnnotationSizePreset size = Enum.IsDefined(SizePreset) ? SizePreset : AnnotationSizePreset.Medium;
        AnnotationToolStylesPreferences normalizedToolStyles = ToolStyles is null
            ? AnnotationToolStylesPreferences.CreateFromLegacy(color, size)
            : ToolStyles.Normalize();

        AnnotationRegionDrawMode safeEraserDrawMode = Enum.IsDefined(EraserDrawMode)
            ? EraserDrawMode
            : AnnotationRegionDrawMode.Brush;
        AnnotationEraserMode resolvedEraserMode = EraserMode is { } explicitEraserMode && Enum.IsDefined(explicitEraserMode)
            ? explicitEraserMode
            : (safeEraserDrawMode == AnnotationRegionDrawMode.Rectangle
                ? AnnotationEraserMode.Rectangle
                : AnnotationEraserMode.Brush);

        if (resolvedEraserMode == AnnotationEraserMode.Brush)
        {
            safeEraserDrawMode = AnnotationRegionDrawMode.Brush;
        }
        else if (resolvedEraserMode == AnnotationEraserMode.Rectangle)
        {
            safeEraserDrawMode = AnnotationRegionDrawMode.Rectangle;
        }

        float resolvedTextFontSize = TextFontSize is { } explicitFontSize && float.IsFinite(explicitFontSize) && explicitFontSize > 0f
            ? AnnotationStyleMetrics.ClampLogicalFontSize(explicitFontSize)
            : AnnotationStyleMetrics.GetLogicalFontSizeFromLegacyPreset(normalizedToolStyles.GetSizePreset(AnnotationToolGroup.Text));
        string resolvedTextFontFamily = AnnotationStyleMetrics.NormalizeFontFamily(TextFontFamily);

        return new AnnotationPreferences
        {
            ColorHex = FormatColorHex(color),
            SizePreset = size,
            PickerColorFormat = Enum.IsDefined(PickerColorFormat) ? PickerColorFormat : ColorFormatMode.Hex,
            ShapeKind = Enum.IsDefined(ShapeKind) ? ShapeKind : AnnotationShapeKind.Rectangle,
            ShapeFillMode = Enum.IsDefined(ShapeFillMode) ? ShapeFillMode : AnnotationShapeFillMode.Stroke,
            LineKind = Enum.IsDefined(LineKind) ? LineKind : AnnotationLineKind.Arrow,
            MosaicDrawMode = Enum.IsDefined(MosaicDrawMode) ? MosaicDrawMode : AnnotationRegionDrawMode.Brush,
            HighlighterDrawMode = Enum.IsDefined(HighlighterDrawMode) ? HighlighterDrawMode : AnnotationRegionDrawMode.Brush,
            EraserDrawMode = safeEraserDrawMode,
            EraserMode = resolvedEraserMode,
            SpotlightShape = Enum.IsDefined(SpotlightShape) ? SpotlightShape : AnnotationSpotlightShape.RoundedRectangle,
            LoupeZoomFactor = AnnotationLoupeMath.NormalizeZoomPreset(LoupeZoomFactor),
            TextFontSize = resolvedTextFontSize,
            TextFontFamily = resolvedTextFontFamily,
            ToolStyles = normalizedToolStyles
        };
    }

    public static string FormatColorHex(AnnotationColor color)
    {
        return string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");
    }

    public static bool TryParseColorHex(string? hex, out AnnotationColor color)
    {
        color = AnnotationColor.Red;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        ReadOnlySpan<char> span = hex.AsSpan().Trim();
        if (span.Length > 0 && span[0] == '#')
        {
            span = span[1..];
        }

        if (span.Length == 6)
        {
            if (byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
                byte.TryParse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
                byte.TryParse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                color = new AnnotationColor(r, g, b, 255);
                return true;
            }

            return false;
        }

        if (span.Length == 8)
        {
            if (byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) &&
                byte.TryParse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
                byte.TryParse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
                byte.TryParse(span.Slice(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                color = new AnnotationColor(r, g, b, 255);
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 应用本地 JSON 持久化配置根模型（纯 net8.0，无 Windows/WPF 依赖）。
/// </summary>
public sealed record AppConfig
{
    public const int CurrentSchemaVersion = 1;
    public const int MinIdleDestroyTimeoutSeconds = 10;
    public const int MaxIdleDestroyTimeoutSeconds = 86_400;

    public static readonly int DefaultIdleDestroyTimeoutSeconds =
        (int)OverlayLifecycleOptions.DefaultIdleDestroyTimeout.TotalSeconds;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public HotkeyConfig CaptureHotkey { get; init; } = HotkeyConfig.FromHotkeyBinding(HotkeyBinding.DefaultF1);

    public int IdleDestroyTimeoutSeconds { get; init; } = DefaultIdleDestroyTimeoutSeconds;

    public bool EnableSmartSubRegionSnap { get; init; } = true;

    public string? LastSaveDirectory { get; init; }

    public QueuePreferences Queue { get; init; } = new();

    public AnnotationPreferences Annotation { get; init; } = new();

    public ScrollingPreferences Scrolling { get; init; } = new();

    public PrivacyPreferences Privacy { get; init; } = new();

    public OcrPreferences Ocr { get; init; } = new();

    public PinPreferences Pin { get; init; } = new();

    public BeautifyOptions Beautify { get; init; } = BeautifyOptions.Default;

    public PipelinePreferences Pipeline { get; init; } = new();

    public McpPreferences Mcp { get; init; } = new();

    public HistoryPreferences History { get; init; } = new();

    public ExportPreferences Export { get; init; } = new();

    public RecordingPreferences Recording { get; init; } = new();

    public OverlayToolbarPreferences OverlayToolbar { get; init; } = OverlayToolbarPreferences.CreateDefault();

    public static AppConfig CreateDefault() => new AppConfig().Normalize();

    public TimeSpan GetIdleDestroyTimeout()
    {
        return TimeSpan.FromSeconds(NormalizeIdleDestroyTimeoutSeconds(IdleDestroyTimeoutSeconds));
    }

    public AppConfig Normalize()
    {
        string? normalizedDir = string.IsNullOrWhiteSpace(LastSaveDirectory)
            ? null
            : LastSaveDirectory.Trim();

        return new AppConfig
        {
            SchemaVersion = CurrentSchemaVersion,
            CaptureHotkey = (CaptureHotkey ?? HotkeyConfig.FromHotkeyBinding(HotkeyBinding.DefaultF1)).Normalize(),
            IdleDestroyTimeoutSeconds = NormalizeIdleDestroyTimeoutSeconds(IdleDestroyTimeoutSeconds),
            EnableSmartSubRegionSnap = EnableSmartSubRegionSnap,
            LastSaveDirectory = normalizedDir,
            Queue = (Queue ?? new QueuePreferences()).Normalize(),
            Annotation = (Annotation ?? new AnnotationPreferences()).Normalize(),
            Scrolling = (Scrolling ?? new ScrollingPreferences()).Normalize(),
            Privacy = (Privacy ?? new PrivacyPreferences()).Normalize(),
            Ocr = (Ocr ?? new OcrPreferences()).Normalize(),
            Pin = (Pin ?? new PinPreferences()).Normalize(),
            Beautify = (Beautify ?? BeautifyOptions.Default).Normalize(),
            Pipeline = (Pipeline ?? new PipelinePreferences()).Normalize(),
            Mcp = (Mcp ?? new McpPreferences()).Normalize(),
            History = (History ?? new HistoryPreferences()).Normalize(),
            Export = (Export ?? new ExportPreferences()).Normalize(),
            Recording = (Recording ?? new RecordingPreferences()).Normalize(),
            OverlayToolbar = (OverlayToolbar ?? OverlayToolbarPreferences.CreateDefault()).Normalize()
        };
    }

    public static int NormalizeIdleDestroyTimeoutSeconds(int seconds)
    {
        if (seconds < MinIdleDestroyTimeoutSeconds || seconds > MaxIdleDestroyTimeoutSeconds)
        {
            return DefaultIdleDestroyTimeoutSeconds;
        }

        return seconds;
    }
}
