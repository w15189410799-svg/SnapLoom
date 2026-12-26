using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 左键抬起时的笔画收口结果：区分正常提交、过短取消，以及线条工具短单击进入单点待落终点态。
/// </summary>
public enum StrokeReleaseResult
{
    None,
    Committed,
    Cancelled,
    EnteredClickPlacement
}

/// <summary>
/// 标注状态机的单点定位绘制（#10）与活跃矢量标注二次编辑（#5）扩展（partial class）。
/// </summary>
public sealed partial class AnnotationSessionState
{
    private bool _strokeExceededDragThreshold;
    private int _activeAnnotationIndex = -1;
    private bool _isHistoricalSelection;
    private AnnotationEditHandle _activeEditHandle = AnnotationEditHandle.None;
    private int _activeEditVertexIndex = -1;
    private PixelPoint _editDragStart;
    private PixelPoint _editLastUnclampedCursor;
    private AnnotationItem? _editInitialItem;
    private PixelRect _editInitialTextBounds;
    private double _editStyleDpiScale = 1.0;
    private int _editDragStartThresholdPixels;
    private bool _hasMovedDuringHandleEdit;
    private TextAnnotation? _reeditBackupText;
    private int _reeditTargetIndex = -1;
    private bool _reeditWasHistorical;

    public bool IsClickPlacingLine { get; private set; }

    public int ActiveAnnotationIndex =>
        _activeAnnotationIndex >= 0 && _activeAnnotationIndex < _committedItems.Count
            ? _activeAnnotationIndex
            : -1;

    public AnnotationItem? ActiveAnnotation =>
        ActiveAnnotationIndex is >= 0 and int idx ? _committedItems[idx] : null;

    public bool HasActiveAnnotation => ActiveAnnotation is not null;

    public bool IsHistoricalSelectionActive => _isHistoricalSelection && HasActiveAnnotation;

    public bool IsSelectToolActive => ActiveTool == AnnotationTool.Select;

    public bool IsDraggingActiveHandle => _activeEditHandle != AnnotationEditHandle.None && _editInitialItem is not null;

    public AnnotationEditHandle ActiveEditHandle => _activeEditHandle;

    public int ActiveEditVertexIndex => _activeEditVertexIndex;

    public bool IsReeditingActiveText => _reeditBackupText is not null && IsEditingText;

    public bool IsReeditingHistoricalText => _reeditWasHistorical && IsReeditingActiveText;

    public int HiddenReeditTextIndex => IsReeditingActiveText ? _reeditTargetIndex : -1;

    public StrokeReleaseResult CompleteOrEnterClickPlacement(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        bool lockAngle = false)
    {
        if (!IsDrawing || selectionBounds.IsEmpty)
        {
            return StrokeReleaseResult.None;
        }

        if (IsClickPlacingLine)
        {
            return FinishClickPlacingPolylineAtPoint(physicalX, physicalY, selectionBounds, lockAngle)
                ? StrokeReleaseResult.Committed
                : StrokeReleaseResult.Cancelled;
        }

        _ = UpdateStroke(physicalX, physicalY, selectionBounds, lockAngle);

        if (InProgressItem is PolylineAnnotation && !_strokeExceededDragThreshold)
        {
            EnterClickPlacingPolyline(physicalX, physicalY, selectionBounds, lockAngle);
            return StrokeReleaseResult.EnteredClickPlacement;
        }

        return CommitStroke() ? StrokeReleaseResult.Committed : StrokeReleaseResult.Cancelled;
    }

    public bool CompleteClickPlacement(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        bool lockAngle = false)
    {
        return FinishClickPlacingPolylineAtPoint(physicalX, physicalY, selectionBounds, lockAngle);
    }

    public AnnotationEditHandle HitTestActiveAnnotation(int physicalX, int physicalY, double dpiScale = 1.0)
    {
        return HitTestActiveAnnotationDetailed(physicalX, physicalY, dpiScale).Handle;
    }

    public AnnotationEditHit HitTestActiveAnnotationDetailed(int physicalX, int physicalY, double dpiScale = 1.0)
    {
        return ActiveAnnotation is { } active
            ? AnnotationEditMath.HitTestDetailed(active, physicalX, physicalY, dpiScale)
            : AnnotationEditHit.None;
    }

    public bool CommitActiveAnnotation()
    {
        if (IsPreviewingTextFontSize)
        {
            _ = CommitPreviewTextFontSize();
        }

        if (IsDraggingActiveHandle)
        {
            EndActiveHandleEdit();
        }

        if (_activeAnnotationIndex < 0)
        {
            _isHistoricalSelection = false;
            return false;
        }

        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        return true;
    }

