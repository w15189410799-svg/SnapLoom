using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class EraserTouchedEdgeCasesTests
{
    private static readonly PixelRect LargeSelection = new(0, 0, 3600, 2000);

    [Fact]
    public void LargeEllipseAndRoundedCornerArc_NarrowRectEraserBetweenSamplePoints_StillLocksSelection()
    {
        // 3200x1600 大空心椭圆：顶部相邻 240 等分点间距约 42px，在两采样点正中放 10x12 窄拉框擦断顶边
        PixelRect ellipseBounds = new(100, 100, 3200, 1600);
        EllipseAnnotation hollowEllipse = new(ellipseBounds, AnnotationColor.Red, StrokeWidth: 4f, AnnotationShapeFillMode.Stroke);
        float cx = 100 + 1600f;
        float midAngle = (MathF.PI * 0.5f) + (MathF.PI / 240f);
        int midX = (int)MathF.Round(cx + (1598f * MathF.Cos(midAngle)));
        EraserRectAnnotation narrowTopEraser = new(new PixelRect(midX - 5, 96, 10, 14));

        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowEllipse, narrowTopEraser], 0));

        // 3200x1600 大实心椭圆：拉框中心位于椭圆外，但底缘切入椭圆顶部弧段（两采样点之间）
        EllipseAnnotation filledEllipse = new(ellipseBounds, AnnotationColor.Red, StrokeWidth: 2f, AnnotationShapeFillMode.Fill);
        EraserRectAnnotation outerGrazingEraser = new(new PixelRect(midX - 5, 90, 10, 14));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledEllipse, outerGrazingEraser], 0));

        // 圆角矩形圆角弧中段被 2x2 窄拉框擦损
        RoundedRectangleAnnotation rounded = new(
            new PixelRect(100, 100, 200, 200),
            AnnotationColor.Blue,
            StrokeWidth: 2f,
            AnnotationShapeFillMode.Stroke);
        ShapeRenderGeometry rg = AnnotationShapeMath.ComputeShapeRenderGeometry(rounded.Bounds, 2f, AnnotationShapeFillMode.Stroke, AnnotationShapeKind.RoundedRectangle);
        float arcMidAngle = -MathF.PI * 0.25f;
        int arcX = (int)MathF.Round((rg.Right - rg.CornerRadius) + (rg.CornerRadius * MathF.Cos(arcMidAngle)));
        int arcY = (int)MathF.Round((rg.Top + rg.CornerRadius) + (rg.CornerRadius * MathF.Sin(arcMidAngle)));
        EraserRectAnnotation tinyArcEraser = new(new PixelRect(arcX - 1, arcY - 1, 2, 2));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([rounded, tinyArcEraser], 0));
    }

    [Fact]
    public void ActiveSelectionEditedIntoUpperEraser_ClearsSelectionAcrossDragDiscreteEditAndTextReedit()
    {
        // 1) 拖拽空心矩形边框进入中央上层橡皮擦 -> EndActiveHandleEdit 自动释放选中态，不留僵尸框
        AnnotationSessionState dragState = new();
        dragState.SelectToolGroup(AnnotationToolGroup.Shape);
        dragState.SetShapeKind(AnnotationShapeKind.Rectangle);
        dragState.SetShapeFillMode(AnnotationShapeFillMode.Stroke);
        Assert.True(dragState.BeginStroke(100, 100, LargeSelection));
        Assert.True(dragState.UpdateStroke(260, 260, LargeSelection));
        Assert.True(dragState.CommitStroke());

        dragState.SelectToolGroup(AnnotationToolGroup.Eraser);
        dragState.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(dragState.BeginStroke(165, 165, LargeSelection));
        Assert.True(dragState.UpdateStroke(195, 195, LargeSelection));
        Assert.True(dragState.CommitStroke());

        dragState.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.True(dragState.TrySelectAndBeginDragAt(100, 180, LargeSelection));
        Assert.True(dragState.UpdateActiveHandleEdit(180, 180, LargeSelection)); // 左边框移入橡皮擦 (165..195)
        dragState.EndActiveHandleEdit();
        Assert.False(dragState.HasActiveAnnotation);
        Assert.False(dragState.TrySelectAnnotationAt(180, 110, LargeSelection));
        Assert.True(dragState.Undo());
        Assert.True(dragState.TrySelectAnnotationAt(100, 180, LargeSelection));

        // 2) 属性栏将空心矩形改为实心导致覆盖到中央上层橡皮擦 -> CommitDiscreteActiveEdit 自动释放选中态
        Assert.True(dragState.SetShapeFillMode(AnnotationShapeFillMode.Fill));
        Assert.False(dragState.HasActiveAnnotation);
        Assert.False(dragState.TrySelectAnnotationAt(110, 110, LargeSelection));
        Assert.True(dragState.Undo());
        Assert.True(dragState.TrySelectAnnotationAt(100, 180, LargeSelection));

        // 3) 双击重编文字加长内容伸入右侧上层橡皮擦 -> CommitTextEdit 自动释放选中态
        AnnotationSessionState textState = new();
        textState.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.True(textState.BeginTextEdit(100, 120, LargeSelection));
        textState.UpdateTextDraft("Hi");
        Assert.True(textState.CommitTextEdit());
        PixelRect shortBounds = AnnotationTextMetrics.MeasureTextBounds((TextAnnotation)textState.CommittedItems[0]);

        textState.SelectToolGroup(AnnotationToolGroup.Eraser);
        textState.SetEraserMode(AnnotationEraserMode.Rectangle);
        Assert.True(textState.BeginStroke(shortBounds.Right + 20, shortBounds.Top, LargeSelection));
        Assert.True(textState.UpdateStroke(shortBounds.Right + 60, shortBounds.Bottom, LargeSelection));
        Assert.True(textState.CommitStroke());

        textState.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.True(textState.TrySelectAnnotationByIndex(0));
        Assert.True(textState.BeginReeditActiveText());
        textState.UpdateTextDraft("Hi extended into upper eraser region");
        Assert.True(textState.CommitTextEdit());
        Assert.False(textState.HasActiveAnnotation);
        Assert.False(textState.TrySelectAnnotationAt(shortBounds.Left + 4, shortBounds.Top + 4, LargeSelection));
        Assert.True(textState.Undo());
        Assert.True(textState.TrySelectAnnotationAt(shortBounds.Left + 4, shortBounds.Top + 4, LargeSelection));
    }

    [Fact]
    public void ZeroPixelAdjacentRectErasers_AreSymmetricAcrossAllFourSidesAndHollowInnerWalls()
    {
        // 实心矩形 (100, 100, 50, 50) 占用半开域 [100, 150) x [100, 150)
        RectangleAnnotation filledRect = new(new PixelRect(100, 100, 50, 50), AnnotationColor.Red, 2f, AnnotationShapeFillMode.Fill);
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(80, 100, 20, 50))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(150, 100, 20, 50))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(100, 80, 50, 20))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(100, 150, 50, 20))], 0));

        // 四边各向内重叠 1px 均对称返回 true
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(81, 100, 20, 50))], 0));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(149, 100, 20, 50))], 0));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(100, 81, 50, 20))], 0));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledRect, new EraserRectAnnotation(new PixelRect(100, 149, 50, 20))], 0));

        // 实心椭圆四边紧贴 0px 同样对称返回 false
        EllipseAnnotation filledEllipse = new(new PixelRect(100, 100, 100, 100), AnnotationColor.Green, 2f, AnnotationShapeFillMode.Fill);
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledEllipse, new EraserRectAnnotation(new PixelRect(80, 100, 20, 100))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledEllipse, new EraserRectAnnotation(new PixelRect(200, 100, 20, 100))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledEllipse, new EraserRectAnnotation(new PixelRect(100, 80, 100, 20))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([filledEllipse, new EraserRectAnnotation(new PixelRect(100, 200, 100, 20))], 0));

        // 空心矩形 (100, 100, 100, 100), stroke=4 -> 边框像素 [100,104) / [196,200)，内部纯空白域 [104, 196) x [104, 196)
        RectangleAnnotation hollowRect = new(new PixelRect(100, 100, 100, 100), AnnotationColor.Blue, 4f, AnnotationShapeFillMode.Stroke);
        // 外侧四边紧贴 0px + 内部紧贴四面内壁 0px 全部对称返回 false
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(80, 100, 20, 100))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(200, 100, 20, 100))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(100, 80, 100, 20))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(100, 200, 100, 20))], 0));
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(104, 104, 92, 92))], 0));

        // 从内部向四面内壁各伸入 1px 均对称返回 true
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(103, 120, 20, 20))], 0));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(177, 120, 20, 20))], 0));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(120, 103, 20, 20))], 0));
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove([hollowRect, new EraserRectAnnotation(new PixelRect(120, 177, 20, 20))], 0));
    }
}
