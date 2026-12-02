using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationExplainerTests
{
    private static readonly PixelRect Selection = new(100, 100, 500, 400);

    [Fact]
    public void StepCounter_SingleClickDragTailAutoIncrementAndUndoRedoSync_WorksAccurately()
    {
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.StepCounter);
        Assert.Equal(AnnotationTool.StepCounter, state.ActiveTool);
        Assert.Equal(1, state.NextStepNumber);

        // 1. 原地 0px 单击 -> 纯圆圈序号 1，下一序号自动递增为 2
        Assert.True(state.BeginStroke(160, 160, Selection, dpiScale: 1.0));
        Assert.Equal(StrokeReleaseResult.Committed, state.CompleteOrEnterClickPlacement(160, 160, Selection));
        StepAnnotation s1 = Assert.IsType<StepAnnotation>(state.CommittedItems[0]);
        Assert.Equal(1, s1.Number);
        Assert.Null(s1.TailTip);
        Assert.False(AnnotationExplainerMath.HasVisibleTail(s1));
        Assert.Equal(2, state.NextStepNumber);

        // 2. 拖拽拉出尖尾（距离 >= Radius + 4f）-> 带尖尾序号 2；中途拖回圆内先变纯圆，再拉出恢复尖尾
        Assert.True(state.BeginStroke(260, 180, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(340, 220, Selection));
        StepAnnotation previewTail = Assert.IsType<StepAnnotation>(state.InProgressItem);
        Assert.Equal(new PixelPoint(340, 220), previewTail.TailTip);
        Assert.True(AnnotationExplainerMath.HasVisibleTail(previewTail));

        Assert.True(state.UpdateStroke(264, 182, Selection));
        Assert.Null(Assert.IsType<StepAnnotation>(state.InProgressItem).TailTip);

        Assert.True(state.UpdateStroke(340, 220, Selection, lockAngle: true));
        Assert.Equal(StrokeReleaseResult.Committed, state.CompleteOrEnterClickPlacement(340, 220, Selection, lockAngle: true));
        StepAnnotation s2 = Assert.IsType<StepAnnotation>(state.CommittedItems[1]);
        Assert.Equal(2, s2.Number);
        Assert.NotNull(s2.TailTip);
        Assert.True(AnnotationExplainerMath.HasVisibleTail(s2));
        Assert.Equal(3, state.NextStepNumber);

        // 3. 手动设号与上限 99 钳位
        Assert.True(state.SetNextStepNumber(99));
        Assert.True(state.BeginStroke(400, 200, Selection, dpiScale: 1.0));
        Assert.True(state.CommitStroke());
        StepAnnotation s99 = Assert.IsType<StepAnnotation>(state.CommittedItems[2]);
        Assert.Equal(99, s99.Number);
        Assert.Equal(99, state.NextStepNumber);

        // 4. Undo / Redo 涉及 StepAnnotation 增删自动回退/恢复下一序号
        Assert.True(state.Undo()); // 移除 99 -> max=2 -> Next=3
        Assert.Equal(3, state.NextStepNumber);
        Assert.True(state.Undo()); // 移除 2 -> max=1 -> Next=2
        Assert.Equal(2, state.NextStepNumber);
        Assert.True(state.Undo()); // 移除 1 -> 全空 -> Next=1
        Assert.Equal(1, state.NextStepNumber);

        Assert.True(state.Redo()); // 恢复 1 -> Next=2
        Assert.Equal(2, state.NextStepNumber);
        Assert.True(state.Redo()); // 恢复 2 -> Next=3
        Assert.Equal(3, state.NextStepNumber);

        // 5. 撤销非步骤图元不覆盖手动设定的 NextStepNumber
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(120, 280, Selection));
        Assert.True(state.UpdateStroke(220, 350, Selection));
        Assert.True(state.CommitStroke());
        Assert.True(state.SetNextStepNumber(15));
        Assert.True(state.Undo()); // 撤销矩形
        Assert.Equal(15, state.NextStepNumber);
        Assert.True(state.ResetStepNumber());
        Assert.Equal(1, state.NextStepNumber);
    }

    [Fact]
    public void StepCounter_SelectMoveRetractTailModifyNumberAndStyleIsolation_Works()
    {
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.StepCounter);
        state.SetColor(AnnotationColor.Red);
        state.SetSizePreset(AnnotationSizePreset.Medium);

        Assert.True(state.BeginStroke(200, 200, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(280, 240, Selection));
        Assert.True(state.CommitStroke());

        // 切换到 Select 工具回选历史序号气泡
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.True(state.TrySelectAndBeginDragAt(200, 200, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateActiveHandleEdit(240, 230, Selection));
        state.EndActiveHandleEdit();

        StepAnnotation moved = Assert.IsType<StepAnnotation>(state.CommittedItems[0]);
        Assert.Equal(new PixelPoint(240, 230), moved.Center);
        Assert.Equal(new PixelPoint(320, 270), moved.TailTip);

        // 拖拽尖尾控制点至新指向，再拖回圆心附近自动吸附收起为纯圆圈
        AnnotationSelectionHit tailHit = state.HitTestForSelectTool(320, 270, Selection, dpiScale: 1.0);
        Assert.Equal(AnnotationEditHandle.LineEnd, tailHit.Handle);
        Assert.True(state.TrySelectAndBeginDragAt(320, 270, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateActiveHandleEdit(245, 232, Selection));
        state.EndActiveHandleEdit();

        StepAnnotation retracted = Assert.IsType<StepAnnotation>(state.CommittedItems[0]);
        Assert.Null(retracted.TailTip);

        // Select 状态下通过二级栏改号/改色/改大小并压入 Modify 记录，且绝不污染 StepCounter 工具记忆
        Assert.True(state.AdjustActiveOrNextStepNumber(4)); // 1 -> 5，NextStepNumber 立即同步为 6
        Assert.Equal(6, state.NextStepNumber);
        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.0, Selection);

        StepAnnotation edited = Assert.IsType<StepAnnotation>(state.CommittedItems[0]);
        Assert.Equal(5, edited.Number);
        Assert.Equal(AnnotationColor.Blue, edited.Color);
        Assert.Equal(AnnotationStyleMetrics.GetStepBadgeRadius(AnnotationSizePreset.Large, 1.0), edited.Radius);
        Assert.Equal(AnnotationColor.Red, state.GetToolColor(AnnotationToolGroup.StepCounter));
        Assert.Equal(AnnotationSizePreset.Medium, state.GetToolSizePreset(AnnotationToolGroup.StepCounter));

        Assert.True(state.Undo()); // 撤销改大小
        Assert.True(state.Undo()); // 撤销改色
        Assert.True(state.Undo()); // 撤销改号 5 -> 1，NextStepNumber 同步回退为 2
        Assert.Equal(1, Assert.IsType<StepAnnotation>(state.CommittedItems[0]).Number);
        Assert.Equal(2, state.NextStepNumber);

        Assert.True(state.Redo()); // 重做改号 1 -> 5，与初次执行保持严格对称 NextStepNumber = 6
        Assert.Equal(5, Assert.IsType<StepAnnotation>(state.CommittedItems[0]).Number);
        Assert.Equal(6, state.NextStepNumber);

        // 重置选中编号为 1 时同样立即同步 NextStepNumber，且 Undo/Redo 严格对称
        Assert.True(state.ResetActiveOrNextStepNumber());
        Assert.Equal(1, Assert.IsType<StepAnnotation>(state.CommittedItems[0]).Number);
        Assert.Equal(2, state.NextStepNumber);
        Assert.True(state.Undo());
        Assert.Equal(6, state.NextStepNumber);
        Assert.True(state.Redo());
        Assert.Equal(2, state.NextStepNumber);
    }

    [Fact]
    public void Spotlight_MultiRegionSelectPriorityResizeAndDimLevels_WorkCorrectly()
    {
        AnnotationSessionState state = new();

        // 先画一条位于亮区内部的前景箭头（索引 0）
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.True(state.BeginStroke(180, 180, Selection));
        Assert.True(state.UpdateStroke(260, 180, Selection));
        Assert.True(state.CommitStroke());

        // 再画两个聚光灯（索引 1 圆角矩形覆盖箭头，索引 2 直角矩形 Shift 锁正方）
        state.SelectToolGroup(AnnotationToolGroup.Spotlight);
        Assert.Equal(AnnotationSpotlightShape.RoundedRectangle, state.SpotlightShape);
        state.SetSizePreset(AnnotationSizePreset.Large);
        Assert.True(state.BeginStroke(140, 140, Selection));
        Assert.True(state.UpdateStroke(320, 260, Selection));
        Assert.True(state.CommitStroke());
        Assert.True(state.HasActiveAnnotation);
        SpotlightAnnotation spot1 = Assert.IsType<SpotlightAnnotation>(state.CommittedItems[1]);
        Assert.Equal(AnnotationSpotlightShape.RoundedRectangle, spot1.Shape);
        Assert.Equal(AnnotationStyleMetrics.GetSpotlightDimAlpha(AnnotationSizePreset.Large), spot1.DimAlpha);

        Assert.True(state.CommitActiveAnnotation());
        Assert.True(state.SetSpotlightShape(AnnotationSpotlightShape.Rectangle));
        state.SetSizePreset(AnnotationSizePreset.Small);
        Assert.True(state.BeginStroke(360, 280, Selection, lockAngle: true));
        Assert.True(state.UpdateStroke(440, 310, Selection, lockAngle: true));
        Assert.True(state.CommitStroke());
        SpotlightAnnotation spot2 = Assert.IsType<SpotlightAnnotation>(state.CommittedItems[2]);
        Assert.Equal(AnnotationSpotlightShape.Rectangle, spot2.Shape);
        Assert.Equal(spot2.Bounds.Width, spot2.Bounds.Height);
        Assert.Equal((byte)96, spot2.DimAlpha);
        Assert.Equal((byte)96, AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(state.CommittedItems));

        // Select 命中仲裁优先级：点击亮区内箭头 (220, 180) 必须优先命中前景箭头（索引 0），点击亮区空白处 (160, 240) 命中聚光灯（索引 1）
        state.SelectToolGroup(AnnotationToolGroup.Select);
        AnnotationSelectionHit arrowHit = state.HitTestForSelectTool(220, 180, Selection, dpiScale: 1.0);
        Assert.Equal(0, arrowHit.Index);
        Assert.Equal(AnnotationEditHandle.Body, arrowHit.Handle);

        AnnotationSelectionHit spotHit = state.HitTestForSelectTool(160, 240, Selection, dpiScale: 1.0);
        Assert.Equal(1, spotHit.Index);
        Assert.Equal(AnnotationEditHandle.Body, spotHit.Handle);

        // 选中聚光灯后 8 向句柄缩放与整体平移
        Assert.True(state.TrySelectAnnotationAt(160, 240, Selection, dpiScale: 1.0));
        AnnotationSelectionHit cornerHit = state.HitTestForSelectTool(spot1.Bounds.Right, spot1.Bounds.Bottom, Selection, dpiScale: 1.0);
        Assert.Equal(AnnotationEditHandle.BottomRight, cornerHit.Handle);

        Assert.True(state.TrySelectAndBeginDragAt(spot1.Bounds.Right, spot1.Bounds.Bottom, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateActiveHandleEdit(350, 290, Selection));
        state.EndActiveHandleEdit();
        SpotlightAnnotation resized = Assert.IsType<SpotlightAnnotation>(state.CommittedItems[1]);
        Assert.True(resized.Bounds.Width > spot1.Bounds.Width);
        Assert.True(resized.Bounds.Height > spot1.Bounds.Height);
    }

    [Fact]
    public void TransformAndEraserMath_SupportStepAndSpotlightWithCorrectOcclusionRules()
    {
        StepAnnotation step = new(new PixelPoint(-200, 120), 3, AnnotationColor.Amber, 16f, new PixelPoint(-140, 160));
        SpotlightAnnotation spotlight = new(new PixelRect(-260, 80, 180, 140), AnnotationSpotlightShape.RoundedRectangle, 148);

        StepAnnotation movedStep = Assert.IsType<StepAnnotation>(AnnotationCoordinateTransform.Translate(step, 260, -80));
        Assert.Equal(new PixelPoint(60, 40), movedStep.Center);
        Assert.Equal(new PixelPoint(120, 80), movedStep.TailTip);

        SpotlightAnnotation movedSpot = Assert.IsType<SpotlightAnnotation>(AnnotationCoordinateTransform.Translate(spotlight, 260, -80));
        Assert.Equal(new PixelRect(0, 0, 180, 140), movedSpot.Bounds);

        // 对象整擦：命中聚光灯内的序号优先清除序号，再命中聚光灯
        List<AnnotationItem> stack = [movedSpot, movedStep];
        Assert.Equal(1, AnnotationEraserMath.HitTestAnyAnnotationForObjectEraser(stack, 60, 40, dpiScale: 1.0));
        Assert.Equal(0, AnnotationEraserMath.HitTestAnyAnnotationForObjectEraser(stack, 10, 10, dpiScale: 1.0));

        // 局部像素橡皮擦：擦损 StepAnnotation 触发锁定，全覆盖触发 IsEditableItemFullyErased；但绝不切碎或锁定 SpotlightAnnotation
        EraserRectAnnotation partialEraser = new(new PixelRect(50, 30, 15, 15));
        List<AnnotationItem> partialStack = [movedSpot, movedStep, partialEraser];
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(partialStack, 1));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(partialStack, 0));
        Assert.False(AnnotationEraserMath.IsEditableItemFullyErased(movedSpot, [new EraserRectAnnotation(new PixelRect(0, 0, 200, 200))]));
        Assert.True(AnnotationEraserMath.IsEditableItemFullyErased(movedStep, [new EraserRectAnnotation(new PixelRect(0, 0, 200, 200))]));

        // 亮暗底色高对比度数字前景色判定
        Assert.Equal(new AnnotationColor(24, 24, 27, 255), AnnotationExplainerMath.GetStepBadgeForegroundColor(AnnotationColor.White));
        Assert.Equal(new AnnotationColor(24, 24, 27, 255), AnnotationExplainerMath.GetStepBadgeForegroundColor(AnnotationColor.Amber));
        Assert.Equal(new AnnotationColor(255, 255, 255, 255), AnnotationExplainerMath.GetStepBadgeForegroundColor(AnnotationColor.Red));
        Assert.Equal(new AnnotationColor(255, 255, 255, 255), AnnotationExplainerMath.GetStepBadgeForegroundColor(AnnotationColor.Black));
    }

    [Fact]
    public void Spotlight_SelectNonTopRegion_DimAlphaChangeUpdatesAllSpotlightsAtomicallyWithUndoRedo()
    {
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.Spotlight);

        // 聚光灯 0：轻度 (96)
        state.SetSizePreset(AnnotationSizePreset.Small);
        Assert.True(state.BeginStroke(120, 120, Selection));
        Assert.True(state.UpdateStroke(220, 200, Selection));
        Assert.True(state.CommitStroke());
        Assert.True(state.CommitActiveAnnotation());

        // 聚光灯 1：深度 (196) -> 画布有效暗度为 196
        state.SetSizePreset(AnnotationSizePreset.Large);
        Assert.True(state.BeginStroke(280, 160, Selection));
        Assert.True(state.UpdateStroke(400, 280, Selection));
        Assert.True(state.CommitStroke());
        Assert.Equal((byte)196, AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(state.CommittedItems));

        // 切至 Select 工具选中首个聚光灯（索引 0），点击「轻」(96) -> 所有聚光灯同步为 96，有效暗度立即生效
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.True(state.TrySelectAnnotationAt(160, 160, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);

        state.SetSizePreset(AnnotationSizePreset.Small, activeDpiScale: 1.0, Selection);
        Assert.Equal((byte)96, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[0]).DimAlpha);
        Assert.Equal((byte)96, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[1]).DimAlpha);
        Assert.Equal((byte)96, AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(state.CommittedItems));
        Assert.Equal(0, state.ActiveAnnotationIndex);

        // 切为「中」(148) -> 全部同步更新为 148，且不污染 Spotlight 工具自身偏好（仍为 Large）
        state.SetSizePreset(AnnotationSizePreset.Medium, activeDpiScale: 1.0, Selection);
        Assert.Equal((byte)148, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[0]).DimAlpha);
        Assert.Equal((byte)148, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[1]).DimAlpha);
        Assert.Equal(AnnotationSizePreset.Large, state.GetToolSizePreset(AnnotationToolGroup.Spotlight));

        // 单步 Undo 恢复全部为 96；再 Undo 恢复原始 [96, 196]（有效暗度 196）；Redo 严格对称
        Assert.True(state.Undo());
        Assert.Equal((byte)96, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[0]).DimAlpha);
        Assert.Equal((byte)96, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[1]).DimAlpha);
        Assert.Equal(0, state.ActiveAnnotationIndex);

        Assert.True(state.Undo());
        Assert.Equal((byte)96, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[0]).DimAlpha);
        Assert.Equal((byte)196, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[1]).DimAlpha);
        Assert.Equal((byte)196, AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(state.CommittedItems));

        Assert.True(state.Redo());
        Assert.Equal((byte)96, AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(state.CommittedItems));
        Assert.True(state.Redo());
        Assert.Equal((byte)148, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[0]).DimAlpha);
        Assert.Equal((byte)148, Assert.IsType<SpotlightAnnotation>(state.CommittedItems[1]).DimAlpha);
    }
}
