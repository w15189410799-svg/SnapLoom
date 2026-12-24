using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 截屏会话内的标注纯状态机（图形 / 线条 / 画笔 / 记号笔 / 马赛克 / 文字 / 橡皮擦 7 大类）：
/// - 支持 Snipaste 开关式工具选择（再点已激活工具退回选区调整态）；
/// - 完整支持 Ctrl+Z / Ctrl+Y 撤销重做栈；
/// - 全部坐标严格保存在虚拟桌面物理像素下，跨屏与高 DPI 下保持 1:1 零漂移。
/// </summary>
public sealed partial class AnnotationSessionState
{
    public const int MinRectangleDimensionPixels = 2;
    public const float MinArrowLengthPixels = 4f;
    public const float MinLineLengthPixels = 2f;

    private readonly List<AnnotationItem> _committedItems = [];
    private readonly List<AnnotationHistoryEntry> _undoStack = [];
    private readonly List<AnnotationHistoryEntry> _redoStack = [];
    private readonly List<PixelPoint> _activeStrokePoints = [];

    private PixelPoint _strokeStart;
    private PixelPoint _lastRawStrokePoint;
    private PixelPoint _lastUnclampedCursorPoint;

    public AnnotationTool ActiveTool { get; private set; } = AnnotationTool.None;

    public IReadOnlyList<AnnotationItem> CommittedItems => _committedItems;

    public AnnotationItem? InProgressItem { get; private set; }

    public TextAnnotationDraft? ActiveTextDraft { get; private set; }

    public long TextDraftGeneration { get; private set; }

    public bool IsAnnotationModeActive => ActiveTool != AnnotationTool.None;

    public bool IsDrawing => InProgressItem is not null || _isObjectErasing;

    public bool IsEditingText => ActiveTextDraft is not null;

    public bool CanUndo => _undoStack.Count > 0 || IsClickPlacingLine;

    public bool CanRedo => _redoStack.Count > 0 && !IsClickPlacingLine;

    public bool HasAnyCommittedAnnotations => _committedItems.Count > 0;

    /// <summary>
    /// 切换具体标注工具；再次点击已激活工具自动退回 AnnotationTool.None（回到选区微调态）。
    /// </summary>
    public void SelectTool(AnnotationTool tool)
    {
        if (IsEditingText)
        {
            _ = CommitTextEdit();
        }

        FinalizePendingStrokeBeforeTransition();
        _ = CommitActiveAnnotation();
        SyncSubtypeForTool(tool);
        ActiveTool = ActiveTool == tool ? AnnotationTool.None : tool;
    }

    /// <summary>
    /// 退出标注工具回到选区调整态（如有正在编辑的非空文字自动提交，并自动固化当前活跃标注）。
    /// </summary>
    public bool DeactivateTool()
    {
        bool hadState = ActiveTool != AnnotationTool.None || IsDrawing || IsEditingText || HasActiveAnnotation;
        if (IsEditingText)
        {
            _ = CommitTextEdit();
        }

        FinalizePendingStrokeBeforeTransition();
        _ = CommitActiveAnnotation();
        ActiveTool = AnnotationTool.None;
        return hadState;
    }

