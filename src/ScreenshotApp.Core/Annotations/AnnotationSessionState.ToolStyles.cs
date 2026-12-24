using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注状态机的 7 大绘制工具大类独立颜色/粗细记忆与隔离边界扩展（partial class）。
/// 样式槽位在 ClearAll() 清理画布图元、切换填充/拉框子模式及选择工具编辑历史标注时均严格保持不被污染。
/// </summary>
public sealed partial class AnnotationSessionState
{
    private AnnotationToolStyle _shapeStyle = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Shape);
    private AnnotationToolStyle _lineStyle = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Line);
    private AnnotationToolStyle _penStyle = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Pen);
    private AnnotationToolStyle _highlighterStyle = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Highlighter);
    private AnnotationSizePreset _mosaicSizePreset = AnnotationToolStyle.GetDefaultSizePreset(AnnotationToolGroup.Mosaic);
    private AnnotationToolStyle _textStyle = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Text);
    private AnnotationSizePreset _eraserSizePreset = AnnotationToolStyle.GetDefaultSizePreset(AnnotationToolGroup.Eraser);
    private AnnotationToolStyle _stepCounterStyle = AnnotationToolStyle.GetDefault(AnnotationToolGroup.StepCounter);
    private AnnotationSizePreset _spotlightSizePreset = AnnotationToolStyle.GetDefaultSizePreset(AnnotationToolGroup.Spotlight);
    private AnnotationToolStyle _loupeStyle = AnnotationToolStyle.GetDefault(AnnotationToolGroup.Loupe);

    // 无工具态（AnnotationTool.None）与选择工具态回退读值及旧版顶层配置兼容槽位。
    private AnnotationColor _fallbackColor = AnnotationColor.Red;
    private AnnotationSizePreset _fallbackSizePreset = AnnotationSizePreset.Medium;

    public AnnotationColor Color => ActiveToolGroup switch
    {
        AnnotationToolGroup.Shape => _shapeStyle.Color,
        AnnotationToolGroup.Line => _lineStyle.Color,
        AnnotationToolGroup.Pen => _penStyle.Color,
        AnnotationToolGroup.Highlighter => _highlighterStyle.Color,
        AnnotationToolGroup.Text => _textStyle.Color,
        AnnotationToolGroup.StepCounter => _stepCounterStyle.Color,
        AnnotationToolGroup.Loupe => _loupeStyle.Color,
        _ => _fallbackColor
    };

    public AnnotationSizePreset SizePreset => ActiveToolGroup switch
    {
        AnnotationToolGroup.Shape => _shapeStyle.SizePreset,
        AnnotationToolGroup.Line => _lineStyle.SizePreset,
        AnnotationToolGroup.Pen => _penStyle.SizePreset,
        AnnotationToolGroup.Highlighter => _highlighterStyle.SizePreset,
        AnnotationToolGroup.Mosaic => _mosaicSizePreset,
        AnnotationToolGroup.Text => _textStyle.SizePreset,
        AnnotationToolGroup.Eraser => _eraserSizePreset,
        AnnotationToolGroup.StepCounter => _stepCounterStyle.SizePreset,
        AnnotationToolGroup.Spotlight => _spotlightSizePreset,
        AnnotationToolGroup.Loupe => _loupeStyle.SizePreset,
        _ => _fallbackSizePreset
    };

    public AnnotationColor FallbackColor => _fallbackColor;

    public AnnotationSizePreset FallbackSizePreset => _fallbackSizePreset;

    public AnnotationColor GetToolColor(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Shape => _shapeStyle.Color,
            AnnotationToolGroup.Line => _lineStyle.Color,
            AnnotationToolGroup.Pen => _penStyle.Color,
            AnnotationToolGroup.Highlighter => _highlighterStyle.Color,
            AnnotationToolGroup.Text => _textStyle.Color,
            AnnotationToolGroup.StepCounter => _stepCounterStyle.Color,
            AnnotationToolGroup.Loupe => _loupeStyle.Color,
            _ => AnnotationToolStyle.GetDefaultColor(group)
        };
    }

    public AnnotationSizePreset GetToolSizePreset(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Shape => _shapeStyle.SizePreset,
            AnnotationToolGroup.Line => _lineStyle.SizePreset,
            AnnotationToolGroup.Pen => _penStyle.SizePreset,
            AnnotationToolGroup.Highlighter => _highlighterStyle.SizePreset,
            AnnotationToolGroup.Mosaic => _mosaicSizePreset,
            AnnotationToolGroup.Text => _textStyle.SizePreset,
            AnnotationToolGroup.Eraser => _eraserSizePreset,
            AnnotationToolGroup.StepCounter => _stepCounterStyle.SizePreset,
            AnnotationToolGroup.Spotlight => _spotlightSizePreset,
            AnnotationToolGroup.Loupe => _loupeStyle.SizePreset,
            _ => AnnotationToolStyle.GetDefaultSizePreset(group)
        };
    }

    public AnnotationToolStyle GetToolStyle(AnnotationToolGroup group)
    {
        return new AnnotationToolStyle(GetToolColor(group), GetToolSizePreset(group));
    }

    public AnnotationToolStyleSet GetToolStylesSnapshot()
    {
        return new AnnotationToolStyleSet
        {
            Shape = _shapeStyle,
            Line = _lineStyle,
            Pen = _penStyle,
            Highlighter = _highlighterStyle,
            MosaicSizePreset = _mosaicSizePreset,
            Text = _textStyle,
            EraserSizePreset = _eraserSizePreset,
            StepCounter = _stepCounterStyle,
            SpotlightSizePreset = _spotlightSizePreset,
            Loupe = _loupeStyle
        };
    }

    public bool SetToolColor(AnnotationToolGroup group, AnnotationColor color)
    {
        switch (group)
        {
            case AnnotationToolGroup.Shape:
                if (_shapeStyle.Color == color)
                {
                    return false;
                }

                _shapeStyle = _shapeStyle with { Color = color };
                return true;

            case AnnotationToolGroup.Line:
                if (_lineStyle.Color == color)
                {
                    return false;
                }

                _lineStyle = _lineStyle with { Color = color };
                return true;

            case AnnotationToolGroup.Pen:
                if (_penStyle.Color == color)
                {
                    return false;
                }

                _penStyle = _penStyle with { Color = color };
                return true;

            case AnnotationToolGroup.Highlighter:
                if (_highlighterStyle.Color == color)
                {
                    return false;
                }

                _highlighterStyle = _highlighterStyle with { Color = color };
                return true;

            case AnnotationToolGroup.Text:
                if (_textStyle.Color == color)
                {
                    return false;
                }

                _textStyle = _textStyle with { Color = color };
                return true;

            case AnnotationToolGroup.StepCounter:
                if (_stepCounterStyle.Color == color)
                {
                    return false;
                }

                _stepCounterStyle = _stepCounterStyle with { Color = color };
                return true;

            case AnnotationToolGroup.Loupe:
                if (_loupeStyle.Color == color)
                {
                    return false;
                }

                _loupeStyle = _loupeStyle with { Color = color };
                return true;

            default:
                return false;
        }
    }

    public bool SetToolSizePreset(AnnotationToolGroup group, AnnotationSizePreset preset)
    {
        if (!Enum.IsDefined(preset))
        {
            return false;
        }

        switch (group)
        {
            case AnnotationToolGroup.Shape:
                if (_shapeStyle.SizePreset == preset)
                {
                    return false;
                }

                _shapeStyle = _shapeStyle with { SizePreset = preset };
                return true;

            case AnnotationToolGroup.Line:
                if (_lineStyle.SizePreset == preset)
                {
                    return false;
                }

                _lineStyle = _lineStyle with { SizePreset = preset };
                return true;

            case AnnotationToolGroup.Pen:
                if (_penStyle.SizePreset == preset)
                {
                    return false;
                }

                _penStyle = _penStyle with { SizePreset = preset };
                return true;

            case AnnotationToolGroup.Highlighter:
                if (_highlighterStyle.SizePreset == preset)
                {
                    return false;
                }

                _highlighterStyle = _highlighterStyle with { SizePreset = preset };
                return true;

            case AnnotationToolGroup.Mosaic:
                if (_mosaicSizePreset == preset)
                {
                    return false;
                }

                _mosaicSizePreset = preset;
                return true;

            case AnnotationToolGroup.Text:
                if (_textStyle.SizePreset == preset)
                {
                    return false;
                }

                _textStyle = _textStyle with { SizePreset = preset };
                return true;

            case AnnotationToolGroup.Eraser:
                if (_eraserSizePreset == preset)
                {
                    return false;
                }

                _eraserSizePreset = preset;
                return true;

            case AnnotationToolGroup.StepCounter:
                if (_stepCounterStyle.SizePreset == preset)
                {
                    return false;
                }

                _stepCounterStyle = _stepCounterStyle with { SizePreset = preset };
                return true;

            case AnnotationToolGroup.Spotlight:
                if (_spotlightSizePreset == preset)
                {
                    return false;
                }

                _spotlightSizePreset = preset;
                return true;

            case AnnotationToolGroup.Loupe:
                if (_loupeStyle.SizePreset == preset)
                {
                    return false;
                }

                _loupeStyle = _loupeStyle with { SizePreset = preset };
                return true;

            default:
                return false;
        }
    }

    public bool SetToolStyle(AnnotationToolGroup group, AnnotationToolStyle style)
    {
        if (!AnnotationToolStyle.IsDrawingGroup(group))
        {
            return false;
        }

        bool colorChanged = AnnotationToolStyle.SupportsColor(group) && SetToolColor(group, style.Color);
        bool sizeChanged = SetToolSizePreset(group, style.SizePreset);
        return colorChanged || sizeChanged;
    }

    public void ApplyToolStyles(
        AnnotationToolStyleSet styles,
        AnnotationColor? fallbackColor = null,
        AnnotationSizePreset? fallbackSizePreset = null)
    {
        ArgumentNullException.ThrowIfNull(styles);

        _shapeStyle = SanitizeToolStyle(AnnotationToolGroup.Shape, styles.Shape);
        _lineStyle = SanitizeToolStyle(AnnotationToolGroup.Line, styles.Line);
        _penStyle = SanitizeToolStyle(AnnotationToolGroup.Pen, styles.Pen);
        _highlighterStyle = SanitizeToolStyle(AnnotationToolGroup.Highlighter, styles.Highlighter);
        _mosaicSizePreset = SanitizeSizePreset(AnnotationToolGroup.Mosaic, styles.MosaicSizePreset);
        _textStyle = SanitizeToolStyle(AnnotationToolGroup.Text, styles.Text);
        _eraserSizePreset = SanitizeSizePreset(AnnotationToolGroup.Eraser, styles.EraserSizePreset);
        _stepCounterStyle = SanitizeToolStyle(AnnotationToolGroup.StepCounter, styles.StepCounter);
        _spotlightSizePreset = SanitizeSizePreset(AnnotationToolGroup.Spotlight, styles.SpotlightSizePreset);
        _loupeStyle = SanitizeToolStyle(AnnotationToolGroup.Loupe, styles.Loupe);

        _fallbackColor = fallbackColor ?? _shapeStyle.Color;
        _fallbackSizePreset = fallbackSizePreset is { } fbSize && Enum.IsDefined(fbSize)
            ? fbSize
            : _shapeStyle.SizePreset;
    }

    public void SetColor(AnnotationColor color)
    {
        if (IsReeditingHistoricalText && ActiveTextDraft is { } historicalDraft)
        {
            ActiveTextDraft = historicalDraft with { Color = color };
            return;
        }

        if (IsHistoricalSelectionActive)
        {
            ApplyColorToActiveAndPreview(color);
            return;
        }

        AnnotationToolGroup group = ActiveToolGroup;
        if (group == AnnotationToolGroup.Select)
        {
            return;
        }

        if (group == AnnotationToolGroup.None)
        {
            _fallbackColor = color;
            return;
        }

        if (!AnnotationToolStyle.SupportsColor(group))
        {
            return;
        }

        if (SetToolColor(group, color))
        {
            _fallbackColor = color;
        }

        if (ActiveTextDraft is { } draft)
        {
            ActiveTextDraft = draft with { Color = color };
        }

        ApplyColorToActiveAndPreview(color);
    }

    public void SetSizePreset(
        AnnotationSizePreset preset,
        double activeDpiScale = 1.0,
        PixelRect? selectionBounds = null)
    {
        if (!Enum.IsDefined(preset))
        {
            return;
        }

        if (IsReeditingHistoricalText && ActiveTextDraft is { } historicalDraft)
        {
            float updatedHistoricalFontSize = AnnotationStyleMetrics.GetFontSize(preset, activeDpiScale);
            ActiveTextDraft = historicalDraft with { FontSize = updatedHistoricalFontSize };
            return;
        }

        if (IsHistoricalSelectionActive)
        {
            ApplySizePresetToActiveAndPreview(preset, activeDpiScale, selectionBounds);
            return;
        }

        AnnotationToolGroup group = ActiveToolGroup;
        if (group == AnnotationToolGroup.Select)
        {
            return;
        }

        if (group == AnnotationToolGroup.None)
        {
            _fallbackSizePreset = preset;
            return;
        }

        if (SetToolSizePreset(group, preset))
        {
            _fallbackSizePreset = preset;
        }

        if (group == AnnotationToolGroup.Text)
        {
            _textLogicalFontSize = AnnotationStyleMetrics.GetLogicalFontSize(
                AnnotationStyleMetrics.GetFontSize(preset, 1.0),
                1.0);
        }

        if (ActiveTextDraft is { } draft)
        {
            float updatedFontSize = AnnotationStyleMetrics.GetFontSize(preset, activeDpiScale);
            ActiveTextDraft = draft with { FontSize = updatedFontSize };
        }

        ApplySizePresetToActiveAndPreview(preset, activeDpiScale, selectionBounds);
    }

    private static AnnotationToolStyle SanitizeToolStyle(AnnotationToolGroup group, AnnotationToolStyle style)
    {
        return new AnnotationToolStyle(
            style.Color,
            SanitizeSizePreset(group, style.SizePreset));
    }

    private static AnnotationSizePreset SanitizeSizePreset(AnnotationToolGroup group, AnnotationSizePreset preset)
    {
        return Enum.IsDefined(preset)
            ? preset
            : AnnotationToolStyle.GetDefaultSizePreset(group);
    }
}
