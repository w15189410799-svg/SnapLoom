namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 自动智能脱敏马赛克块的原地命中测试与单块原位撤除扩展（partial class）：
/// - 严格保持 AnnotationEditMath.SupportsActiveEdit 不变，不破坏 SelectTool 跳过马赛克的既有行为；
/// - 单块撤除压入标准 AnnotationHistoryKind.Delete 记录，支持单次 Ctrl+Z 原位恢复单块、再次 Ctrl+Z 回退整批 AddBatch 以及 Ctrl+Y 完整重做。
/// </summary>
public sealed partial class AnnotationSessionState
{
    /// <summary>
    /// 当前已提交标注列表中是否存在至少一个自动智能脱敏生成的马赛克块。
    /// </summary>
    public bool HasAnyAutoRedactedMosaic
    {
        get
        {
            for (int i = _committedItems.Count - 1; i >= 0; i--)
            {
                if (_committedItems[i] is MosaicRectAnnotation { IsAutoRedacted: true } mosaic &&
                    !mosaic.Bounds.IsEmpty)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// 逆序（顶层优先）查找包含指定物理像素点的自动智能脱敏马赛克块索引；跳过手动马赛克，未命中返回 -1。
    /// </summary>
    public int HitTestAutoRedactedMosaicIndex(int physicalX, int physicalY)
    {
        for (int i = _committedItems.Count - 1; i >= 0; i--)
        {
            AnnotationItem item = _committedItems[i];
            if (AnnotationEraserMath.IsEraserItem(item))
            {
                if (AnnotationEraserMath.IsPointCoveredByEraser(item, physicalX, physicalY))
                {
                    return -1;
                }

                continue;
            }

            if (item is MosaicRectAnnotation { IsAutoRedacted: true } mosaic &&
                !mosaic.Bounds.IsEmpty &&
                ContainsPoint(mosaic.Bounds, physicalX, physicalY))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// 原位删除指定索引处的自动智能脱敏马赛克块，并压入 1 条标准 Delete 历史记录（清空重做栈）。
    /// 非自动脱敏块、越界索引或文字编辑中均安全返回 false 且不污染撤销/重做栈。
    /// </summary>
    public bool TryRemoveAutoRedactedMosaicAt(int index)
    {
        if (IsEditingText || index < 0 || index >= _committedItems.Count)
        {
            return false;
        }

        if (_committedItems[index] is not MosaicRectAnnotation { IsAutoRedacted: true } target)
        {
            return false;
        }

        FinalizePendingStrokeBeforeTransition();
        _ = CommitActiveAnnotation();

        // 防御性重检（例如 FinalizePendingStrokeBeforeTransition 若追加了未落地折线不影响原索引，但仍保持边界安全）
        if (index >= _committedItems.Count || !ReferenceEquals(_committedItems[index], target))
        {
            return false;
        }

        _committedItems.RemoveAt(index);
        _undoStack.Add(AnnotationHistoryEntry.CreateDelete(index, target));
        _redoStack.Clear();
        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        return true;
    }
}
