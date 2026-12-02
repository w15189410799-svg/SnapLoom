using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class EraserOcclusionAndObjectModeTests
{
    private static readonly PixelRect Selection = new(-500, 100, 400, 300);

    [Fact]
    public void Config_EraserMode_BackwardCompatibleWithLegacyEraserDrawModeAndSupportsObjectMode()
    {
        AnnotationPreferences legacyRect = new()
        {
            EraserDrawMode = AnnotationRegionDrawMode.Rectangle,
            EraserMode = null
        };
        AnnotationPreferences normalizedLegacy = legacyRect.Normalize();
        Assert.Equal(AnnotationRegionDrawMode.Rectangle, normalizedLegacy.EraserDrawMode);
        Assert.Equal(AnnotationEraserMode.Rectangle, normalizedLegacy.EraserMode);
        Assert.Equal(AnnotationEraserMode.Rectangle, normalizedLegacy.GetEffectiveEraserMode());

        AnnotationPreferences objectMode = new()
        {
            EraserDrawMode = AnnotationRegionDrawMode.Brush,
            EraserMode = AnnotationEraserMode.Object
        };
        AnnotationPreferences normalizedObj = objectMode.Normalize();
        Assert.Equal(AnnotationEraserMode.Object, normalizedObj.EraserMode);
        Assert.Equal(AnnotationRegionDrawMode.Brush, normalizedObj.EraserDrawMode);

        AnnotationSessionState state = new();
        Assert.True(state.SetEraserMode(AnnotationEraserMode.Object));
        Assert.Equal(AnnotationEraserMode.Object, state.EraserMode);
        Assert.Equal(AnnotationRegionDrawMode.Brush, state.EraserDrawMode);
        Assert.True(state.SetRegionDrawMode(AnnotationTool.Eraser, AnnotationRegionDrawMode.Brush));
        Assert.Equal(AnnotationEraserMode.Brush, state.EraserMode);
        Assert.True(state.SetRegionDrawMode(AnnotationTool.Eraser, AnnotationRegionDrawMode.Rectangle));
        Assert.Equal(AnnotationEraserMode.Rectangle, state.EraserMode);
    }

    [Fact]
    public void Layer1_SelectToolAndAutoRedaction_AreBlockedByUpperBrushAndRectErasers_WhileUnmaskedAndAboveRemainSelectable()
    {
        AnnotationSessionState state = new();

        // [0] 实心矩形 (-480, 120) .. (-320, 260)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Fill);
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.True(state.UpdateStroke(-320, 260, Selection));
        Assert.True(state.CommitStroke());

        // [1] 自动脱敏马赛克块 (-300, 120) .. (-220, 180)
        Assert.Equal(1, state.AddCommittedBatch([new MosaicRectAnnotation(new PixelRect(-300, 120, 80, 60), 12, IsAutoRedacted: true)]));

        // [2] 拉框橡皮擦覆盖 [0] 左半与 [1] 左半（局部擦除，不删原图元）
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(state.BeginStroke(-460, 140, Selection));
        Assert.True(state.UpdateStroke(-400, 220, Selection));
        Assert.True(state.CommitStroke());

        Assert.True(state.BeginStroke(-300, 120, Selection));
        Assert.True(state.UpdateStroke(-260, 180, Selection));
        Assert.True(state.CommitStroke());

        // [4] 自由涂抹橡皮擦覆盖 (-350, 160) .. (-350, 210)
        state.SetEraserMode(AnnotationEraserMode.Brush);
        Assert.True(state.BeginStroke(-350, 160, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(-350, 210, Selection));
        Assert.True(state.CommitStroke());

        // [5] 在橡皮擦之上新画一个实心矩形 (-450, 160) .. (-420, 190) -> 应正常选中！
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-450, 160, Selection));
        Assert.True(state.UpdateStroke(-420, 190, Selection));
        Assert.True(state.CommitStroke());

        state.SelectToolGroup(AnnotationToolGroup.Select);

        // 上层新图形 [5] 在橡皮擦之上 -> 正常命中 [5]
        Assert.True(state.TrySelectAnnotationAt(-435, 175, Selection));
        Assert.Equal(5, state.ActiveAnnotationIndex);

        // 被拉框橡皮擦遮挡的 (-410, 200) -> 严禁穿透选出 [0]
        Assert.False(state.TrySelectAnnotationAt(-410, 200, Selection));
        Assert.False(state.HasActiveAnnotation);

        // 被自由涂抹橡皮擦遮挡的 (-350, 185) -> 严禁穿透选出 [0]
        Assert.False(state.TrySelectAnnotationAt(-350, 185, Selection));

        // [0] 已被上层橡皮擦局部擦损 -> 即便点击未被覆盖的残片 (-475, 130) 也锁定不可选中（防止拖出复活）
        Assert.False(state.TrySelectAnnotationAt(-475, 130, Selection));
        Assert.False(state.HasActiveAnnotation);

        // 自动脱敏块被橡皮擦盖住的 (-280, 150) 阻断，未被盖住的 (-240, 150) 正常命中
        Assert.Equal(-1, state.HitTestAutoRedactedMosaicIndex(-280, 150));
        Assert.Equal(1, state.HitTestAutoRedactedMosaicIndex(-240, 150));
    }

    [Fact]
    public void Layer2_FullyErasedSingleVector_RemovesGhostAndOmitsRedundantMask_WithAtomicUndoRedo()
    {
        AnnotationSessionState state = new();

        // 单个空心矩形 (-440, 150) .. (-360, 220)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Stroke);
        Assert.True(state.BeginStroke(-440, 150, Selection));
        Assert.True(state.UpdateStroke(-360, 220, Selection));
        Assert.True(state.CommitStroke());
        Assert.Single(state.CommittedItems);

        // 用拉框橡皮擦完全覆盖该矩形 -> 矩形被原子清除，且下方无其他受影响图元，不残留空白橡皮擦！
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(state.BeginStroke(-460, 135, Selection));
        Assert.True(state.UpdateStroke(-340, 235, Selection));
        Assert.True(state.CommitStroke());

        Assert.Empty(state.CommittedItems);

        // 单次 Ctrl+Z 100% 还原原矩形，单次 Ctrl+Y 再次彻底清空
        Assert.True(state.Undo());
        Assert.Single(state.CommittedItems);
        Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);

        Assert.True(state.Redo());
        Assert.Empty(state.CommittedItems);
    }

    [Fact]
    public void Layer2_FullyErasedVectorAboveOtherItem_RemovesGhostAndKeepsMaskAtomicallyWithExactZOrderUndoRedo()
    {
        AnnotationSessionState state = new();

        // [0] 底层画笔横线 (-480, 180) -> (-220, 180)
        state.SelectToolGroup(AnnotationToolGroup.Pen);
        Assert.True(state.BeginStroke(-480, 180, Selection));
        Assert.True(state.UpdateStroke(-220, 180, Selection));
        Assert.True(state.CommitStroke());

        // [1] 中层小实心椭圆 (-410, 160) .. (-350, 200)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Ellipse);
        state.SetShapeFillMode(AnnotationShapeFillMode.Fill);
        Assert.True(state.BeginStroke(-410, 160, Selection));
        Assert.True(state.UpdateStroke(-350, 200, Selection));
        Assert.True(state.CommitStroke());

        // [2] 顶层文字标注（在远处不受影响）
        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(state.BeginTextEdit(-200, 320, Selection));
        state.UpdateTextDraft("Keep");
        Assert.True(state.CommitTextEdit());
        Assert.Equal(3, state.CommittedItems.Count);

        // 用拉框橡皮擦完全覆盖 [1]（同时相交底层 [0] 画笔）-> 移除 [1] 并保留橡皮擦遮罩
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(state.BeginStroke(-425, 145, Selection));
        Assert.True(state.UpdateStroke(-335, 215, Selection));
        Assert.True(state.CommitStroke());

        Assert.Equal(3, state.CommittedItems.Count);
        Assert.IsType<PenAnnotation>(state.CommittedItems[0]);
        Assert.IsType<TextAnnotation>(state.CommittedItems[1]);
        Assert.IsType<EraserRectAnnotation>(state.CommittedItems[2]);

        // 单次 Undo 严格原位恢复 [0]=Pen, [1]=Ellipse, [2]=Text
        Assert.True(state.Undo());
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.IsType<PenAnnotation>(state.CommittedItems[0]);
        Assert.IsType<EllipseAnnotation>(state.CommittedItems[1]);
        Assert.IsType<TextAnnotation>(state.CommittedItems[2]);

        // 单次 Redo 再次精准移除 [1] 并加回橡皮擦
        Assert.True(state.Redo());
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.IsType<PenAnnotation>(state.CommittedItems[0]);
        Assert.IsType<TextAnnotation>(state.CommittedItems[1]);
        Assert.IsType<EraserRectAnnotation>(state.CommittedItems[2]);
    }

    [Fact]
    public void Layer3_ObjectEraserMode_SwipesMultipleAnnotationsAtomically_SupportsSingleUndoRedoAndCancelRestore()
    {
        AnnotationSessionState state = new();

        // [0] 实心矩形 (-470, 140) .. (-410, 200)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Fill);
        Assert.True(state.BeginStroke(-470, 140, Selection));
        Assert.True(state.UpdateStroke(-410, 200, Selection));
        Assert.True(state.CommitStroke());

        // [1] 箭头 (-390, 170) -> (-310, 170)
        state.SelectToolGroup(AnnotationToolGroup.Line);
        state.SetLineKind(AnnotationLineKind.Arrow);
        Assert.True(state.BeginStroke(-390, 170, Selection));
        Assert.True(state.UpdateStroke(-310, 170, Selection));
        Assert.True(state.CommitStroke());

        // [2] 记号笔框 (-290, 140) .. (-220, 200)
        state.SelectToolGroup(AnnotationToolGroup.Highlighter);
        state.SetRegionDrawMode(AnnotationTool.Highlighter, AnnotationRegionDrawMode.Rectangle);
        Assert.True(state.BeginStroke(-290, 140, Selection));
        Assert.True(state.UpdateStroke(-220, 200, Selection));
        Assert.True(state.CommitStroke());
        Assert.Equal(3, state.CommittedItems.Count);

        // 切对象整擦：先测试中途 CancelStroke 原地恢复
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetEraserMode(AnnotationEraserMode.Object);
        Assert.True(state.HitTestObjectEraserCandidate(-440, 170) >= 0);

        Assert.True(state.BeginStroke(-440, 170, Selection));
        Assert.Equal(2, state.CommittedItems.Count); // 即划即消
        state.CancelStroke();
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);

        // 正式单次拖拽手势横扫全部 3 个图元 -> 实时清空，松手打包单条原子历史
        Assert.True(state.BeginStroke(-440, 170, Selection));
        Assert.True(state.UpdateStroke(-350, 170, Selection));
        Assert.True(state.UpdateStroke(-255, 170, Selection));
        Assert.Empty(state.CommittedItems);
        Assert.True(state.CommitStroke());
        Assert.Empty(state.CommittedItems);

        // 一次 Undo 恢复整笔划掉的 3 个图元且 Z-order 严丝合缝
        Assert.True(state.Undo());
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);
        Assert.IsType<ArrowAnnotation>(state.CommittedItems[1]);
        Assert.IsType<HighlighterRectAnnotation>(state.CommittedItems[2]);

        // 一次 Redo 再次全部移除
        Assert.True(state.Redo());
        Assert.Empty(state.CommittedItems);
    }
}