    public bool DeleteActiveAnnotation()
    {
        if (IsEditingText || ActiveAnnotationIndex is not (>= 0 and int index))
        {
            return false;
        }

        CancelActiveHandleEdit();
        ClearContinuousTextFontSizePreviewState();
        AnnotationItem removed = _committedItems[index];
        _committedItems.RemoveAt(index);
        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        _undoStack.Add(AnnotationHistoryEntry.CreateDelete(index, removed));
        _redoStack.Clear();
        if (removed is StepAnnotation)
        {
            SyncNextStepNumberFromCommittedItems();
        }

        return true;
    }

    public bool TryBeginActiveHandleEdit(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        double dpiScale = 1.0,
        double? fontStyleDpiScale = null)
    {
        if (selectionBounds.IsEmpty ||
            IsEditingText ||
            IsDrawing ||
            ActiveAnnotationIndex is not (>= 0 and int activeIndex))
        {
            return false;
        }

        if (IsPreviewingTextFontSize)
        {
            _ = CommitPreviewTextFontSize();
        }

        AnnotationItem active = _committedItems[activeIndex];
        AnnotationEditHit hit = AnnotationEditMath.HitTestDetailed(active, physicalX, physicalY, dpiScale);
        if (hit.Handle == AnnotationEditHandle.None ||
            (active is not SpotlightAnnotation &&
             AnnotationEraserMath.IsPointCoveredByAnyEraserAbove(_committedItems, activeIndex, physicalX, physicalY)))
        {
            return false;
        }

        int dragStartThreshold = ActiveTool == AnnotationTool.Select && hit.Handle == AnnotationEditHandle.Body
            ? AnnotationEditMath.GetSelectDragThresholdPixels(dpiScale)
            : 0;
        BeginHandleEditInternal(
            activeIndex,
            hit.Handle,
            hit.VertexIndex,
            physicalX,
            physicalY,
            dragStartThreshold,
            fontStyleDpiScale ?? dpiScale);
        return true;
    }

    private void BeginHandleEditInternal(
        int targetIndex,
        AnnotationEditHandle handle,
        int vertexIndex,
        int physicalX,
        int physicalY,
        int dragStartThresholdPixels = 0,
        double styleDpiScale = 1.0)
    {
        _activeEditHandle = handle;
        _activeEditVertexIndex = vertexIndex;
        _editDragStart = new PixelPoint(physicalX, physicalY);
        _editLastUnclampedCursor = new PixelPoint(physicalX, physicalY);
        _editInitialItem = _committedItems[targetIndex];
        _editInitialTextBounds = _editInitialItem is TextAnnotation initialText
            ? AnnotationTextMetrics.MeasureTextBounds(initialText)
            : PixelRect.Empty;
        _editStyleDpiScale = double.IsFinite(styleDpiScale) && styleDpiScale > 0d ? styleDpiScale : 1.0;
        _editDragStartThresholdPixels = Math.Max(0, dragStartThresholdPixels);
        _hasMovedDuringHandleEdit = false;
    }

    public bool UpdateActiveHandleEdit(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        bool lockConstraint = false)
    {
        if (!IsDraggingActiveHandle || selectionBounds.IsEmpty || _editInitialItem is null)
        {
            return false;
        }

        if (!_hasMovedDuringHandleEdit)
        {
            long dx = (long)physicalX - _editDragStart.X;
            long dy = (long)physicalY - _editDragStart.Y;
            if (dx == 0 && dy == 0)
            {
                return false;
            }

            if (_editDragStartThresholdPixels > 0)
            {
                long thresholdSq = (long)_editDragStartThresholdPixels * _editDragStartThresholdPixels;
                if (((dx * dx) + (dy * dy)) < thresholdSq)
                {
                    return false;
                }
            }

            _hasMovedDuringHandleEdit = true;
        }

        _editLastUnclampedCursor = new PixelPoint(physicalX, physicalY);
        return ApplyHandleEdit(_editLastUnclampedCursor, selectionBounds, lockConstraint);
    }

    public bool UpdateActiveHandleConstraint(PixelRect selectionBounds, bool lockConstraint)
    {
        if (!IsDraggingActiveHandle || !_hasMovedDuringHandleEdit || selectionBounds.IsEmpty || _editInitialItem is null)
        {
            return false;
        }

        return ApplyHandleEdit(_editLastUnclampedCursor, selectionBounds, lockConstraint);
    }

