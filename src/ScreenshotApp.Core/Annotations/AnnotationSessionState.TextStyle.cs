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
    private TextAnnotation? _continuousTextFontSizeInitial;
    private int _continuousTextFontSizeTargetIndex = -1;
    private bool _isContinuousTextFontSizeActive;

    public float CurrentTextLogicalFontSize => _textLogicalFontSize;

    public string CurrentTextFontFamily => _textFontFamily;

    public bool IsPreviewingTextFontSize => _isContinuousTextFontSizeActive;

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

    /// <summary>
    /// 连续滑块拖拽预览字号：实时更新内存态/草稿/活跃文字（基于起始锚点计算防漂移），绝不逐像素入 Undo 栈。
    /// 拖拽结束或弹层关闭时调用 <see cref="CommitPreviewTextFontSize"/> 一次性合并提交单条修改记录。
    /// </summary>
    public void PreviewTextFontSize(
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
            PreviewActiveTextFontSize(physicalSize, selectionBounds);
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

        PreviewActiveTextFontSize(physicalSize, selectionBounds);
    }

    /// <summary>
    /// 结束连续字号预览并将活跃文字标注的变化一次性合并写入单条 Undo 记录；若回到初始值则不产生多余撤销项。
    /// </summary>
    public bool CommitPreviewTextFontSize()
    {
        if (!_isContinuousTextFontSizeActive)
        {
            return false;
        }

        int targetIndex = _continuousTextFontSizeTargetIndex;
        TextAnnotation? initial = _continuousTextFontSizeInitial;
        ClearContinuousTextFontSizePreviewState();

        if (initial is null ||
            targetIndex < 0 ||
            targetIndex >= _committedItems.Count ||
            targetIndex != ActiveAnnotationIndex)
        {
            return false;
        }

        AnnotationItem current = _committedItems[targetIndex];
        if (Equals(current, initial))
        {
            return false;
        }

        if (_isHistoricalSelection || !CanCoalesceIntoLastAdd(targetIndex))
        {
            _undoStack.Add(AnnotationHistoryEntry.CreateModify(targetIndex, initial, current));
        }
        else
        {
            _undoStack[^1] = AnnotationHistoryEntry.CreateAdd(targetIndex, current);
        }

        _redoStack.Clear();
        ClearSelectionIfActiveTouchedByEraserAbove();
        return true;
    }

    /// <summary>
    /// 取消进行中的连续字号预览并将活跃文字标注复原到预览开始前的快照。
    /// </summary>
    public void CancelContinuousTextFontSizePreview()
    {
        if (!_isContinuousTextFontSizeActive)
        {
            return;
        }

        int targetIndex = _continuousTextFontSizeTargetIndex;
        TextAnnotation? initial = _continuousTextFontSizeInitial;
        ClearContinuousTextFontSizePreviewState();

        if (initial is not null && targetIndex >= 0 && targetIndex < _committedItems.Count)
        {
            _committedItems[targetIndex] = initial;
        }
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

    private void PreviewActiveTextFontSize(float physicalFontSize, PixelRect? selectionBounds)
    {
        if (IsDraggingActiveHandle)
        {
            EndActiveHandleEdit();
        }

        int activeIndex = ActiveAnnotationIndex;
        if (activeIndex < 0 || _committedItems[activeIndex] is not TextAnnotation currentText)
        {
            ClearContinuousTextFontSizePreviewState();
            return;
        }

        if (!_isContinuousTextFontSizeActive ||
            _continuousTextFontSizeTargetIndex != activeIndex ||
            _continuousTextFontSizeInitial is null)
        {
            _isContinuousTextFontSizeActive = true;
            _continuousTextFontSizeTargetIndex = activeIndex;
            _continuousTextFontSizeInitial = currentText;
        }

        if (MathF.Abs(physicalFontSize - _continuousTextFontSizeInitial.FontSize) < 0.01f)
        {
            _committedItems[activeIndex] = _continuousTextFontSizeInitial;
            return;
        }

        TextAnnotation resized = _continuousTextFontSizeInitial with { FontSize = physicalFontSize };
        if (selectionBounds is { IsEmpty: false } bounds)
        {
            PixelPoint clampedAnchor = AnnotationTextMetrics.ClampTextAnchor(resized, bounds);
            resized = resized with { Anchor = clampedAnchor };
        }

        _committedItems[activeIndex] = resized;
    }

    private void ClearContinuousTextFontSizePreviewState()
    {
        _isContinuousTextFontSizeActive = false;
        _continuousTextFontSizeTargetIndex = -1;
        _continuousTextFontSizeInitial = null;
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
