namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注状态机的批量原子提交与单步撤销/重做扩展（供 V1.2 一键智能脱敏等批量马赛克写入场景复用）。
/// </summary>
public sealed partial class AnnotationSessionState
{
    /// <summary>
    /// 以单条原子历史记录（AddBatch）批量追加标注图元：
    /// - 空列表安全返回 0 且不写入撤销栈、不清空重做栈；
    /// - 非空时先固化待提交文字、收口未落定折线并固化活跃标注，再将整批图元追加至已提交列表并压入 1 条 AddBatch 记录；
    /// - 保持当前激活工具（ActiveTool）与各工具独立样式记忆不变。
    /// </summary>
    public int AddCommittedBatch(IReadOnlyList<AnnotationItem>? items)
    {
        if (items is null || items.Count == 0)
        {
            return 0;
        }

        List<AnnotationItem> validItems = new(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is { } item)
            {
                validItems.Add(item);
            }
        }

        if (validItems.Count == 0)
        {
            return 0;
        }

        if (IsEditingText)
        {
            _ = CommitTextEdit();
        }

        FinalizePendingStrokeBeforeTransition();
        _ = CommitActiveAnnotation();

        int startIndex = _committedItems.Count;
        _committedItems.AddRange(validItems);
        _undoStack.Add(AnnotationHistoryEntry.CreateAddBatch(startIndex, validItems));
        _redoStack.Clear();
        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        return validItems.Count;
    }

    private void UndoAddBatch(AnnotationHistoryEntry entry)
    {
        if (entry.BatchItems is { Count: > 0 } batch &&
            entry.Index >= 0 &&
            entry.Index < _committedItems.Count)
        {
            int removeCount = Math.Min(batch.Count, _committedItems.Count - entry.Index);
            _committedItems.RemoveRange(entry.Index, removeCount);
        }

        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
    }

    private void RedoAddBatch(AnnotationHistoryEntry entry)
    {
        if (entry.BatchItems is { Count: > 0 } batch)
        {
            int insertIndex = Math.Clamp(entry.Index, 0, _committedItems.Count);
            _committedItems.InsertRange(insertIndex, batch);
        }

        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
    }

    private void UndoModifyBatch(AnnotationHistoryEntry entry)
    {
        if (entry.ModifiedItems is { Count: > 0 } mods)
        {
            for (int i = 0; i < mods.Count; i++)
            {
                IndexedAnnotationModification m = mods[i];
                if (m.Index >= 0 && m.Index < _committedItems.Count)
                {
                    _committedItems[m.Index] = m.OldItem;
                }
            }
        }

        if (entry.Index >= 0 && entry.Index < _committedItems.Count)
        {
            RestoreActiveStateAfterHistoryChange(entry.Index, _committedItems[entry.Index], allowTask12Coalesce: false);
        }
        else
        {
            _activeAnnotationIndex = -1;
            _isHistoricalSelection = false;
        }
    }

    private void RedoModifyBatch(AnnotationHistoryEntry entry)
    {
        if (entry.ModifiedItems is { Count: > 0 } mods)
        {
            for (int i = 0; i < mods.Count; i++)
            {
                IndexedAnnotationModification m = mods[i];
                if (m.Index >= 0 && m.Index < _committedItems.Count)
                {
                    _committedItems[m.Index] = m.NewItem;
                }
            }
        }

        if (entry.Index >= 0 && entry.Index < _committedItems.Count)
        {
            RestoreActiveStateAfterHistoryChange(entry.Index, _committedItems[entry.Index], allowTask12Coalesce: false);
        }
        else
        {
            _activeAnnotationIndex = -1;
            _isHistoricalSelection = false;
        }
    }
}
