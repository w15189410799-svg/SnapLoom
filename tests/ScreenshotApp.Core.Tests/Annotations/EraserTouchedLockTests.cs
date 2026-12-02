using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class EraserTouchedLockTests
{
    private static readonly PixelRect Selection = new(-500, 100, 460, 320);

    [Fact]
    public void PartiallyErasedEditableVectors_AreLockedAgainstSelectDragAndReeditAcrossShapesArrowAndText()
    {
        AnnotationSessionState state = new();

        // [0] 实心矩形 (-480..-380, 120..200)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Fill);
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.True(state.UpdateStroke(-380, 200, Selection));
        Assert.True(state.CommitStroke());

        // [1] 空心矩形 (-350..-250, 120..200)
        state.CommitActiveAnnotation();
        state.SetShapeFillMode(AnnotationShapeFillMode.Stroke);
        Assert.True(state.BeginStroke(-350, 120, Selection));
        Assert.True(state.UpdateStroke(-250, 200, Selection));
        Assert.True(state.CommitStroke());

        // [2] 箭头 (-480, 250) -> (-360, 250)
        state.SelectToolGroup(AnnotationToolGroup.Line);
        state.SetLineKind(AnnotationLineKind.Arrow);
        Assert.True(state.BeginStroke(-480, 250, Selection));
        Assert.True(state.UpdateStroke(-360, 250, Selection));
        Assert.True(state.CommitStroke());

        // [3] 文字 (-330, 240)
        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(state.BeginTextEdit(-330, 240, Selection));
        state.UpdateTextDraft("LockedText");
        Assert.True(state.CommitTextEdit());
        PixelRect textBounds = AnnotationTextMetrics.MeasureTextBounds((TextAnnotation)state.CommittedItems[3]);

        // 对四个图元各做轻微局部擦损（远未全擦净，留下大面积可见残片）
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Brush);

        // 1) 自由涂抹划过实心矩形中央一小段（不影响四角残片）
        Assert.True(state.BeginStroke(-435, 160, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(-425, 160, Selection));
        Assert.True(state.CommitStroke());

        // 2) 拉矩形框擦损空心矩形右边框中段
        state.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(state.BeginStroke(-256, 155, Selection));
        Assert.True(state.UpdateStroke(-244, 168, Selection));
        Assert.True(state.CommitStroke());

        // 3) 自由涂抹擦断箭头中段
        state.SetEraserMode(AnnotationEraserMode.Brush);
        Assert.True(state.BeginStroke(-420, 244, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(-420, 256, Selection));
        Assert.True(state.CommitStroke());

        // 4) 拉矩形框擦损文字左端一小角
        state.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(state.BeginStroke(textBounds.Left, textBounds.Top, Selection));
        Assert.True(state.UpdateStroke(textBounds.Left + 8, textBounds.Top + 10, Selection));
        Assert.True(state.CommitStroke());

        // 切选择工具：点击所有图元未被擦除的远端残片，全部必须锁定不可选、不可拖、不可按索引重编
        state.SelectToolGroup(AnnotationToolGroup.Select);

        // 实心矩形左上残片 (-470, 130)
        Assert.False(state.HitTestForSelectTool(-470, 130, Selection).IsHit);
        Assert.False(state.TrySelectAnnotationAt(-470, 130, Selection));
        Assert.False(state.TrySelectAndBeginDragAt(-470, 130, Selection));
        Assert.False(state.TrySelectAnnotationByIndex(0));

        // 空心矩形左边框完整段 (-350, 160)
        Assert.False(state.HitTestForSelectTool(-350, 160, Selection).IsHit);
        Assert.False(state.TrySelectAnnotationAt(-350, 160, Selection));
        Assert.False(state.TrySelectAndBeginDragAt(-350, 160, Selection));
        Assert.False(state.TrySelectAnnotationByIndex(1));

        // 箭头起点未擦除段 (-470, 250)
        Assert.False(state.HitTestForSelectTool(-470, 250, Selection).IsHit);
        Assert.False(state.TrySelectAnnotationAt(-470, 250, Selection));
        Assert.False(state.TrySelectAndBeginDragAt(-470, 250, Selection));
        Assert.False(state.TrySelectAnnotationByIndex(2));

        // 文字右端未擦除段
        int textRightX = textBounds.Right - 4;
        int textMidY = textBounds.Top + (textBounds.Height / 2);
        Assert.False(state.HitTestForSelectTool(textRightX, textMidY, Selection).IsHit);
        Assert.False(state.TrySelectAnnotationAt(textRightX, textMidY, Selection));
        Assert.False(state.TrySelectAndBeginDragAt(textRightX, textMidY, Selection));
        Assert.False(state.TrySelectAnnotationByIndex(3));
    }

    [Fact]
    public void HollowShapes_ErasingOnlyInteriorBlankSpace_DoesNotLockOutlineSelectionOrDragging()
    {
        AnnotationSessionState state = new();

        // [0] 空心矩形 (-480..-340, 120..240)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Stroke);
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.True(state.UpdateStroke(-340, 240, Selection));
        Assert.True(state.CommitStroke());

        // [1] 空心椭圆 (-310..-170, 120..240)
        state.CommitActiveAnnotation();
        state.SetShapeKind(AnnotationShapeKind.Ellipse);
        Assert.True(state.BeginStroke(-310, 120, Selection));
        Assert.True(state.UpdateStroke(-170, 240, Selection));
        Assert.True(state.CommitStroke());

        // 分别在两个空心图形正中央纯空白处使用涂抹橡皮擦与拉框橡皮擦（距边框充足，不触碰描边）
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(state.BeginStroke(-430, 165, Selection));
        Assert.True(state.UpdateStroke(-390, 195, Selection));
        Assert.True(state.CommitStroke());

        state.SetEraserMode(AnnotationEraserMode.Brush);
        state.SetSizePreset(AnnotationSizePreset.Small);
        Assert.True(state.BeginStroke(-245, 180, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(-235, 180, Selection));
        Assert.True(state.CommitStroke());

        // 两者都未被擦损边框 -> 选择工具点击边框均应正常选中并支持拖拽
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(state.CommittedItems, 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(state.CommittedItems, 1));

        Assert.True(state.TrySelectAndBeginDragAt(-480, 180, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);
        Assert.True(state.UpdateActiveHandleEdit(-460, 180, Selection));
        state.EndActiveHandleEdit();
        Assert.Equal(-460, ((RectangleAnnotation)state.CommittedItems[0]).Bounds.Left);

        // 空心椭圆顶点 (-240, 120) 同样正常选中
        Assert.True(state.TrySelectAnnotationAt(-240, 120, Selection));
        Assert.Equal(1, state.ActiveAnnotationIndex);
    }

    [Fact]
    public void UndoPartialEraser_UnlocksVectorForSelectionAndDrag_WhileObjectEraserCanStillRemoveDamagedRemnant()
    {
        AnnotationSessionState state = new();

        // [0] 实心矩形 (-460..-340, 140..240)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Fill);
        Assert.True(state.BeginStroke(-460, 140, Selection));
        Assert.True(state.UpdateStroke(-340, 240, Selection));
        Assert.True(state.CommitStroke());

        // [1] 用拉框橡皮擦擦掉中央一角 (-410..-390, 180..200)
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(state.BeginStroke(-410, 180, Selection));
        Assert.True(state.UpdateStroke(-390, 200, Selection));
        Assert.True(state.CommitStroke());

        // 1) 选择工具无法选中未擦除的残片 (-450, 150)
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.False(state.TrySelectAnnotationAt(-450, 150, Selection));

        // 2) 切换到对象整擦：点击残片 (-450, 150) 仍可整块清除，且单次 Undo 完整还原
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Object);
        Assert.Equal(0, state.HitTestObjectEraserCandidate(-450, 150));
        Assert.True(state.BeginStroke(-450, 150, Selection));
        Assert.True(state.CommitStroke());
        Assert.Single(state.CommittedItems); // 仅剩橡皮擦，矩形已被整擦清除

        Assert.True(state.Undo()); // 撤回对象整擦 -> 恢复被局部擦损的矩形与上层橡皮擦
        Assert.Equal(2, state.CommittedItems.Count);
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.False(state.TrySelectAnnotationAt(-450, 150, Selection)); // 仍被上层局部橡皮擦锁定

        // 3) 再次 Undo 撤回局部橡皮擦 -> 原矩形立即解锁，可正常选中并拖动
        Assert.True(state.Undo());
        Assert.Single(state.CommittedItems);
        Assert.True(state.TrySelectAndBeginDragAt(-450, 150, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);
        Assert.True(state.UpdateActiveHandleEdit(-430, 170, Selection));
        state.EndActiveHandleEdit();
        Assert.Equal(-440, ((RectangleAnnotation)state.CommittedItems[0]).Bounds.Left);
    }
}