    public bool BeginStroke(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        double dpiScale = 1.0,
        bool lockAngle = false)
    {
        if (selectionBounds.IsEmpty ||
            ActiveTool is not (AnnotationTool.Rectangle or AnnotationTool.RoundedRectangle or AnnotationTool.Ellipse
                or AnnotationTool.Arrow or AnnotationTool.Mosaic
                or AnnotationTool.Line or AnnotationTool.Pen or AnnotationTool.Highlighter or AnnotationTool.Eraser
                or AnnotationTool.StepCounter or AnnotationTool.Spotlight or AnnotationTool.Loupe))
        {
            return false;
        }

        _ = CommitActiveAnnotation();
        ResetClickPlacingPolylineState();
        _activeSelectionBounds = selectionBounds;
        _lastStrokeLockAngle = lockAngle;
        _strokeExceededDragThreshold = false;
        PixelPoint clamped = ClampToBounds(physicalX, physicalY, selectionBounds);
        _strokeStart = clamped;
        _lastRawStrokePoint = clamped;
        _lastUnclampedCursorPoint = new PixelPoint(physicalX, physicalY);
        _activeStrokePoints.Clear();

        switch (ActiveTool)
        {
            case AnnotationTool.Rectangle:
                InProgressItem = new RectangleAnnotation(
                    new PixelRect(clamped.X, clamped.Y, 1, 1),
                    Color,
                    AnnotationStyleMetrics.GetStrokeWidth(SizePreset, dpiScale),
                    ShapeFillMode);
                return true;

            case AnnotationTool.RoundedRectangle:
                InProgressItem = new RoundedRectangleAnnotation(
                    new PixelRect(clamped.X, clamped.Y, 1, 1),
                    Color,
                    AnnotationStyleMetrics.GetStrokeWidth(SizePreset, dpiScale),
                    ShapeFillMode);
                return true;

            case AnnotationTool.Ellipse:
                InProgressItem = new EllipseAnnotation(
                    new PixelRect(clamped.X, clamped.Y, 1, 1),
                    Color,
                    AnnotationStyleMetrics.GetStrokeWidth(SizePreset, dpiScale),
                    ShapeFillMode);
                return true;

            case AnnotationTool.Arrow:
                InProgressItem = new ArrowAnnotation(
                    clamped,
                    clamped,
                    Color,
                    AnnotationStyleMetrics.GetStrokeWidth(SizePreset, dpiScale));
                return true;

            case AnnotationTool.Mosaic:
                if (MosaicDrawMode == AnnotationRegionDrawMode.Rectangle)
                {
                    InProgressItem = new MosaicRectAnnotation(
                        new PixelRect(clamped.X, clamped.Y, 1, 1),
                        AnnotationStyleMetrics.GetMosaicBlockSize(SizePreset, dpiScale));
                    return true;
                }

                _activeStrokePoints.Add(clamped);
                InProgressItem = new MosaicAnnotation(
                    _activeStrokePoints.ToArray(),
                    AnnotationStyleMetrics.GetMosaicBrushRadius(SizePreset, dpiScale),
                    AnnotationStyleMetrics.GetMosaicBlockSize(SizePreset, dpiScale));
                return true;

            case AnnotationTool.Line:
                InProgressItem = new LineAnnotation(
                    clamped,
                    clamped,
                    Color,
                    AnnotationStyleMetrics.GetStrokeWidth(SizePreset, dpiScale));
                return true;

            case AnnotationTool.Pen:
                _activeStrokePoints.Add(clamped);
                InProgressItem = new PenAnnotation(
                    _activeStrokePoints.ToArray(),
                    Color,
                    AnnotationStyleMetrics.GetStrokeWidth(SizePreset, dpiScale));
                return true;

            case AnnotationTool.Highlighter:
                if (HighlighterDrawMode == AnnotationRegionDrawMode.Rectangle)
                {
                    InProgressItem = new HighlighterRectAnnotation(
                        new PixelRect(clamped.X, clamped.Y, 1, 1),
                        AnnotationStyleMetrics.WithHighlighterAlpha(Color));
                    return true;
                }

                _activeStrokePoints.Add(clamped);
                InProgressItem = new HighlighterAnnotation(
                    _activeStrokePoints.ToArray(),
                    AnnotationStyleMetrics.WithHighlighterAlpha(Color),
                    AnnotationStyleMetrics.GetHighlighterStrokeWidth(SizePreset, dpiScale));
                return true;

            case AnnotationTool.Eraser:
                if (EraserMode == AnnotationEraserMode.Object)
                {
                    return BeginObjectEraserStroke(clamped, dpiScale);
                }

                if (EraserMode == AnnotationEraserMode.Rectangle)
                {
                    InProgressItem = new EraserRectAnnotation(new PixelRect(clamped.X, clamped.Y, 1, 1));
                    return true;
                }

                _activeStrokePoints.Add(clamped);
                InProgressItem = new EraserAnnotation(
                    _activeStrokePoints.ToArray(),
                    AnnotationStyleMetrics.GetEraserBrushRadius(SizePreset, dpiScale));
                return true;

            case AnnotationTool.StepCounter:
                return BeginStepCounterStroke(clamped, dpiScale);

            case AnnotationTool.Spotlight:
                return BeginSpotlightStroke(clamped);

            case AnnotationTool.Loupe:
                return BeginLoupeStroke(clamped, selectionBounds, dpiScale);

            default:
                return false;
        }
    }

