using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationEngineTests
{
    private static readonly PixelRect Selection = new(-500, 100, 240, 160);

    [Fact]
    public void SessionState_ToolToggleAndAutoCommitTextDraft_BehavesLikeSnipaste()
    {
        AnnotationSessionState state = new();

        Assert.False(state.IsAnnotationModeActive);
        state.SelectTool(AnnotationTool.Rectangle);
        Assert.Equal(AnnotationTool.Rectangle, state.ActiveTool);
        Assert.True(state.IsAnnotationModeActive);

        // 再次点击当前已激活工具自动退回选区调整态
        state.SelectTool(AnnotationTool.Rectangle);
        Assert.Equal(AnnotationTool.None, state.ActiveTool);
        Assert.False(state.IsAnnotationModeActive);

        // 文字输入过程中切换其他工具应自动提交非空文字
        state.SelectTool(AnnotationTool.Text);
        Assert.True(state.BeginTextEdit(-460, 130, Selection, dpiScale: 1.5));
        Assert.Equal(1, state.TextDraftGeneration);
        state.UpdateTextDraft("第一行\r\n第二行");
        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.5);

        Assert.Equal(AnnotationColor.Blue, state.ActiveTextDraft!.Color);
        Assert.Equal(AnnotationStyleMetrics.GetFontSize(AnnotationSizePreset.Large, 1.5), state.ActiveTextDraft.FontSize);

        state.SelectTool(AnnotationTool.Arrow);
        Assert.False(state.IsEditingText);
        TextAnnotation committed = Assert.IsType<TextAnnotation>(Assert.Single(state.CommittedItems));
        Assert.Equal("第一行\n第二行", committed.Text);
        Assert.Equal(AnnotationColor.Blue, committed.Color);
    }

    [Fact]
    public void SessionState_RejectsAccidentalTinyRectAndArrow_AndSupportsUndoRedo()
    {
        AnnotationSessionState state = new();

        // 1px 误点矩形不应入栈
        state.SelectTool(AnnotationTool.Rectangle);
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.False(state.CommitStroke());
        Assert.Empty(state.CommittedItems);

        // 合法矩形入栈
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.True(state.UpdateStroke(-420, 170, Selection));
        Assert.True(state.CommitStroke());
        Assert.Single(state.CommittedItems);

        // 极短箭头不应入栈
        state.SelectTool(AnnotationTool.Arrow);
        Assert.True(state.BeginStroke(-400, 140, Selection));
        Assert.True(state.UpdateStroke(-399, 141, Selection));
        Assert.False(state.CommitStroke());
        Assert.Single(state.CommittedItems);

        // 合法箭头入栈
        Assert.True(state.BeginStroke(-400, 140, Selection));
        Assert.True(state.UpdateStroke(-310, 210, Selection));
        Assert.True(state.CommitStroke());
        Assert.Equal(2, state.CommittedItems.Count);

        // Undo / Redo 栈
        Assert.True(state.CanUndo);
        Assert.False(state.CanRedo);
        Assert.True(state.Undo());
        Assert.Single(state.CommittedItems);
        Assert.True(state.CanRedo);

        Assert.True(state.Redo());
        Assert.Equal(2, state.CommittedItems.Count);
        Assert.False(state.CanRedo);

        // 撤销后新增标注应清空 Redo 栈
        Assert.True(state.Undo());
        state.SelectTool(AnnotationTool.Mosaic);
        Assert.True(state.BeginStroke(-450, 180, Selection));
        Assert.True(state.CommitStroke());
        Assert.False(state.CanRedo);
        Assert.Equal(2, state.CommittedItems.Count);
    }

    [Fact]
    public void SessionState_WhitespaceOnlyTextIsDiscarded_AndCancelTextDoesNotCommit()
    {
        AnnotationSessionState state = new();
        state.SelectTool(AnnotationTool.Text);

        Assert.True(state.BeginTextEdit(-460, 130, Selection));
        state.UpdateTextDraft("   \r\n\t  ");
        Assert.False(state.CommitTextEdit());
        Assert.Empty(state.CommittedItems);

        Assert.True(state.BeginTextEdit(-450, 140, Selection));
        state.UpdateTextDraft("放弃文字");
        Assert.True(state.CancelTextEdit());
        Assert.False(state.IsEditingText);
        Assert.Empty(state.CommittedItems);
    }

    [Fact]
    public void GeometryMath_ArrowAndNegativeCoordMosaicCells_AreDeterministicAndClipped()
    {
        IReadOnlyList<FloatPoint> emptyArrow = AnnotationGeometryMath.ComputeArrowPolygon(new PixelPoint(10, 10), new PixelPoint(10, 10), 4f);
        Assert.Empty(emptyArrow);

        PixelPoint start = new(-480, 120);
        PixelPoint end = new(-360, 200);
        IReadOnlyList<FloatPoint> polygon = AnnotationGeometryMath.ComputeArrowPolygon(start, end, 4f);
        Assert.Equal(7, polygon.Count);
        Assert.Equal(end.X, polygon[3].X);
        Assert.Equal(end.Y, polygon[3].Y);

        // 负坐标 FloorDiv 验证
        Assert.Equal(-1, AnnotationGeometryMath.FloorDiv(-1, 12));
        Assert.Equal(-1, AnnotationGeometryMath.FloorDiv(-12, 12));
        Assert.Equal(-2, AnnotationGeometryMath.FloorDiv(-13, 12));

        // 单点轻点马赛克在负坐标选区内生成至少 1 个格子且严格钳位在 clipBounds 内
        IReadOnlyList<MosaicCell> cells = AnnotationGeometryMath.ComputeMosaicCells(
            [new PixelPoint(-498, 102)],
            brushRadius: 16f,
            blockSize: 12,
            clipBounds: Selection);
        Assert.NotEmpty(cells);
        Assert.All(cells, cell =>
        {
            Assert.True(cell.PhysicalBounds.Left >= Selection.Left);
            Assert.True(cell.PhysicalBounds.Top >= Selection.Top);
            Assert.True(cell.PhysicalBounds.Right <= Selection.Right);
            Assert.True(cell.PhysicalBounds.Bottom <= Selection.Bottom);
        });
    }

    [Theory]
    [InlineData(1, 2f)]
    [InlineData(2, 4f)]
    [InlineData(4, 6f)]
    [InlineData(6, 4f)]
    [InlineData(9, 8f)]
    [InlineData(12, 9f)]
    [InlineData(18, 12f)]
    [InlineData(19, 4f)]
    [InlineData(25, 6f)]
    public void GeometryMath_ComputeArrowPolygon_ShortAndNormalLengths_NeverThrowAndReturnValidSevenVertices(
        int deltaX,
        float strokeWidth)
    {
        PixelPoint start = new(-300, 150);
        PixelPoint end = new(-300 + deltaX, 150);

        IReadOnlyList<FloatPoint> polygon = AnnotationGeometryMath.ComputeArrowPolygon(start, end, strokeWidth);

        Assert.Equal(7, polygon.Count);
        Assert.Equal(end.X, polygon[3].X);
        Assert.Equal(end.Y, polygon[3].Y);
        Assert.All(polygon, pt =>
        {
            Assert.True(float.IsFinite(pt.X));
            Assert.True(float.IsFinite(pt.Y));
        });
    }

    [Fact]
    public void AnnotationRenderer_ShortLegalArrowAndPureChineseMultiLineText_RenderVisibly()
    {
        int width = 220;
        int height = 140;
        int stride = width * 4;
        byte[] darkPixels = new byte[stride * height];
        for (int i = 0; i < darkPixels.Length; i += 4)
        {
            darkPixels[i] = 20;
            darkPixels[i + 1] = 20;
            darkPixels[i + 2] = 20;
            darkPixels[i + 3] = 255;
        }

        PixelRect bounds = new(100, 100, width, height);
        CapturedImage baseImage = new(bounds, width, height, stride, darkPixels);

        List<AnnotationItem> annotations =
        [
            // 合法短箭头（length = 5px >= MinArrowLengthPixels）
            new ArrowAnnotation(new PixelPoint(110, 115), new PixelPoint(115, 115), AnnotationColor.Amber, StrokeWidth: 6f),
            // 纯中文双行文本（不含任何 ASCII 字符）
            new TextAnnotation(new PixelPoint(112, 130), "中文标注测试\n第二行汉字", AnnotationColor.White, FontSize: 22f)
        ];

        CapturedImage baked = AnnotationRenderer.Render(baseImage, annotations);
        ReadOnlySpan<byte> outPixels = baked.GetPixelBytes();

        // 合法短箭头应成功绘制琥珀色像素而不崩溃
        int arrowPixels = 0;
        for (int y = 10; y < 22; y++)
        {
            for (int x = 8; x < 20; x++)
            {
                (byte r, byte g, byte b) = ReadRgb(outPixels, stride, x, y);
                if (r > 180 && g > 110 && b < 80)
                {
                    arrowPixels++;
                }
            }
        }

        Assert.True(arrowPixels > 0, "Expected short 5px arrow to render visible amber pixels.");

        // 分别校验第一行（y=30..58）与第二行（y=58..95）纯中文均渲染出清晰白色像素
        int line1White = CountBrightWhitePixels(outPixels, stride, xStart: 10, xEnd: 210, yStart: 30, yEnd: 58);
        int line2White = CountBrightWhitePixels(outPixels, stride, xStart: 10, xEnd: 210, yStart: 58, yEnd: 95);
        Assert.True(line1White > 30, $"Expected pure Chinese line 1 white pixels > 30, got {line1White}");
        Assert.True(line2White > 30, $"Expected pure Chinese line 2 white pixels > 30, got {line2White}");
    }

    [Fact]
    public void AnnotationRenderer_MosaicAfterRectangle_SamplesOriginalBaseImageClippedToSelection()
    {
        // 纯蓝色底图（R=10, G=20, B=220），先画亮绿矩形框，再在矩形框上叠加马赛克
        int width = 80;
        int height = 80;
        int stride = width * 4;
        byte[] blueBase = new byte[stride * height];
        for (int i = 0; i < blueBase.Length; i += 4)
        {
            blueBase[i] = 220;
            blueBase[i + 1] = 20;
            blueBase[i + 2] = 10;
            blueBase[i + 3] = 255;
        }

        PixelRect bounds = new(0, 0, width, height);
        CapturedImage baseImage = new(bounds, width, height, stride, blueBase);

        List<AnnotationItem> annotations =
        [
            new RectangleAnnotation(new PixelRect(12, 12, 48, 48), AnnotationColor.Green, StrokeWidth: 6f),
            new MosaicAnnotation([new PixelPoint(14, 14)], BrushRadius: 14f, BlockSize: 12)
        ];

        CapturedImage baked = AnnotationRenderer.Render(baseImage, annotations);
        ReadOnlySpan<byte> outPixels = baked.GetPixelBytes();

        // 马赛克采样原底图（纯蓝），因此被马赛克覆盖的 (14, 14) 像素必须为原底图蓝色而非混入绿色矩形
        (byte r, byte g, byte b) = ReadRgb(outPixels, stride, 14, 14);
        Assert.Equal(10, r);
        Assert.Equal(20, g);
        Assert.Equal(220, b);
    }

    [Fact]
    public void AnnotationRenderer_BakesAllFourAnnotationTypesWithNegativeSourceBoundsAndOpaqueAlpha()
    {
        // 构建 240x160 棋盘底图（红/蓝交替 2x2 像素块）用于验证马赛克平均化与矩形/箭头/文字烘焙
        int width = Selection.Width;
        int height = Selection.Height;
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = (y * stride) + (x * 4);
                bool checker = ((x + y) & 1) == 0;
                pixels[idx] = checker ? (byte)20 : (byte)200;     // B
                pixels[idx + 1] = 40;                              // G
                pixels[idx + 2] = checker ? (byte)200 : (byte)20;  // R
                pixels[idx + 3] = 255;                             // A
            }
        }

        CapturedImage baseImage = new(Selection, width, height, stride, pixels);

        // 空标注直接原样返回
        Assert.Same(baseImage, AnnotationRenderer.Render(baseImage, []));

        List<AnnotationItem> annotations =
        [
            new MosaicAnnotation([new PixelPoint(-470, 130)], BrushRadius: 12f, BlockSize: 12),
            new RectangleAnnotation(new PixelRect(-420, 120, 60, 40), AnnotationColor.Green, StrokeWidth: 4f),
            new ArrowAnnotation(new PixelPoint(-340, 140), new PixelPoint(-280, 140), AnnotationColor.Amber, StrokeWidth: 4f),
            new TextAnnotation(new PixelPoint(-480, 190), "Hello 中文\nLine 2", AnnotationColor.White, FontSize: 22f)
        ];

        CapturedImage baked = AnnotationRenderer.Render(baseImage, annotations);
        Assert.Equal(Selection, baked.SourceBounds);
        Assert.Equal(width, baked.Width);
        Assert.Equal(height, baked.Height);

        ReadOnlySpan<byte> outPixels = baked.GetPixelBytes();

        // 1. 全图不透明 alpha == 255
        for (int a = 3; a < outPixels.Length; a += 4)
        {
            Assert.Equal(255, outPixels[a]);
        }

        // 2. 马赛克格子 (-470, 130) -> 局部 (30, 30)：相邻像素已平均为同一色，不再呈红蓝棋盘
        (byte r1, byte g1, byte b1) = ReadRgb(outPixels, stride, 30, 30);
        (byte r2, byte g2, byte b2) = ReadRgb(outPixels, stride, 31, 30);
        Assert.Equal((r1, g1, b1), (r2, g2, b2));
        Assert.InRange(r1, 90, 130);
        Assert.InRange(b1, 90, 130);

        // 3. 绿色矩形框顶边 (-400, 121) -> 局部 (100, 21) 为绿色
        (byte rr, byte rg, byte rb) = ReadRgb(outPixels, stride, 100, 21);
        Assert.True(rg > 170 && rr < 80 && rb < 120, $"Expected green rectangle pixel, got ({rr},{rg},{rb})");

        // 4. 琥珀黄箭头轴心 (-300, 140) -> 局部 (200, 40) 为琥珀黄
        (byte ar, byte ag, byte ab) = ReadRgb(outPixels, stride, 200, 40);
        Assert.True(ar > 200 && ag > 120 && ab < 50, $"Expected amber arrow pixel, got ({ar},{ag},{ab})");

        // 5. 文字区域 (局部 x=20..180, y=90..150) 存在大量白色文字像素（说明英文与中文均成功渲染）
        int brightWhitePixels = 0;
        for (int y = 90; y < 150; y++)
        {
            for (int x = 20; x < 180; x++)
            {
                (byte tr, byte tg, byte tb) = ReadRgb(outPixels, stride, x, y);
                if (tr > 220 && tg > 220 && tb > 220)
                {
                    brightWhitePixels++;
                }
            }
        }

        Assert.True(brightWhitePixels > 40, $"Expected rendered text pixels > 40, got {brightWhitePixels}");
    }

    private static (byte R, byte G, byte B) ReadRgb(ReadOnlySpan<byte> bgra, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }

    private static int CountBrightWhitePixels(ReadOnlySpan<byte> bgra, int stride, int xStart, int xEnd, int yStart, int yEnd)
    {
        int count = 0;
        for (int y = yStart; y < yEnd; y++)
        {
            for (int x = xStart; x < xEnd; x++)
            {
                (byte r, byte g, byte b) = ReadRgb(bgra, stride, x, y);
                if (r > 220 && g > 220 && b > 220)
                {
                    count++;
                }
            }
        }

        return count;
    }
}