    public void EndActiveHandleEdit()
    {
        if (!IsDraggingActiveHandle)
        {
            return;
        }

        int activeIndex = ActiveAnnotationIndex;
        AnnotationItem? initial = _editInitialItem;
        AnnotationItem? current = activeIndex >= 0 ? _committedItems[activeIndex] : null;
        ClearHandleDragState();

        if (activeIndex < 0 || initial is null || current is null)
        {
            return;
        }

        if (!IsEditedItemValid(current))
        {
            _committedItems[activeIndex] = initial;
            return;
        }

        if (Equals(current, initial))
        {
            return;
        }

        if (_isHistoricalSelection || !CanCoalesceIntoLastAdd(activeIndex))
        {
            _undoStack.Add(AnnotationHistoryEntry.CreateModify(activeIndex, initial, current));
        }
        else
        {
            _undoStack[^1] = AnnotationHistoryEntry.CreateAdd(activeIndex, current);
        }

        _redoStack.Clear();
        ClearSelectionIfActiveTouchedByEraserAbove();
    }

    public void CancelActiveHandleEdit()
    {
        if (!IsDraggingActiveHandle)
        {
            return;
        }

        int activeIndex = ActiveAnnotationIndex;
        AnnotationItem? initial = _editInitialItem;
        ClearHandleDragState();

        if (initial is not null && activeIndex >= 0)
        {
            _committedItems[activeIndex] = initial;
        }
    }

    public bool BeginReeditActiveText()
    {
        if (IsEditingText || IsDrawing)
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

        int targetIndex = ActiveAnnotationIndex;
        if (targetIndex < 0 || _committedItems[targetIndex] is not TextAnnotation activeText)
        {
            return false;
        }

        _reeditTargetIndex = targetIndex;
        _reeditWasHistorical = _isHistoricalSelection;
        _reeditBackupText = activeText;
        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        TextDraftGeneration++;
        ActiveTextDraft = new TextAnnotationDraft(
            activeText.Anchor,
            activeText.Text,
            activeText.Color,
            activeText.FontSize,
            activeText.FontFamily);
        return true;
    }

    private bool ApplyHandleEdit(PixelPoint rawCursor, PixelRect selectionBounds, bool lockConstraint)
    {
        if (_editInitialItem is null || !HasActiveAnnotation)
        {
            return false;
        }

        int dx = rawCursor.X - _editDragStart.X;
        int dy = rawCursor.Y - _editDragStart.Y;
        AnnotationItem updated;

        switch (_editInitialItem)
        {
            case ShapeAnnotation initialShape:
                PixelRect nextBounds = _activeEditHandle == AnnotationEditHandle.Body
                    ? AnnotationEditMath.TranslateRectClamped(initialShape.Bounds, dx, dy, selectionBounds)
                    : AnnotationEditMath.ResizeShapeBounds(initialShape.Bounds, _activeEditHandle, rawCursor, selectionBounds, lockConstraint);
                updated = initialShape with { Bounds = nextBounds };
                break;

            case PolylineAnnotation initialPolyline:
                PixelPoint[] nextPoints = _activeEditHandle == AnnotationEditHandle.Body
                    ? AnnotationPolylineMath.TranslatePolylineClamped(
                        initialPolyline.Points,
                        dx,
                        dy,
                        selectionBounds)
                    : AnnotationPolylineMath.UpdatePolylineVertex(
                        initialPolyline.Points,
                        _activeEditVertexIndex,
                        rawCursor,
                        selectionBounds,
                        lockConstraint);
                updated = initialPolyline with { Points = nextPoints };
                break;

            case TextAnnotation initialText:
                if (AnnotationEditMath.IsTextCornerHandle(_activeEditHandle))
                {
                    updated = AnnotationEditMath.ResizeTextByCornerHandle(
                        initialText,
                        _editInitialTextBounds,
                        _activeEditHandle,
                        _editDragStart,
                        rawCursor,
                        selectionBounds,
                        _editStyleDpiScale);
                }
                else
                {
                    PixelPoint nextAnchor = AnnotationEditMath.TranslateTextAnchorClamped(
                        initialText,
                        dx,
                        dy,
                        selectionBounds);
                    updated = initialText with { Anchor = nextAnchor };
                }

                break;

            default:
                if (TryApplyLoupeHandleEdit(_editInitialItem, rawCursor, dx, dy, selectionBounds, out AnnotationItem? loupeUpdated) &&
                    loupeUpdated is not null)
                {
                    updated = loupeUpdated;
                    break;
                }

                if (!TryApplyExplainerHandleEdit(_editInitialItem, rawCursor, dx, dy, selectionBounds, lockConstraint, out AnnotationItem? explainerUpdated) ||
                    explainerUpdated is null)
                {
                    return false;
                }

                updated = explainerUpdated;
                break;
        }

        if (Equals(updated, ActiveAnnotation))
        {
            return false;
        }

        int activeIndex = ActiveAnnotationIndex;
        if (activeIndex < 0)
        {
            return false;
        }

        _committedItems[activeIndex] = updated;
        return true;
    }

