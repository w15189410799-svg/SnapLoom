using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注状态机的文字自由字号与字体一等公民状态管理（partial class）：
/// 完整覆盖新建草稿、双击重编历史文字、Select 选中已有文字（含越界钳位与撤销）与空闲默认记忆 4 种状态。
/// </summary>
public sealed partial class AnnotationSessionState
{
    private float _textLogicalFontSize = AnnotationStyleMetrics.DefaultLogicalFontSize;
    private string _textFontFamily = AnnotationStyleMetrics.DefaultTextFontFamily;

    public float CurrentTextLogicalFontSize => _textLogicalFontSize;

    public string CurrentTextFontFamily => _textFontFamily;

    public void ApplyTextStylePreferences(float logicalFontSize, string? fontFamily)
    {
        _textLogicalFontSize = AnnotationStyleMetrics.ClampLogicalFontSize(logicalFontSize);
        _textFontFamily = AnnotationStyleMetrics.NormalizeFontFamily(fontFamily);
    }

    public float GetDisplayTextLogicalFontSize(double activeDpiScale = 1.0)
    {
        if (ActiveTextDraft is { } draft)
        {
            return AnnotationStyleMetrics.GetLogicalFontSize(draft.FontSize, activeDpiScale);
        }

        if (ActiveAnnotation is TextAnnotation text)
        {
            return AnnotationStyleMetrics.GetLogicalFontSize(text.FontSize, activeDpiScale);
        }

        return _textLogicalFontSize;
    }

    public string GetDisplayTextFontFamily()
    {
        if (ActiveTextDraft is { } draft)
        {
            return AnnotationStyleMetrics.NormalizeFontFamily(draft.FontFamily);
        }

        if (ActiveAnnotation is TextAnnotation text)
        {
            return AnnotationStyleMetrics.NormalizeFontFamily(text.FontFamily);
        }

        return _textFontFamily;
    }

    public void SetTextFontSize(
        float logicalFontSize,
        double activeDpiScale = 1.0,
        PixelRect? selectionBounds = null)
    {
        float clampedLogical = AnnotationStyleMetrics.ClampLogicalFontSize(logicalFontSize);
        float physicalSize = AnnotationStyleMetrics.GetPhysicalFontSize(clampedLogical, activeDpiScale);

        if (IsReeditingHistoricalText && ActiveTextDraft is { } historicalDraft)
        {
            ActiveTextDraft = historicalDraft with { FontSize = physicalSize };
            return;
        }

        if (IsHistoricalSelectionActive)
        {
            ApplyTextFontSizeToActive(physicalSize, selectionBounds);
            return;
        }

        if (ActiveToolGroup == AnnotationToolGroup.Select)
        {
            return;
        }

        _textLogicalFontSize = clampedLogical;

        if (ActiveTextDraft is { } draft)
        {
            ActiveTextDraft = draft with { FontSize = physicalSize };
        }

        ApplyTextFontSizeToActive(physicalSize, selectionBounds);
    }

    public void SetTextFontFamily(string? fontFamily, PixelRect? selectionBounds = null)
    {
        string normalizedFamily = AnnotationStyleMetrics.NormalizeFontFamily(fontFamily);

        if (IsReeditingHistoricalText && ActiveTextDraft is { } historicalDraft)
        {
            ActiveTextDraft = historicalDraft with { FontFamily = normalizedFamily };
            return;
        }

        if (IsHistoricalSelectionActive)
        {
            ApplyTextFontFamilyToActive(normalizedFamily, selectionBounds);
            return;
        }

        if (ActiveToolGroup == AnnotationToolGroup.Select)
        {
            return;
        }

        _textFontFamily = normalizedFamily;

        if (ActiveTextDraft is { } draft)
        {
            ActiveTextDraft = draft with { FontFamily = normalizedFamily };
        }

        ApplyTextFontFamilyToActive(normalizedFamily, selectionBounds);
    }

    private void ApplyTextFontSizeToActive(float physicalFontSize, PixelRect? selectionBounds)
    {
        _ = CommitDiscreteActiveEdit(active =>
        {
            if (active is not TextAnnotation text)
            {
                return null;
            }

            TextAnnotation resized = text with { FontSize = physicalFontSize };
            if (selectionBounds is { IsEmpty: false } bounds)
            {
                PixelPoint clampedAnchor = AnnotationTextMetrics.ClampTextAnchor(resized, bounds);
                resized = resized with { Anchor = clampedAnchor };
            }

            return resized;
        });
    }

    private void ApplyTextFontFamilyToActive(string normalizedFontFamily, PixelRect? selectionBounds)
    {
        _ = CommitDiscreteActiveEdit(active =>
        {
            if (active is not TextAnnotation text)
            {
                return null;
            }

            TextAnnotation updated = text with { FontFamily = normalizedFontFamily };
            if (selectionBounds is { IsEmpty: false } bounds)
            {
                PixelPoint clampedAnchor = AnnotationTextMetrics.ClampTextAnchor(updated, bounds);
                updated = updated with { Anchor = clampedAnchor };
            }

            return updated;
        });
    }
}
