using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationCoordinateTransformTests
{
    [Fact]
    public void TranslateAll_All13AnnotationTypes_PreservesAttributesAndShiftsCoordinates()
    {
        const int dx = -120;
        const int dy = -80;

        AnnotationItem[] items =
        [
            new RectangleAnnotation(new PixelRect(150, 100, 40, 30), AnnotationColor.Red, 3f, AnnotationShapeFillMode.Stroke),
            new RoundedRectangleAnnotation(new PixelRect(160, 110, 50, 35), AnnotationColor.Amber, 4f, AnnotationShapeFillMode.Fill),
            new EllipseAnnotation(new PixelRect(170, 120, 60, 45), AnnotationColor.Green, 5f, AnnotationShapeFillMode.Stroke),
            new ArrowAnnotation([new PixelPoint(130, 90), new PixelPoint(160, 110), new PixelPoint(200, 130)], AnnotationColor.Blue, 4f),
            new LineAnnotation([new PixelPoint(140, 95), new PixelPoint(190, 145)], AnnotationColor.White, 2f),
            new PenAnnotation([new PixelPoint(125, 85), new PixelPoint(135, 95)], AnnotationColor.Black, 3.5f),
            new HighlighterAnnotation([new PixelPoint(130, 100), new PixelPoint(180, 100)], AnnotationStyleMetrics.WithHighlighterAlpha(AnnotationColor.Amber), 22f),
            new HighlighterRectAnnotation(new PixelRect(140, 110, 40, 20), AnnotationStyleMetrics.WithHighlighterAlpha(AnnotationColor.Green)),
            new MosaicAnnotation([new PixelPoint(150, 120)], 18f, 12),
            new MosaicRectAnnotation(new PixelRect(160, 130, 44, 18), 10, IsAutoRedacted: true, AutoRedactionLabel: "手机号"),
            new TextAnnotation(new PixelPoint(145, 115), "本地备注\n第二行", AnnotationColor.Red, 24f, "Segoe UI"),
            new EraserAnnotation([new PixelPoint(132, 88), new PixelPoint(142, 98)], 16f),
            new EraserRectAnnotation(new PixelRect(155, 125, 24, 24))
        ];

        IReadOnlyList<AnnotationItem> translated = AnnotationCoordinateTransform.TranslateAll(items, dx, dy);

        Assert.Equal(13, translated.Count);

        RectangleAnnotation rect = Assert.IsType<RectangleAnnotation>(translated[0]);
        Assert.Equal(new PixelRect(30, 20, 40, 30), rect.Bounds);
        Assert.Equal(AnnotationShapeFillMode.Stroke, rect.FillMode);

        RoundedRectangleAnnotation rounded = Assert.IsType<RoundedRectangleAnnotation>(translated[1]);
        Assert.Equal(new PixelRect(40, 30, 50, 35), rounded.Bounds);
        Assert.Equal(AnnotationShapeFillMode.Fill, rounded.FillMode);

        EllipseAnnotation ellipse = Assert.IsType<EllipseAnnotation>(translated[2]);
        Assert.Equal(new PixelRect(50, 40, 60, 45), ellipse.Bounds);
        Assert.Equal(AnnotationColor.Green, ellipse.Color);

        ArrowAnnotation arrow = Assert.IsType<ArrowAnnotation>(translated[3]);
        Assert.Equal([new PixelPoint(10, 10), new PixelPoint(40, 30), new PixelPoint(80, 50)], arrow.Points);

        LineAnnotation line = Assert.IsType<LineAnnotation>(translated[4]);
        Assert.Equal([new PixelPoint(20, 15), new PixelPoint(70, 65)], line.Points);

        PenAnnotation pen = Assert.IsType<PenAnnotation>(translated[5]);
        Assert.Equal([new PixelPoint(5, 5), new PixelPoint(15, 15)], pen.Points);
        Assert.Equal(3.5f, pen.StrokeWidth);

        HighlighterAnnotation hl = Assert.IsType<HighlighterAnnotation>(translated[6]);
        Assert.Equal([new PixelPoint(10, 20), new PixelPoint(60, 20)], hl.Points);
        Assert.Equal(AnnotationStyleMetrics.HighlighterAlpha, hl.Color.A);

        HighlighterRectAnnotation hlRect = Assert.IsType<HighlighterRectAnnotation>(translated[7]);
        Assert.Equal(new PixelRect(20, 30, 40, 20), hlRect.Bounds);

        MosaicAnnotation mosaic = Assert.IsType<MosaicAnnotation>(translated[8]);
        Assert.Equal([new PixelPoint(30, 40)], mosaic.Points);
        Assert.Equal(18f, mosaic.BrushRadius);
        Assert.Equal(12, mosaic.BlockSize);

        MosaicRectAnnotation mosaicRect = Assert.IsType<MosaicRectAnnotation>(translated[9]);
        Assert.Equal(new PixelRect(40, 50, 44, 18), mosaicRect.Bounds);
        Assert.Equal(10, mosaicRect.BlockSize);
        Assert.True(mosaicRect.IsAutoRedacted);
        Assert.Equal("手机号", mosaicRect.AutoRedactionLabel);

        TextAnnotation text = Assert.IsType<TextAnnotation>(translated[10]);
        Assert.Equal(new PixelPoint(25, 35), text.Anchor);
        Assert.Equal("本地备注\n第二行", text.Text);
        Assert.Equal(24f, text.FontSize);
        Assert.Equal("Segoe UI", text.FontFamily);

        EraserAnnotation eraser = Assert.IsType<EraserAnnotation>(translated[11]);
        Assert.Equal([new PixelPoint(12, 8), new PixelPoint(22, 18)], eraser.Points);
        Assert.Equal(16f, eraser.BrushRadius);

        EraserRectAnnotation eraserRect = Assert.IsType<EraserRectAnnotation>(translated[12]);
        Assert.Equal(new PixelRect(35, 45, 24, 24), eraserRect.Bounds);
    }

    [Fact]
    public void Translate_ZeroDelta_ReturnsSameInstance()
    {
        RectangleAnnotation item = new(new PixelRect(10, 20, 30, 40), AnnotationColor.Red, 4f);
        AnnotationItem result = AnnotationCoordinateTransform.Translate(item, 0, 0);
        Assert.Same(item, result);
    }

    [Fact]
    public void RenderLocal_EmptyAnnotations_ReturnsSameBaseImageZeroCopy()
    {
        CapturedImage baseImg = CreateSolidImage(new PixelRect(-1500, -300, 64, 48), 30, 60, 90);
        CapturedImage rendered = AnnotationRenderer.RenderLocal(baseImg, []);
        Assert.Same(baseImg, rendered);
    }

    [Fact]
    public void RenderLocal_NegativeSecondaryMonitorSourceBounds_BakesAtLocalOriginWithoutShift()
    {
        PixelRect negativeSourceBounds = new(-1600, -240, 80, 60);
        CapturedImage baseImg = CreateSolidImage(negativeSourceBounds, 20, 40, 60);
        RectangleAnnotation localFill = new(
            new PixelRect(10, 12, 20, 16),
            new AnnotationColor(220, 30, 40, 255),
            2f,
            AnnotationShapeFillMode.Fill);

        CapturedImage rendered = AnnotationRenderer.RenderLocal(baseImg, [localFill]);

        Assert.NotSame(baseImg, rendered);
        Assert.Equal(negativeSourceBounds, rendered.SourceBounds);

        // 验证本地坐标 (15, 18) 已被准确烘焙为填充红，原图保持无损
        AssertPixelRgb(rendered, 15, 18, expectedR: 220, expectedG: 30, expectedB: 40);
        AssertPixelRgb(rendered, 2, 2, expectedR: 20, expectedG: 40, expectedB: 60);
        AssertPixelRgb(baseImg, 15, 18, expectedR: 20, expectedG: 40, expectedB: 60);
    }

    [Fact]
    public void LoadInitialItems_SupportsHistoricalSelectEditDeleteAutoRedactionRemoveAndUndoRedo()
    {
        PixelRect bounds = new(0, 0, 300, 200);
        RectangleAnnotation initialRect = new(new PixelRect(20, 20, 80, 60), AnnotationColor.Red, 4f);
        MosaicRectAnnotation initialAutoMosaic = new(new PixelRect(140, 40, 90, 24), 10, IsAutoRedacted: true, AutoRedactionLabel: "邮箱");

        AnnotationSessionState state = new();
        state.LoadInitialItems([initialRect, initialAutoMosaic]);

        Assert.Equal(2, state.CommittedItems.Count);
        Assert.False(state.CanUndo);
        Assert.False(state.CanRedo);
        Assert.False(state.HasActiveAnnotation);
        Assert.Equal(AnnotationTool.None, state.ActiveTool);

        // 1. Select 选中初始矩形并改色 -> 撤销/重做闭环
        state.SelectTool(AnnotationTool.Select);
        Assert.True(state.TrySelectAnnotationAt(20, 50, bounds, 1.0));
        state.SetColor(AnnotationColor.Blue);
        Assert.Equal(AnnotationColor.Blue, Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]).Color);
        Assert.True(state.CanUndo);

        Assert.True(state.Undo());
        Assert.Equal(AnnotationColor.Red, Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]).Color);
        Assert.True(state.CanRedo);

        Assert.True(state.Redo());
        Assert.Equal(AnnotationColor.Blue, Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]).Color);

        // 2. 删除历史标注并撤销恢复
        Assert.True(state.DeleteActiveAnnotation());
        Assert.Single(state.CommittedItems);
        Assert.True(state.Undo());
        Assert.Equal(2, state.CommittedItems.Count);

        // 3. 单击撤除初始自动脱敏块并支持 Ctrl+Z 恢复
        int hitAuto = state.HitTestAutoRedactedMosaicIndex(160, 50);
        Assert.Equal(1, hitAuto);
        Assert.True(state.TryRemoveAutoRedactedMosaicAt(hitAuto));
        Assert.Single(state.CommittedItems);
        Assert.True(state.Undo());
        Assert.Equal(2, state.CommittedItems.Count);
        Assert.True(Assert.IsType<MosaicRectAnnotation>(state.CommittedItems[1]).IsAutoRedacted);
    }

    private static CapturedImage CreateSolidImage(PixelRect sourceBounds, byte r, byte g, byte b)
    {
        int stride = sourceBounds.Width * 4;
        byte[] pixels = new byte[stride * sourceBounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(sourceBounds, sourceBounds.Width, sourceBounds.Height, stride, pixels);
    }

    private static void AssertPixelRgb(CapturedImage image, int x, int y, byte expectedR, byte expectedG, byte expectedB)
    {
        ReadOnlySpan<byte> bytes = image.GetPixelBytes();
        int offset = (y * image.Stride) + (x * 4);
        Assert.Equal(expectedB, bytes[offset]);
        Assert.Equal(expectedG, bytes[offset + 1]);
        Assert.Equal(expectedR, bytes[offset + 2]);
    }
}