    private bool CommitDiscreteActiveEdit(Func<AnnotationItem, AnnotationItem?> transform)
    {
        if (IsPreviewingTextFontSize)
        {
            _ = CommitPreviewTextFontSize();
        }

        if (IsDraggingActiveHandle)
        {
            EndActiveHandleEdit();
        }

        int activeIndex = ActiveAnnotationIndex;
        if (activeIndex < 0)
        {
            return false;
        }

        AnnotationItem before = _committedItems[activeIndex];
        AnnotationItem? updated = transform(before);
        if (updated is null || Equals(before, updated))
        {
            return false;
        }

        _committedItems[activeIndex] = updated;
        if (_isHistoricalSelection || !CanCoalesceIntoLastAdd(activeIndex))
        {
            _undoStack.Add(AnnotationHistoryEntry.CreateModify(activeIndex, before, updated));
        }
        else
        {
            _undoStack[^1] = AnnotationHistoryEntry.CreateAdd(activeIndex, updated);
        }

        _redoStack.Clear();
        ClearSelectionIfActiveTouchedByEraserAbove();
        return true;
    }

    private void ClearSelectionIfActiveTouchedByEraserAbove()
    {
        int activeIndex = ActiveAnnotationIndex;
        if (activeIndex >= 0 &&
            AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(_committedItems, activeIndex))
        {
            _activeAnnotationIndex = -1;
            _isHistoricalSelection = false;
        }
    }

    private void ApplyColorToActiveAndPreview(AnnotationColor color)
    {
        if (IsClickPlacingLine && InProgressItem is PolylineAnnotation previewPolyline)
        {
            InProgressItem = previewPolyline with { Color = color };
        }

        _ = CommitDiscreteActiveEdit(active => active switch
        {
            ShapeAnnotation shape => shape with { Color = color },
            PolylineAnnotation polyline => polyline with { Color = color },
            TextAnnotation text => text with { Color = color },
            StepAnnotation step => step with { Color = color },
            LoupeAnnotation loupe => loupe with { BorderColor = color },
            _ => null
        });
    }

    private void ApplySizePresetToActiveAndPreview(
        AnnotationSizePreset preset,
        double activeDpiScale,
        PixelRect? selectionBounds)
    {
        if (IsClickPlacingLine && InProgressItem is PolylineAnnotation previewPolyline)
        {
            float previewStroke = AnnotationStyleMetrics.GetStrokeWidth(preset, activeDpiScale);
            InProgressItem = previewPolyline with { StrokeWidth = previewStroke };
        }

        if (ActiveAnnotation is SpotlightAnnotation)
        {
            _ = ApplySpotlightDimAlphaToAll(AnnotationStyleMetrics.GetSpotlightDimAlpha(preset));
            return;
        }

        _ = CommitDiscreteActiveEdit(active => active switch
        {
            ShapeAnnotation shape => shape with { StrokeWidth = AnnotationStyleMetrics.GetStrokeWidth(preset, activeDpiScale) },
            PolylineAnnotation polyline => polyline with { StrokeWidth = AnnotationStyleMetrics.GetStrokeWidth(preset, activeDpiScale) },
            TextAnnotation text => ResizeActiveTextFont(text, preset, activeDpiScale, selectionBounds),
            StepAnnotation step => ResizeActiveStepBadge(step, preset, activeDpiScale),
            _ => null
        });
    }

    private static TextAnnotation ResizeActiveTextFont(
        TextAnnotation text,
        AnnotationSizePreset preset,
        double activeDpiScale,
        PixelRect? selectionBounds)
    {
        float updatedFontSize = AnnotationStyleMetrics.GetFontSize(preset, activeDpiScale);
        TextAnnotation resized = text with { FontSize = updatedFontSize };
        if (selectionBounds is { IsEmpty: false } bounds)
        {
            PixelPoint clampedAnchor = AnnotationTextMetrics.ClampTextAnchor(resized, bounds);
            resized = resized with { Anchor = clampedAnchor };
        }

        return resized;
    }