    public bool UpdateStroke(int physicalX, int physicalY, PixelRect selectionBounds, bool lockAngle = false)
    {
        if (selectionBounds.IsEmpty)
        {
            return false;
        }

        if (_isObjectErasing)
        {
            _activeSelectionBounds = selectionBounds;
            PixelPoint clampedObj = ClampToBounds(physicalX, physicalY, selectionBounds);
            _lastRawStrokePoint = clampedObj;
            _lastUnclampedCursorPoint = new PixelPoint(physicalX, physicalY);
            return UpdateObjectEraserStroke(clampedObj);
        }

        if (InProgressItem is null)
        {
            return false;
        }

        if (IsClickPlacingLine)
        {
            return UpdateClickPlacingPolylinePreview(physicalX, physicalY, selectionBounds, lockAngle);
        }

        _activeSelectionBounds = selectionBounds;
        _lastStrokeLockAngle = lockAngle;
        PixelPoint clamped = ClampToBounds(physicalX, physicalY, selectionBounds);
        PixelPoint rawCursor = new(physicalX, physicalY);
        _lastRawStrokePoint = clamped;
        _lastUnclampedCursorPoint = rawCursor;
        if (!_strokeExceededDragThreshold && AnnotationEditMath.ExceedsClickDragThreshold(_strokeStart, rawCursor))
        {
            _strokeExceededDragThreshold = true;
        }

        switch (InProgressItem)
        {
            case ShapeAnnotation shape:
                PixelRect bounds = AnnotationShapeMath.ComputeShapeBounds(
                    _strokeStart,
                    rawCursor,
                    selectionBounds,
                    lockAspectRatio: lockAngle);
                InProgressItem = shape with { Bounds = bounds };
                return true;

            case PolylineAnnotation polyline:
                PixelPoint resolvedEnd = lockAngle
                    ? AnnotationStrokeMath.SnapLineEndTo45Degrees(_strokeStart, rawCursor, selectionBounds)
                    : clamped;
                InProgressItem = polyline with { Points = [_strokeStart, resolvedEnd] };
                return true;

            case MosaicAnnotation mosaic:
                int minStep = Math.Max(2, mosaic.BlockSize / 4);
                PixelPoint lastMosaic = _activeStrokePoints[^1];
                int mdx = clamped.X - lastMosaic.X;
                int mdy = clamped.Y - lastMosaic.Y;
                if ((mdx * mdx) + (mdy * mdy) < minStep * minStep)
                {
                    return false;
                }

                _activeStrokePoints.Add(clamped);
                InProgressItem = mosaic with { Points = _activeStrokePoints.ToArray() };
                return true;

            case MosaicRectAnnotation mosaicRect:
                InProgressItem = mosaicRect with
                {
                    Bounds = AnnotationShapeMath.ComputeShapeBounds(
                        _strokeStart,
                        rawCursor,
                        selectionBounds,
                        lockAspectRatio: false)
                };
                return true;

            case PenAnnotation pen:
                if (!AnnotationStrokeMath.ShouldAppendStrokePoint(_activeStrokePoints[^1], clamped, pen.StrokeWidth))
                {
                    return false;
                }

                _activeStrokePoints.Add(clamped);
                InProgressItem = pen with { Points = _activeStrokePoints.ToArray() };
                return true;

            case HighlighterAnnotation highlighter:
                if (!AnnotationStrokeMath.ShouldAppendStrokePoint(_activeStrokePoints[^1], clamped, highlighter.StrokeWidth))
                {
                    return false;
                }

                _activeStrokePoints.Add(clamped);
                InProgressItem = highlighter with { Points = _activeStrokePoints.ToArray() };
                return true;

            case HighlighterRectAnnotation highlighterRect:
                InProgressItem = highlighterRect with
                {
                    Bounds = AnnotationShapeMath.ComputeShapeBounds(
                        _strokeStart,
                        rawCursor,
                        selectionBounds,
                        lockAspectRatio: false)
                };
                return true;

            case EraserAnnotation eraser:
                if (!AnnotationStrokeMath.ShouldAppendStrokePoint(_activeStrokePoints[^1], clamped, eraser.BrushRadius * 2f))
                {
                    return false;
                }

                _activeStrokePoints.Add(clamped);
                InProgressItem = eraser with { Points = _activeStrokePoints.ToArray() };
                return true;

            case EraserRectAnnotation eraserRect:
                InProgressItem = eraserRect with
                {
                    Bounds = AnnotationShapeMath.ComputeShapeBounds(
                        _strokeStart,
                        rawCursor,
                        selectionBounds,
                        lockAspectRatio: false)
                };
                return true;

            case StepAnnotation step:
                return UpdateStepCounterStroke(step, rawCursor, clamped, selectionBounds, lockAngle);

            case SpotlightAnnotation spotlight:
                return UpdateSpotlightStroke(spotlight, rawCursor, selectionBounds, lockAngle);

            case LoupeAnnotation loupe:
                return UpdateLoupeStroke(loupe, rawCursor);

            default:
                return false;
        }
    }

