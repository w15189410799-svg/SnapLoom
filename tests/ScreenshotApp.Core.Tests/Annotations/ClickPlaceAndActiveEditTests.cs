using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class ClickPlaceAndActiveEditTests
{
    private static readonly PixelRect Selection = new(-500, 100, 300, 200);

    [Fact]
    public void LineAndArrow_AutoDistinguishDragAndClickPlace_WithShiftSnapAndShortCancel()
    {
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.Equal(AnnotationTool.Arrow, state.ActiveTool);

        // 1. 位移 >= 4px 的拖拽松手直接完成并进入活跃编辑态
        Assert.True(state.BeginStroke(-450, 150, Selection));
        Assert.True(state.UpdateStroke(-446, 150, Selection));
        Assert.Equal(StrokeReleaseResult.Committed, state.CompleteOrEnterClickPlacement(-446, 150, Selection));
        Assert.False(state.IsClickPlacingLine);
        Assert.True(state.HasActiveAnnotation);
        Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);

        // 2. 短单击 (< 4px) 进入单点待落终点态，支持移动实时预览与中途切换 Shift 45° 保角钳位
        Assert.True(state.BeginStroke(-360, 120, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-358, 121, Selection));
        Assert.True(state.IsClickPlacingLine);
        Assert.True(state.IsDrawing);

        Assert.True(state.UpdateStroke(-260, 20, Selection, lockAngle: false));
        Assert.True(state.UpdateActiveStrokeConstraint(Selection, lockAngle: true));
        ArrowAnnotation snappedPreview = Assert.IsType<ArrowAnnotation>(state.InProgressItem);
        Assert.Equal(new PixelPoint(-340, 100), snappedPreview.End);

        // 3. 过短二次单击 (< MinArrowLengthPixels) 自动取消不生成废线
        int countBeforeShortClick = state.CommittedItems.Count;
        Assert.False(state.CompleteClickPlacement(-359, 121, Selection));
        Assert.False(state.IsClickPlacingLine);
        Assert.False(state.IsDrawing);
        Assert.Equal(countBeforeShortClick, state.CommittedItems.Count);

        // 4. 直线子模式同样支持单点定位并在二次单击后进入活跃编辑态
        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        Assert.True(state.BeginStroke(-480, 220, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-479, 220, Selection));
        Assert.True(state.IsClickPlacingLine);
        Assert.True(state.CompleteClickPlacement(-300, 232, Selection, lockAngle: true));
        Assert.False(state.IsClickPlacingLine);
        LineAnnotation placedLine = Assert.IsType<LineAnnotation>(state.ActiveAnnotation);
        Assert.Equal(new PixelPoint(-480, 220), placedLine.Start);
        Assert.Equal(new PixelPoint(-300, 220), placedLine.End);

        // 5. 切换工具或导出快照前自动取消未落地的单点预览
        Assert.True(state.BeginStroke(-400, 250, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-400, 250, Selection));
        Assert.True(state.IsClickPlacingLine);
        IReadOnlyList<AnnotationItem> snapshot = state.CommitPendingAndGetSnapshot();
        Assert.False(state.IsClickPlacingLine);
        Assert.False(state.HasActiveAnnotation);
        Assert.Equal(2, snapshot.Count);
    }

    [Fact]
    public void ActiveEditMath_HitTestHandlesBordersAndTransforms_SupportFlipShiftAndClampedTranslate()
    {
        // 1. 线条/箭头命中：端点优先，轴身按 DPI 容差 (~6px) 命中，远离未命中
        ArrowAnnotation arrow = new(new PixelPoint(-440, 180), new PixelPoint(-320, 180), AnnotationColor.Red, 4f);
        Assert.Equal(AnnotationEditHandle.LineStart, AnnotationEditMath.HitTest(arrow, -442, 182, dpiScale: 1.5));
        Assert.Equal(AnnotationEditHandle.LineEnd, AnnotationEditMath.HitTest(arrow, -318, 178, dpiScale: 1.5));
        Assert.Equal(AnnotationEditHandle.Body, AnnotationEditMath.HitTest(arrow, -380, 187, dpiScale: 1.5));
        Assert.Equal(AnnotationEditHandle.None, AnnotationEditMath.HitTest(arrow, -380, 210, dpiScale: 1.5));

        // 线条平移碰到右/下边界时保长度与角度刚性钳位
        (PixelPoint movedStart, PixelPoint movedEnd) = AnnotationEditMath.TranslateLineClamped(
            new PixelPoint(-440, 180),
            new PixelPoint(-340, 240),
            deltaX: 500,
            deltaY: 500,
            Selection);
        Assert.Equal(100, movedEnd.X - movedStart.X);
        Assert.Equal(60, movedEnd.Y - movedStart.Y);
        Assert.Equal(Selection.Right - 1, movedEnd.X);
        Assert.Equal(Selection.Bottom - 1, movedEnd.Y);

        // 2. 空心图形：8 向锚点命中、边框命中、空心内部返回 None；实心椭圆内部命中、外接角返回 None
        RectangleAnnotation hollowRect = new(new PixelRect(-460, 130, 120, 80), AnnotationColor.Green, 4f, AnnotationShapeFillMode.Stroke);
        Assert.Equal(AnnotationEditHandle.TopLeft, AnnotationEditMath.HitTest(hollowRect, -460, 130));
        Assert.Equal(AnnotationEditHandle.BottomRight, AnnotationEditMath.HitTest(hollowRect, -340, 210));
        Assert.Equal(AnnotationEditHandle.Top, AnnotationEditMath.HitTest(hollowRect, -400, 130));
        Assert.Equal(AnnotationEditHandle.Body, AnnotationEditMath.HitTest(hollowRect, -420, 133));
        Assert.Equal(AnnotationEditHandle.None, AnnotationEditMath.HitTest(hollowRect, -400, 170));

        EllipseAnnotation filledEllipse = new(new PixelRect(-460, 130, 120, 80), AnnotationColor.Blue, 4f, AnnotationShapeFillMode.Fill);
        Assert.Equal(AnnotationEditHandle.Body, AnnotationEditMath.HitTest(filledEllipse, -400, 170));
        Assert.Equal(AnnotationEditHandle.None, AnnotationEditMath.HitTest(filledEllipse, -451, 136));

        // 3. 图形 8 向缩放：支持反向拉越自动翻转 + Shift 正形边界保比例钳位 + 平移不越界
        PixelRect flippedCorner = AnnotationEditMath.ResizeShapeBounds(
            hollowRect.Bounds,
            AnnotationEditHandle.BottomRight,
            new PixelPoint(-490, 110),
            Selection,
            lockAspectRatio: false);
        Assert.Equal(-490, flippedCorner.Left);
        Assert.Equal(-459, flippedCorner.Right);
        Assert.Equal(110, flippedCorner.Top);
        Assert.Equal(131, flippedCorner.Bottom);

        PixelRect flippedEdge = AnnotationEditMath.ResizeShapeBounds(
            hollowRect.Bounds,
            AnnotationEditHandle.Right,
            new PixelPoint(-485, 170),
            Selection,
            lockAspectRatio: false);
        Assert.Equal(-485, flippedEdge.Left);
        Assert.Equal(-459, flippedEdge.Right);
        Assert.Equal(hollowRect.Bounds.Height, flippedEdge.Height);

        PixelRect shiftClampedSquare = AnnotationEditMath.ResizeShapeBounds(
            hollowRect.Bounds,
            AnnotationEditHandle.BottomRight,
            new PixelPoint(-220, 450),
            Selection,
            lockAspectRatio: true);
        Assert.Equal(shiftClampedSquare.Width, shiftClampedSquare.Height);
        Assert.Equal(Selection.Bottom, shiftClampedSquare.Bottom);
        Assert.True(shiftClampedSquare.Right <= Selection.Right);

        PixelRect translated = AnnotationEditMath.TranslateRectClamped(hollowRect.Bounds, deltaX: -500, deltaY: 500, Selection);
        Assert.Equal(Selection.Left, translated.Left);
        Assert.Equal(Selection.Bottom, translated.Bottom);
        Assert.Equal(hollowRect.Bounds.Width, translated.Width);
        Assert.Equal(hollowRect.Bounds.Height, translated.Height);
    }

    [Fact]
    public void ActiveAnnotation_ScopeLiveStyleSyncTextReeditDeleteUndoRedoAndBakeConsistency()
    {
        AnnotationSessionState state = new();

        // 1. 图形绘制后进入活跃编辑态，二级属性栏实时修改颜色、粗细、子类型、实心/空心并同步偏好
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-480, 120, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(-400, 180, Selection));
        Assert.True(state.CommitStroke());
        Assert.True(state.HasActiveAnnotation);
        Assert.IsType<RectangleAnnotation>(state.ActiveAnnotation);

        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.0, Selection);
        Assert.True(state.SetShapeKind(AnnotationShapeKind.Ellipse));
        Assert.True(state.SetShapeFillMode(AnnotationShapeFillMode.Fill));

        EllipseAnnotation morphed = Assert.IsType<EllipseAnnotation>(state.ActiveAnnotation);
        Assert.Equal(AnnotationColor.Blue, morphed.Color);
        Assert.Equal(AnnotationShapeFillMode.Fill, morphed.FillMode);
        Assert.Equal(AnnotationStyleMetrics.GetStrokeWidth(AnnotationSizePreset.Large, 1.0), morphed.StrokeWidth);
        Assert.Equal(AnnotationColor.Blue, state.Color);
        Assert.Equal(AnnotationShapeKind.Ellipse, state.ShapeKind);
        Assert.Equal(AnnotationShapeFillMode.Fill, state.ShapeFillMode);

        // 拖拽微调位置
        Assert.True(state.TryBeginActiveHandleEdit(-440, 150, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-420, 165, Selection));
        state.EndActiveHandleEdit();
        EllipseAnnotation movedShape = Assert.IsType<EllipseAnnotation>(state.ActiveAnnotation);
        Assert.Equal(-460, movedShape.Bounds.Left);
        Assert.Equal(135, movedShape.Bounds.Top);

        // 2. 线条活跃编辑态支持箭头 <-> 直线实时互转，及 Ctrl+Z / Ctrl+Y 与 Delete 可撤销
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.False(state.HasActiveAnnotation); // 切大类自动固化前一个活跃图形

        Assert.True(state.BeginStroke(-450, 220, Selection));
        Assert.True(state.UpdateStroke(-350, 220, Selection));
        Assert.True(state.CommitStroke());
        Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);

        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        Assert.IsType<LineAnnotation>(state.ActiveAnnotation);

        // Delete 删除活跃标注，Ctrl+Z 撤销恢复，Ctrl+Y 再次删除
        Assert.True(state.DeleteActiveAnnotation());
        Assert.False(state.HasActiveAnnotation);
        Assert.Single(state.CommittedItems);
        Assert.True(state.CanUndo);

        Assert.True(state.Undo());
        Assert.Equal(2, state.CommittedItems.Count);
        Assert.IsType<LineAnnotation>(state.ActiveAnnotation);

        Assert.True(state.Redo());
        Assert.Single(state.CommittedItems);
        Assert.False(state.HasActiveAnnotation);

        // 3. 文字提交后进入活跃编辑态：实时改色改字号、平移、双击重编取消恢复与提交覆盖
        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(state.BeginTextEdit(-460, 240, Selection, dpiScale: 1.0));
        state.UpdateTextDraft("Helo");
        Assert.True(state.CommitTextEdit());
        TextAnnotation activeText = Assert.IsType<TextAnnotation>(state.ActiveAnnotation);
        Assert.Equal("Helo", activeText.Text);

        state.SetColor(AnnotationColor.Green);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.0, Selection);
        activeText = Assert.IsType<TextAnnotation>(state.ActiveAnnotation);
        Assert.Equal(AnnotationColor.Green, activeText.Color);
        Assert.Equal(AnnotationStyleMetrics.GetFontSize(AnnotationSizePreset.Large, 1.0), activeText.FontSize);

        // 重编按 Esc 还原原文本不丢失
        Assert.True(state.BeginReeditActiveText());
        Assert.True(state.IsReeditingActiveText);
        state.UpdateTextDraft("临时误改");
        Assert.True(state.CancelTextEdit());
        Assert.Equal("Helo", Assert.IsType<TextAnnotation>(state.ActiveAnnotation).Text);

        // 再次重编修正错别字并提交
        Assert.True(state.BeginReeditActiveText());
        state.UpdateTextDraft("Hello");
        Assert.True(state.CommitTextEdit());
        Assert.Equal("Hello", Assert.IsType<TextAnnotation>(state.ActiveAnnotation).Text);
        Assert.Equal(2, state.CommittedItems.Count);

        // 4. 画笔 / 记号笔 / 马赛克 / 橡皮擦落笔即固化，不进入活跃编辑态
        state.SelectToolGroup(AnnotationToolGroup.Pen);
        Assert.True(state.BeginStroke(-450, 260, Selection));
        Assert.True(state.UpdateStroke(-420, 260, Selection));
        Assert.True(state.CommitStroke());
        Assert.False(state.HasActiveAnnotation);

        // 5. CommitPendingAndGetSnapshot 包含全部最新微调结果且 SkiaSharp 成功烘焙
        IReadOnlyList<AnnotationItem> finalItems = state.CommitPendingAndGetSnapshot();
        Assert.Equal(3, finalItems.Count);
        Assert.IsType<EllipseAnnotation>(finalItems[0]);
        Assert.Equal("Hello", Assert.IsType<TextAnnotation>(finalItems[1]).Text);

        CapturedImage baseImage = CreateSolidImage(Selection, 20, 20, 20);
        CapturedImage baked = AnnotationRenderer.Render(baseImage, finalItems);
        ReadOnlySpan<byte> outPixels = baked.GetPixelBytes();
        int idx = (65 * baked.Stride) + (80 * 4); // 移动后实心蓝椭圆中心 (-420, 165) -> 局部 (80, 65)
        Assert.True(outPixels[idx] > 200 && outPixels[idx + 2] < 40, "Expected baked moved blue ellipse at new center.");
    }

    [Fact]
    public void ReviewGuards_EmptyUndoRedoNoOp_ZeroDisplacementHandleClick_AndDeleteDuringInvalidDrag()
    {
        // 1. 连线态下空重做栈 Redo 严格为空操作不毁预览；Ctrl+Z/Undo 只回退/取消当前预览，绝不误撤更早的已提交标注
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.True(state.BeginStroke(-450, 150, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-450, 150, Selection));
        Assert.True(state.UpdateStroke(-330, 180, Selection));
        Assert.True(state.IsClickPlacingLine);

        Assert.False(state.Redo());
        Assert.True(state.IsClickPlacingLine);
        Assert.Equal(new PixelPoint(-330, 180), Assert.IsType<ArrowAnnotation>(state.InProgressItem).End);

        // 落地箭头后 _redoStack 仍为空；零位移单击端点命中圈边缘不得跳变，拖拽途中 Redo 空栈也不得打断拖拽
        Assert.True(state.CompleteClickPlacement(-330, 180, Selection));
        ArrowAnnotation originalArrow = Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);

        Assert.True(state.TryBeginActiveHandleEdit(-323, 184, Selection, dpiScale: 1.5));
        Assert.False(state.UpdateActiveHandleEdit(-323, 184, Selection));
        Assert.False(state.UpdateActiveHandleConstraint(Selection, lockConstraint: true));
        state.EndActiveHandleEdit();
        Assert.Equal(originalArrow, state.ActiveAnnotation);

        // 拖拽箭头终点至起点重叠（临时 0px 非法状态）期间按 Redo（空栈）不打断，按 Delete 必须先回退至合法原箭头再删除入栈
        Assert.True(state.TryBeginActiveHandleEdit(-330, 180, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-450, 150, Selection));
        Assert.False(state.Redo());
        Assert.True(state.IsDraggingActiveHandle);

        Assert.True(state.DeleteActiveAnnotation());
        Assert.Empty(state.CommittedItems);
        Assert.False(state.IsDraggingActiveHandle);
        Assert.True(state.Undo());
        Assert.Equal(originalArrow, Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation));

        // 2. 图形右侧/底侧锚点零位移单击不得触发 +1px 膨胀或命中圈跳变；拖缩至 1x1 临时非法尺寸期间 Delete 再 Ctrl+Z 必须还原合法原图形
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(-460, 130, Selection));
        Assert.True(state.UpdateStroke(-361, 209, Selection));
        Assert.True(state.CommitStroke());
        RectangleAnnotation originalRect = Assert.IsType<RectangleAnnotation>(state.ActiveAnnotation);
        Assert.Equal(new PixelRect(-460, 130, 100, 80), originalRect.Bounds);

        // 精确单击 BottomRight 半开锚点坐标 (-360, 210) 与命中圈偏移 (-355, 214) 均不得改尺寸
        foreach (PixelPoint clickPoint in new[] { new PixelPoint(-360, 210), new PixelPoint(-355, 214), new PixelPoint(-360, 170) })
        {
            Assert.True(state.TryBeginActiveHandleEdit(clickPoint.X, clickPoint.Y, Selection, dpiScale: 1.5));
            Assert.False(state.UpdateActiveHandleEdit(clickPoint.X, clickPoint.Y, Selection));
            state.EndActiveHandleEdit();
            Assert.Equal(originalRect.Bounds, Assert.IsType<RectangleAnnotation>(state.ActiveAnnotation).Bounds);
        }

        // 拖缩至 1x1 非法临时尺寸后直接 Delete，再 Undo 还原合法 100x80 矩形
        Assert.True(state.TryBeginActiveHandleEdit(-360, 210, Selection));
        Assert.True(state.UpdateActiveHandleEdit(-460, 130, Selection));
        Assert.Equal(1, Assert.IsType<RectangleAnnotation>(state.ActiveAnnotation).Bounds.Width);
        Assert.True(state.DeleteActiveAnnotation());
        Assert.Single(state.CommittedItems);
        Assert.True(state.Undo());
        Assert.Equal(originalRect.Bounds, Assert.IsType<RectangleAnnotation>(state.ActiveAnnotation).Bounds);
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
}
