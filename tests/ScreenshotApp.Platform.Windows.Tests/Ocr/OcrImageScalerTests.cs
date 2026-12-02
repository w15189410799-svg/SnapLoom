using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class OcrImageScalerTests
{
    [Fact]
    public void ComputePlan_SmallImage_UpscalesAndMapsRectAccurately()
    {
        OcrScalePlan plan = OcrImageScaler.ComputePlan(200, 30, maxImageDimension: 2600);

        Assert.True(plan.NeedsResize);
        Assert.Equal(400, plan.ScaledWidth);
        Assert.Equal(60, plan.ScaledHeight);
        Assert.Equal(2.0, plan.ScaleX, precision: 6);
        Assert.Equal(2.0, plan.ScaleY, precision: 6);

        PixelRect mapped = OcrImageScaler.MapRectToOriginal(20.0, 10.0, 100.0, 24.0, plan);
        Assert.Equal(new PixelRect(10, 5, 50, 12), mapped);
    }

    [Fact]
    public void ComputePlan_MediumImage_AppliesGentleUpscaleWithoutExceedingLimit()
    {
        OcrScalePlan plan = OcrImageScaler.ComputePlan(600, 120, maxImageDimension: 2600);

        Assert.True(plan.NeedsResize);
        Assert.Equal(900, plan.ScaledWidth);
        Assert.Equal(180, plan.ScaledHeight);

        PixelRect mapped = OcrImageScaler.MapRectToOriginal(45.0, 30.0, 150.0, 45.0, plan);
        Assert.Equal(new PixelRect(30, 20, 100, 30), mapped);
    }

    [Fact]
    public void ComputePlan_WideThinStrip_CapsUpscaleAtMaxImageDimension()
    {
        OcrScalePlan plan = OcrImageScaler.ComputePlan(1800, 36, maxImageDimension: 2600);

        Assert.True(plan.NeedsResize);
        Assert.True(plan.ScaledWidth <= 2600);
        Assert.True(plan.ScaledHeight <= 2600);
        Assert.Equal(2600, plan.ScaledWidth);
    }

    [Fact]
    public void ComputePlan_OversizedImage_DownscalesAndClampsInverseMappedRect()
    {
        OcrScalePlan plan = OcrImageScaler.ComputePlan(5200, 2600, maxImageDimension: 2600);

        Assert.True(plan.NeedsResize);
        Assert.Equal(2600, plan.ScaledWidth);
        Assert.Equal(1300, plan.ScaledHeight);

        PixelRect mapped = OcrImageScaler.MapRectToOriginal(2500.0, 1250.0, 110.0, 60.0, plan);
        Assert.Equal(new PixelRect(5000, 2500, 200, 100), mapped);

        Assert.Equal(PixelRect.Empty, OcrImageScaler.MapRectToOriginal(10, 10, 0, 20, plan));
        Assert.Equal(PixelRect.Empty, OcrImageScaler.MapRectToOriginal(double.NaN, 10, 20, 20, plan));
    }

    [Fact]
    public void ConvertAndScaleToGray8_ConvertsLuminanceAndPreservesEdgesOnUpscaleAndDownscale()
    {
        // 4x2 image: left half black, right half white (with A=0 to verify alpha independence)
        byte[] bgra = new byte[4 * 2 * 4];
        for (int y = 0; y < 2; y++)
        {
            for (int x = 2; x < 4; x++)
            {
                int offset = (y * 16) + (x * 4);
                bgra[offset] = 255;
                bgra[offset + 1] = 255;
                bgra[offset + 2] = 255;
                bgra[offset + 3] = 0;
            }
        }

        OcrImageInput input = new(4, 2, 16, bgra);

        OcrScalePlan identity = new(4, 2, 4, 2, 1.0, 1.0);
        byte[] grayIdentity = OcrImageScaler.ConvertAndScaleToGray8(input, identity);
        Assert.Equal(0, grayIdentity[0]);
        Assert.Equal(255, grayIdentity[2]);

        OcrScalePlan upPlan = OcrImageScaler.ComputePlan(4, 2, maxImageDimension: 2600);
        byte[] grayUp = OcrImageScaler.ConvertAndScaleToGray8(input, upPlan);
        Assert.Equal(upPlan.ScaledWidth * upPlan.ScaledHeight, grayUp.Length);
        Assert.Equal(0, grayUp[0]);
        Assert.Equal(255, grayUp[upPlan.ScaledWidth - 1]);

        OcrScalePlan downPlan = new(4, 2, 2, 1, 0.5, 0.5);
        byte[] grayDown = OcrImageScaler.ConvertAndScaleToGray8(input, downPlan);
        Assert.Equal(2, grayDown.Length);
        Assert.Equal(0, grayDown[0]);
        Assert.Equal(255, grayDown[1]);
    }

    [Fact]
    public void SelectFallbackLanguageTag_PrefersZhHansThenZhThenEnThenFirst()
    {
        Assert.Equal("zh-Hans-CN", WinRtOcrService.SelectFallbackLanguageTag(["ja-JP", "en-US", "zh-Hant-TW", "zh-Hans-CN"]));
        Assert.Equal("zh-Hant-TW", WinRtOcrService.SelectFallbackLanguageTag(["ja-JP", "en-US", "zh-Hant-TW"]));
        Assert.Equal("en-US", WinRtOcrService.SelectFallbackLanguageTag(["ja-JP", "en-US", "fr-FR"]));
        Assert.Equal("ja-JP", WinRtOcrService.SelectFallbackLanguageTag(["ja-JP", "fr-FR"]));
        Assert.Null(WinRtOcrService.SelectFallbackLanguageTag([]));
    }

    [Fact]
    public void ComputePlan_RelaxedCodeSelectionThresholds_UpscalesAndMapsCoordinatesAccurately()
    {
        // maxDim < 520 -> 2.0x
        OcrScalePlan smallCodePlan = OcrImageScaler.ComputePlan(480, 160, maxImageDimension: 2600);
        Assert.True(smallCodePlan.NeedsResize);
        Assert.Equal(960, smallCodePlan.ScaledWidth);
        Assert.Equal(320, smallCodePlan.ScaledHeight);
        Assert.Equal(new PixelRect(40, 20, 120, 24), OcrImageScaler.MapRectToOriginal(80.0, 40.0, 240.0, 48.0, smallCodePlan));

        // minDim < 64 -> 2.0x
        OcrScalePlan singleLineTerminal = OcrImageScaler.ComputePlan(800, 56, maxImageDimension: 2600);
        Assert.True(singleLineTerminal.NeedsResize);
        Assert.Equal(1600, singleLineTerminal.ScaledWidth);
        Assert.Equal(112, singleLineTerminal.ScaledHeight);
        Assert.Equal(new PixelRect(100, 10, 200, 28), OcrImageScaler.MapRectToOriginal(200.0, 20.0, 400.0, 56.0, singleLineTerminal));

        // maxDim < 1400 (半屏代码编辑器/终端) -> 1.5x
        OcrScalePlan halfScreenIde = OcrImageScaler.ComputePlan(1200, 700, maxImageDimension: 2600);
        Assert.True(halfScreenIde.NeedsResize);
        Assert.Equal(1800, halfScreenIde.ScaledWidth);
        Assert.Equal(1050, halfScreenIde.ScaledHeight);
        Assert.Equal(new PixelRect(200, 100, 300, 40), OcrImageScaler.MapRectToOriginal(300.0, 150.0, 450.0, 60.0, halfScreenIde));

        // maxDim >= 1400 且 minDim >= 64 -> 保持 1.0x 原尺寸
        OcrScalePlan largeEditor = OcrImageScaler.ComputePlan(1600, 900, maxImageDimension: 2600);
        Assert.False(largeEditor.NeedsResize);
        Assert.Equal(1600, largeEditor.ScaledWidth);
        Assert.Equal(900, largeEditor.ScaledHeight);

        // 受 maxImageDimension 钳位时，非整数缩放比反算仍 1:1 精准
        OcrScalePlan cappedPlan = OcrImageScaler.ComputePlan(1350, 700, maxImageDimension: 2000);
        Assert.True(cappedPlan.NeedsResize);
        Assert.Equal(2000, cappedPlan.ScaledWidth);
        Assert.True(cappedPlan.ScaledHeight <= 2000);
        PixelRect remapped = OcrImageScaler.MapRectToOriginal(
            135 * cappedPlan.ScaleX,
            70 * cappedPlan.ScaleY,
            270 * cappedPlan.ScaleX,
            35 * cappedPlan.ScaleY,
            cappedPlan);
        Assert.InRange(Math.Abs(remapped.Left - 135), 0, 1);
        Assert.InRange(Math.Abs(remapped.Top - 70), 0, 1);
        Assert.InRange(Math.Abs(remapped.Width - 270), 0, 2);
        Assert.InRange(Math.Abs(remapped.Height - 35), 0, 2);
    }

    [Fact]
    public void ConvertAndScaleToGray8_DarkAndLightThemes_PreserveOriginalPolarityWithoutInversion()
    {
        // WinRT 内置极性归一化，外部暗色反色经实测零收益，暗底与亮底均应保持原始灰度极性
        OcrImageInput darkIde = CreateTwoToneImage(20, 10, bgR: 0x1E, bgG: 0x1E, bgB: 0x1E, fgR: 0xD4, fgG: 0xD4, fgB: 0xD4, fgRows: 1);
        OcrScalePlan identity = new(20, 10, 20, 10, 1.0, 1.0);
        byte[] darkGray = OcrImageScaler.ConvertAndScaleToGray8(darkIde, identity);
        Assert.Equal(0xD4, darkGray[0]);
        Assert.Equal(0x1E, darkGray[(5 * 20) + 5]);

        OcrImageInput lightWeb = CreateTwoToneImage(20, 10, bgR: 0xF5, bgG: 0xF5, bgB: 0xF5, fgR: 0x1E, fgG: 0x1E, fgB: 0x1E, fgRows: 1);
        byte[] lightGray = OcrImageScaler.ConvertAndScaleToGray8(lightWeb, identity);
        Assert.Equal(0x1E, lightGray[0]);
        Assert.Equal(0xF5, lightGray[(5 * 20) + 5]);
    }

    [Fact]
    public void PrepareGray8ForOcr_ShortSideOrEdgeForeground_TriggersSameColorPaddingAndSkipsCleanLargeImages()
    {
        // 1. 短边 < 300px（暗色 200x40 笔记截屏）-> 触发 20px 同底色 Padding + 2x Bilinear 放大，不反色
        OcrImageInput shortDark = CreateTwoToneImage(200, 40, bgR: 0x1E, bgG: 0x1E, bgB: 0x1E, fgR: 0xD4, fgG: 0xD4, fgB: 0xD4, fgRows: 2);
        OcrPreparedImage shortPrepared = OcrImageScaler.PrepareGray8ForOcr(shortDark, maxImageDimension: 2600);

        Assert.Equal(20, shortPrepared.Plan.PaddingPixels);
        Assert.Equal(400, shortPrepared.Plan.ScaledWidth);
        Assert.Equal(80, shortPrepared.Plan.ScaledHeight);
        Assert.Equal(440, shortPrepared.Plan.OutputWidth);
        Assert.Equal(120, shortPrepared.Plan.OutputHeight);
        Assert.Equal(shortPrepared.Plan.OutputWidth * shortPrepared.Plan.OutputHeight, shortPrepared.GrayPixels.Length);
        // 四周填充区应为四角背景中位数灰度 0x1E
        Assert.Equal(0x1E, shortPrepared.GrayPixels[0]);
        Assert.Equal(0x1E, shortPrepared.GrayPixels[(119 * 440) + 439]);
        // 内容区顶部第 0 行（位于 y=20, x=20）应保持原始前景亮度 0xD4
        Assert.Equal(0xD4, shortPrepared.GrayPixels[(20 * 440) + 20]);

        // 2. 大图（400x400，短边 >= 300）且边缘 8px 内无高对比度前景 -> 跳过 Padding
        OcrImageInput cleanLarge = CreateFramedImage(
            width: 400,
            height: 400,
            bgGray: 0xF5,
            fgGray: 0x1E,
            fgLeft: 60,
            fgTop: 60,
            fgWidth: 200,
            fgHeight: 120);
        OcrPreparedImage cleanPrepared = OcrImageScaler.PrepareGray8ForOcr(cleanLarge, maxImageDimension: 2600);
        Assert.Equal(0, cleanPrepared.Plan.PaddingPixels);
        Assert.Equal(cleanPrepared.Plan.ScaledWidth, cleanPrepared.Plan.OutputWidth);
        Assert.Equal(cleanPrepared.Plan.ScaledHeight, cleanPrepared.Plan.OutputHeight);

        // 3. 大图（400x400，短边 >= 300）但左侧 3px 处存在高对比度文字 -> 触发 20px 同底色 Padding
        OcrImageInput tightEdgeLarge = CreateFramedImage(
            width: 400,
            height: 400,
            bgGray: 0x20,
            fgGray: 0xE0,
            fgLeft: 3,
            fgTop: 120,
            fgWidth: 80,
            fgHeight: 24);
        OcrPreparedImage tightPrepared = OcrImageScaler.PrepareGray8ForOcr(tightEdgeLarge, maxImageDimension: 2600);
        Assert.Equal(20, tightPrepared.Plan.PaddingPixels);
        Assert.Equal(tightPrepared.Plan.ScaledWidth + 40, tightPrepared.Plan.OutputWidth);
        Assert.Equal(tightPrepared.Plan.ScaledHeight + 40, tightPrepared.Plan.OutputHeight);
        Assert.Equal(0x20, tightPrepared.GrayPixels[0]);

        // 4. 受 maxImageDimension 约束时，OutputWidth/OutputHeight 绝不越限
        OcrImageInput wideStrip = CreateTwoToneImage(1800, 36, bgR: 0x20, bgG: 0x20, bgB: 0x20, fgR: 0xE0, fgG: 0xE0, fgB: 0xE0, fgRows: 2);
        OcrPreparedImage cappedPrepared = OcrImageScaler.PrepareGray8ForOcr(wideStrip, maxImageDimension: 2600);
        Assert.Equal(20, cappedPrepared.Plan.PaddingPixels);
        Assert.True(cappedPrepared.Plan.OutputWidth <= 2600);
        Assert.True(cappedPrepared.Plan.OutputHeight <= 2600);
    }

    [Fact]
    public void MapRectToOriginal_WithPaddingAndBilinearScale_InverseMapsWithZeroDrift()
    {
        // 1. 2x Bilinear 放大 + 20px Padding：先扣 Padding 再除 ScaleX/ScaleY，零坐标漂移
        OcrScalePlan paddedPlan = OcrImageScaler.ComputePlan(200, 40, maxImageDimension: 2600, paddingPixels: 20);
        Assert.Equal(20, paddedPlan.PaddingPixels);
        Assert.Equal(2.0, paddedPlan.ScaleX, precision: 6);
        Assert.Equal(2.0, paddedPlan.ScaleY, precision: 6);

        // 原始 (15, 6, 80, 18) -> 缩放后 (30, 12, 160, 36) -> 加 20px Padding 后 (50, 32, 160, 36)
        PixelRect exact = OcrImageScaler.MapRectToOriginal(50.0, 32.0, 160.0, 36.0, paddedPlan);
        Assert.Equal(new PixelRect(15, 6, 80, 18), exact);

        // 词框略微渗入左/上 Padding 边界时自动钳位回 [0, OriginalWidth/Height]
        PixelRect clampedEdge = OcrImageScaler.MapRectToOriginal(16.0, 18.0, 24.0, 22.0, paddedPlan);
        Assert.Equal(new PixelRect(0, 0, 10, 10), clampedEdge);

        // 完全落于 Padding 空白区内的异常词框应返回 Empty
        Assert.Equal(PixelRect.Empty, OcrImageScaler.MapRectToOriginal(2.0, 2.0, 14.0, 14.0, paddedPlan));
        Assert.Equal(PixelRect.Empty, OcrImageScaler.MapRectToOriginal(422.0, 50.0, 15.0, 20.0, paddedPlan));

        // 2. 非整数受限缩放 + Padding 组合逆映射同样精准
        OcrScalePlan cappedPadded = OcrImageScaler.ComputePlan(1350, 200, maxImageDimension: 2000, paddingPixels: 20);
        Assert.Equal(20, cappedPadded.PaddingPixels);
        Assert.True(cappedPadded.OutputWidth <= 2000);
        PixelRect remapped = OcrImageScaler.MapRectToOriginal(
            (135 * cappedPadded.ScaleX) + cappedPadded.PaddingPixels,
            (40 * cappedPadded.ScaleY) + cappedPadded.PaddingPixels,
            270 * cappedPadded.ScaleX,
            30 * cappedPadded.ScaleY,
            cappedPadded);
        Assert.InRange(Math.Abs(remapped.Left - 135), 0, 1);
        Assert.InRange(Math.Abs(remapped.Top - 40), 0, 1);
        Assert.InRange(Math.Abs(remapped.Width - 270), 0, 2);
        Assert.InRange(Math.Abs(remapped.Height - 30), 0, 2);
    }

    private static OcrImageInput CreateFramedImage(
        int width,
        int height,
        byte bgGray,
        byte fgGray,
        int fgLeft,
        int fgTop,
        int fgWidth,
        int fgHeight)
    {
        int stride = width * 4;
        byte[] bgra = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool isFg = x >= fgLeft && x < fgLeft + fgWidth && y >= fgTop && y < fgTop + fgHeight;
                byte v = isFg ? fgGray : bgGray;
                int offset = (y * stride) + (x * 4);
                bgra[offset] = v;
                bgra[offset + 1] = v;
                bgra[offset + 2] = v;
                bgra[offset + 3] = 255;
            }
        }

        return new OcrImageInput(width, height, stride, bgra);
    }

    private static OcrImageInput CreateTwoToneImage(
        int width,
        int height,
        byte bgR,
        byte bgG,
        byte bgB,
        byte fgR,
        byte fgG,
        byte fgB,
        int fgRows)
    {
        int stride = width * 4;
        byte[] bgra = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            bool isFg = y < fgRows;
            byte r = isFg ? fgR : bgR;
            byte g = isFg ? fgG : bgG;
            byte b = isFg ? fgB : bgB;

            for (int x = 0; x < width; x++)
            {
                int offset = (y * stride) + (x * 4);
                bgra[offset] = b;
                bgra[offset + 1] = g;
                bgra[offset + 2] = r;
                bgra[offset + 3] = 255;
            }
        }

        return new OcrImageInput(width, height, stride, bgra);
    }
}