    /// <summary>
    /// 拖拽直线/箭头或矢量图形途中动态按下或松开 Shift 时，基于最后一次采样光标位置即时切换 45° 锁角或正形锁定状态。
    /// </summary>
    public bool UpdateActiveStrokeConstraint(PixelRect selectionBounds, bool lockAngle)
    {
        if (InProgressItem is null || selectionBounds.IsEmpty)
        {
            return false;
        }

        if (IsClickPlacingLine)
        {
            return UpdateClickPlacingPolylineConstraint(selectionBounds, lockAngle);
        }

        _activeSelectionBounds = selectionBounds;
        _lastStrokeLockAngle = lockAngle;

        switch (InProgressItem)
        {
            case PolylineAnnotation polyline:
                PixelPoint resolvedEnd = lockAngle
                    ? AnnotationStrokeMath.SnapLineEndTo45Degrees(_strokeStart, _lastUnclampedCursorPoint, selectionBounds)
                    : _lastRawStrokePoint;
                if (resolvedEnd == polyline.End && polyline.Points.Count == 2)
                {
                    return false;
                }

                InProgressItem = polyline with { Points = [_strokeStart, resolvedEnd] };
                return true;

            case ShapeAnnotation shape:
                PixelRect resolvedBounds = AnnotationShapeMath.ComputeShapeBounds(
                    _strokeStart,
                    _lastUnclampedCursorPoint,
                    selectionBounds,
                    lockAspectRatio: lockAngle);
                if (resolvedBounds == shape.Bounds)
                {
                    return false;
                }

                InProgressItem = shape with { Bounds = resolvedBounds };
                return true;

            case StepAnnotation step:
                return UpdateStepCounterStroke(step, _lastUnclampedCursorPoint, _lastRawStrokePoint, selectionBounds, lockAngle);

            case SpotlightAnnotation spotlight:
                return UpdateSpotlightStroke(spotlight, _lastUnclampedCursorPoint, selectionBounds, lockAngle);

            default:
                return false;
        }
    }

