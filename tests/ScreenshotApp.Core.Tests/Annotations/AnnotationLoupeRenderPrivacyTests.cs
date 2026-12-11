using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationLoupeRenderPrivacyTests
{
    [Fact]
    public void Render_LoupeOverAutoRedactedAndManualMosaic_NeverLeaksOriginalRedGreenPixels()
    {
        // 左半 (x < 100) 纯红 (220, 20, 20)，右半 (x >= 100) 纯绿 (20, 220, 20)
        // 在 x=100 交界处以 blockSize=20 打马赛克（网格对齐 x=90..110？注意网格以原点 0 起步：80..100 全红, 100..120 全绿；
        // 所以把红绿分界放在 x=90 (半个 blockSize=20 处)：80..100 这格一半纯红一半纯绿，马赛克均色约 (120, 120, 20)！）
        CapturedImage source = CreateSplitRedGreenImage(width: 240, height: 200, splitX: 90);

        MosaicRectAnnotation autoRedacted = new(
            Bounds: new PixelRect(60, 40, 60, 120),
            BlockSize: 20,
            IsAutoRedacted: true,
            AutoRedactionLabel: "手机号");

        // 错位放大镜采样中心正对红绿分界格 (90, 100)，镜面放在右侧 (180, 100)
        LoupeAnnotation loupe = new(
            LensCenter: new PixelPoint(180, 100),
            SourceCenter: new PixelPoint(90, 100),
            Radius: 44f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.Blue,
            BorderWidth: 3.0f);

        // 同时验证两种顺序：[先马赛克后放大镜] 与 [先放大镜后补智能脱敏] 均绝不泄密
        CapturedImage bakedNormal = AnnotationRenderer.RenderLocal(source, [autoRedacted, loupe]);
        CapturedImage bakedReversed = AnnotationRenderer.RenderLocal(source, [loupe, autoRedacted]);

        // 马赛克格 (80..100) 混合色为 R≈120, G≈120, B≈20；原始未打码左侧为 R=220,G=20，右侧为 R=20,G=220
        AssertLoupeCenterMatchesBlendedMosaic(bakedNormal, 180, 100);
        AssertLoupeCenterMatchesBlendedMosaic(bakedReversed, 180, 100);
    }

    [Fact]
    public void Render_LoupeOverBrushMosaic_SamplesMosaicBlockNotRawBase()
    {
        CapturedImage source = CreateSplitRedGreenImage(width: 240, height: 200, splitX: 90);
        MosaicAnnotation brushMosaic = new(
            Points: [new PixelPoint(85, 100), new PixelPoint(95, 100)],
            BrushRadius: 24f,
            BlockSize: 20);
        LoupeAnnotation inPlaceLoupe = new(
            LensCenter: new PixelPoint(90, 100),
            SourceCenter: new PixelPoint(90, 100),
            Radius: 40f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.Amber,
            BorderWidth: 3.0f);

        CapturedImage baked = AnnotationRenderer.RenderLocal(source, [brushMosaic, inPlaceLoupe]);
        AssertLoupeCenterMatchesBlendedMosaic(baked, 90, 100);
    }

    [Fact]
    public void Render_LoupeInSpotlightDimZone_RemainsBrightAndSupportsForegroundEraserAbove()
    {
        CapturedImage source = CreateSolidImage(width: 260, height: 200, r: 200, g: 180, b: 160);
        SpotlightAnnotation spotlight = new(
            Bounds: new PixelRect(160, 120, 80, 60),
            Shape: AnnotationSpotlightShape.Rectangle,
            DimAlpha: 180);

        // 放大镜位于暗幕压暗区域 (70, 80)
        LoupeAnnotation loupeInDimZone = new(
            LensCenter: new PixelPoint(70, 80),
            SourceCenter: new PixelPoint(70, 80),
            Radius: 36f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.Blue,
            BorderWidth: 3.0f);

        CapturedImage baked = AnnotationRenderer.RenderLocal(source, [spotlight, loupeInDimZone]);

        // 暗区普通背景 (10, 10) 应被压暗
        (byte dimR, byte dimG, byte dimB) = ReadPixelRgb(baked, 10, 10);
        Assert.True(dimR < 100 && dimG < 100 && dimB < 100, $"Expected dimmed pixel, got ({dimR},{dimG},{dimB})");

        // 暗区内放大镜镜心 (70, 80) 必须保持原始明亮底图色 (200, 180, 160)，不被暗幕压暗
        (byte lensR, byte lensG, byte lensB) = ReadPixelRgb(baked, 70, 80);
        Assert.InRange(Math.Abs(lensR - 200), 0, 2);
        Assert.InRange(Math.Abs(lensG - 180), 0, 2);
        Assert.InRange(Math.Abs(lensB - 160), 0, 2);

        // 放大镜之上叠加前景橡皮擦：擦除区域还原为暗幕（而非刺眼未压暗底图），且聚光灯亮区不受破坏
        EraserRectAnnotation fgEraser = new(new PixelRect(62, 72, 16, 16));
        CapturedImage bakedErased = AnnotationRenderer.RenderLocal(source, [spotlight, loupeInDimZone, fgEraser]);
        (byte erasedR, byte erasedG, byte erasedB) = ReadPixelRgb(bakedErased, 70, 80);
        Assert.InRange(Math.Abs(erasedR - dimR), 0, 2);
        Assert.InRange(Math.Abs(erasedG - dimG), 0, 2);
        Assert.InRange(Math.Abs(erasedB - dimB), 0, 2);
    }

    [Fact]
    public void Render_LoupeAtImageEdgeOutOfBounds_FillsCharcoalWithoutArtifactsAndDrawsWhiteContrastOutline()
    {
        CapturedImage source = CreateSolidImage(width: 160, height: 160, r: 245, g: 245, b: 245);

        // 源中心在图像左上角 (2, 2)，镜心在 (80, 80)，半径 48，倍率 2x => sourceRadius = 24
        // 镜面左上象限 (dx < -4, dy < -4) 全部越界到图像外部，应填深炭 #18181B (24, 24, 27)
        // 镜面右下象限有效区域应为浅底 (245, 245, 245)
        LoupeAnnotation edgeWhiteLoupe = new(
            LensCenter: new PixelPoint(80, 80),
            SourceCenter: new PixelPoint(2, 2),
            Radius: 48f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.White,
            BorderWidth: 3.0f);

        CapturedImage baked = AnnotationRenderer.RenderLocal(source, [edgeWhiteLoupe]);

        // 越界象限内部点 (55, 55) => 相对镜心 (-25, -25)，对应源坐标 (-10.5, -10.5) < 0 => 必须是深炭 #18181B
        (byte oobR, byte oobG, byte oobB) = ReadPixelRgb(baked, 55, 55);
        Assert.InRange(Math.Abs(oobR - 24), 0, 2);
        Assert.InRange(Math.Abs(oobG - 24), 0, 2);
        Assert.InRange(Math.Abs(oobB - 27), 0, 2);

        // 有效象限内部点 (100, 100) => 对应源坐标 (12, 12) => 浅底 (245, 245, 245)
        (byte validR, byte validG, byte validB) = ReadPixelRgb(baked, 100, 100);
        Assert.InRange(Math.Abs(validR - 245), 0, 2);
        Assert.InRange(Math.Abs(validG - 245), 0, 2);
        Assert.InRange(Math.Abs(validB - 245), 0, 2);

        // 纯白镜环在极浅底 (245, 245, 245) 外缘 r + borderW/2 + 0.5 = 80 + 50 = 130 处应出现深灰对比细描边（亮度显著低于 245）
        (byte outlineR, byte outlineG, byte outlineB) = ReadPixelRgb(baked, 130, 80);
        Assert.True(outlineR < 200 && outlineG < 200 && outlineB < 200,
            $"Expected dark contrast outline around white loupe ring, got ({outlineR},{outlineG},{outlineB})");
    }

    private static void AssertLoupeCenterMatchesBlendedMosaic(CapturedImage baked, int cx, int cy)
    {
        // 在镜心附近采样左右偏移点 (-8, 0) 与 (+8, 0)，对应源坐标 (86, 100) 与 (94, 100) 均落在同一马赛克格 (80..100) 内
        foreach (int offsetX in new[] { -8, 0, 8 })
        {
            (byte r, byte g, byte b) = ReadPixelRgb(baked, cx + offsetX, cy);
            Assert.InRange(r, 95, 145);
            Assert.InRange(g, 95, 145);
            Assert.InRange(b, 0, 45);
        }
    }

    private static CapturedImage CreateSplitRedGreenImage(int width, int height, int splitX)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = (y * stride) + (x * 4);
                bool left = x < splitX;
                pixels[idx] = 20;
                pixels[idx + 1] = left ? (byte)20 : (byte)220;
                pixels[idx + 2] = left ? (byte)220 : (byte)20;
                pixels[idx + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte r, byte g, byte b)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static (byte R, byte G, byte B) ReadPixelRgb(CapturedImage image, int x, int y)
    {
        ReadOnlySpan<byte> px = image.GetPixelBytes();
        int idx = (y * image.Stride) + (x * 4);
        return (px[idx + 2], px[idx + 1], px[idx]);
    }
}
