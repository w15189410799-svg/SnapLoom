using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class TextCornerResizeTests
{
    [Fact]
    public void HitTestDetailed_TextAnnotation_HitsFourCornersAndBodyWhileHitTestBodyIgnoresCorners()
    {
        TextAnnotation text = new(new PixelPoint(120, 100), "CornerTest", AnnotationColor.Red, 24f, "Microsoft YaHei UI");
        (AnnotationEditHandle Handle, PixelPoint Position)[] corners = AnnotationEditMath.GetTextCornerHandlePoints(text, dpiScale: 1.0);
        Assert.Equal(4, corners.Length);

        foreach ((AnnotationEditHandle expectedHandle, PixelPoint pos) in corners)
        {
            Assert.Equal(expectedHandle, AnnotationEditMath.HitTest(text, pos.X, pos.Y, dpiScale: 1.0));
        }

        PixelRect textBounds = AnnotationTextMetrics.MeasureTextBounds(text);
        int centerX = textBounds.Left + (textBounds.Width / 2);
        int centerY = textBounds.Top + (textBounds.Height / 2);

        Assert.Equal(AnnotationEditHandle.Body, AnnotationEditMath.HitTest(text, centerX, centerY, dpiScale: 1.0));
        Assert.True(AnnotationEditMath.HitTestBody(text, centerX, centerY, dpiScale: 1.0));
    }

    [Theory]
    [InlineData(AnnotationEditHandle.BottomRight, 40, 20)]
    [InlineData(AnnotationEditHandle.BottomLeft, -40, 20)]
    [InlineData(AnnotationEditHandle.TopRight, 40, -20)]
    [InlineData(AnnotationEditHandle.TopLeft, -40, -20)]
    public void ResizeTextByCornerHandle_AnchorsOppositeCornerAcrossAllFourCorners(
        AnnotationEditHandle handle,
        int dx,
        int dy)
    {
        PixelRect selection = new(0, 0, 1000, 800);
        TextAnnotation initial = new(new PixelPoint(300, 260), "SnapLoom", AnnotationColor.Blue, 24f, "Microsoft YaHei UI");
        PixelRect initialBounds = AnnotationTextMetrics.MeasureTextBounds(initial);

        PixelPoint dragStart = handle switch
        {
            AnnotationEditHandle.TopLeft => new PixelPoint(initialBounds.Left, initialBounds.Top),
            AnnotationEditHandle.TopRight => new PixelPoint(initialBounds.Right, initialBounds.Top),
            AnnotationEditHandle.BottomLeft => new PixelPoint(initialBounds.Left, initialBounds.Bottom),
            _ => new PixelPoint(initialBounds.Right, initialBounds.Bottom)
        };
        PixelPoint rawCursor = new(dragStart.X + dx, dragStart.Y + dy);

        TextAnnotation resized = AnnotationEditMath.ResizeTextByCornerHandle(
            initial,
            initialBounds,
            handle,
            dragStart,
            rawCursor,
            selection,
            styleDpiScale: 1.0);

        Assert.True(resized.FontSize > initial.FontSize, $"Expected font size to grow from {initial.FontSize}, got {resized.FontSize}.");
        PixelRect resizedBounds = AnnotationTextMetrics.MeasureTextBounds(resized);

        switch (handle)
        {
            case AnnotationEditHandle.BottomRight:
                Assert.Equal(initialBounds.Left, resizedBounds.Left);
                Assert.Equal(initialBounds.Top, resizedBounds.Top);
                break;

            case AnnotationEditHandle.BottomLeft:
                Assert.Equal(initialBounds.Right, resizedBounds.Right);
                Assert.Equal(initialBounds.Top, resizedBounds.Top);
                break;

            case AnnotationEditHandle.TopRight:
                Assert.Equal(initialBounds.Left, resizedBounds.Left);
                Assert.Equal(initialBounds.Bottom, resizedBounds.Bottom);
                break;

            case AnnotationEditHandle.TopLeft:
                Assert.Equal(initialBounds.Right, resizedBounds.Right);
                Assert.Equal(initialBounds.Bottom, resizedBounds.Bottom);
                break;
        }
    }

    [Fact]
    public void ResizeTextByCornerHandle_ClampsLogicalFontSize10To144At150DpiAndClampsInsideSelection()
    {
        PixelRect selection = new(100, 100, 420, 240);
        const double dpiScale = 1.5;
        TextAnnotation initial = new(
            new PixelPoint(360, 260),
            "ClampBox",
            AnnotationColor.Red,
            AnnotationStyleMetrics.GetPhysicalFontSize(24f, dpiScale),
            "Microsoft YaHei UI");
        PixelRect initialBounds = AnnotationTextMetrics.MeasureTextBounds(initial);
        PixelPoint brStart = new(initialBounds.Right, initialBounds.Bottom);

        // 极限拉大：逻辑字号钳位 144px（150% DPI => 216px），且包围盒不越出选区边界
        TextAnnotation maxResized = AnnotationEditMath.ResizeTextByCornerHandle(
            initial,
            initialBounds,
            AnnotationEditHandle.BottomRight,
            brStart,
            new PixelPoint(brStart.X + 2000, brStart.Y + 2000),
            selection,
            styleDpiScale: dpiScale);
        Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(144f, dpiScale), maxResized.FontSize);
        Assert.True(maxResized.Anchor.X >= selection.Left);
        Assert.True(maxResized.Anchor.Y >= selection.Top);

        // 极限缩小（反向拖过对角）：逻辑字号钳位 10px（150% DPI => 15px）
        TextAnnotation minResized = AnnotationEditMath.ResizeTextByCornerHandle(
            initial,
            initialBounds,
            AnnotationEditHandle.BottomRight,
            brStart,
            new PixelPoint(brStart.X - 600, brStart.Y - 600),
            selection,
            styleDpiScale: dpiScale);
        Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(10f, dpiScale), minResized.FontSize);
    }

    [Fact]
    public void SessionState_SelectTextCornerDrag_NoFrameDriftAndCoalescesIntoSingleUndo()
    {
        AnnotationSessionState state = new();
        PixelRect selection = new(0, 0, 1200, 800);
        const double dpiScale = 1.5;

        state.SelectTool(AnnotationTool.Text);
        Assert.True(state.BeginTextEdit(520, 360, selection, dpiScale));
        state.UpdateTextDraft("DragResize");
        Assert.True(state.CommitTextEdit());

        TextAnnotation original = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        PixelRect originalBounds = AnnotationTextMetrics.MeasureTextBounds(original);

        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.True(state.TrySelectAnnotationByIndex(0));

        (AnnotationEditHandle Handle, PixelPoint Position)[] corners = AnnotationEditMath.GetTextCornerHandlePoints(original, dpiScale);
        PixelPoint topLeftCorner = corners.First(c => c.Handle == AnnotationEditHandle.TopLeft).Position;

        Assert.True(state.TrySelectAndBeginDragAt(topLeftCorner.X, topLeftCorner.Y, selection, dpiScale, dpiScale));
        Assert.Equal(AnnotationEditHandle.TopLeft, state.ActiveEditHandle);

        // 先向左上拖拽大幅放大，再拖回中间，再拖回起点验证零漂移，最后停在目标放大位置
        Assert.True(state.UpdateActiveHandleEdit(topLeftCorner.X - 160, topLeftCorner.Y - 90, selection));
        TextAnnotation enlarged = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.True(enlarged.FontSize > original.FontSize);
        PixelRect enlargedBounds = AnnotationTextMetrics.MeasureTextBounds(enlarged);
        Assert.Equal(originalBounds.Right, enlargedBounds.Right);
        Assert.Equal(originalBounds.Bottom, enlargedBounds.Bottom);

        Assert.True(state.UpdateActiveHandleEdit(topLeftCorner.X, topLeftCorner.Y, selection));
        TextAnnotation backToOrigin = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(original.FontSize, backToOrigin.FontSize);
        Assert.Equal(original.Anchor, backToOrigin.Anchor);

        Assert.True(state.UpdateActiveHandleEdit(topLeftCorner.X - 90, topLeftCorner.Y - 45, selection));
        TextAnnotation finalScaled = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.True(finalScaled.FontSize > original.FontSize);
        state.EndActiveHandleEdit();

        // 单次 Ctrl+Z 完整撤回整次角点拖拽（还原字号与原始锚点），再按一次才删除文本
        Assert.True(state.Undo());
        TextAnnotation undone = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(original.FontSize, undone.FontSize);
        Assert.Equal(original.Anchor, undone.Anchor);

        Assert.True(state.Undo());
        Assert.Empty(state.CommittedItems);
    }

    [Fact]
    public void ResizeTextByCornerHandle_WideSingleLineText_NeverInvertsOnVerticalJitterAndStaysControlledAt45Degrees()
    {
        PixelRect selection = new(0, 0, 1200, 800);
        TextAnnotation initial = new(
            new PixelPoint(100, 100),
            "这是一段用于验证宽文本拖拽缩放的示例文字",
            AnnotationColor.Red,
            20f,
            "Microsoft YaHei UI");
        PixelRect wideBounds = new(100, 100, 300, 26);
        PixelPoint brStart = new(wideBounds.Right, wideBounds.Bottom);

        // 1. 抓右下角向左缩 dx=-150 且带垂直向下抖动 dy=+18：正交投影必须严格缩小，绝不反向放大
        TextAnnotation shrunkWithJitter = AnnotationEditMath.ResizeTextByCornerHandle(
            initial,
            wideBounds,
            AnnotationEditHandle.BottomRight,
            brStart,
            new PixelPoint(brStart.X - 150, brStart.Y + 18),
            selection,
            styleDpiScale: 1.0);
        Assert.True(
            shrunkWithJitter.FontSize < initial.FontSize,
            $"Expected wide text dragged inward (-150, +18) to shrink below {initial.FontSize}, got {shrunkWithJitter.FontSize}.");
        Assert.InRange(shrunkWithJitter.FontSize, 10f, 12f);

        // 2. 沿 45° 向右下温和拖 (+30, +30)：正交投影温和放大（20 -> 22），绝不因短边权重过大跳涨到 33
        TextAnnotation diagonalGrow = AnnotationEditMath.ResizeTextByCornerHandle(
            initial,
            wideBounds,
            AnnotationEditHandle.BottomRight,
            brStart,
            new PixelPoint(brStart.X + 30, brStart.Y + 30),
            selection,
            styleDpiScale: 1.0);
        Assert.InRange(diagonalGrow.FontSize, 21f, 24f);
    }
}