    public bool CommitStroke()
    {
        if (_isObjectErasing)
        {
            _strokeExceededDragThreshold = false;
            return CommitObjectEraserStroke();
        }

        AnnotationItem? current = InProgressItem;
        if (current is not null && _activeStrokePoints.Count > 0 && _lastRawStrokePoint != _activeStrokePoints[^1])
        {
            _activeStrokePoints.Add(_lastRawStrokePoint);
            current = current switch
            {
                MosaicAnnotation mosaic => mosaic with { Points = _activeStrokePoints.ToArray() },
                PenAnnotation pen => pen with { Points = _activeStrokePoints.ToArray() },
                HighlighterAnnotation highlighter => highlighter with { Points = _activeStrokePoints.ToArray() },
                EraserAnnotation eraser => eraser with { Points = _activeStrokePoints.ToArray() },
                _ => current
            };
        }

        InProgressItem = null;
        _activeStrokePoints.Clear();
        ResetClickPlacingPolylineState();
        ResetLoupeStrokeState();
        _strokeExceededDragThreshold = false;

        if (current is null)
        {
            return false;
        }

        switch (current)
        {
            case ShapeAnnotation shape:
                if (shape.Bounds.Width < MinRectangleDimensionPixels || shape.Bounds.Height < MinRectangleDimensionPixels)
                {
                    return false;
                }

                break;

            case ArrowAnnotation arrow:
                if (AnnotationPolylineMath.ComputeTotalLength(arrow.Points) < MinArrowLengthPixels)
                {
                    return false;
                }

                break;

            case MosaicAnnotation mosaic:
                if (mosaic.Points.Count == 0)
                {
                    return false;
                }

                break;

            case MosaicRectAnnotation mosaicRect:
                if (mosaicRect.Bounds.Width < MinRectangleDimensionPixels || mosaicRect.Bounds.Height < MinRectangleDimensionPixels)
                {
                    return false;
                }

                break;

            case LineAnnotation line:
                if (AnnotationPolylineMath.ComputeTotalLength(line.Points) < MinLineLengthPixels)
                {
                    return false;
                }

                break;

            case PenAnnotation pen:
                if (pen.Points.Count == 0)
                {
                    return false;
                }

                break;

            case HighlighterAnnotation highlighter:
                if (highlighter.Points.Count == 0)
                {
                    return false;
                }

                break;

            case HighlighterRectAnnotation highlighterRect:
                if (highlighterRect.Bounds.Width < MinRectangleDimensionPixels || highlighterRect.Bounds.Height < MinRectangleDimensionPixels)
                {
                    return false;
                }

                break;

            case EraserAnnotation eraser:
                if (eraser.Points.Count == 0)
                {
                    return false;
                }

                break;

            case EraserRectAnnotation eraserRect:
                if (eraserRect.Bounds.Width < MinRectangleDimensionPixels || eraserRect.Bounds.Height < MinRectangleDimensionPixels)
                {
                    return false;
                }

                break;

            case SpotlightAnnotation spotlight:
                if (spotlight.Bounds.Width < MinRectangleDimensionPixels || spotlight.Bounds.Height < MinRectangleDimensionPixels)
                {
                    return false;
                }

                break;

            case StepAnnotation:
            case LoupeAnnotation:
                break;
        }

        if (AnnotationEraserMath.IsEraserItem(current))
        {
            CommitMaskEraserWithFullEraseCleanup(current);
            return true;
        }

        PushCommitted(current);
        if (current is StepAnnotation committedStep)
        {
            OnStepAnnotationCommitted(committedStep);
        }

        return true;
    }

    public void CancelStroke()
    {
        CancelObjectEraserStroke();
        InProgressItem = null;
        _activeStrokePoints.Clear();
        ResetClickPlacingPolylineState();
        ResetLoupeStrokeState();
        _strokeExceededDragThreshold = false;
    }

    public bool BeginTextEdit(int physicalX, int physicalY, PixelRect selectionBounds, double dpiScale = 1.0)
    {
        if (ActiveTool != AnnotationTool.Text || selectionBounds.IsEmpty)
        {
            return false;
        }

        if (IsEditingText)
        {
            _ = CommitTextEdit();
        }

        _ = CommitActiveAnnotation();
        _reeditBackupText = null;
        _reeditTargetIndex = -1;
        _reeditWasHistorical = false;
        PixelPoint clamped = ClampToBounds(physicalX, physicalY, selectionBounds);
        TextDraftGeneration++;
        ActiveTextDraft = new TextAnnotationDraft(
            clamped,
            string.Empty,
            Color,
            AnnotationStyleMetrics.GetPhysicalFontSize(_textLogicalFontSize, dpiScale),
            _textFontFamily);
        return true;
    }

    public void UpdateTextDraft(string? text)
    {
        if (ActiveTextDraft is null)
        {
            return;
        }

        ActiveTextDraft = ActiveTextDraft with { Text = text ?? string.Empty };
    }

