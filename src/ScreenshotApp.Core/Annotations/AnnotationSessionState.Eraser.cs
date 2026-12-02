using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注状态机的橡皮擦全擦净原子清理、对象整擦实时手势与复合原子撤销/重做扩展（partial class）。
/// </summary>
public sealed partial class AnnotationSessionState
{
    private readonly List<int> _objectEraserOriginalIndices = [];
    private readonly List<IndexedAnnotationItem> _objectEraserPendingRemovals = [];
    private bool _isObjectErasing;
    private PixelPoint _lastObjectEraserPoint;
    private double _objectEraserDpiScale = 1.0;

    public bool IsObjectErasing => _isObjectErasing;

    /// <summary>
    /// 在对象整擦模式下探测当前光标位置是否存在可被整条擦除的可见标注图元（用于悬停光标反馈）。
    /// </summary>
    public int HitTestObjectEraserCandidate(int physicalX, int physicalY, double dpiScale = 1.0)
    {
        return AnnotationEraserMath.HitTestAnyAnnotationForObjectEraser(
            _committedItems,
            physicalX,
            physicalY,
            dpiScale);
    }

    private bool BeginObjectEraserStroke(PixelPoint clamped, double dpiScale)
    {
        _objectEraserOriginalIndices.Clear();
        _objectEraserPendingRemovals.Clear();
        for (int i = 0; i < _committedItems.Count; i++)
        {
            _objectEraserOriginalIndices.Add(i);
        }

        _isObjectErasing = true;
        _objectEraserDpiScale = dpiScale;
        _lastObjectEraserPoint = clamped;
        _ = TryRemoveSingleItemAtForObjectEraser(clamped.X, clamped.Y);
        return true;
    }

    private bool UpdateObjectEraserStroke(PixelPoint clamped)
    {
        if (!_isObjectErasing || clamped == _lastObjectEraserPoint)
        {
            return false;
        }

        PixelPoint start = _lastObjectEraserPoint;
        _lastObjectEraserPoint = clamped;

        float dx = clamped.X - start.X;
        float dy = clamped.Y - start.Y;
        float dist = MathF.Sqrt((dx * dx) + (dy * dy));
        int steps = Math.Clamp((int)MathF.Ceiling(dist / 4f), 1, 200);

        bool erasedAny = false;
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            int px = (int)MathF.Round(start.X + (dx * t));
            int py = (int)MathF.Round(start.Y + (dy * t));
            if (TryRemoveSingleItemAtForObjectEraser(px, py))
            {
                erasedAny = true;
            }
        }

