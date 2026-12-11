namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 单个标注绘制工具大类的独立样式记忆值（颜色 + 粗细/字号预设）。
/// 无色工具（马赛克 / 橡皮擦）仅使用 SizePreset，不消费 Color。
/// </summary>
public readonly record struct AnnotationToolStyle(
    AnnotationColor Color,
    AnnotationSizePreset SizePreset)
{
    public static bool IsDrawingGroup(AnnotationToolGroup group)
    {
        return group is AnnotationToolGroup.Shape
            or AnnotationToolGroup.Line
            or AnnotationToolGroup.Pen
            or AnnotationToolGroup.Highlighter
            or AnnotationToolGroup.Mosaic
            or AnnotationToolGroup.Text
            or AnnotationToolGroup.Eraser
            or AnnotationToolGroup.StepCounter
            or AnnotationToolGroup.Spotlight
            or AnnotationToolGroup.Loupe;
    }

    public static bool SupportsColor(AnnotationToolGroup group)
    {
        return group is AnnotationToolGroup.Shape
            or AnnotationToolGroup.Line
            or AnnotationToolGroup.Pen
            or AnnotationToolGroup.Highlighter
            or AnnotationToolGroup.Text
            or AnnotationToolGroup.StepCounter
            or AnnotationToolGroup.Loupe;
    }

    public static bool SupportsSizePreset(AnnotationToolGroup group)
    {
        return IsDrawingGroup(group);
    }

    public static AnnotationColor GetDefaultColor(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Highlighter => AnnotationColor.Amber,
            AnnotationToolGroup.Loupe => AnnotationColor.Blue,
            _ => AnnotationColor.Red
        };
    }

    public static AnnotationSizePreset GetDefaultSizePreset(AnnotationToolGroup group)
    {
        return group == AnnotationToolGroup.Highlighter
            ? AnnotationSizePreset.Large
            : AnnotationSizePreset.Medium;
    }

    public static AnnotationToolStyle GetDefault(AnnotationToolGroup group)
    {
        return new AnnotationToolStyle(
            GetDefaultColor(group),
            GetDefaultSizePreset(group));
    }
}

/// <summary>
/// 7 大绘制工具大类的强类型不可变样式快照（无 Dictionary 判等与键大小写隐患）。
/// </summary>
public sealed record AnnotationToolStyleSet
{
    public static AnnotationToolStyleSet Default { get; } = new();

    public AnnotationToolStyle Shape { get; init; } = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Shape);

    public AnnotationToolStyle Line { get; init; } = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Line);

    public AnnotationToolStyle Pen { get; init; } = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Pen);

    public AnnotationToolStyle Highlighter { get; init; } = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Highlighter);

    public AnnotationSizePreset MosaicSizePreset { get; init; } = AnnotationToolStyle.GetDefaultSizePreset(AnnotationToolGroup.Mosaic);

    public AnnotationToolStyle Text { get; init; } = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Text);

    public AnnotationSizePreset EraserSizePreset { get; init; } = AnnotationToolStyle.GetDefaultSizePreset(AnnotationToolGroup.Eraser);

    public AnnotationToolStyle StepCounter { get; init; } = AnnotationToolStyle.GetDefault(AnnotationToolGroup.StepCounter);

    public AnnotationSizePreset SpotlightSizePreset { get; init; } = AnnotationToolStyle.GetDefaultSizePreset(AnnotationToolGroup.Spotlight);

    public AnnotationToolStyle Loupe { get; init; } = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Loupe);

    public AnnotationColor GetColor(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Shape => Shape.Color,
            AnnotationToolGroup.Line => Line.Color,
            AnnotationToolGroup.Pen => Pen.Color,
            AnnotationToolGroup.Highlighter => Highlighter.Color,
            AnnotationToolGroup.Text => Text.Color,
            AnnotationToolGroup.StepCounter => StepCounter.Color,
            AnnotationToolGroup.Loupe => Loupe.Color,
            _ => AnnotationToolStyle.GetDefaultColor(group)
        };
    }

    public AnnotationSizePreset GetSizePreset(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Shape => Shape.SizePreset,
            AnnotationToolGroup.Line => Line.SizePreset,
            AnnotationToolGroup.Pen => Pen.SizePreset,
            AnnotationToolGroup.Highlighter => Highlighter.SizePreset,
            AnnotationToolGroup.Mosaic => MosaicSizePreset,
            AnnotationToolGroup.Text => Text.SizePreset,
            AnnotationToolGroup.Eraser => EraserSizePreset,
            AnnotationToolGroup.StepCounter => StepCounter.SizePreset,
            AnnotationToolGroup.Spotlight => SpotlightSizePreset,
            AnnotationToolGroup.Loupe => Loupe.SizePreset,
            _ => AnnotationToolStyle.GetDefaultSizePreset(group)
        };
    }

    public AnnotationToolStyle GetStyle(AnnotationToolGroup group)
    {
        return new AnnotationToolStyle(GetColor(group), GetSizePreset(group));
    }
}
