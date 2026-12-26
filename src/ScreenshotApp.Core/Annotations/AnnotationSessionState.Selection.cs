using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 选择工具命中测试结果：记录命中的已提交标注原 Z-order 索引、控制点类型与折线顶点索引。
/// </summary>
public readonly record struct AnnotationSelectionHit(
    int Index,
    AnnotationEditHandle Handle,
    int VertexIndex = -1)
{
    public bool IsHit => Index >= 0 && Handle != AnnotationEditHandle.None;

    public static AnnotationSelectionHit None => new(-1, AnnotationEditHandle.None, -1);
}

/// <summary>
/// 标注状态机的独立选择工具（AnnotationTool.Select）逆序 Z-order 单选、直接拖拽与原位保序编辑扩展（partial class）。
/// </summary>
public sealed partial class AnnotationSessionState
{
    /// <summary>
    /// 选择工具两阶段命中测试：
    /// 1) 优先命中当前已选中标注的可见缩放/顶点控制锚点（锚点绘制在最顶层）；
    /// 2) 其次在选区内按已提交列表逆序（顶层优先）检测可编辑矢量标注本体（跳过画笔/记号笔/马赛克/橡皮擦）。
    /// </summary>
    public AnnotationSelectionHit HitTestForSelectTool(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        double dpiScale = 1.0)
    {
        if (ActiveAnnotationIndex is >= 0 and int activeIndex)
        {
            AnnotationItem activeItem = _committedItems[activeIndex];
            if (AnnotationEditMath.SupportsActiveEdit(activeItem) &&
                !AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(_committedItems, activeIndex))
            {
                AnnotationEditHit activeHit = AnnotationEditMath.HitTestDetailed(
                    activeItem,
                    physicalX,
                    physicalY,
                    dpiScale);
                if (activeHit.Handle != AnnotationEditHandle.None &&
                    activeHit.Handle != AnnotationEditHandle.Body &&
                    (activeItem is SpotlightAnnotation ||
                     !AnnotationEraserMath.IsPointCoveredByAnyEraserAbove(_committedItems, activeIndex, physicalX, physicalY)))
                {
                    return new AnnotationSelectionHit(activeIndex, activeHit.Handle, activeHit.VertexIndex);
                }
            }
        }

        if (selectionBounds.IsEmpty || !ContainsPoint(selectionBounds, physicalX, physicalY))
        {
            return AnnotationSelectionHit.None;
        }

        // 命中仲裁优先级：前景可见矢量标注优先于聚光灯亮区（避免画了聚光灯后选不中亮区内的箭头/文字/序号）。
        int firstHitSpotlightIndex = -1;
        bool foregroundBlockedByEraser = false;

        for (int i = _committedItems.Count - 1; i >= 0; i--)
        {
            AnnotationItem candidate = _committedItems[i];
            if (AnnotationEraserMath.IsEraserItem(candidate))
            {
                if (AnnotationEraserMath.IsPointCoveredByEraser(candidate, physicalX, physicalY))
                {
                    foregroundBlockedByEraser = true;
                }

                continue;
            }

            if (candidate is SpotlightAnnotation)
            {
                if (firstHitSpotlightIndex < 0 &&
                    AnnotationEditMath.HitTestBody(candidate, physicalX, physicalY, dpiScale))
                {
                    firstHitSpotlightIndex = i;
                }

                continue;
            }

            if (foregroundBlockedByEraser ||
                !AnnotationEditMath.SupportsActiveEdit(candidate) ||
                AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(_committedItems, i))
            {
                continue;
            }

            if (AnnotationEditMath.HitTestBody(candidate, physicalX, physicalY, dpiScale))
            {
                return new AnnotationSelectionHit(i, AnnotationEditHandle.Body, -1);
            }
        }

        return firstHitSpotlightIndex >= 0
            ? new AnnotationSelectionHit(firstHitSpotlightIndex, AnnotationEditHandle.Body, -1)
            : AnnotationSelectionHit.None;
    }