    private bool ApplyShapeKindToActive(AnnotationShapeKind kind)
    {
        return CommitDiscreteActiveEdit(active =>
        {
            if (active is not ShapeAnnotation activeShape || activeShape.ShapeKind == kind)
            {
                return null;
            }

            return kind switch
            {
                AnnotationShapeKind.RoundedRectangle => new RoundedRectangleAnnotation(
                    activeShape.Bounds,
                    activeShape.Color,
                    activeShape.StrokeWidth,
                    activeShape.FillMode),
                AnnotationShapeKind.Ellipse => new EllipseAnnotation(
                    activeShape.Bounds,
                    activeShape.Color,
                    activeShape.StrokeWidth,
                    activeShape.FillMode),
                _ => new RectangleAnnotation(
                    activeShape.Bounds,
                    activeShape.Color,
                    activeShape.StrokeWidth,
                    activeShape.FillMode)
            };
        });
    }

    private bool ApplyShapeFillModeToActive(AnnotationShapeFillMode fillMode)
    {
        return CommitDiscreteActiveEdit(active =>
            active is ShapeAnnotation activeShape && activeShape.FillMode != fillMode
                ? activeShape with { FillMode = fillMode }
                : null);
    }

    private bool ApplyLineKindToActive(AnnotationLineKind kind)
    {
        return CommitDiscreteActiveEdit(active =>
        {
            if (active is ArrowAnnotation activeArrow && kind == AnnotationLineKind.Line)
            {
                return new LineAnnotation(
                    activeArrow.Points,
                    activeArrow.Color,
                    activeArrow.StrokeWidth);
            }

            if (active is LineAnnotation activeLine && kind == AnnotationLineKind.Arrow)
            {
                return new ArrowAnnotation(
                    activeLine.Points,
                    activeLine.Color,
                    activeLine.StrokeWidth);
            }

            return null;
        });
    }

    private static bool IsEditedItemValid(AnnotationItem item)
    {
        switch (item)
        {
            case ShapeAnnotation shape:
                return shape.Bounds.Width >= MinRectangleDimensionPixels &&
                       shape.Bounds.Height >= MinRectangleDimensionPixels;

            case ArrowAnnotation arrow:
                return AnnotationPolylineMath.ComputeTotalLength(arrow.Points) >= MinArrowLengthPixels;

            case LineAnnotation line:
                return AnnotationPolylineMath.ComputeTotalLength(line.Points) >= MinLineLengthPixels;

            case TextAnnotation text:
                return !string.IsNullOrWhiteSpace(text.Text);

            case StepAnnotation step:
                return float.IsFinite(step.Radius) && step.Radius > 0f;

            case SpotlightAnnotation spotlight:
                return spotlight.Bounds.Width >= MinRectangleDimensionPixels &&
                       spotlight.Bounds.Height >= MinRectangleDimensionPixels;

            case LoupeAnnotation loupe:
                return float.IsFinite(loupe.Radius) &&
                       loupe.Radius >= LoupeAnnotation.MinRadius &&
                       loupe.Radius <= LoupeAnnotation.MaxRadius &&
                       float.IsFinite(loupe.ZoomFactor) &&
                       loupe.ZoomFactor >= LoupeAnnotation.MinZoomFactor &&
                       loupe.ZoomFactor <= LoupeAnnotation.MaxZoomFactor;

            default:
                return true;
        }
    }

    private bool MatchesCurrentEditableToolState(AnnotationItem item)
    {
        return item switch
        {
            ShapeAnnotation shape => ActiveTool == shape.Tool && ShapeFillMode == shape.FillMode,
            ArrowAnnotation => ActiveTool == AnnotationTool.Arrow,
            LineAnnotation => ActiveTool == AnnotationTool.Line,
            TextAnnotation => ActiveTool == AnnotationTool.Text,
            StepAnnotation => ActiveTool == AnnotationTool.StepCounter,
            SpotlightAnnotation spotlight => ActiveTool == AnnotationTool.Spotlight && SpotlightShape == spotlight.Shape,
            LoupeAnnotation => ActiveTool == AnnotationTool.Loupe,
            _ => false
        };
    }

    private void ClearHandleDragState()
    {
        _activeEditHandle = AnnotationEditHandle.None;
        _activeEditVertexIndex = -1;
        _editInitialItem = null;
        _editInitialTextBounds = PixelRect.Empty;
        _editStyleDpiScale = 1.0;
        _editDragStartThresholdPixels = 0;
        _hasMovedDuringHandleEdit = false;
    }

    private void ResetEditingStateOnClear()
    {
        ClearHandleDragState();
        ClearContinuousTextFontSizePreviewState();
        _activeAnnotationIndex = -1;
        _isHistoricalSelection = false;
        _reeditBackupText = null;
        _reeditTargetIndex = -1;
        _reeditWasHistorical = false;
        ResetClickPlacingPolylineState();
        _activeSelectionBounds = PixelRect.Empty;
        _strokeExceededDragThreshold = false;
    }
}