    public bool CommitTextEdit()
    {
        TextAnnotationDraft? draft = ActiveTextDraft;
        TextAnnotation? reeditBackup = _reeditBackupText;
        int reeditIndex = _reeditTargetIndex;
        bool reeditWasHistorical = _reeditWasHistorical;

        ActiveTextDraft = null;
        _reeditBackupText = null;
        _reeditTargetIndex = -1;
        _reeditWasHistorical = false;

        if (draft is null)
        {
            return false;
        }

        string normalized = draft.Text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        if (reeditBackup is not null && reeditIndex >= 0 && reeditIndex < _committedItems.Count)
        {
            if (string.IsNullOrWhiteSpace(normalized))
            {
                _committedItems.RemoveAt(reeditIndex);
                _undoStack.Add(AnnotationHistoryEntry.CreateDelete(reeditIndex, reeditBackup));
                _redoStack.Clear();
                _activeAnnotationIndex = -1;
                _isHistoricalSelection = false;
                return false;
            }

            TextAnnotation updated = new(
                draft.Anchor,
                normalized,
                draft.Color,
                draft.FontSize,
                draft.FontFamily);

            _activeAnnotationIndex = reeditIndex;
            _isHistoricalSelection = reeditWasHistorical;

            if (Equals(updated, reeditBackup))
            {
                ClearSelectionIfActiveTouchedByEraserAbove();
                return true;
            }

            _committedItems[reeditIndex] = updated;
            if (reeditWasHistorical || !CanCoalesceIntoLastAdd(reeditIndex))
            {
                _undoStack.Add(AnnotationHistoryEntry.CreateModify(reeditIndex, reeditBackup, updated));
            }
            else
            {
                _undoStack[^1] = AnnotationHistoryEntry.CreateAdd(reeditIndex, updated);
            }

            _redoStack.Clear();
            ClearSelectionIfActiveTouchedByEraserAbove();
            return true;
        }

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        PushCommitted(new TextAnnotation(
            draft.Anchor,
            normalized,
            draft.Color,
            draft.FontSize,
            draft.FontFamily));
        return true;
    }

    public bool CancelTextEdit()
    {
        if (ActiveTextDraft is null)
        {
            return false;
        }

        ActiveTextDraft = null;
        if (_reeditBackupText is not null)
        {
            int restoreIndex = _reeditTargetIndex;
            bool restoreHistorical = _reeditWasHistorical;
            _reeditBackupText = null;
            _reeditTargetIndex = -1;
            _reeditWasHistorical = false;

            if (restoreIndex >= 0 && restoreIndex < _committedItems.Count)
            {
                _activeAnnotationIndex = restoreIndex;
                _isHistoricalSelection = restoreHistorical;
            }
        }

        return true;
    }

    public bool Undo()
    {
        if (IsEditingText)
        {
            return false;
        }

        if (IsClickPlacingLine)
        {
            return StepBackClickPlacingVertex();
        }

        if (_undoStack.Count == 0)
        {
            return false;
        }

        CancelContinuousTextFontSizePreview();
        CancelActiveHandleEdit();
        CancelStroke();

        int lastIndex = _undoStack.Count - 1;
        AnnotationHistoryEntry entry = _undoStack[lastIndex];
        _undoStack.RemoveAt(lastIndex);
        _redoStack.Add(entry);

        switch (entry.Kind)
        {
            case AnnotationHistoryKind.Add:
                if (entry.Index >= 0 && entry.Index < _committedItems.Count)
                {
                    _committedItems.RemoveAt(entry.Index);
                }

                _activeAnnotationIndex = -1;
                _isHistoricalSelection = false;
                break;

            case AnnotationHistoryKind.Delete:
                if (entry.OldItem is { } restoredOnDelete)
                {
                    int insertIndex = Math.Clamp(entry.Index, 0, _committedItems.Count);
                    _committedItems.Insert(insertIndex, restoredOnDelete);
                    RestoreActiveStateAfterHistoryChange(insertIndex, restoredOnDelete, allowTask12Coalesce: true);
                }
                else
                {
                    _activeAnnotationIndex = -1;
                    _isHistoricalSelection = false;
                }

                break;

            case AnnotationHistoryKind.Modify:
                if (entry.OldItem is { } previousItem &&
                    entry.Index >= 0 &&
                    entry.Index < _committedItems.Count)
                {
                    _committedItems[entry.Index] = previousItem;
                    RestoreActiveStateAfterHistoryChange(entry.Index, previousItem, allowTask12Coalesce: false);
                }
                else
                {
                    _activeAnnotationIndex = -1;
                    _isHistoricalSelection = false;
                }

                break;

            case AnnotationHistoryKind.AddBatch:
                UndoAddBatch(entry);
                break;

            case AnnotationHistoryKind.CompositeEdit:
                UndoCompositeEdit(entry);
                break;

            case AnnotationHistoryKind.ModifyBatch:
                UndoModifyBatch(entry);
                break;
        }

        SyncNextStepNumberAfterHistoryChange(entry);
        return true;
    }

