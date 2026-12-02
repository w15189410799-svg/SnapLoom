namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注撤销/重做栈的原子操作类型（新增、原位删除、原位属性/几何修改、批量原子新增、复合原子擦除编辑）。
/// </summary>
internal enum AnnotationHistoryKind
{
    Add,
    Delete,
    Modify,
    AddBatch,
    CompositeEdit,
    ModifyBatch
}

/// <summary>
/// 记录复合原子操作中被移除图元及其操作前的原始 Z-order 索引。
/// </summary>
internal readonly record struct IndexedAnnotationItem(int OriginalIndex, AnnotationItem Item);

/// <summary>
/// 记录批量原位修改操作中单条图元的索引与变更前后快照。
/// </summary>
internal readonly record struct IndexedAnnotationModification(int Index, AnnotationItem OldItem, AnnotationItem NewItem);

/// <summary>
/// 统一操作级历史记录条目：记录精确 Z-order 索引与变更前后不可变图元快照，确保 Undo/Redo 严格原位还原与重做。
/// </summary>
internal readonly record struct AnnotationHistoryEntry(
    AnnotationHistoryKind Kind,
    int Index,
    AnnotationItem? OldItem,
    AnnotationItem? NewItem,
    IReadOnlyList<AnnotationItem>? BatchItems = null,
    IReadOnlyList<IndexedAnnotationItem>? RemovedItems = null,
    IReadOnlyList<IndexedAnnotationModification>? ModifiedItems = null)
{
    public static AnnotationHistoryEntry CreateAdd(int index, AnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new AnnotationHistoryEntry(AnnotationHistoryKind.Add, index, OldItem: null, NewItem: item);
    }

    public static AnnotationHistoryEntry CreateDelete(int index, AnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new AnnotationHistoryEntry(AnnotationHistoryKind.Delete, index, OldItem: item, NewItem: null);
    }

    public static AnnotationHistoryEntry CreateModify(int index, AnnotationItem oldItem, AnnotationItem newItem)
    {
        ArgumentNullException.ThrowIfNull(oldItem);
        ArgumentNullException.ThrowIfNull(newItem);
        return new AnnotationHistoryEntry(AnnotationHistoryKind.Modify, index, OldItem: oldItem, NewItem: newItem);
    }

    public static AnnotationHistoryEntry CreateAddBatch(int startIndex, IReadOnlyList<AnnotationItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            throw new ArgumentException("Batch history entry requires at least one item.", nameof(items));
        }

        AnnotationItem[] snapshot = new AnnotationItem[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            snapshot[i] = items[i] ?? throw new ArgumentException("Batch items cannot contain null.", nameof(items));
        }

        return new AnnotationHistoryEntry(
            AnnotationHistoryKind.AddBatch,
            startIndex,
            OldItem: null,
            NewItem: null,
            BatchItems: Array.AsReadOnly(snapshot));
    }

    public static AnnotationHistoryEntry CreateCompositeEdit(
        IReadOnlyList<IndexedAnnotationItem> removedItems,
        int addedIndex = -1,
        AnnotationItem? addedItem = null)
    {
        ArgumentNullException.ThrowIfNull(removedItems);
        if (removedItems.Count == 0 && addedItem is null)
        {
            throw new ArgumentException("Composite edit requires at least one removed or added item.", nameof(removedItems));
        }

        IndexedAnnotationItem[] sortedRemoved = new IndexedAnnotationItem[removedItems.Count];
        for (int i = 0; i < removedItems.Count; i++)
        {
            IndexedAnnotationItem entry = removedItems[i];
            if (entry.Item is null)
            {
                throw new ArgumentException("Removed items cannot contain null.", nameof(removedItems));
            }

            sortedRemoved[i] = entry;
        }

        Array.Sort(sortedRemoved, static (left, right) => left.OriginalIndex.CompareTo(right.OriginalIndex));

        return new AnnotationHistoryEntry(
            AnnotationHistoryKind.CompositeEdit,
            addedItem is not null ? addedIndex : -1,
            OldItem: null,
            NewItem: addedItem,
            BatchItems: null,
            RemovedItems: Array.AsReadOnly(sortedRemoved));
    }

    public static AnnotationHistoryEntry CreateModifyBatch(
        int activeIndex,
        IReadOnlyList<IndexedAnnotationModification> modifications)
    {
        ArgumentNullException.ThrowIfNull(modifications);
        if (modifications.Count == 0)
        {
            throw new ArgumentException("ModifyBatch history entry requires at least one modification.", nameof(modifications));
        }

        IndexedAnnotationModification[] copy = new IndexedAnnotationModification[modifications.Count];
        for (int i = 0; i < modifications.Count; i++)
        {
            IndexedAnnotationModification m = modifications[i];
            if (m.OldItem is null || m.NewItem is null)
            {
                throw new ArgumentException("ModifyBatch entries cannot contain null items.", nameof(modifications));
            }

            copy[i] = m;
        }

        return new AnnotationHistoryEntry(
            AnnotationHistoryKind.ModifyBatch,
            activeIndex,
            OldItem: null,
            NewItem: null,
            BatchItems: null,
            RemovedItems: null,
            ModifiedItems: Array.AsReadOnly(copy));
    }
}