        return erasedAny;
    }

    private bool CommitObjectEraserStroke()
    {
        if (!_isObjectErasing)
        {
            return false;
        }

        _isObjectErasing = false;
        _objectEraserOriginalIndices.Clear();

        if (_objectEraserPendingRemovals.Count == 0)
        {
            return false;
        }

        AnnotationHistoryEntry entry = AnnotationHistoryEntry.CreateCompositeEdit(
            _objectEraserPendingRemovals,
            addedIndex: -1,
            addedItem: null);
        _objectEraserPendingRemovals.Clear();

        _undoStack.Add(entry);
        _redoStack.Clear();
        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        SyncNextStepNumberAfterHistoryChange(entry);
        return true;
    }

    private void CancelObjectEraserStroke()
    {
        if (!_isObjectErasing)
        {
            return;
        }

        _isObjectErasing = false;
        _objectEraserOriginalIndices.Clear();

        if (_objectEraserPendingRemovals.Count == 0)
        {
            return;
        }

        _objectEraserPendingRemovals.Sort(static (left, right) => left.OriginalIndex.CompareTo(right.OriginalIndex));
        for (int i = 0; i < _objectEraserPendingRemovals.Count; i++)
        {
            IndexedAnnotationItem item = _objectEraserPendingRemovals[i];
            int insertIndex = Math.Clamp(item.OriginalIndex, 0, _committedItems.Count);
            _committedItems.Insert(insertIndex, item.Item);
        }

        _objectEraserPendingRemovals.Clear();
    }

    private void DiscardObjectEraserState()
    {
        _isObjectErasing = false;
        _objectEraserOriginalIndices.Clear();
        _objectEraserPendingRemovals.Clear();
    }

    private bool TryRemoveSingleItemAtForObjectEraser(int physicalX, int physicalY)
    {
        int hitIndex = AnnotationEraserMath.HitTestAnyAnnotationForObjectEraser(
            _committedItems,
            physicalX,
            physicalY,
            _objectEraserDpiScale);
        if (hitIndex < 0 || hitIndex >= _committedItems.Count)
        {
            return false;
        }

        int originalIndex = hitIndex < _objectEraserOriginalIndices.Count
            ? _objectEraserOriginalIndices[hitIndex]
            : hitIndex;
        AnnotationItem removed = _committedItems[hitIndex];
        _committedItems.RemoveAt(hitIndex);
        if (hitIndex < _objectEraserOriginalIndices.Count)
        {
            _objectEraserOriginalIndices.RemoveAt(hitIndex);
        }

        _objectEraserPendingRemovals.Add(new IndexedAnnotationItem(originalIndex, removed));
        return true;
    }

    private void CommitMaskEraserWithFullEraseCleanup(AnnotationItem eraserItem)
    {
        List<IndexedAnnotationItem> fullyErased = [];
        List<AnnotationItem> erasersAbove = [];

        for (int i = 0; i < _committedItems.Count; i++)
        {
            AnnotationItem candidate = _committedItems[i];
            if (!AnnotationEditMath.SupportsActiveEdit(candidate))
            {
                continue;
            }

            erasersAbove.Clear();
            for (int j = i + 1; j < _committedItems.Count; j++)
            {
                if (AnnotationEraserMath.IsEraserItem(_committedItems[j]))
                {
                    erasersAbove.Add(_committedItems[j]);
                }
            }

            erasersAbove.Add(eraserItem);
            if (AnnotationEraserMath.IsEditableItemFullyErased(candidate, erasersAbove))
            {
                fullyErased.Add(new IndexedAnnotationItem(i, candidate));
            }
        }

        if (fullyErased.Count == 0)
        {
            PushCommitted(eraserItem);
            return;
        }

        HashSet<int> removedIndexSet = new(fullyErased.Count);
        for (int i = 0; i < fullyErased.Count; i++)
        {
            _ = removedIndexSet.Add(fullyErased[i].OriginalIndex);
        }

        PixelRect eraserBounds = AnnotationEraserMath.GetAnnotationBoundingBox(eraserItem);
        bool hasOtherAffectedItemBelow = false;
        for (int i = 0; i < _committedItems.Count; i++)
        {
            if (removedIndexSet.Contains(i) ||
                AnnotationEraserMath.IsEraserItem(_committedItems[i]) ||
                _committedItems[i] is SpotlightAnnotation)
            {
                continue;
            }

            PixelRect itemBounds = AnnotationEraserMath.GetAnnotationBoundingBox(_committedItems[i]);
            if (AnnotationEraserMath.BoundsIntersect(itemBounds, eraserBounds))
            {
                hasOtherAffectedItemBelow = true;
                break;
            }
        }

        for (int i = fullyErased.Count - 1; i >= 0; i--)
        {
            _committedItems.RemoveAt(fullyErased[i].OriginalIndex);
        }

        AnnotationHistoryEntry compositeEntry;
        if (hasOtherAffectedItemBelow)
        {
            int addedIndex = _committedItems.Count;
            _committedItems.Add(eraserItem);
            compositeEntry = AnnotationHistoryEntry.CreateCompositeEdit(fullyErased, addedIndex, eraserItem);
        }
        else
        {
            compositeEntry = AnnotationHistoryEntry.CreateCompositeEdit(fullyErased, addedIndex: -1, addedItem: null);
        }

        _undoStack.Add(compositeEntry);
        _redoStack.Clear();
        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        SyncNextStepNumberAfterHistoryChange(compositeEntry);
    }

    private void UndoCompositeEdit(AnnotationHistoryEntry entry)
    {
        if (entry.NewItem is not null &&
            entry.Index >= 0 &&
            entry.Index < _committedItems.Count)
        {
            _committedItems.RemoveAt(entry.Index);
        }

        if (entry.RemovedItems is { Count: > 0 } removed)
        {
            for (int i = 0; i < removed.Count; i++)
            {
                int insertIndex = Math.Clamp(removed[i].OriginalIndex, 0, _committedItems.Count);
                _committedItems.Insert(insertIndex, removed[i].Item);
            }
        }

        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
    }

    private void RedoCompositeEdit(AnnotationHistoryEntry entry)
    {
        if (entry.RemovedItems is { Count: > 0 } removed)
        {
            for (int i = removed.Count - 1; i >= 0; i--)
            {
                int removeIndex = removed[i].OriginalIndex;
                if (removeIndex >= 0 && removeIndex < _committedItems.Count)
                {
                    _committedItems.RemoveAt(removeIndex);
                }
            }
        }

        if (entry.NewItem is { } added)
        {
            int insertIndex = Math.Clamp(entry.Index, 0, _committedItems.Count);
            _committedItems.Insert(insertIndex, added);
        }

        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
    }
}
