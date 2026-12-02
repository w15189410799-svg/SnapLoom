using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注状态机的步骤序号标号（StepCounter）与聚光灯高亮聚焦（Spotlight）扩展（partial class）：
/// - 维护 1..99 自动递增编号、手动调号/重置及 Undo/Redo 增删智能编号回退；
/// - 支持聚光灯矩形/圆角形状偏好记忆与多亮区 8 向微调。
/// </summary>
public sealed partial class AnnotationSessionState
{
    public int NextStepNumber { get; private set; } = StepAnnotation.MinStepNumber;

    public AnnotationSpotlightShape SpotlightShape { get; private set; } = AnnotationSpotlightShape.RoundedRectangle;

    public bool SetNextStepNumber(int number)
    {
        int clamped = Math.Clamp(number, StepAnnotation.MinStepNumber, StepAnnotation.MaxStepNumber);
        if (NextStepNumber == clamped)
        {
            return false;
        }

        NextStepNumber = clamped;
        return true;
    }

    public bool ResetStepNumber() => SetNextStepNumber(StepAnnotation.MinStepNumber);

    public bool SetActiveStepNumber(int number)
    {
        int clamped = Math.Clamp(number, StepAnnotation.MinStepNumber, StepAnnotation.MaxStepNumber);
        bool updated = CommitDiscreteActiveEdit(active =>
            active is StepAnnotation step && step.Number != clamped ? step with { Number = clamped } : null);
        if (updated)
        {
            SyncNextStepNumberFromCommittedItems();
        }

        return updated;
    }

    public bool AdjustActiveOrNextStepNumber(int delta) =>
        ActiveTool == AnnotationTool.Select && ActiveAnnotation is StepAnnotation selectedStep
            ? SetActiveStepNumber(selectedStep.Number + delta)
            : SetNextStepNumber(NextStepNumber + delta);

    public bool ResetActiveOrNextStepNumber() =>
        ActiveTool == AnnotationTool.Select && ActiveAnnotation is StepAnnotation
            ? SetActiveStepNumber(StepAnnotation.MinStepNumber)
            : ResetStepNumber();

    public bool SetSpotlightShape(AnnotationSpotlightShape shape)
    {
        if (!Enum.IsDefined(shape))
        {
            return false;
        }

        if (IsHistoricalSelectionActive)
        {
            return ApplySpotlightShapeToActive(shape);
        }

        bool changed = SpotlightShape != shape;
        SpotlightShape = shape;

        if (InProgressItem is SpotlightAnnotation inProgress && inProgress.Shape != shape)
        {
            InProgressItem = inProgress with { Shape = shape };
        }

        _ = ApplySpotlightShapeToActive(shape);
        return changed;
    }

    private bool BeginStepCounterStroke(PixelPoint clamped, double dpiScale)
    {
        float radius = AnnotationStyleMetrics.GetStepBadgeRadius(SizePreset, dpiScale);
        InProgressItem = new StepAnnotation(
            clamped,
            NextStepNumber,
            Color,
            radius,
            TailTip: null);
        return true;
    }

    private bool BeginSpotlightStroke(PixelPoint clamped)
    {
        InProgressItem = new SpotlightAnnotation(
            new PixelRect(clamped.X, clamped.Y, 1, 1),
            SpotlightShape,
            AnnotationStyleMetrics.GetSpotlightDimAlpha(SizePreset));
        return true;
    }

    private bool UpdateStepCounterStroke(
        StepAnnotation step,
        PixelPoint rawCursor,
        PixelPoint clamped,
        PixelRect selectionBounds,
        bool lockAngle)
    {
        PixelPoint candidateTip = lockAngle
            ? AnnotationStrokeMath.SnapLineEndTo45Degrees(step.Center, rawCursor, selectionBounds)
            : clamped;
        PixelPoint? nextTail = AnnotationExplainerMath.HasVisibleTail(step.Center, step.Radius, candidateTip)
            ? candidateTip
            : null;
        if (step.TailTip == nextTail)
        {
            return false;
        }

        InProgressItem = step with { TailTip = nextTail };
        return true;
    }

    private bool UpdateSpotlightStroke(
        SpotlightAnnotation spotlight,
        PixelPoint rawCursor,
        PixelRect selectionBounds,
        bool lockAngle)
    {
        PixelRect bounds = AnnotationShapeMath.ComputeShapeBounds(
            _strokeStart,
            rawCursor,
            selectionBounds,
            lockAspectRatio: lockAngle);
        if (bounds == spotlight.Bounds)
        {
            return false;
        }

        InProgressItem = spotlight with { Bounds = bounds };
        return true;
    }

    private bool ApplySpotlightShapeToActive(AnnotationSpotlightShape shape)
    {
        return CommitDiscreteActiveEdit(active =>
            active is SpotlightAnnotation spotlight && spotlight.Shape != shape
                ? spotlight with { Shape = shape }
                : null);
    }