    /// <summary>
    /// 在选择工具下按逆序 Z-order 单选命中的历史矢量标注；未命中则仅取消当前选中（停留在选择工具待选态，不写入撤销记录）。
    /// </summary>
    public bool TrySelectAnnotationAt(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        double dpiScale = 1.0)
    {
        if (ActiveTool != AnnotationTool.Select || IsEditingText || IsDrawing || selectionBounds.IsEmpty)
        {
            return false;
        }

        if (IsPreviewingTextFontSize)
        {
            _ = CommitPreviewTextFontSize();
        }

        if (IsDraggingActiveHandle)
        {
            EndActiveHandleEdit();
        }

        AnnotationSelectionHit hit = HitTestForSelectTool(physicalX, physicalY, selectionBounds, dpiScale);
        if (!hit.IsHit)
        {
            _ = ClearSelection();
            return false;
        }

        _activeAnnotationIndex = hit.Index;
        _isHistoricalSelection = true;
        return true;
    }

    /// <summary>
    /// 在选择工具下按下左键执行“命中即选中 + 立即进入锚点或主体拖拽”：
    /// 单击不移动松手仅选中且零撤销噪点；按住拖动一次动作完成选中并平移或缩放，松手写入单条原子修改记录。
    /// </summary>
    public bool TrySelectAndBeginDragAt(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        double dpiScale = 1.0,
        double? fontStyleDpiScale = null)
    {
        if (ActiveTool != AnnotationTool.Select || IsEditingText || IsDrawing || selectionBounds.IsEmpty)
        {
            return false;
        }

        if (IsPreviewingTextFontSize)
        {
            _ = CommitPreviewTextFontSize();
        }

        if (IsDraggingActiveHandle)
        {
            EndActiveHandleEdit();
        }

        AnnotationSelectionHit hit = HitTestForSelectTool(physicalX, physicalY, selectionBounds, dpiScale);
        if (!hit.IsHit)
        {
            _ = ClearSelection();
            return false;
        }

        _activeAnnotationIndex = hit.Index;
        _isHistoricalSelection = true;
        int dragStartThreshold = hit.Handle == AnnotationEditHandle.Body
            ? AnnotationEditMath.GetSelectDragThresholdPixels(dpiScale)
            : 0;
        BeginHandleEditInternal(
            hit.Index,
            hit.Handle,
            hit.VertexIndex,
            physicalX,
            physicalY,
            dragStartThreshold,
            fontStyleDpiScale ?? dpiScale);
        return true;
    }

    /// <summary>
    /// 取消当前选中编辑态并停留在当前工具（选择工具下进入待选态），绝不写入无效撤销记录。
    /// </summary>
    public bool ClearSelection()
    {
        return CommitActiveAnnotation();
    }

    /// <summary>
    /// 按原 Z-order 索引直接选中可编辑历史标注（供选择工具双击重编文字等精确命中场景复用）。
    /// </summary>
    public bool TrySelectAnnotationByIndex(int index)
    {
        if (ActiveTool != AnnotationTool.Select ||
            IsEditingText ||
            IsDrawing ||
            index < 0 ||
            index >= _committedItems.Count ||
            !AnnotationEditMath.SupportsActiveEdit(_committedItems[index]) ||
            AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(_committedItems, index))
        {
            return false;
        }

        if (IsPreviewingTextFontSize)
        {
            _ = CommitPreviewTextFontSize();
        }

        if (IsDraggingActiveHandle)
        {
            EndActiveHandleEdit();
        }

        _activeAnnotationIndex = index;
        _isHistoricalSelection = true;
        return true;
    }

    private bool CanCoalesceIntoLastAdd(int index)
    {
        return _undoStack.Count > 0 &&
               _undoStack[^1].Kind == AnnotationHistoryKind.Add &&
               _undoStack[^1].Index == index;
    }

    private void RestoreActiveStateAfterHistoryChange(int index, AnnotationItem item, bool allowTask12Coalesce)
    {
        if (ActiveTool == AnnotationTool.Select)
        {
            if (AnnotationEditMath.SupportsActiveEdit(item) &&
                !AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(_committedItems, index))
            {
                _activeAnnotationIndex = index;
                _isHistoricalSelection = true;
            }
            else
            {
                _activeAnnotationIndex = -1;
                _isHistoricalSelection = false;
            }

            return;
        }

        if (allowTask12Coalesce &&
            index == _committedItems.Count - 1 &&
            MatchesCurrentEditableToolState(item) &&
            CanCoalesceIntoLastAdd(index))
        {
            _activeAnnotationIndex = index;
            _isHistoricalSelection = false;
            return;
        }

        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }
}
