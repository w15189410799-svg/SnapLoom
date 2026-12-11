using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenshotApp.Core.Annotations;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 有色绘制工具（图形 / 线条 / 画笔 / 记号笔 / 文字）的独立颜色与粗细持久化配置。
/// </summary>
public sealed record ColoredToolStylePreference
{
    public string? ColorHex { get; init; }

    [JsonConverter(typeof(LenientNullableAnnotationSizePresetConverter))]
    public AnnotationSizePreset? SizePreset { get; init; }

    public AnnotationColor GetColor(AnnotationToolGroup group)
    {
        return AnnotationPreferences.TryParseColorHex(ColorHex, out AnnotationColor color)
            ? color
            : AnnotationToolStyle.GetDefaultColor(group);
    }

    public AnnotationSizePreset GetSizePreset(AnnotationToolGroup group)
    {
        return SizePreset is { } preset && Enum.IsDefined(preset)
            ? preset
            : AnnotationToolStyle.GetDefaultSizePreset(group);
    }

    public AnnotationToolStyle ToToolStyle(AnnotationToolGroup group)
    {
        return new AnnotationToolStyle(GetColor(group), GetSizePreset(group));
    }

    public ColoredToolStylePreference Normalize(AnnotationToolGroup group)
    {
        AnnotationToolStyle normalized = ToToolStyle(group);
        return FromToolStyle(normalized);
    }

    public static ColoredToolStylePreference FromToolStyle(AnnotationToolStyle style)
    {
        AnnotationSizePreset size = Enum.IsDefined(style.SizePreset)
            ? style.SizePreset
            : AnnotationSizePreset.Medium;
        return new ColoredToolStylePreference
        {
            ColorHex = AnnotationPreferences.FormatColorHex(style.Color),
            SizePreset = size
        };
    }

    public static ColoredToolStylePreference CreateDefault(AnnotationToolGroup group)
    {
        return FromToolStyle(AnnotationToolStyle.GetDefault(group));
    }
}

/// <summary>
/// 无色绘制工具（马赛克 / 橡皮擦）的独立粗细持久化配置（仅序列化 sizePreset，绝不输出无意义的 colorHex）。
/// </summary>
public sealed record SizedToolStylePreference
{
    [JsonConverter(typeof(LenientNullableAnnotationSizePresetConverter))]
    public AnnotationSizePreset? SizePreset { get; init; }

    public AnnotationSizePreset GetSizePreset(AnnotationToolGroup group)
    {
        return SizePreset is { } preset && Enum.IsDefined(preset)
            ? preset
            : AnnotationToolStyle.GetDefaultSizePreset(group);
    }

    public SizedToolStylePreference Normalize(AnnotationToolGroup group)
    {
        return new SizedToolStylePreference
        {
            SizePreset = GetSizePreset(group)
        };
    }

    public static SizedToolStylePreference Create(AnnotationSizePreset preset)
    {
        return new SizedToolStylePreference
        {
            SizePreset = Enum.IsDefined(preset) ? preset : AnnotationSizePreset.Medium
        };
    }

    public static SizedToolStylePreference CreateDefault(AnnotationToolGroup group)
    {
        return new SizedToolStylePreference
        {
            SizePreset = AnnotationToolStyle.GetDefaultSizePreset(group)
        };
    }
}

