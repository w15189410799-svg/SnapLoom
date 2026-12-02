using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class ExtendedAnnotationTests
{
    private static readonly PixelRect NegativeSelection = new(-500, 100, 240, 160);

    [Fact]
    public void StrokeMath_SnapLineEndTo45Degrees_SnapsAxesDiagonalsAndPreservesAngleAtBounds()
    {
        PixelPoint start = new(-400, 180);

        // 接近水平 -> 锁定 0°（Y 不变）
        PixelPoint horizontal = AnnotationStrokeMath.SnapLineEndTo45Degrees(start, new PixelPoint(-320, 195), NegativeSelection);
        Assert.Equal(new PixelPoint(-320, 180), horizontal);

        // 接近垂直 -> 锁定 90°（X 不变）
        PixelPoint vertical = AnnotationStrokeMath.SnapLineEndTo45Degrees(start, new PixelPoint(-388, 245), NegativeSelection);
        Assert.Equal(new PixelPoint(-400, 245), vertical);

        // 接近 45° 对角线 -> 严格满足 |dx| == |dy|
        PixelPoint diagonal = AnnotationStrokeMath.SnapLineEndTo45Degrees(start, new PixelPoint(-350, 224), NegativeSelection);
        int ddx = diagonal.X - start.X;
        int ddy = diagonal.Y - start.Y;
        Assert.Equal(Math.Abs(ddx), Math.Abs(ddy));
        Assert.True(ddx > 0 && ddy > 0);

        // 朝上边缘拉 45° 超出选区上边界 -> 保角钳位（不得破坏 45° 角度且严禁越界）
        PixelPoint nearTopStart = new(-360, 120);
        PixelPoint clampedDiag = AnnotationStrokeMath.SnapLineEndTo45Degrees(nearTopStart, new PixelPoint(-260, 20), NegativeSelection);
        int cdx = clampedDiag.X - nearTopStart.X;
        int cdy = clampedDiag.Y - nearTopStart.Y;
        Assert.Equal(Math.Abs(cdx), Math.Abs(cdy));
        Assert.Equal(NegativeSelection.Top, clampedDiag.Y);
        Assert.Equal(20, cdx);
        Assert.Equal(-20, cdy);
    }

    [Fact]
    public void StrokeMath_ComputeSmoothStrokeSegments_HandlesEmptySingleTwoAndMultiPoints()
    {
        Assert.True(AnnotationStrokeMath.ComputeSmoothStrokeSegments([]).IsEmpty);

        SmoothStrokePath single = AnnotationStrokeMath.ComputeSmoothStrokeSegments([new PixelPoint(10, 20)]);
        Assert.False(single.IsEmpty);
        Assert.True(single.IsSinglePoint);
        Assert.Equal(new FloatPoint(10f, 20f), single.Start);

        SmoothStrokePath two = AnnotationStrokeMath.ComputeSmoothStrokeSegments([new PixelPoint(10, 20), new PixelPoint(30, 40)]);
        Assert.False(two.IsSinglePoint);
        Assert.Empty(two.Curves);
        Assert.Equal(new FloatPoint(30f, 40f), two.FinalLineEnd);

        // 3+ 点：平滑弧线首尾点严格锁定且全程二次贝塞尔收敛至终点；180° 折返顶点精确保留不缩水
        SmoothStrokePath smoothArc = AnnotationStrokeMath.ComputeSmoothStrokeSegments(
            [new PixelPoint(0, 0), new PixelPoint(15, 10), new PixelPoint(30, 12)]);
        Assert.Equal(new FloatPoint(0f, 0f), smoothArc.Start);
        Assert.Single(smoothArc.Curves);
        Assert.Equal(new FloatPoint(30f, 12f), smoothArc.Curves[0].End);
        Assert.Null(smoothArc.FinalLineEnd);

        SmoothStrokePath sharpFold = AnnotationStrokeMath.ComputeSmoothStrokeSegments(
            [new PixelPoint(20, 100), new PixelPoint(140, 100), new PixelPoint(60, 100)]);
        Assert.Contains(sharpFold.Curves, static seg => seg.End == new FloatPoint(140f, 100f));
        Assert.Equal(new FloatPoint(60f, 100f), sharpFold.Curves[^1].End);

        SmoothStrokePath multi = AnnotationStrokeMath.ComputeSmoothStrokeSegments(
            [new PixelPoint(0, 0), new PixelPoint(15, 12), new PixelPoint(35, 16), new PixelPoint(55, 26)]);
        Assert.False(multi.IsSinglePoint);
        Assert.Equal(new FloatPoint(0f, 0f), multi.Start);
        Assert.Equal(2, multi.Curves.Count);
        Assert.Equal(new FloatPoint(55f, 26f), multi.Curves[^1].End);
        Assert.Null(multi.FinalLineEnd);
    }

    [Fact]
    public void StrokeMath_SmoothingDampsHighFrequencyJitterAndFiltersMicroStepNoise()
    {
        // 1~2px 微抖动应被采样过滤器拦截，>= 3px 步长正常接收
        Assert.False(AnnotationStrokeMath.ShouldAppendStrokePoint(new PixelPoint(100, 100), new PixelPoint(102, 100), strokeWidth: 3f));
        Assert.False(AnnotationStrokeMath.ShouldAppendStrokePoint(new PixelPoint(100, 100), new PixelPoint(102, 101), strokeWidth: 3f));
        Assert.True(AnnotationStrokeMath.ShouldAppendStrokePoint(new PixelPoint(100, 100), new PixelPoint(103, 100), strokeWidth: 3f));

        // 高频 ±1px 锯齿抖动水平轨迹 -> 保端点低通滤波应将内部锯齿振幅压平至 < 0.25px
        PixelPoint[] jitteredHorizontal =
        [
            new(0, 50), new(3, 51), new(6, 50), new(9, 51),
            new(12, 50), new(15, 51), new(18, 50)
        ];

        SmoothStrokePath smooth = AnnotationStrokeMath.ComputeSmoothStrokeSegments(jitteredHorizontal);
        Assert.Equal(new FloatPoint(0f, 50f), smooth.Start);
        Assert.Equal(new FloatPoint(18f, 50f), smooth.Curves[^1].End);
        Assert.Null(smooth.FinalLineEnd);

        // 中段控制点 Y 应平滑贴近 50.5 均值，远离 0/1 剧烈锯齿振荡
        foreach (SmoothQuadSegment seg in smooth.Curves.Skip(1).Take(smooth.Curves.Count - 2))
        {
            Assert.InRange(seg.Control.Y, 50.25f, 50.75f);
            Assert.InRange(seg.End.Y, 50.25f, 50.75f);
        }
    }

    [Fact]
    public void SessionState_ExtendedTools_SupportShiftLockLiveToggleSingleClickAndUndoRedo()
    {
        AnnotationSessionState state = new();

        // 1. 直线工具：极短误点不入栈；拖拽途中动态切换 Shift 锁角与解锁
        state.SelectTool(AnnotationTool.Line);
        Assert.True(state.BeginStroke(-480, 150, NegativeSelection));
        Assert.False(state.CommitStroke());
        Assert.Empty(state.CommittedItems);

        Assert.True(state.BeginStroke(-480, 150, NegativeSelection));
        Assert.True(state.UpdateStroke(-380, 162, NegativeSelection, lockAngle: false));
        LineAnnotation freePreview = Assert.IsType<LineAnnotation>(state.InProgressItem);
        Assert.Equal(new PixelPoint(-380, 162), freePreview.End);

        // 拖到一半按下 Shift -> 立即吸附至水平 (-380, 150)
        Assert.True(state.UpdateActiveStrokeConstraint(NegativeSelection, lockAngle: true));
        LineAnnotation lockedPreview = Assert.IsType<LineAnnotation>(state.InProgressItem);
        Assert.Equal(new PixelPoint(-380, 150), lockedPreview.End);

        // 松开 Shift -> 立即恢复原光标 (-380, 162)
        Assert.True(state.UpdateActiveStrokeConstraint(NegativeSelection, lockAngle: false));
        Assert.Equal(new PixelPoint(-380, 162), Assert.IsType<LineAnnotation>(state.InProgressItem).End);

        // 再次按下 Shift 并提交
        Assert.True(state.UpdateActiveStrokeConstraint(NegativeSelection, lockAngle: true));
        Assert.True(state.CommitStroke());
        LineAnnotation committedLine = Assert.IsType<LineAnnotation>(Assert.Single(state.CommittedItems));
        Assert.Equal(new PixelPoint(-380, 150), committedLine.End);

        // 光标沿 45° 拖出选区上边界后，动态按 Shift 仍须保持 45° 保角钳位而不误跳为水平
        Assert.True(state.BeginStroke(-360, 120, NegativeSelection));
        Assert.True(state.UpdateStroke(-260, 20, NegativeSelection, lockAngle: false));
        Assert.True(state.UpdateActiveStrokeConstraint(NegativeSelection, lockAngle: true));
        LineAnnotation outOfBoundsLocked = Assert.IsType<LineAnnotation>(state.InProgressItem);
        Assert.Equal(new PixelPoint(-340, 100), outOfBoundsLocked.End);
        state.CancelStroke();

        // 2. 自由画笔：支持单点轻点与连续轨迹补齐松手末点
        state.SelectTool(AnnotationTool.Pen);
        Assert.True(state.BeginStroke(-460, 180, NegativeSelection));
        Assert.True(state.CommitStroke());
        PenAnnotation dotPen = Assert.IsType<PenAnnotation>(state.CommittedItems[^1]);
        Assert.Single(dotPen.Points);

        Assert.True(state.BeginStroke(-450, 180, NegativeSelection));
        _ = state.UpdateStroke(-449, 180, NegativeSelection); // 小于步长，但松手提交时应补齐末点
        Assert.True(state.CommitStroke());
        PenAnnotation shortPen = Assert.IsType<PenAnnotation>(state.CommittedItems[^1]);
        Assert.Equal(2, shortPen.Points.Count);
        Assert.Equal(new PixelPoint(-449, 180), shortPen.Points[^1]);

        // 3. 记号笔：强制半透明 Alpha 且不改变当前调色板选中色
        state.SetColor(AnnotationColor.Amber);
        state.SelectTool(AnnotationTool.Highlighter);
        Assert.True(state.BeginStroke(-440, 200, NegativeSelection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-340, 200, NegativeSelection));
        Assert.True(state.CommitStroke());
        HighlighterAnnotation highlighter = Assert.IsType<HighlighterAnnotation>(state.CommittedItems[^1]);
        Assert.Equal(AnnotationStyleMetrics.HighlighterAlpha, highlighter.Color.A);
        Assert.Equal(AnnotationColor.Amber.R, highlighter.Color.R);
        Assert.Equal(AnnotationColor.Amber, state.Color);

        // 4. 橡皮擦：正常入栈并完整参与 Undo / Redo
        state.SelectTool(AnnotationTool.Eraser);
        Assert.True(state.BeginStroke(-420, 150, NegativeSelection, dpiScale: 1.5));
        Assert.True(state.UpdateStroke(-390, 150, NegativeSelection));
        Assert.True(state.CommitStroke());
        Assert.IsType<EraserAnnotation>(state.CommittedItems[^1]);
        Assert.Equal(5, state.CommittedItems.Count);

        Assert.True(state.Undo());
        Assert.Equal(4, state.CommittedItems.Count);
        Assert.True(state.Redo());
        Assert.Equal(5, state.CommittedItems.Count);
        Assert.IsType<EraserAnnotation>(state.CommittedItems[^1]);
    }

    [Fact]
    public void AnnotationRenderer_BakesLinePenHighlighterWithoutSelfDarkeningAndPixelExactEraser()
    {
        // 构建可辨识底图（深灰偏蓝 R=30, G=50, B=90），含负坐标 SourceBounds
        int width = NegativeSelection.Width;
        int height = NegativeSelection.Height;
        int stride = width * 4;
        byte[] basePixels = new byte[stride * height];
        for (int i = 0; i < basePixels.Length; i += 4)
        {
            basePixels[i] = 90;     // B
            basePixels[i + 1] = 50; // G
            basePixels[i + 2] = 30; // R
            basePixels[i + 3] = 255;
        }

        CapturedImage baseImage = new(NegativeSelection, width, height, stride, basePixels);

        // 1. 绿色水平直线 (局部 y=25, x=20..120)
        LineAnnotation line = new(
            new PixelPoint(-480, 125),
            new PixelPoint(-380, 125),
            AnnotationColor.Green,
            StrokeWidth: 6f);

        // 2. 红色自由画笔曲线 (局部 x=20..110, y=55..75)
        PenAnnotation pen = new(
            [
                new PixelPoint(-480, 155),
                new PixelPoint(-450, 175),
                new PixelPoint(-420, 155),
                new PixelPoint(-390, 175)
            ],
            AnnotationColor.Red,
            StrokeWidth: 6f);

        // 3. 琥珀黄半透明记号笔（故意在同一段来回折返，验证单次 DrawPath 不会自叠加变深）
        HighlighterAnnotation foldedHighlighter = new(
            [
                new PixelPoint(-480, 210),
                new PixelPoint(-360, 210),
                new PixelPoint(-440, 210)
            ],
            AnnotationStyleMetrics.WithHighlighterAlpha(AnnotationColor.Amber),
            StrokeWidth: 20f);

        // 4. 橡皮擦擦过直线中段 (局部 x=70, y=25)
        EraserAnnotation eraser = new(
            [new PixelPoint(-430, 125)],
            BrushRadius: 12f);

        // 5. 擦除之后在擦除中心再画蓝色小圆点画笔（验证擦除后后续标注按提交顺序正常叠加）
        PenAnnotation postEraseDot = new(
            [new PixelPoint(-430, 125)],
            AnnotationColor.Blue,
            StrokeWidth: 4f);

        CapturedImage baked = AnnotationRenderer.Render(
            baseImage,
            [line, pen, foldedHighlighter, eraser, postEraseDot]);

        ReadOnlySpan<byte> outPixels = baked.GetPixelBytes();

        // 全图输出 alpha 必须为 255
        for (int a = 3; a < outPixels.Length; a += 4)
        {
            Assert.Equal(255, outPixels[a]);
        }

        // A. 直线未被擦除部分 (局部 35, 25) 为绿色
        (byte lr, byte lg, byte lb) = ReadRgb(outPixels, stride, 35, 25);
        Assert.True(lg > 170 && lr < 80 && lb < 120, $"Expected green line at (35,25), got ({lr},{lg},{lb})");

        // B. 直线被橡皮擦擦除且非蓝点处 (局部 64, 25) 精确还原为原始底图色 (30, 50, 90)
        (byte er, byte eg, byte eb) = ReadRgb(outPixels, stride, 64, 25);
        Assert.Equal((30, 50, 90), (er, eg, eb));

        // C. 橡皮擦之后叠加的蓝色圆点中心 (局部 70, 25) 为蓝色
        (byte br, byte bg, byte bb) = ReadRgb(outPixels, stride, 70, 25);
        Assert.True(bb > 200 && bg > 130 && br < 40, $"Expected blue dot after erase at (70,25), got ({br},{bg},{bb})");

        // D. 红色画笔起点 (局部 20, 55) 为红色
        (byte pr, byte pg, byte pb) = ReadRgb(outPixels, stride, 20, 55);
        Assert.True(pr > 200 && pg < 90 && pb < 90, $"Expected red pen pixel at (20,55), got ({pr},{pg},{pb})");

        // E. 记号笔半透明 SrcOver 混合验证：
        // 单程段 (局部 35, 110) 与折返重叠段 (局部 90, 110) 必须完全一致（无自叠加变深），
        // 且满足标准 SrcOver 公式：out = round(src * alpha + dst * (1 - alpha))
        (byte hr1, byte hg1, byte hb1) = ReadRgb(outPixels, stride, 35, 110);
        (byte hr2, byte hg2, byte hb2) = ReadRgb(outPixels, stride, 90, 110);
        Assert.Equal((hr1, hg1, hb1), (hr2, hg2, hb2));

        double alpha = AnnotationStyleMetrics.HighlighterAlpha / 255.0;
        byte expectedR = (byte)Math.Round((AnnotationColor.Amber.R * alpha) + (30 * (1.0 - alpha)));
        byte expectedG = (byte)Math.Round((AnnotationColor.Amber.G * alpha) + (50 * (1.0 - alpha)));
        byte expectedB = (byte)Math.Round((AnnotationColor.Amber.B * alpha) + (90 * (1.0 - alpha)));
        Assert.InRange(hr1, expectedR - 2, expectedR + 2);
        Assert.InRange(hg1, expectedG - 2, expectedG + 2);
        Assert.InRange(hb1, expectedB - 2, expectedB + 2);
    }

    [Fact]
    public void AnnotationRenderer_EraserRestoresOriginalPixelsUnderMosaic()
    {
        // 棋盘格原图 -> 先大面积马赛克 -> 再用橡皮擦局部擦回原清晰棋盘格
        int width = 80;
        int height = 80;
        int stride = width * 4;
        byte[] checker = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = (y * stride) + (x * 4);
                bool even = ((x + y) & 1) == 0;
                checker[idx] = even ? (byte)20 : (byte)220;
                checker[idx + 1] = 40;
                checker[idx + 2] = even ? (byte)220 : (byte)20;
                checker[idx + 3] = 255;
            }
        }

        CapturedImage baseImage = new(new PixelRect(0, 0, width, height), width, height, stride, checker);
        CapturedImage baked = AnnotationRenderer.Render(
            baseImage,
            [
                new MosaicAnnotation([new PixelPoint(40, 40)], BrushRadius: 28f, BlockSize: 12),
                new EraserAnnotation([new PixelPoint(40, 40)], BrushRadius: 10f)
            ]);

        ReadOnlySpan<byte> outPixels = baked.GetPixelBytes();

        // 橡皮擦中心 (40, 40) 与相邻 (41, 40) 恢复原始红蓝棋盘差异
        (byte r0, byte g0, byte b0) = ReadRgb(outPixels, stride, 40, 40);
        (byte r1, byte g1, byte b1) = ReadRgb(outPixels, stride, 41, 40);
        Assert.Equal((220, 40, 20), (r0, g0, b0));
        Assert.Equal((20, 40, 220), (r1, g1, b1));

        // 马赛克未擦除区域 (22, 40) 与 (23, 40) 仍为平均马赛克同色
        (byte mr0, byte mg0, byte mb0) = ReadRgb(outPixels, stride, 22, 40);
        (byte mr1, byte mg1, byte mb1) = ReadRgb(outPixels, stride, 23, 40);
        Assert.Equal((mr0, mg0, mb0), (mr1, mg1, mb1));
    }

    private static (byte R, byte G, byte B) ReadRgb(ReadOnlySpan<byte> bgra, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }
}