    public bool Redo()
    {
        if (IsEditingText || IsClickPlacingLine || _redoStack.Count == 0)
        {
            return false;
        }

        CancelContinuousTextFontSizePreview();
        CancelActiveHandleEdit();
        CancelStroke();

        int lastIndex = _redoStack.Count - 1;
        AnnotationHistoryEntry entry = _redoStack[lastIndex];
        _redoStack.RemoveAt(lastIndex);
        _undoStack.Add(entry);

        switch (entry.Kind)
        {
            case AnnotationHistoryKind.Add:
                if (entry.NewItem is { } readded)
                {
                    int insertIndex = Math.Clamp(entry.Index, 0, _committedItems.Count);
                    _committedItems.Insert(insertIndex, readded);
                    RestoreActiveStateAfterHistoryChange(insertIndex, readded, allowTask12Coalesce: true);
                }
                else
                {
                    _activeAnnotationIndex = -1;
                    _isHistoricalSelection = false;
                }

                break;

            case AnnotationHistoryKind.Delete:
                if (entry.Index >= 0 && entry.Index < _committedItems.Count)
                {
                    _committedItems.RemoveAt(entry.Index);
                }

                _activeAnnotationIndex = -1;
                _isHistoricalSelection = false;
                break;

            case AnnotationHistoryKind.Modify:
                if (entry.NewItem is { } redoneItem &&
                    entry.Index >= 0 &&
                    entry.Index < _committedItems.Count)
                {
                    _committedItems[entry.Index] = redoneItem;
                    RestoreActiveStateAfterHistoryChange(entry.Index, redoneItem, allowTask12Coalesce: false);
                }
                else
                {
                    _activeAnnotationIndex = -1;
                    _isHistoricalSelection = false;
                }

                break;

            case AnnotationHistoryKind.AddBatch:
                RedoAddBatch(entry);
                break;

            case AnnotationHistoryKind.CompositeEdit:
                RedoCompositeEdit(entry);
                break;

            case AnnotationHistoryKind.ModifyBatch:
                RedoModifyBatch(entry);
                break;
        }

        SyncNextStepNumberAfterHistoryChange(entry);
        return true;
    }

    public void ClearAll()
    {
        DiscardObjectEraserState();
        _committedItems.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        CancelStroke();
        ResetEditingStateOnClear();
        ResetStepNumberOnClear();
        ActiveTextDraft = null;
        ActiveTool = AnnotationTool.None;
    }

    /// <summary>
    /// 导出或入队前一键提交有效文字草稿、固化活跃标注并返回最终不可变标注快照。
    /// </summary>
    public IReadOnlyList<AnnotationItem> CommitPendingAndGetSnapshot()
    {
        if (IsEditingText)
        {
            _ = CommitTextEdit();
        }

        FinalizePendingStrokeBeforeTransition();
        _ = CommitActiveAnnotation();
        return _committedItems.Count == 0 ? [] : _committedItems.ToArray();
    }

    private void PushCommitted(AnnotationItem item)
    {
        int index = _committedItems.Count;
        _committedItems.Add(item);
        _undoStack.Add(AnnotationHistoryEntry.CreateAdd(index, item));
        _redoStack.Clear();
        _activeAnnotationIndex = AnnotationEditMath.SupportsActiveEdit(item) ? index : -1;
        _isHistoricalSelection = false;
    }

    private static PixelPoint ClampToBounds(int x, int y, PixelRect bounds)
    {
        int clampedX = Math.Clamp(x, bounds.Left, bounds.Right - 1);
        int clampedY = Math.Clamp(y, bounds.Top, bounds.Bottom - 1);
        return new PixelPoint(clampedX, clampedY);
    }
}