/// <summary>
/// 7 大绘制工具大类的强类型不可变持久化样式集合（禁用 Dictionary 以保持严格值语义判等与大小写安全）。
/// </summary>
public sealed record AnnotationToolStylesPreferences
{
    public ColoredToolStylePreference Shape { get; init; } = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Shape);

    public ColoredToolStylePreference Line { get; init; } = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Line);

    public ColoredToolStylePreference Pen { get; init; } = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Pen);

    public ColoredToolStylePreference Highlighter { get; init; } = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Highlighter);

    public SizedToolStylePreference Mosaic { get; init; } = SizedToolStylePreference.CreateDefault(AnnotationToolGroup.Mosaic);

    public ColoredToolStylePreference Text { get; init; } = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Text);

    public SizedToolStylePreference Eraser { get; init; } = SizedToolStylePreference.CreateDefault(AnnotationToolGroup.Eraser);

    public ColoredToolStylePreference StepCounter { get; init; } = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.StepCounter);

    public SizedToolStylePreference Spotlight { get; init; } = SizedToolStylePreference.CreateDefault(AnnotationToolGroup.Spotlight);

    public ColoredToolStylePreference Loupe { get; init; } = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Loupe);

    public static AnnotationToolStylesPreferences CreateDefault() => new();

    /// <summary>
    /// 从旧版 config.json 顶层 colorHex / sizePreset 平滑迁移：
    /// 通用绘制工具继承旧顶层设置，记号笔/步骤序号/聚光灯则自动初始化为专属开箱默认值。
    /// </summary>
    public static AnnotationToolStylesPreferences CreateFromLegacy(
        AnnotationColor legacyColor,
        AnnotationSizePreset legacySizePreset)
    {
        AnnotationSizePreset sanitizedSize = Enum.IsDefined(legacySizePreset)
            ? legacySizePreset
            : AnnotationSizePreset.Medium;
        ColoredToolStylePreference legacyColored = ColoredToolStylePreference.FromToolStyle(
            new AnnotationToolStyle(legacyColor, sanitizedSize));
        SizedToolStylePreference legacySized = SizedToolStylePreference.Create(sanitizedSize);

        return new AnnotationToolStylesPreferences
        {
            Shape = legacyColored,
            Line = legacyColored,
            Pen = legacyColored,
            Highlighter = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Highlighter),
            Mosaic = legacySized,
            Text = legacyColored,
            Eraser = legacySized,
            StepCounter = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.StepCounter),
            Spotlight = SizedToolStylePreference.CreateDefault(AnnotationToolGroup.Spotlight),
            Loupe = ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Loupe)
        };
    }

    public static AnnotationToolStylesPreferences FromToolStyleSet(AnnotationToolStyleSet styles)
    {
        ArgumentNullException.ThrowIfNull(styles);

        return new AnnotationToolStylesPreferences
        {
            Shape = ColoredToolStylePreference.FromToolStyle(styles.Shape).Normalize(AnnotationToolGroup.Shape),
            Line = ColoredToolStylePreference.FromToolStyle(styles.Line).Normalize(AnnotationToolGroup.Line),
            Pen = ColoredToolStylePreference.FromToolStyle(styles.Pen).Normalize(AnnotationToolGroup.Pen),
            Highlighter = ColoredToolStylePreference.FromToolStyle(styles.Highlighter).Normalize(AnnotationToolGroup.Highlighter),
            Mosaic = SizedToolStylePreference.Create(styles.MosaicSizePreset).Normalize(AnnotationToolGroup.Mosaic),
            Text = ColoredToolStylePreference.FromToolStyle(styles.Text).Normalize(AnnotationToolGroup.Text),
            Eraser = SizedToolStylePreference.Create(styles.EraserSizePreset).Normalize(AnnotationToolGroup.Eraser),
            StepCounter = ColoredToolStylePreference.FromToolStyle(styles.StepCounter).Normalize(AnnotationToolGroup.StepCounter),
            Spotlight = SizedToolStylePreference.Create(styles.SpotlightSizePreset).Normalize(AnnotationToolGroup.Spotlight),
            Loupe = ColoredToolStylePreference.FromToolStyle(styles.Loupe).Normalize(AnnotationToolGroup.Loupe)
        };
    }

    public AnnotationToolStylesPreferences Normalize()
    {
        return new AnnotationToolStylesPreferences
        {
            Shape = (Shape ?? ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Shape)).Normalize(AnnotationToolGroup.Shape),
            Line = (Line ?? ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Line)).Normalize(AnnotationToolGroup.Line),
            Pen = (Pen ?? ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Pen)).Normalize(AnnotationToolGroup.Pen),
            Highlighter = (Highlighter ?? ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Highlighter)).Normalize(AnnotationToolGroup.Highlighter),
            Mosaic = (Mosaic ?? SizedToolStylePreference.CreateDefault(AnnotationToolGroup.Mosaic)).Normalize(AnnotationToolGroup.Mosaic),
            Text = (Text ?? ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Text)).Normalize(AnnotationToolGroup.Text),
            Eraser = (Eraser ?? SizedToolStylePreference.CreateDefault(AnnotationToolGroup.Eraser)).Normalize(AnnotationToolGroup.Eraser),
            StepCounter = (StepCounter ?? ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.StepCounter)).Normalize(AnnotationToolGroup.StepCounter),
            Spotlight = (Spotlight ?? SizedToolStylePreference.CreateDefault(AnnotationToolGroup.Spotlight)).Normalize(AnnotationToolGroup.Spotlight),
            Loupe = (Loupe ?? ColoredToolStylePreference.CreateDefault(AnnotationToolGroup.Loupe)).Normalize(AnnotationToolGroup.Loupe)
        };
    }

    public AnnotationToolStyleSet ToToolStyleSet()
    {
        AnnotationToolStylesPreferences normalized = Normalize();
        return new AnnotationToolStyleSet
        {
            Shape = normalized.Shape.ToToolStyle(AnnotationToolGroup.Shape),
            Line = normalized.Line.ToToolStyle(AnnotationToolGroup.Line),
            Pen = normalized.Pen.ToToolStyle(AnnotationToolGroup.Pen),
            Highlighter = normalized.Highlighter.ToToolStyle(AnnotationToolGroup.Highlighter),
            MosaicSizePreset = normalized.Mosaic.GetSizePreset(AnnotationToolGroup.Mosaic),
            Text = normalized.Text.ToToolStyle(AnnotationToolGroup.Text),
            EraserSizePreset = normalized.Eraser.GetSizePreset(AnnotationToolGroup.Eraser),
            StepCounter = normalized.StepCounter.ToToolStyle(AnnotationToolGroup.StepCounter),
            SpotlightSizePreset = normalized.Spotlight.GetSizePreset(AnnotationToolGroup.Spotlight),
            Loupe = normalized.Loupe.ToToolStyle(AnnotationToolGroup.Loupe)
        };
    }

    public AnnotationColor GetColor(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Shape => (Shape ?? ColoredToolStylePreference.CreateDefault(group)).GetColor(group),
            AnnotationToolGroup.Line => (Line ?? ColoredToolStylePreference.CreateDefault(group)).GetColor(group),
            AnnotationToolGroup.Pen => (Pen ?? ColoredToolStylePreference.CreateDefault(group)).GetColor(group),
            AnnotationToolGroup.Highlighter => (Highlighter ?? ColoredToolStylePreference.CreateDefault(group)).GetColor(group),
            AnnotationToolGroup.Text => (Text ?? ColoredToolStylePreference.CreateDefault(group)).GetColor(group),
            AnnotationToolGroup.StepCounter => (StepCounter ?? ColoredToolStylePreference.CreateDefault(group)).GetColor(group),
            AnnotationToolGroup.Loupe => (Loupe ?? ColoredToolStylePreference.CreateDefault(group)).GetColor(group),
            _ => AnnotationToolStyle.GetDefaultColor(group)
        };
    }

    public AnnotationSizePreset GetSizePreset(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Shape => (Shape ?? ColoredToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Line => (Line ?? ColoredToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Pen => (Pen ?? ColoredToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Highlighter => (Highlighter ?? ColoredToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Mosaic => (Mosaic ?? SizedToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Text => (Text ?? ColoredToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Eraser => (Eraser ?? SizedToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.StepCounter => (StepCounter ?? ColoredToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Spotlight => (Spotlight ?? SizedToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            AnnotationToolGroup.Loupe => (Loupe ?? ColoredToolStylePreference.CreateDefault(group)).GetSizePreset(group),
            _ => AnnotationToolStyle.GetDefaultSizePreset(group)
        };
    }
}

internal sealed class LenientNullableAnnotationSizePresetConverter : JsonConverter<AnnotationSizePreset?>
{
    public override AnnotationSizePreset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;

            case JsonTokenType.String:
                string? raw = reader.GetString();
                if (!string.IsNullOrWhiteSpace(raw) &&
                    Enum.TryParse(raw.Trim(), ignoreCase: true, out AnnotationSizePreset parsed) &&
                    Enum.IsDefined(parsed))
                {
                    return parsed;
                }

                return null;

            case JsonTokenType.Number:
                if (reader.TryGetInt32(out int numeric))
                {
                    AnnotationSizePreset candidate = (AnnotationSizePreset)numeric;
                    return Enum.IsDefined(candidate) ? candidate : null;
                }

                return null;

            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                reader.Skip();
                return null;

            default:
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, AnnotationSizePreset? value, JsonSerializerOptions options)
    {
        if (value is { } preset && Enum.IsDefined(preset))
        {
            writer.WriteStringValue(preset.ToString());
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
