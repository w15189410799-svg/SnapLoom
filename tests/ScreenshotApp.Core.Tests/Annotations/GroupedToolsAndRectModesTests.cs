using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class GroupedToolsAndRectModesTests
{
    private static readonly PixelRect NegativeSelection = new(-500, 100, 240, 160);

    [Fact]
    public void ShapeMath_ShiftLockAspectRatio_ClampsProportionallyAtAllEdgesAndNegativeCoords()
    {
        // 1. 右下拖出下边界：不得压扁，必须保比例收缩为严格正方形且贴合下边界
        PixelPoint startBottomRight = new(-400, 220);
        PixelRect brRect = AnnotationShapeMath.ComputeShapeBounds(
            startBottomRight,
            new PixelPoint(-280, 420),
            NegativeSelection,
            lockAspectRatio: true);
        Assert.Equal(brRect.Width, brRect.Height);
        Assert.Equal(40, brRect.Width);
        Assert.Equal(NegativeSelection.Bottom, brRect.Bottom);
        AssertInsideBounds(brRect, NegativeSelection);

        // 2. 左上拖出左边界：保比例收缩为严格正方形且贴合左边界
        PixelPoint startTopLeft = new(-470, 210);
        PixelRect tlRect = AnnotationShapeMath.ComputeShapeBounds(
            startTopLeft,
            new PixelPoint(-650, 110),
            NegativeSelection,
            lockAspectRatio: true);
        Assert.Equal(tlRect.Width, tlRect.Height);
        Assert.Equal(31, tlRect.Width);
        Assert.Equal(NegativeSelection.Left, tlRect.Left);
        AssertInsideBounds(tlRect, NegativeSelection);

        // 3. 右上拖出上边界：严格正方形且贴合上边界
        PixelPoint startTopRight = new(-360, 125);
        PixelRect trRect = AnnotationShapeMath.ComputeShapeBounds(
            startTopRight,
            new PixelPoint(-270, 10),
            NegativeSelection,
            lockAspectRatio: true);
        Assert.Equal(trRect.Width, trRect.Height);
        Assert.Equal(26, trRect.Width);
        Assert.Equal(NegativeSelection.Top, trRect.Top);
        AssertInsideBounds(trRect, NegativeSelection);

        // 4. 左下拖出右/下边界外：仍严格正方形且不越界
        PixelPoint startBottomLeft = new(-320, 230);
        PixelRect blRect = AnnotationShapeMath.ComputeShapeBounds(
            startBottomLeft,
            new PixelPoint(-490, 390),
            NegativeSelection,
            lockAspectRatio: true);
        Assert.Equal(blRect.Width, blRect.Height);
        Assert.Equal(30, blRect.Width);
        Assert.Equal(NegativeSelection.Bottom, blRect.Bottom);
        AssertInsideBounds(blRect, NegativeSelection);

        // 5. 起点紧贴右边缘并纯垂直向下拖（dx == 0）：自动向左侧可用空间展开正方形而非坍缩为 1px
        PixelPoint rightEdgeStart = new(NegativeSelection.Right - 1, 120);
        PixelRect edgeSquare = AnnotationShapeMath.ComputeShapeBounds(
            rightEdgeStart,
            new PixelPoint(NegativeSelection.Right - 1, 180),
            NegativeSelection,
            lockAspectRatio: true);
        Assert.Equal(edgeSquare.Width, edgeSquare.Height);
        Assert.Equal(61, edgeSquare.Width);
        Assert.Equal(NegativeSelection.Right, edgeSquare.Right);
        AssertInsideBounds(edgeSquare, NegativeSelection);
    }

    [Theory]
    [InlineData(0f, 10f, 0f)]
    [InlineData(2f, 2f, 0.4f)]
    [InlineData(4f, 4f, 0.8f)]
    [InlineData(10f, 30f, 2f)]
    [InlineData(60f, 40f, 8f)]
    [InlineData(400f, 300f, 24f)]
    public void ShapeMath_RoundedRectangleCornerRadius_ClampsSafelyAcrossSizes(
        float width,
        float height,
        float expectedRadius)
    {
        float radius = AnnotationShapeMath.ComputeRoundedRectangleCornerRadius(width, height);
        Assert.True(float.IsFinite(radius));
        Assert.InRange(radius, 0f, MathF.Max(0f, MathF.Min(width, height) * 0.5f));
        Assert.Equal(expectedRadius, radius, precision: 3);

        Assert.Equal(0f, AnnotationShapeMath.ComputeRoundedRectangleCornerRadius(float.NaN, 10f));
        Assert.Equal(0f, AnnotationShapeMath.ComputeRoundedRectangleCornerRadius(10f, float.PositiveInfinity));
    }

    [Fact]
    public void SessionState_GroupedToolsSubtypesFillAndRectModes_SupportShiftConstraintsAndPersistAcrossClearAll()
    {
        AnnotationSessionState state = new();

        // 1. 图形大类：切换子类型与实心填充不退出工具，按 Shift 实时切换正形，再次点大类开关退回 None
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.Equal(AnnotationTool.Rectangle, state.ActiveTool);
        Assert.Equal(AnnotationToolGroup.Shape, state.ActiveToolGroup);

        Assert.True(state.SetShapeKind(AnnotationShapeKind.RoundedRectangle));
        Assert.Equal(AnnotationTool.RoundedRectangle, state.ActiveTool);
        Assert.True(state.SetShapeFillMode(AnnotationShapeFillMode.Fill));
        Assert.Equal(AnnotationShapeFillMode.Fill, state.ShapeFillMode);

        Assert.True(state.BeginStroke(-450, 120, NegativeSelection));
        Assert.True(state.UpdateStroke(-350, 160, NegativeSelection, lockAngle: false));
        RoundedRectangleAnnotation freePreview = Assert.IsType<RoundedRectangleAnnotation>(state.InProgressItem);
        Assert.Equal(AnnotationShapeFillMode.Fill, freePreview.FillMode);
        Assert.Equal(101, freePreview.Bounds.Width);
        Assert.Equal(41, freePreview.Bounds.Height);

        Assert.True(state.UpdateActiveStrokeConstraint(NegativeSelection, lockAngle: true));
        RoundedRectangleAnnotation lockedPreview = Assert.IsType<RoundedRectangleAnnotation>(state.InProgressItem);
        Assert.Equal(lockedPreview.Bounds.Width, lockedPreview.Bounds.Height);
        Assert.Equal(101, lockedPreview.Bounds.Width);
        Assert.True(state.CommitStroke());
        Assert.IsType<RoundedRectangleAnnotation>(Assert.Single(state.CommittedItems));

        // 切换椭圆并再点图形大类 -> 退回 None，再次点图形大类 -> 记住椭圆
        Assert.True(state.SetShapeKind(AnnotationShapeKind.Ellipse));
        Assert.Equal(AnnotationTool.Ellipse, state.ActiveTool);
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.Equal(AnnotationTool.None, state.ActiveTool);
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.Equal(AnnotationTool.Ellipse, state.ActiveTool);

        // 2. 线条大类：默认箭头，支持拖拽 Shift 45° 锁角及中途切换；切直线后大类记忆直线
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.Equal(AnnotationTool.Arrow, state.ActiveTool);
        Assert.True(state.BeginStroke(-360, 120, NegativeSelection));
        Assert.True(state.UpdateStroke(-260, 20, NegativeSelection, lockAngle: false));
        Assert.True(state.UpdateActiveStrokeConstraint(NegativeSelection, lockAngle: true));
        ArrowAnnotation clampedArrow = Assert.IsType<ArrowAnnotation>(state.InProgressItem);
        Assert.Equal(new PixelPoint(-340, 100), clampedArrow.End);
        Assert.True(state.CommitStroke());
        Assert.IsType<ArrowAnnotation>(state.CommittedItems[^1]);

        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        Assert.Equal(AnnotationTool.Line, state.ActiveTool);
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.Equal(AnnotationTool.None, state.ActiveTool);
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.Equal(AnnotationTool.Line, state.ActiveTool);

        // 3. 马赛克 / 记号笔 / 橡皮擦拉框模式：拒绝 1px 误点，合法矩形正常入栈并支持 Undo / Redo
        Assert.True(state.SetRegionDrawMode(AnnotationTool.Mosaic, AnnotationRegionDrawMode.Rectangle));
        state.SelectToolGroup(AnnotationToolGroup.Mosaic);
        Assert.True(state.BeginStroke(-480, 120, NegativeSelection));
        Assert.False(state.CommitStroke()); // 1x1 拒绝
        Assert.True(state.BeginStroke(-480, 120, NegativeSelection));
        Assert.True(state.UpdateStroke(-420, 160, NegativeSelection));
        Assert.True(state.CommitStroke());
        Assert.IsType<MosaicRectAnnotation>(state.CommittedItems[^1]);

        Assert.True(state.SetRegionDrawMode(AnnotationTool.Highlighter, AnnotationRegionDrawMode.Rectangle));
        state.SelectToolGroup(AnnotationToolGroup.Highlighter);
        Assert.True(state.BeginStroke(-460, 170, NegativeSelection));
        Assert.True(state.UpdateStroke(-380, 200, NegativeSelection));
        Assert.True(state.CommitStroke());
        HighlighterRectAnnotation hlRect = Assert.IsType<HighlighterRectAnnotation>(state.CommittedItems[^1]);
        Assert.Equal(AnnotationStyleMetrics.HighlighterAlpha, hlRect.Color.A);

        Assert.True(state.SetRegionDrawMode(AnnotationTool.Eraser, AnnotationRegionDrawMode.Rectangle));
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        Assert.True(state.BeginStroke(-450, 130, NegativeSelection));
        Assert.True(state.UpdateStroke(-430, 150, NegativeSelection));
        Assert.True(state.CommitStroke());
        Assert.IsType<EraserRectAnnotation>(state.CommittedItems[^1]);

        int countBeforeUndo = state.CommittedItems.Count;
        Assert.True(state.Undo());
        Assert.Equal(countBeforeUndo - 1, state.CommittedItems.Count);
        Assert.True(state.Redo());
        Assert.Equal(countBeforeUndo, state.CommittedItems.Count);

        // 4. ClearAll 清理画布与 ActiveTool，但保留全部用户子类型/模式偏好
        state.ClearAll();
        Assert.Empty(state.CommittedItems);
        Assert.Equal(AnnotationTool.None, state.ActiveTool);
        Assert.Equal(AnnotationShapeKind.Ellipse, state.ShapeKind);
        Assert.Equal(AnnotationShapeFillMode.Fill, state.ShapeFillMode);
        Assert.Equal(AnnotationLineKind.Line, state.LineKind);
        Assert.Equal(AnnotationRegionDrawMode.Rectangle, state.MosaicDrawMode);
        Assert.Equal(AnnotationRegionDrawMode.Rectangle, state.HighlighterDrawMode);
        Assert.Equal(AnnotationRegionDrawMode.Rectangle, state.EraserDrawMode);
    }

    [Fact]
    public void AnnotationRenderer_BakesRoundedRectangleEllipseAndFillModesWithNegativeSourceBounds()
    {
        CapturedImage baseImage = CreateSolidImage(NegativeSelection, r: 24, g: 32, b: 48);

        List<AnnotationItem> annotations =
        [
            // 1. 实心红色矩形（局部 10..60, 10..50）
            new RectangleAnnotation(
                new PixelRect(-490, 110, 50, 40),
                AnnotationColor.Red,
                StrokeWidth: 4f,
                FillMode: AnnotationShapeFillMode.Fill),

            // 2. 实心绿色圆角矩形（局部 75..155, 10..70）：角点圆弧外应保持底图色，中心应为绿色
            new RoundedRectangleAnnotation(
                new PixelRect(-425, 110, 80, 60),
                AnnotationColor.Green,
                StrokeWidth: 4f,
                FillMode: AnnotationShapeFillMode.Fill),

            // 3. 空心蓝色椭圆（局部 10..110, 80..140）：外接角点与中心均为底图色，顶边中点为蓝色
            new EllipseAnnotation(
                new PixelRect(-490, 180, 100, 60),
                AnnotationColor.Blue,
                StrokeWidth: 6f,
                FillMode: AnnotationShapeFillMode.Stroke),

            // 4. 实心琥珀黄正圆（局部 130..190, 85..145）：中心为琥珀黄，外接矩形角点为底图色
            new EllipseAnnotation(
                new PixelRect(-370, 185, 60, 60),
                AnnotationColor.Amber,
                StrokeWidth: 4f,
                FillMode: AnnotationShapeFillMode.Fill),

            // 5. 极小尺寸圆角矩形（4x4，验证圆角钳位不畸变、不抛异常）
            new RoundedRectangleAnnotation(
                new PixelRect(-290, 120, 4, 4),
                AnnotationColor.White,
                StrokeWidth: 4f,
                FillMode: AnnotationShapeFillMode.Stroke)
        ];

        CapturedImage baked = AnnotationRenderer.Render(baseImage, annotations);
        ReadOnlySpan<byte> pixels = baked.GetPixelBytes();
        int stride = baked.Stride;

        for (int a = 3; a < pixels.Length; a += 4)
        {
            Assert.Equal(255, pixels[a]);
        }

        // 实心红色矩形中心 (35, 30) 与角内 (11, 11) 均为红色
        AssertNearColor(AnnotationColor.Red, ReadRgb(pixels, stride, 35, 30), tolerance: 4);
        AssertNearColor(AnnotationColor.Red, ReadRgb(pixels, stride, 11, 11), tolerance: 4);

        // 实心圆角矩形：外角 (75, 10) 为底图色，中心 (115, 40) 为绿色
        Assert.Equal((24, 32, 48), ReadRgb(pixels, stride, 75, 10));
        AssertNearColor(AnnotationColor.Green, ReadRgb(pixels, stride, 115, 40), tolerance: 4);

        // 空心蓝色椭圆：外接角 (11, 81) 与中心 (60, 110) 均为底图色，顶边中点 (60, 83) 为蓝色
        Assert.Equal((24, 32, 48), ReadRgb(pixels, stride, 11, 81));
        Assert.Equal((24, 32, 48), ReadRgb(pixels, stride, 60, 110));
        AssertNearColor(AnnotationColor.Blue, ReadRgb(pixels, stride, 60, 83), tolerance: 12);

        // 实心琥珀黄正圆：中心 (160, 115) 为琥珀黄，外接角 (131, 86) 为底图色
        AssertNearColor(AnnotationColor.Amber, ReadRgb(pixels, stride, 160, 115), tolerance: 4);
        Assert.Equal((24, 32, 48), ReadRgb(pixels, stride, 131, 86));
    }

    [Fact]
    public void AnnotationRenderer_BakesMosaicRectHighlighterRectAndEraserRectAccurately()
    {
        // 构建带负坐标的棋盘底图，验证马赛克矩形平均化、记号笔矩形单次 SrcOver 及橡皮擦矩形 1:1 还原与后续叠加
        int width = NegativeSelection.Width;
        int height = NegativeSelection.Height;
        int stride = width * 4;
        byte[] checker = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = (y * stride) + (x * 4);
                bool even = ((x + y) & 1) == 0;
                checker[idx] = even ? (byte)20 : (byte)200;     // B
                checker[idx + 1] = 40;                           // G
                checker[idx + 2] = even ? (byte)200 : (byte)20;  // R
                checker[idx + 3] = 255;
            }
        }

        // 在右下方放置一块纯深灰底区（局部 x=120..220, y=90..150）用于精确检验记号笔 SrcOver 公式
        for (int y = 90; y < 150; y++)
        {
            for (int x = 120; x < 220; x++)
            {
                int idx = (y * stride) + (x * 4);
                checker[idx] = 90;
                checker[idx + 1] = 50;
                checker[idx + 2] = 30;
                checker[idx + 3] = 255;
            }
        }

        CapturedImage baseImage = new(NegativeSelection, width, height, stride, checker);

        // 故意传入略超出选区右/上边界的马赛克矩形，验证交集裁剪绝不越界
        PixelRect rawMosaicRect = new(-490, 90, 60, 50);
        IReadOnlyList<MosaicCell> mosaicCells = AnnotationGeometryMath.ComputeMosaicCellsForRect(
            rawMosaicRect,
            blockSize: 12,
            clipBounds: NegativeSelection);
        Assert.NotEmpty(mosaicCells);
        Assert.All(mosaicCells, cell =>
        {
            AssertInsideBounds(cell.PhysicalBounds, NegativeSelection);
            AssertInsideBounds(cell.PhysicalBounds, rawMosaicRect);
        });

        List<AnnotationItem> annotations =
        [
            // 1. 拉框马赛克（局部 x=10..70, y=0..40）
            new MosaicRectAnnotation(rawMosaicRect, BlockSize: 12),
            // 2. 实心红框（局部 x=20..100, y=50..130）
            new RectangleAnnotation(new PixelRect(-480, 150, 80, 80), AnnotationColor.Red, StrokeWidth: 4f, FillMode: AnnotationShapeFillMode.Fill),
            // 3. 拉框橡皮擦覆盖红框与马赛克局部（局部 x=30..65, y=20..90）
            new EraserRectAnnotation(new PixelRect(-470, 120, 35, 70)),
            // 4. 擦除后在其内部叠画实心蓝矩形（局部 x=40..50, y=60..70）
            new RectangleAnnotation(new PixelRect(-460, 160, 10, 10), AnnotationColor.Blue, StrokeWidth: 2f, FillMode: AnnotationShapeFillMode.Fill),
            // 5. 拉框记号笔覆盖纯深灰区（局部 x=130..210, y=100..140）
            new HighlighterRectAnnotation(
                new PixelRect(-370, 200, 80, 40),
                AnnotationStyleMetrics.WithHighlighterAlpha(AnnotationColor.Amber))
        ];

        CapturedImage baked = AnnotationRenderer.Render(baseImage, annotations);
        ReadOnlySpan<byte> outPixels = baked.GetPixelBytes();

        // A. 马赛克矩形内未被擦除区域 (15, 10) 与 (16, 10) 为同一平均色，而矩形外 (5, 10) 仍为原始棋盘红
        (byte m1r, byte m1g, byte m1b) = ReadRgb(outPixels, stride, 15, 10);
        (byte m2r, byte m2g, byte m2b) = ReadRgb(outPixels, stride, 16, 10);
        Assert.Equal((m1r, m1g, m1b), (m2r, m2g, m2b));
        Assert.InRange(m1r, 90, 130);
        Assert.Equal((20, 40, 200), ReadRgb(outPixels, stride, 5, 10));

        // B. 橡皮擦矩形内 (35, 30) 与 (36, 30) 精确还原原始红蓝棋盘差异，(35, 75) 还原被红框覆盖前的棋盘像素
        Assert.Equal((20, 40, 200), ReadRgb(outPixels, stride, 35, 30));
        Assert.Equal((200, 40, 20), ReadRgb(outPixels, stride, 36, 30));
        Assert.Equal((200, 40, 20), ReadRgb(outPixels, stride, 35, 75));

        // C. 橡皮擦之后叠加的蓝矩形 (45, 65) 正常显示蓝色；红框未擦除部分 (80, 80) 仍为红色
        AssertNearColor(AnnotationColor.Blue, ReadRgb(outPixels, stride, 45, 65), tolerance: 4);
        AssertNearColor(AnnotationColor.Red, ReadRgb(outPixels, stride, 80, 80), tolerance: 4);

        // D. 拉框记号笔矩形内任意两点 (140, 110) 与 (195, 130) 均匀一致，符合标准单次 SrcOver 混合
        (byte h1r, byte h1g, byte h1b) = ReadRgb(outPixels, stride, 140, 110);
        (byte h2r, byte h2g, byte h2b) = ReadRgb(outPixels, stride, 195, 130);
        Assert.Equal((h1r, h1g, h1b), (h2r, h2g, h2b));

        double alpha = AnnotationStyleMetrics.HighlighterAlpha / 255.0;
        byte expectedR = (byte)Math.Round((AnnotationColor.Amber.R * alpha) + (30 * (1.0 - alpha)));
        byte expectedG = (byte)Math.Round((AnnotationColor.Amber.G * alpha) + (50 * (1.0 - alpha)));
        byte expectedB = (byte)Math.Round((AnnotationColor.Amber.B * alpha) + (90 * (1.0 - alpha)));
        Assert.InRange(h1r, expectedR - 2, expectedR + 2);
        Assert.InRange(h1g, expectedG - 2, expectedG + 2);
        Assert.InRange(h1b, expectedB - 2, expectedB + 2);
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

    private static void AssertInsideBounds(PixelRect inner, PixelRect outer)
    {
        Assert.True(inner.Left >= outer.Left, $"Left {inner.Left} < {outer.Left}");
        Assert.True(inner.Top >= outer.Top, $"Top {inner.Top} < {outer.Top}");
        Assert.True(inner.Right <= outer.Right, $"Right {inner.Right} > {outer.Right}");
        Assert.True(inner.Bottom <= outer.Bottom, $"Bottom {inner.Bottom} > {outer.Bottom}");
    }

    private static void AssertNearColor(AnnotationColor expected, (byte R, byte G, byte B) actual, int tolerance)
    {
        Assert.True(
            Math.Abs(expected.R - actual.R) <= tolerance &&
            Math.Abs(expected.G - actual.G) <= tolerance &&
            Math.Abs(expected.B - actual.B) <= tolerance,
            $"Expected near ({expected.R},{expected.G},{expected.B}) ±{tolerance}, got ({actual.R},{actual.G},{actual.B})");
    }

    private static (byte R, byte G, byte B) ReadRgb(ReadOnlySpan<byte> bgra, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }
}