    private bool ApplySpotlightDimAlphaToAll(byte targetDimAlpha)
    {
        if (IsDraggingActiveHandle)
        {
            EndActiveHandleEdit();
        }

        int activeIndex = ActiveAnnotationIndex;
        if (activeIndex < 0 || _committedItems[activeIndex] is not SpotlightAnnotation)
        {
            return false;
        }

        byte effectiveDimAlpha = AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(_committedItems);
        if (effectiveDimAlpha == targetDimAlpha)
        {
            return false;
        }

        List<IndexedAnnotationModification> changes = [];
        for (int i = 0; i < _committedItems.Count; i++)
        {
            if (_committedItems[i] is SpotlightAnnotation spot && spot.DimAlpha != targetDimAlpha)
            {
                SpotlightAnnotation updated = spot with { DimAlpha = targetDimAlpha };
                _committedItems[i] = updated;
                changes.Add(new IndexedAnnotationModification(i, spot, updated));
            }
        }

        if (changes.Count == 0)
        {
            return false;
        }

        if (changes.Count == 1 &&
            changes[0].Index == activeIndex &&
            !_isHistoricalSelection &&
            CanCoalesceIntoLastAdd(activeIndex))
        {
            _undoStack[^1] = AnnotationHistoryEntry.CreateAdd(activeIndex, changes[0].NewItem);
        }
        else if (changes.Count == 1 && changes[0].Index == activeIndex)
        {
            _undoStack.Add(AnnotationHistoryEntry.CreateModify(activeIndex, changes[0].OldItem, changes[0].NewItem));
        }
        else
        {
            _undoStack.Add(AnnotationHistoryEntry.CreateModifyBatch(activeIndex, changes));
        }

        _redoStack.Clear();
        return true;
    }

    private static StepAnnotation ResizeActiveStepBadge(
        StepAnnotation step,
        AnnotationSizePreset preset,
        double activeDpiScale)
    {
        float nextRadius = AnnotationStyleMetrics.GetStepBadgeRadius(preset, activeDpiScale);
        PixelPoint? nextTail = AnnotationExplainerMath.HasVisibleTail(step.Center, nextRadius, step.TailTip)
            ? step.TailTip
            : null;
        return step with { Radius = nextRadius, TailTip = nextTail };
    }

    private bool TryApplyExplainerHandleEdit(
        AnnotationItem initialItem,
        PixelPoint rawCursor,
        int dx,
        int dy,
        PixelRect selectionBounds,
        bool lockConstraint,
        out AnnotationItem? updated)
    {
        if (initialItem is StepAnnotation initialStep)
        {
            if (_activeEditHandle == AnnotationEditHandle.LineEnd)
            {
                PixelPoint tip = AnnotationEditMath.ComputeUpdatedLineEndpoint(initialStep.Center, rawCursor, selectionBounds, lockConstraint);
                PixelPoint? resolvedTip = AnnotationExplainerMath.HasVisibleTail(initialStep.Center, initialStep.Radius, tip) ? tip : null;
                updated = initialStep with { TailTip = resolvedTip };
                return true;
            }

            if (_activeEditHandle == AnnotationEditHandle.Body)
            {
                (PixelPoint nextCenter, PixelPoint? nextTail) = AnnotationEditMath.TranslateStepClamped(initialStep, dx, dy, selectionBounds);
                updated = initialStep with { Center = nextCenter, TailTip = nextTail };
                return true;
            }

            updated = null;
            return false;
        }

        if (initialItem is SpotlightAnnotation initialSpotlight)
        {
            PixelRect nextBounds = _activeEditHandle == AnnotationEditHandle.Body
                ? AnnotationEditMath.TranslateRectClamped(initialSpotlight.Bounds, dx, dy, selectionBounds)
                : AnnotationEditMath.ResizeShapeBounds(initialSpotlight.Bounds, _activeEditHandle, rawCursor, selectionBounds, lockConstraint);
            updated = initialSpotlight with { Bounds = nextBounds };
            return true;
        }

        updated = null;
        return false;
    }

    private void OnStepAnnotationCommitted(StepAnnotation committedStep) =>
        NextStepNumber = Math.Min(StepAnnotation.MaxStepNumber, committedStep.Number + 1);

    private void ResetStepNumberOnClear() => NextStepNumber = StepAnnotation.MinStepNumber;

    private void SyncNextStepNumberFromCommittedItems()
    {
        int maxNumber = 0;
        for (int i = 0; i < _committedItems.Count; i++)
        {
            if (_committedItems[i] is StepAnnotation step && step.Number > maxNumber)
            {
                maxNumber = step.Number;
            }
        }

        NextStepNumber = maxNumber <= 0 ? StepAnnotation.MinStepNumber : Math.Min(StepAnnotation.MaxStepNumber, maxNumber + 1);
    }

    private void SyncNextStepNumberAfterHistoryChange(AnnotationHistoryEntry entry)
    {
        if (HistoryEntryAffectsStepSequence(entry))
        {
            SyncNextStepNumberFromCommittedItems();
        }
    }

    private static bool HistoryEntryAffectsStepSequence(AnnotationHistoryEntry entry) => entry.Kind switch
    {
        AnnotationHistoryKind.Add => entry.NewItem is StepAnnotation,
        AnnotationHistoryKind.Delete => entry.OldItem is StepAnnotation,
        AnnotationHistoryKind.Modify => entry.OldItem is StepAnnotation o && entry.NewItem is StepAnnotation n && o.Number != n.Number,
        AnnotationHistoryKind.AddBatch => entry.BatchItems?.Any(static x => x is StepAnnotation) == true,
        AnnotationHistoryKind.CompositeEdit => entry.NewItem is StepAnnotation || entry.RemovedItems?.Any(static x => x.Item is StepAnnotation) == true,
        _ => false
    };
}
