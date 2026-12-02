using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class PolylineAndMultiSegmentArrowTests
{
    private static readonly PixelRect Selection = new(-500, 100, 320, 220);

    [Fact]
    public void PolylineModel_EnforcesMinTwoVerticesAndValueEqualityWithBackwardCompatConstructors()
    {
        PixelPoint p0 = new(-460, 140);
        PixelPoint p1 = new(-360, 140);
        PixelPoint p2 = new(-360, 240);

        LineAnnotation twoPointLine = new(p0, p1, AnnotationColor.Blue, 4f);
        Assert.Equal(2, twoPointLine.Points.Count);
        Assert.Equal(p0, twoPointLine.Start);
        Assert.Equal(p1, twoPointLine.End);

        ArrowAnnotation multiA = new([p0, p1, p2], AnnotationColor.Red, 4f);
        ArrowAnnotation multiB = new([p0, p1, p2], AnnotationColor.Red, 4f);
        Assert.Equal(multiA, multiB);
        Assert.Equal(multiA.GetHashCode(), multiB.GetHashCode());
        Assert.Equal(p0, multiA.Start);
        Assert.Equal(p2, multiA.End);

        // 修改传入原数组不得污染不可变图元
        PixelPoint[] mutable = [p0, p1, p2];
        LineAnnotation snapshotLine = new(mutable, AnnotationColor.Green, 6f);
        mutable[1] = new PixelPoint(0, 0);
        Assert.Equal(p1, snapshotLine.Points[1]);

        Assert.Throws<ArgumentException>(() => new LineAnnotation([p0], AnnotationColor.Red, 4f));
        Assert.Throws<ArgumentException>(() => new ArrowAnnotation([], AnnotationColor.Red, 4f));
        Assert.Throws<ArgumentException>(() => multiA with { Points = [p0] });
    }

    [Fact]
    public void ClickPlacingPolyline_SupportsMultiVertexPlacementShiftSnapStepBackDedupAndAutoFinalize()
    {
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.Line);

        // 先提交一条单段拖拽箭头（验证连线回退/取消绝不误撤更早的已提交标注）
        Assert.True(state.BeginStroke(-480, 120, Selection));
        Assert.True(state.UpdateStroke(-420, 120, Selection));
        Assert.Equal(StrokeReleaseResult.Committed, state.CompleteOrEnterClickPlacement(-420, 120, Selection));
        ArrowAnnotation earlierCommitted = Assert.IsType<ArrowAnnotation>(Assert.Single(state.CommittedItems));

        // 1. 短单击进入连续多点折线态，依次落 4 点（中间段支持 Shift 45° 锁角 + 过短单击忽略）
        Assert.True(state.BeginStroke(-460, 160, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-459, 160, Selection));
        Assert.True(state.IsClickPlacingPolyline);
        Assert.Equal(1, state.ClickPlacingFixedPointCount);

        // 距上一固定点 < 4px 忽略，保持连线态
        Assert.False(state.TryAddClickPlacingVertex(-458, 161, Selection));
        Assert.Equal(1, state.ClickPlacingFixedPointCount);
        Assert.True(state.IsClickPlacingPolyline);

        // 追加第 2 点（水平 Shift 锁角）
        Assert.True(state.TryAddClickPlacingVertex(-360, 172, Selection, lockAngle: true));
        Assert.Equal(2, state.ClickPlacingFixedPointCount);
        Assert.Equal(new PixelPoint(-360, 160), state.ClickPlacingFixedPoints[1]);

        // 追加第 3 点（垂直 Shift 锁角）与第 4 点
        Assert.True(state.TryAddClickPlacingVertex(-352, 240, Selection, lockAngle: true));
        Assert.Equal(new PixelPoint(-360, 240), state.ClickPlacingFixedPoints[2]);
        Assert.True(state.TryAddClickPlacingVertex(-280, 240, Selection));
        Assert.Equal(4, state.ClickPlacingFixedPointCount);

        // 悬停预览尾巴跟随并支持中途切换 Shift 锁角
        Assert.True(state.UpdateStroke(-220, 250, Selection, lockAngle: false));
        ArrowAnnotation hoverPreview = Assert.IsType<ArrowAnnotation>(state.InProgressItem);
        Assert.Equal(5, hoverPreview.Points.Count);
        Assert.Equal(new PixelPoint(-220, 250), hoverPreview.End);

        Assert.True(state.UpdateActiveStrokeConstraint(Selection, lockAngle: true));
        Assert.Equal(new PixelPoint(-220, 240), Assert.IsType<ArrowAnnotation>(state.InProgressItem).End);

        // 2. Backspace / Ctrl+Z 连线中途回退拐点：先退第 4 点，再退第 3 点
        Assert.True(state.StepBackClickPlacingVertex(Selection, lockAngle: false));
        Assert.Equal(3, state.ClickPlacingFixedPointCount);
        Assert.Equal(new PixelPoint(-360, 240), state.ClickPlacingFixedPoints[^1]);
        Assert.True(state.Undo()); // Ctrl+Z 回退第 3 点
        Assert.Equal(2, state.ClickPlacingFixedPointCount);
        Assert.Equal(new PixelPoint(-360, 160), state.ClickPlacingFixedPoints[^1]);

        // 此时仍有 2 个固定顶点 + 悬停尾巴 (-220, 250)；右键/Enter 收口仅提交 2 个固定顶点（不含悬停尾巴）
        Assert.True(state.FinishOrCancelClickPlacingPolyline());
        Assert.False(state.IsClickPlacingPolyline);
        ArrowAnnotation committedTwoPoint = Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);
        Assert.Equal(2, committedTwoPoint.Points.Count);
        Assert.Equal(new PixelPoint(-460, 160), committedTwoPoint.Points[0]);
        Assert.Equal(new PixelPoint(-360, 160), committedTwoPoint.Points[1]);
        Assert.Equal(2, state.CommittedItems.Count);

        // 3. 只剩 1 个起点时 Ctrl+Z 取消预览且绝不误撤更早的已提交标注
        Assert.True(state.BeginStroke(-440, 260, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-440, 260, Selection));
        Assert.True(state.Undo());
        Assert.False(state.IsClickPlacingPolyline);
        Assert.Equal(2, state.CommittedItems.Count);
        Assert.Equal(earlierCommitted, state.CommittedItems[0]);

        // 4. 双击收口去重（含 Shift 锁角双击场景：首击落点后同物理位置双击绝不追加零长度/锁角偏移尾巴）
        Assert.True(state.BeginStroke(-450, 180, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-450, 180, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-370, 180, Selection));
        // 首击在 (-358, 260) 按 Shift 锁角吸附到 (-370, 260)
        Assert.True(state.TryAddClickPlacingVertex(-358, 260, Selection, lockAngle: true));
        // 双击第二击在同一物理位置 (-358, 260)
        Assert.True(state.FinishClickPlacingPolylineAtPoint(-358, 260, Selection, lockAngle: true));
        ArrowAnnotation dblCommitted = Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);
        Assert.Equal(3, dblCommitted.Points.Count);
        Assert.Equal(new PixelPoint(-370, 260), dblCommitted.Points[2]);

        // 5. 切工具与导出前自动收口：>= 2 固定顶点自动提交（不含悬停尾巴），仅 1 顶点自动取消
        Assert.True(state.BeginStroke(-440, 190, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-440, 190, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-340, 190, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-340, 270, Selection));
        Assert.True(state.UpdateStroke(-260, 290, Selection));
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.False(state.IsClickPlacingPolyline);
        ArrowAnnotation autoCommittedOnSwitch = Assert.IsType<ArrowAnnotation>(state.CommittedItems[^1]);
        Assert.Equal(3, autoCommittedOnSwitch.Points.Count);
        Assert.Equal(new PixelPoint(-340, 270), autoCommittedOnSwitch.End);

        // 仅 1 顶点切导出快照时自动取消
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.True(state.BeginStroke(-410, 210, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-410, 210, Selection));
        int countBeforeSnapshot = state.CommittedItems.Count;
        IReadOnlyList<AnnotationItem> snapshot = state.CommitPendingAndGetSnapshot();
        Assert.False(state.IsClickPlacingPolyline);
        Assert.Equal(countBeforeSnapshot, snapshot.Count);
    }

    [Fact]
    public void ClickPlacingPolyline_MidPlacementLineKindSwitchAndHighDpiShiftDoubleClickDedup_StayConsistent()
    {
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.Equal(AnnotationTool.Arrow, state.ActiveTool);

        // 1. 仅固定 1 个起点时切直线 -> 保持连线态无损转换预览，不丢失起点也不中断绘制
        Assert.True(state.BeginStroke(-460, 150, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-460, 150, Selection));
        Assert.True(state.UpdateStroke(-360, 150, Selection));
        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        Assert.True(state.IsClickPlacingPolyline);
        Assert.Equal(1, state.ClickPlacingFixedPointCount);
        Assert.IsType<LineAnnotation>(state.InProgressItem);

        // 2. 固定 >= 2 个顶点后再切回箭头 -> 保持连线态与全部固定顶点并可继续追加顶点
        Assert.True(state.TryAddClickPlacingVertex(-360, 150, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-360, 220, Selection));
        Assert.True(state.SetLineKind(AnnotationLineKind.Arrow));
        Assert.True(state.IsClickPlacingPolyline);
        Assert.Equal(3, state.ClickPlacingFixedPointCount);
        Assert.IsType<ArrowAnnotation>(state.InProgressItem);

        // 3. 150% DPI 下按住 Shift 锁角双击发生 5px 物理手抖：必须识别为同一双击去重，绝不拉出错误垂直尾段
        // 首击在 (-260, 245) 按 Shift 相对 (-360, 220) 水平锁角至 (-260, 220)
        Assert.True(state.TryAddClickPlacingVertex(-260, 245, Selection, lockAngle: true));
        Assert.Equal(new PixelPoint(-260, 220), state.ClickPlacingFixedPoints[^1]);
        // 第二击手抖 +5px 至 (-255, 245)（150% DPI 下仍在 SM_CXDOUBLECLK 范围内）
        Assert.True(state.FinishClickPlacingPolylineAtPoint(-255, 245, Selection, lockAngle: true, dpiScale: 1.5));
        ArrowAnnotation highDpiArrow = Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);
        Assert.Equal(4, highDpiArrow.Points.Count);
        Assert.Equal(new PixelPoint(-260, 220), highDpiArrow.End);

        // 4. 200% DPI 下普通双击 7px 物理抖动同样去重，不生成压缩箭头的 7px 废段
        Assert.True(state.BeginStroke(-450, 260, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-450, 260, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-320, 260, Selection));
        Assert.True(state.FinishClickPlacingPolylineAtPoint(-313, 260, Selection, lockAngle: false, dpiScale: 2.0));
        ArrowAnnotation dpi200Arrow = Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);
        Assert.Equal(2, dpi200Arrow.Points.Count);
        Assert.Equal(new PixelPoint(-320, 260), dpi200Arrow.End);

        // 5. HitTestPolyline 对非有限线宽（NaN）安全兜底，仍能正确命中主体
        AnnotationEditHit nanHit = AnnotationPolylineMath.HitTestPolyline(
            dpi200Arrow.Points,
            float.NaN,
            isArrow: true,
            px: -380,
            py: 262,
            handleRadius: 7.5f,
            bodyTolerance: 6f);
        Assert.Equal(AnnotationEditHandle.Body, nanHit.Handle);
    }

    [Fact]
    public void PolylineArrowGeometry_PreservesTwoPointLegacyHandlesShortTailSafelyAndBakesWithSkia()
    {
        // 1. 2 点箭头与旧 ComputeArrowPolygon 100% 一致（零视觉回退）
        PixelPoint a = new(-460, 150);
        PixelPoint b = new(-320, 150);
        PolylineArrowRenderGeometry twoPt = AnnotationPolylineMath.ComputePolylineArrowGeometry([a, b], 4f);
        Assert.False(twoPt.IsEmpty);
        Assert.True(twoPt.IsLegacyTwoPointPolygon);
        Assert.Empty(twoPt.ShaftPoints);
        Assert.Equal(AnnotationGeometryMath.ComputeArrowPolygon(a, b, 4f), twoPt.FillPolygon);

        // 2. 3 点标准折线箭头：杆身包含拐点并止于箭头颈部基线，无 NaN
        PixelPoint[] normalPoly = [new(-470, 140), new(-350, 140), new(-350, 250)];
        PolylineArrowRenderGeometry normalGeom = AnnotationPolylineMath.ComputePolylineArrowGeometry(normalPoly, 4f);
        Assert.False(normalGeom.IsEmpty);
        Assert.False(normalGeom.IsLegacyTwoPointPolygon);
        Assert.Equal(3, normalGeom.ShaftPoints.Count);
        Assert.Equal(3, normalGeom.FillPolygon.Count);
        Assert.True(normalGeom.ShaftPoints[^1].Y > 140f && normalGeom.ShaftPoints[^1].Y < 250f);
        AssertAllFinite(normalGeom);

        // 3. 极短末段（1px、2px、4px、8px，短于标准头部长度）与极端线宽（NaN/Infinity/0）：杆身止于倒数第二点，绝不反向越界或 NaN
        foreach (int stubLen in new[] { 1, 2, 4, 8 })
        {
            PixelPoint[] shortTail = [new(-470, 140), new(-350, 140), new(-350, 140 + stubLen)];
            PolylineArrowRenderGeometry shortGeom = AnnotationPolylineMath.ComputePolylineArrowGeometry(shortTail, 6f);
            Assert.False(shortGeom.IsEmpty);
            AssertAllFinite(shortGeom);
            Assert.Equal(2, shortGeom.ShaftPoints.Count); // 严格止于拐点 (-350, 140)，绝不反向穿出
            Assert.Equal(new FloatPoint(-350f, 140f), shortGeom.ShaftPoints[^1]);
            Assert.Equal(new FloatPoint(-350f, 140f + stubLen), shortGeom.FillPolygon[1]);
            // 箭头基线不得反向退到 y < 140
            Assert.True(shortGeom.FillPolygon[0].Y >= 139.9f && shortGeom.FillPolygon[2].Y >= 139.9f);
        }

        PolylineArrowRenderGeometry nanStrokeGeom = AnnotationPolylineMath.ComputePolylineArrowGeometry(normalPoly, float.NaN);
        Assert.False(nanStrokeGeom.IsEmpty);
        AssertAllFinite(nanStrokeGeom);

        // 4. SkiaSharp 烘焙验证（负坐标选区）：多段折线 + 多段折线箭头 + 极短末段折线箭头
        CapturedImage baseImg = CreateSolidImage(Selection, 20, 20, 20);
        List<AnnotationItem> items =
        [
            new LineAnnotation(
                [new PixelPoint(-480, 120), new PixelPoint(-400, 120), new PixelPoint(-400, 190)],
                AnnotationColor.Green,
                StrokeWidth: 6f),
            new ArrowAnnotation(
                [new PixelPoint(-360, 130), new PixelPoint(-260, 130), new PixelPoint(-260, 230)],
                AnnotationColor.Red,
                StrokeWidth: 6f),
            new ArrowAnnotation(
                [new PixelPoint(-470, 260), new PixelPoint(-400, 260), new PixelPoint(-400, 264)],
                AnnotationColor.Blue,
                StrokeWidth: 6f)
        ];

        CapturedImage baked = AnnotationRenderer.Render(baseImg, items);
        ReadOnlySpan<byte> px = baked.GetPixelBytes();
        int stride = baked.Stride;

        // 绿色折线拐点 (-400, 120) -> 局部 (100, 20) 及第二段中点 (-400, 155) -> 局部 (100, 55)
        AssertGreenDominant(ReadRgb(px, stride, 100, 20));
        AssertGreenDominant(ReadRgb(px, stride, 100, 55));

        // 红色折线箭头首段 (-310, 130) -> (190, 30)、颈部 (-260, 205) -> (240, 105) 与箭头头部内部 (-260, 222) -> (240, 122)
        AssertRedDominant(ReadRgb(px, stride, 190, 30));
        AssertRedDominant(ReadRgb(px, stride, 240, 105));
        AssertRedDominant(ReadRgb(px, stride, 240, 122));

        // 极短末段蓝色折线箭头杆身 (-430, 260) -> (70, 160) 正常渲染且拐点上方 (-400, 245) -> (100, 145) 无反向畸形溢出
        (byte br, byte bg, byte bb) = ReadRgb(px, stride, 70, 160);
        Assert.True(bb > 200 && br < 40);
        Assert.Equal((20, 20, 20), ReadRgb(px, stride, 100, 145));
    }

    [Fact]
    public void ActivePolylineEditing_VertexDragShiftSnapSegmentHitTranslateLiveStyleConvertAndUndoRedo()
    {
        AnnotationSessionState state = new();
        state.SelectToolGroup(AnnotationToolGroup.Line);

        // 单点创建 4 点折线箭头：(-460,140) -> (-360,140) -> (-360,220) -> (-260,220)
        Assert.True(state.BeginStroke(-460, 140, Selection));
        Assert.Equal(StrokeReleaseResult.EnteredClickPlacement, state.CompleteOrEnterClickPlacement(-460, 140, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-360, 140, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-360, 220, Selection));
        Assert.True(state.TryAddClickPlacingVertex(-260, 220, Selection));
        Assert.True(state.FinishOrCancelClickPlacingPolyline());

        // 1. 逐顶点精细命中（0=LineStart, 1/2=PolylineVertex, 3=LineEnd）及每一段主体命中
        AnnotationEditHit hit0 = state.HitTestActiveAnnotationDetailed(-460, 140);
        Assert.Equal(new AnnotationEditHit(AnnotationEditHandle.LineStart, 0), hit0);
        AnnotationEditHit hit1 = state.HitTestActiveAnnotationDetailed(-360, 140);
        Assert.Equal(new AnnotationEditHit(AnnotationEditHandle.PolylineVertex, 1), hit1);
        AnnotationEditHit hit2 = state.HitTestActiveAnnotationDetailed(-360, 220);
        Assert.Equal(new AnnotationEditHit(AnnotationEditHandle.PolylineVertex, 2), hit2);
        AnnotationEditHit hit3 = state.HitTestActiveAnnotationDetailed(-260, 220);
        Assert.Equal(new AnnotationEditHit(AnnotationEditHandle.LineEnd, 3), hit3);

        // 第 1/2/3 段主体均可命中 Body，远处返回 None
        Assert.Equal(AnnotationEditHandle.Body, state.HitTestActiveAnnotation(-410, 142));
        Assert.Equal(AnnotationEditHandle.Body, state.HitTestActiveAnnotation(-362, 180));
        Assert.Equal(AnnotationEditHandle.Body, state.HitTestActiveAnnotation(-310, 218));
        Assert.Equal(AnnotationEditHandle.None, state.HitTestActiveAnnotation(-430, 260));

        // 2. 拖中间拐点 #2 并按住 Shift 相对相邻点 #1 (-360, 140) 45° 锁角 + 选区内钳位
        Assert.True(state.TryBeginActiveHandleEdit(-360, 220, Selection));
        Assert.Equal(2, state.ActiveEditVertexIndex);
        Assert.True(state.UpdateActiveHandleEdit(-350, 260, Selection, lockConstraint: true));
        state.EndActiveHandleEdit();
        ArrowAnnotation vertexEdited = Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);
        Assert.Equal(new PixelPoint(-360, 260), vertexEdited.Points[2]); // 相对 (-360, 140) 垂直锁角

        // 3. 拖第 2 段主体向右下方越界拖动 -> 整条 4 点折线刚性平移并贴边钳位，所有段向量不变形
        IReadOnlyList<PixelPoint> beforeMove = vertexEdited.Points;
        Assert.True(state.TryBeginActiveHandleEdit(-360, 200, Selection));
        Assert.Equal(AnnotationEditHandle.Body, state.ActiveEditHandle);
        Assert.True(state.UpdateActiveHandleEdit(-100, 400, Selection));
        state.EndActiveHandleEdit();
        ArrowAnnotation moved = Assert.IsType<ArrowAnnotation>(state.ActiveAnnotation);
        for (int i = 0; i < beforeMove.Count - 1; i++)
        {
            Assert.Equal(beforeMove[i + 1].X - beforeMove[i].X, moved.Points[i + 1].X - moved.Points[i].X);
            Assert.Equal(beforeMove[i + 1].Y - beforeMove[i].Y, moved.Points[i + 1].Y - moved.Points[i].Y);
        }

        Assert.Equal(Selection.Right - 1, moved.Points.Max(p => p.X));
        Assert.Equal(Selection.Bottom - 1, moved.Points.Max(p => p.Y));

        // 4. 二级属性栏切换颜色、线宽与箭头 <-> 直线，完整保留全部 4 个顶点并支持 Delete/Undo/Redo
        state.SetColor(AnnotationColor.Green);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.0, Selection);
        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        LineAnnotation convertedLine = Assert.IsType<LineAnnotation>(state.ActiveAnnotation);
        Assert.Equal(moved.Points, convertedLine.Points);
        Assert.Equal(AnnotationColor.Green, convertedLine.Color);
        Assert.Equal(AnnotationStyleMetrics.GetStrokeWidth(AnnotationSizePreset.Large, 1.0), convertedLine.StrokeWidth);

        Assert.True(state.DeleteActiveAnnotation());
        Assert.Empty(state.CommittedItems);
        Assert.True(state.Undo());
        Assert.Equal(convertedLine, Assert.IsType<LineAnnotation>(state.ActiveAnnotation));
        Assert.True(state.Redo());
        Assert.Empty(state.CommittedItems);
    }

    private static void AssertAllFinite(PolylineArrowRenderGeometry geom)
    {
        foreach (FloatPoint p in geom.ShaftPoints)
        {
            Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y));
        }

        foreach (FloatPoint p in geom.FillPolygon)
        {
            Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y));
        }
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

    private static void AssertGreenDominant((byte R, byte G, byte B) rgb)
    {
        Assert.True(rgb.G > 160 && rgb.R < 80, $"Expected green pixel, got ({rgb.R},{rgb.G},{rgb.B})");
    }

    private static void AssertRedDominant((byte R, byte G, byte B) rgb)
    {
        Assert.True(rgb.R > 180 && rgb.G < 90, $"Expected red pixel, got ({rgb.R},{rgb.G},{rgb.B})");
    }
}
