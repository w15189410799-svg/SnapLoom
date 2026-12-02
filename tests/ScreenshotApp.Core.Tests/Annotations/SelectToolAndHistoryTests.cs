using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class SelectToolAndHistoryTests
{
    private static readonly PixelRect Selection = new(-500, 100, 360, 260);

    [Fact]
    public void SelectTool_ReverseZOrderHitTest_SkipsNonVectorTools_HandlesHollowAndActiveHandles()
    {
        AnnotationSessionState state = new();

        // [0] 实心红矩形 (-480..-340, 120..220)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Fill);
        state.SetColor(AnnotationColor.Red);
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.True(state.UpdateStroke(-341, 219, Selection));
        Assert.True(state.CommitStroke());

        // [1] 空心绿矩形 (-440..-320, 140..230)，与 [0] 部分重叠
        state.CommitActiveAnnotation();
        state.SetShapeFillMode(AnnotationShapeFillMode.Stroke);
        state.SetColor(AnnotationColor.Green);
        Assert.True(state.BeginStroke(-440, 140, Selection));
        Assert.True(state.UpdateStroke(-321, 229, Selection));
        Assert.True(state.CommitStroke());

        // [2] 拉框马赛克、[3] 画笔、[4] 拉框记号笔、[5] 拉框橡皮擦（全部不可选）
        state.SelectToolGroup(AnnotationToolGroup.Mosaic);
        state.SetRegionDrawMode(AnnotationTool.Mosaic, AnnotationRegionDrawMode.Rectangle);
        Assert.True(state.BeginStroke(-470, 130, Selection));
        Assert.True(state.UpdateStroke(-390, 200, Selection));
        Assert.True(state.CommitStroke());

        state.SelectToolGroup(AnnotationToolGroup.Pen);
        Assert.True(state.BeginStroke(-460, 160, Selection));
        Assert.True(state.UpdateStroke(-380, 160, Selection));
        Assert.True(state.CommitStroke());

        state.SelectToolGroup(AnnotationToolGroup.Highlighter);
        state.SetRegionDrawMode(AnnotationTool.Highlighter, AnnotationRegionDrawMode.Rectangle);
        Assert.True(state.BeginStroke(-460, 150, Selection));
        Assert.True(state.UpdateStroke(-370, 200, Selection));
        Assert.True(state.CommitStroke());

        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetRegionDrawMode(AnnotationTool.Eraser, AnnotationRegionDrawMode.Rectangle);
        Assert.True(state.BeginStroke(-200, 130, Selection));
        Assert.True(state.UpdateStroke(-150, 175, Selection));
        Assert.True(state.CommitStroke());

        // [6] 三点折线箭头
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.True(state.BeginStroke(-360, 260, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-360, 260, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-280, 260, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-280, 320, Selection));
        Assert.True(state.FinishOrCancelClickPlacingPolyline());

        // [7] 文字标注
        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(state.BeginTextEdit(-470, 280, Selection));
        state.UpdateTextDraft("Hello");
        Assert.True(state.CommitTextEdit());

        Assert.Equal(8, state.CommittedItems.Count);

        // 切到选择工具：自动固化活跃文字，进入待选态
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.Equal(AnnotationTool.Select, state.ActiveTool);
        Assert.True(state.IsSelectToolActive);
        Assert.False(state.HasActiveAnnotation);

        // 1a. 点击独立橡皮擦区域 (-175, 150) -> 跳过非矢量橡皮擦，不产生误选
        Assert.False(state.TrySelectAnnotationAt(-175, 150, Selection));
        Assert.False(state.HasActiveAnnotation);

        // 1b. 点击马赛克/画笔/记号笔叠加区且位于 [1] 空心内部、[0] 实心矩形内 -> 跳过涂抹类与空心内部，精准命中 [0]
        Assert.True(state.TrySelectAnnotationAt(-400, 175, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);
        Assert.True(state.IsHistoricalSelectionActive);

        // 2. 点击 [1] 空心绿矩形边框未擦除段（即使被马赛克覆盖）-> 逆序优先命中顶层 [1]
        Assert.True(state.TrySelectAnnotationAt(-440, 145, Selection));
        Assert.Equal(1, state.ActiveAnnotationIndex);

        // 3. 选中 [0] 后，[0] 的可见角锚点 (-340, 120) 在最顶层优先命中 TopRight
        Assert.True(state.TrySelectAnnotationAt(-470, 130, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);
        AnnotationSelectionHit cornerHit = state.HitTestForSelectTool(-340, 120, Selection);
        Assert.Equal(new AnnotationSelectionHit(0, AnnotationEditHandle.TopRight, -1), cornerHit);

        // 4. 命中 [6] 多顶点折线箭头与中间顶点锚点
        Assert.True(state.TrySelectAnnotationAt(-280, 290, Selection));
        Assert.Equal(6, state.ActiveAnnotationIndex);
        AnnotationSelectionHit vertexHit = state.HitTestForSelectTool(-280, 260, Selection);
        Assert.Equal(new AnnotationSelectionHit(6, AnnotationEditHandle.PolylineVertex, 1), vertexHit);

        // 5. 命中 [7] 文字标注
        Assert.True(state.TrySelectAnnotationAt(-450, 292, Selection));
        Assert.Equal(7, state.ActiveAnnotationIndex);

        // 6. 点击空白处仅取消选中，停留在选择工具待选态，不触发新绘制
        Assert.False(state.TrySelectAndBeginDragAt(-180, 120, Selection));
        Assert.False(state.HasActiveAnnotation);
        Assert.Equal(AnnotationTool.Select, state.ActiveTool);
        Assert.Null(state.InProgressItem);

        // 7. 再次点击选择工具退回选区微调态
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.Equal(AnnotationTool.None, state.ActiveTool);
    }

    [Fact]
    public void SelectTool_ModifyingLowerIndexedShape_PreservesExactZOrderUnderMosaicInSkiaBake()
    {
        AnnotationSessionState state = new();

        // [0] 实心红矩形 (-480..-340, 120..220)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Fill);
        state.SetColor(AnnotationColor.Red);
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.True(state.UpdateStroke(-341, 219, Selection));
        Assert.True(state.CommitStroke());

        // [1] 拉框马赛克 (-440..-380, 140..200) 覆盖在 [0] 正中央
        state.SelectToolGroup(AnnotationToolGroup.Mosaic);
        state.SetRegionDrawMode(AnnotationTool.Mosaic, AnnotationRegionDrawMode.Rectangle);
        Assert.True(state.BeginStroke(-440, 140, Selection));
        Assert.True(state.UpdateStroke(-381, 199, Selection));
        Assert.True(state.CommitStroke());

        // [2] 顶部蓝色箭头
        state.SelectToolGroup(AnnotationToolGroup.Line);
        state.SetColor(AnnotationColor.Blue);
        Assert.True(state.BeginStroke(-300, 140, Selection));
        Assert.True(state.UpdateStroke(-200, 140, Selection));
        Assert.True(state.CommitStroke());

        // 切到选择工具回选底层 [0]，平移并改色为绿色 + 圆角矩形
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.True(state.TrySelectAndBeginDragAt(-465, 135, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);
        Assert.True(state.UpdateActiveHandleEdit(-455, 145, Selection));
        state.EndActiveHandleEdit();
        state.SetColor(AnnotationColor.Green);
        Assert.True(state.SetShapeKind(AnnotationShapeKind.RoundedRectangle));

        // 严格保持原 Z-order 索引：[0]=圆角绿矩形，[1]=马赛克，[2]=蓝色箭头
        Assert.Equal(3, state.CommittedItems.Count);
        RoundedRectangleAnnotation editedRect = Assert.IsType<RoundedRectangleAnnotation>(state.CommittedItems[0]);
        Assert.Equal(new PixelRect(-470, 130, 140, 100), editedRect.Bounds);
        Assert.IsType<MosaicRectAnnotation>(state.CommittedItems[1]);
        Assert.IsType<ArrowAnnotation>(state.CommittedItems[2]);

        // SkiaSharp 烘焙验证：纯蓝底图 (10, 20, 220) 上，马赛克覆在 [0] 上方，中心点 (-410, 170) 必须保持底图蓝色而非被绿框盖住
        CapturedImage baseImg = CreateSolidImage(Selection, r: 10, g: 20, b: 220);
        CapturedImage baked = AnnotationRenderer.Render(baseImg, state.CommitPendingAndGetSnapshot());
        ReadOnlySpan<byte> px = baked.GetPixelBytes();

        // 未被马赛克覆盖的 [0] 左侧 (-455, 170) -> 局部 (45, 70) 为绿色
        (byte gr, byte gg, byte gb) = ReadRgb(px, baked.Stride, 45, 70);
        Assert.True(gg > 170 && gr < 80, $"Expected green shape pixel at (45,70), got ({gr},{gg},{gb})");

        // 被 [1] 马赛克覆盖的中心 (-410, 170) -> 局部 (90, 70) 仍为马赛克采样的原蓝底色
        Assert.Equal((10, 20, 220), ReadRgb(px, baked.Stride, 90, 70));
    }

    [Fact]
    public void SelectTool_AtomicOperationLevelUndoRedo_WorksAcrossAllMutationsAndPreservesPreferences()
    {
        AnnotationSessionState state = new();

        // [0] 空心红矩形 (-480..-380, 120..200)
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetShapeKind(AnnotationShapeKind.Rectangle);
        state.SetShapeFillMode(AnnotationShapeFillMode.Stroke);
        state.SetColor(AnnotationColor.Red);
        state.SetSizePreset(AnnotationSizePreset.Medium, activeDpiScale: 1.0);
        Assert.True(state.BeginStroke(-480, 120, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(-381, 199, Selection));
        Assert.True(state.CommitStroke());
        RectangleAnnotation origShape = Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);

        // [1] 马赛克作为中间层哨兵
        state.SelectToolGroup(AnnotationToolGroup.Mosaic);
        state.SetRegionDrawMode(AnnotationTool.Mosaic, AnnotationRegionDrawMode.Rectangle);
        Assert.True(state.BeginStroke(-360, 120, Selection));
        Assert.True(state.UpdateStroke(-330, 150, Selection));
        Assert.True(state.CommitStroke());
        MosaicRectAnnotation origMosaic = Assert.IsType<MosaicRectAnnotation>(state.CommittedItems[1]);

        // [2] 3 点箭头折线
        state.SelectToolGroup(AnnotationToolGroup.Line);
        state.SetLineKind(AnnotationLineKind.Arrow);
        Assert.True(state.BeginStroke(-300, 140, Selection, dpiScale: 1.0));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-300, 140, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-240, 140, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-240, 210, Selection));
        Assert.True(state.FinishOrCancelClickPlacingPolyline());
        ArrowAnnotation origArrow = Assert.IsType<ArrowAnnotation>(state.CommittedItems[2]);

        // [3] 文字 "Alpha"
        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(state.BeginTextEdit(-460, 240, Selection, dpiScale: 1.0));
        state.UpdateTextDraft("Alpha");
        Assert.True(state.CommitTextEdit());
        TextAnnotation origText = Assert.IsType<TextAnnotation>(state.CommittedItems[3]);

        // 切入选择工具依次执行 11 次原子变更（平移、缩放、改色、改线宽、改填充、改形状、改拐点、箭头转直线、改文字、删底层框、清空文字删）
        state.SelectToolGroup(AnnotationToolGroup.Select);

        // Op 1: 平移 [0]
        Assert.True(state.TrySelectAndBeginDragAt(-430, 120, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-420, 130, Selection));
        state.EndActiveHandleEdit();
        RectangleAnnotation s1 = Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);
        Assert.Equal(new PixelRect(-470, 130, 100, 80), s1.Bounds);

        // Op 2: 缩放 [0] 右下角
        Assert.True(state.TrySelectAndBeginDragAt(-370, 210, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-351, 229, Selection));
        state.EndActiveHandleEdit();
        RectangleAnnotation s2 = Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);
        Assert.Equal(new PixelRect(-470, 130, 120, 100), s2.Bounds);

        // Op 3~6: 改色 / 改线宽 / 改填充 / 改形状（不得污染全局绘制偏好）
        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.0, Selection);
        Assert.True(state.SetShapeFillMode(AnnotationShapeFillMode.Fill));
        Assert.True(state.SetShapeKind(AnnotationShapeKind.Ellipse));
        EllipseAnnotation s6 = Assert.IsType<EllipseAnnotation>(state.CommittedItems[0]);
        Assert.Equal(AnnotationColor.Blue, s6.Color);
        Assert.Equal(AnnotationShapeFillMode.Fill, s6.FillMode);
        Assert.Equal(AnnotationStyleMetrics.GetStrokeWidth(AnnotationSizePreset.Large, 1.0), s6.StrokeWidth);

        // 全局偏好严格保持不变
        Assert.Equal(AnnotationColor.Red, state.Color);
        Assert.Equal(AnnotationSizePreset.Medium, state.SizePreset);
        Assert.Equal(AnnotationShapeKind.Rectangle, state.ShapeKind);
        Assert.Equal(AnnotationShapeFillMode.Stroke, state.ShapeFillMode);

        // Op 7~8: 选中 [2] 拖拐点并转为直线
        Assert.True(state.TrySelectAnnotationAt(-270, 140, Selection));
        Assert.Equal(2, state.ActiveAnnotationIndex);
        Assert.True(state.TrySelectAndBeginDragAt(-240, 140, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-220, 160, Selection));
        state.EndActiveHandleEdit();
        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        LineAnnotation lineAfterOp8 = Assert.IsType<LineAnnotation>(state.CommittedItems[2]);
        Assert.Equal(new PixelPoint(-220, 160), lineAfterOp8.Points[1]);
        Assert.Equal(AnnotationLineKind.Arrow, state.LineKind); // 全局偏好不变

        // Op 9: 双击重编 [3] 文字 "Alpha" -> "Beta"
        Assert.True(state.TrySelectAnnotationAt(-440, 250, Selection));
        Assert.Equal(3, state.ActiveAnnotationIndex);
        Assert.True(state.BeginReeditActiveText());
        Assert.Equal(3, state.HiddenReeditTextIndex);
        state.UpdateTextDraft("Beta");
        Assert.True(state.CommitTextEdit());
        TextAnnotation textAfterOp9 = Assert.IsType<TextAnnotation>(state.CommittedItems[3]);
        Assert.Equal("Beta", textAfterOp9.Text);

        // Op 10: 删除底层 [0]（此后列表变为 [0]=Mosaic, [1]=Line, [2]=Text）
        Assert.True(state.TrySelectAnnotationAt(-410, 180, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);
        Assert.True(state.DeleteActiveAnnotation());
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.Equal(origMosaic, state.CommittedItems[0]);

        // Op 11: 清空文字提交 -> 按可撤销删除处理
        Assert.True(state.TrySelectAnnotationAt(-440, 250, Selection));
        Assert.Equal(2, state.ActiveAnnotationIndex);
        Assert.True(state.BeginReeditActiveText());
        state.UpdateTextDraft("   ");
        Assert.False(state.CommitTextEdit());
        Assert.Equal(2, state.CommittedItems.Count);

        // 逐步撤销全部 11 步并校验原位恢复，绝不误删原图元
        Assert.True(state.Undo()); // Undo Op 11 -> Text "Beta" 回到索引 2
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.Equal(textAfterOp9, state.CommittedItems[2]);
        Assert.Equal(2, state.ActiveAnnotationIndex);

        Assert.True(state.Undo()); // Undo Op 10 -> Ellipse s6 精确插回索引 0（仍在 Mosaic 之下）
        Assert.Equal(4, state.CommittedItems.Count);
        Assert.Equal(s6, state.CommittedItems[0]);
        Assert.Equal(origMosaic, state.CommittedItems[1]);
        Assert.Equal(0, state.ActiveAnnotationIndex);

        Assert.True(state.Undo()); // Undo Op 9 -> Text "Alpha"
        Assert.Equal(origText, state.CommittedItems[3]);

        Assert.True(state.Undo()); // Undo Op 8 -> Line 回退为 Arrow
        Assert.IsType<ArrowAnnotation>(state.CommittedItems[2]);

        Assert.True(state.Undo()); // Undo Op 7 -> Arrow 顶点复原
        Assert.Equal(origArrow, state.CommittedItems[2]);

        for (int i = 0; i < 6; i++)
        {
            Assert.True(state.Undo()); // Undo Op 6..1
        }

        // 撤销完 11 步编辑后，4 个原始标注完好无损且 Z-order 丝毫未变
        Assert.Equal(4, state.CommittedItems.Count);
        Assert.Equal(origShape, state.CommittedItems[0]);
        Assert.Equal(origMosaic, state.CommittedItems[1]);
        Assert.Equal(origArrow, state.CommittedItems[2]);
        Assert.Equal(origText, state.CommittedItems[3]);

        // 重做全部 11 步并核对终态
        for (int i = 0; i < 11; i++)
        {
            Assert.True(state.Redo());
        }

        Assert.Equal(2, state.CommittedItems.Count);
        Assert.Equal(origMosaic, state.CommittedItems[0]);
        Assert.Equal(lineAfterOp8, state.CommittedItems[1]);
        Assert.False(state.CanRedo);
    }

    [Fact]
    public void SelectTool_ZeroNoiseGuards_PresetInference_AndTask12ZeroRegression()
    {
        AnnotationSessionState state = new();

        // 准备 [0] 矩形与 [1] 文字，再准备一条待重做项验证纯无操作不清空 Redo 栈
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-480, 120, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-401, 179, Selection));
        Assert.True(state.CommitStroke());

        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(state.BeginTextEdit(-460, 220, Selection, dpiScale: 1.5));
        state.UpdateTextDraft("Keep");
        Assert.True(state.CommitTextEdit());

        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-300, 120, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-240, 170, Selection));
        Assert.True(state.CommitStroke());
        Assert.True(state.Undo()); // 留一个 Redo 条目作为噪点探针
        Assert.True(state.CanRedo);

        state.SelectToolGroup(AnnotationToolGroup.Select);

        // 1. 仅选中、零位移点击、拖出去又拖回原点、无效 1x1 拖拽回滚、右键取消拖拽、点相同颜色/大小/形状/填充、点空白取消选中 -> 均零噪点且不破坏 Redo
        Assert.True(state.TrySelectAndBeginDragAt(-440, 120, Selection, dpiScale: 1.5));
        state.EndActiveHandleEdit();
        Assert.True(state.CanRedo);

        Assert.True(state.TrySelectAndBeginDragAt(-440, 120, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateActiveHandleEdit(-420, 140, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-440, 120, Selection));
        state.EndActiveHandleEdit();
        Assert.True(state.CanRedo);

        Assert.True(state.TrySelectAndBeginDragAt(-400, 180, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateActiveHandleEdit(-480, 120, Selection)); // 1x1 非法尺寸
        state.EndActiveHandleEdit();
        Assert.Equal(new PixelRect(-480, 120, 80, 60), Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]).Bounds);
        Assert.True(state.CanRedo);

        Assert.True(state.TrySelectAndBeginDragAt(-440, 120, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateActiveHandleEdit(-410, 150, Selection));
        state.CancelActiveHandleEdit();
        Assert.True(state.CanRedo);

        state.SetColor(AnnotationColor.Red);
        state.SetSizePreset(AnnotationSizePreset.Medium, activeDpiScale: 1.5, Selection);
        Assert.False(state.SetShapeKind(AnnotationShapeKind.Rectangle));
        Assert.False(state.SetShapeFillMode(AnnotationShapeFillMode.Stroke));
        Assert.True(state.CanRedo);

        // 2. 双击重编文字按 Esc 取消 / 未改动直接提交 -> 均零噪点且不破坏 Redo
        Assert.True(state.TrySelectAnnotationAt(-440, 232, Selection, dpiScale: 1.5));
        Assert.True(state.BeginReeditActiveText());
        state.UpdateTextDraft("Discarded");
        Assert.True(state.CancelTextEdit());
        Assert.Equal("Keep", Assert.IsType<TextAnnotation>(state.CommittedItems[1]).Text);
        Assert.True(state.CanRedo);

        Assert.True(state.BeginReeditActiveText());
        Assert.True(state.CommitTextEdit());
        Assert.Equal("Keep", Assert.IsType<TextAnnotation>(state.CommittedItems[1]).Text);
        Assert.True(state.CanRedo);

        Assert.False(state.TrySelectAndBeginDragAt(-200, 300, Selection, dpiScale: 1.5));
        Assert.True(state.CanRedo);

        // 3. Task 12 零回归：新画图形编辑后按 1 次 Ctrl+Z 直接撤销新图形
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-320, 200, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-241, 259, Selection));
        Assert.True(state.CommitStroke());
        Assert.Equal(3, state.CommittedItems.Count);
        state.SetColor(AnnotationColor.Green);
        Assert.True(state.TryBeginActiveHandleEdit(-280, 200, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateActiveHandleEdit(-260, 210, Selection));
        state.EndActiveHandleEdit();
        Assert.True(state.Undo());
        Assert.Equal(2, state.CommittedItems.Count);

        // 4. 线宽/字号三档反推覆盖 100%/150%/200% DPI
        foreach (double dpi in new[] { 1.0, 1.5, 2.0 })
        {
            foreach (AnnotationSizePreset preset in Enum.GetValues<AnnotationSizePreset>())
            {
                Assert.Equal(preset, AnnotationStyleMetrics.InferStrokeSizePreset(AnnotationStyleMetrics.GetStrokeWidth(preset, dpi), dpi));
                Assert.Equal(preset, AnnotationStyleMetrics.InferFontSizePreset(AnnotationStyleMetrics.GetFontSize(preset, dpi), dpi));
            }
        }
    }

    [Fact]
    public void SelectTool_ReviewGuards_ClickJitterDeadzone_AndDiscreteEditDuringInvalidDragRollback()
    {
        AnnotationSessionState state = new();

        // [0] 80x60 矩形，[1] 箭头，[2] 文字，再准备一条待重做项作为零噪点探针
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-480, 120, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-401, 179, Selection));
        Assert.True(state.CommitStroke());
        RectangleAnnotation origRect = Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);

        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.True(state.BeginStroke(-360, 150, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-260, 150, Selection));
        Assert.True(state.CommitStroke());
        ArrowAnnotation origArrow = Assert.IsType<ArrowAnnotation>(state.CommittedItems[1]);

        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(state.BeginTextEdit(-460, 220, Selection, dpiScale: 1.5));
        state.UpdateTextDraft("Keep");
        Assert.True(state.CommitTextEdit());
        TextAnnotation origText = Assert.IsType<TextAnnotation>(state.CommittedItems[2]);

        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-240, 220, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-180, 270, Selection));
        Assert.True(state.CommitStroke());
        Assert.True(state.Undo());
        Assert.True(state.CanRedo);

        state.SelectToolGroup(AnnotationToolGroup.Select);

        // 1. 150% DPI 下单击选中图形发生 1~2px 自然手抖：不位移、不写撤销记录、不清空 Redo 栈
        Assert.True(state.TrySelectAndBeginDragAt(-460, 120, Selection, dpiScale: 1.5));
        Assert.False(state.UpdateActiveHandleEdit(-459, 121, Selection));
        Assert.False(state.UpdateActiveHandleEdit(-458, 122, Selection));
        state.EndActiveHandleEdit();
        Assert.Equal(origRect, state.CommittedItems[0]);
        Assert.True(state.CanRedo);

        // 超过死区后可按原始起点精细回拉到 +2px 落位，随后撤销复原
        Assert.True(state.TrySelectAndBeginDragAt(-460, 120, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateActiveHandleEdit(-454, 120, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-458, 120, Selection));
        state.EndActiveHandleEdit();
        Assert.Equal(new PixelRect(-478, 120, 80, 60), Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]).Bounds);
        Assert.True(state.Undo());
        Assert.Equal(origRect, state.CommittedItems[0]);

        // 2. 双击历史文字第 1 击发生 2px 抖动后再进入重编：仅产生 1 条改字撤销记录（1 次 Ctrl+Z 即完全还原）
        Assert.True(state.TrySelectAndBeginDragAt(-440, 232, Selection, dpiScale: 1.5));
        Assert.False(state.UpdateActiveHandleEdit(-438, 233, Selection));
        state.EndActiveHandleEdit();
        Assert.Equal(origText, state.CommittedItems[2]);
        Assert.True(state.CanRedo);

        Assert.True(state.BeginReeditActiveText());
        state.UpdateTextDraft("Edited");
        Assert.True(state.CommitTextEdit());
        Assert.Equal("Edited", Assert.IsType<TextAnnotation>(state.CommittedItems[2]).Text);
        Assert.Equal(origText.Anchor, Assert.IsType<TextAnnotation>(state.CommittedItems[2]).Anchor);
        Assert.True(state.Undo());
        Assert.Equal(origText, state.CommittedItems[2]);

        // 3. 拖拽图形至 1x1 非法尺寸途中触发离散改色/改形状：必须先回滚非法尺寸至合法原尺寸，再应用颜色/形状变更
        Assert.True(state.TrySelectAnnotationAt(-440, 120, Selection, dpiScale: 1.5));
        Assert.True(state.TrySelectAndBeginDragAt(-400, 180, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateActiveHandleEdit(-480, 120, Selection)); // 临时 1x1 非法尺寸
        Assert.Equal(1, Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]).Bounds.Width);

        state.SetColor(AnnotationColor.Blue);
        Assert.False(state.IsDraggingActiveHandle);
        RectangleAnnotation recoloredValid = Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);
        Assert.Equal(origRect.Bounds, recoloredValid.Bounds);
        Assert.Equal(AnnotationColor.Blue, recoloredValid.Color);

        Assert.True(state.Undo());
        Assert.Equal(origRect, state.CommittedItems[0]);

        // 4. 拖拽箭头终点至起点重叠（0px 非法长度）途中切换为直线：必须先回滚合法端点，再转为合法直线
        Assert.True(state.TrySelectAnnotationAt(-310, 150, Selection, dpiScale: 1.5));
        Assert.True(state.TrySelectAndBeginDragAt(-260, 150, Selection, dpiScale: 1.5));
        Assert.True(state.UpdateActiveHandleEdit(-360, 150, Selection)); // 0px 非法长度
        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        Assert.False(state.IsDraggingActiveHandle);

        LineAnnotation validLine = Assert.IsType<LineAnnotation>(state.CommittedItems[1]);
        Assert.Equal(origArrow.Points, validLine.Points);
        Assert.True(state.Undo());
        Assert.Equal(origArrow, state.CommittedItems[1]);
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte r, byte g, byte b)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }

    private static (byte R, byte G, byte B) ReadRgb(ReadOnlySpan<byte> bgra, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }
}
