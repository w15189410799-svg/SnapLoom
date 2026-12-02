using ScreenshotApp.OcrWorker;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class EmDashGapRestorerTests
{
    [Fact]
    public void Restore_DarkThemeHorizontalMidlineDash_MergesBlocksAndInsertsEmDashWordPreservingBounds()
    {
        // 模拟暗色主题 Obsidian：`类词` (X=10..50) + [间隙 50..88 画浅色中线横条] + `只要不写下半身裸露，只画腿和鞋。` (X=88..320)
        OcrWorkerImageFrame image = CreateSolidBgraImage(360, 64, r: 30, g: 30, b: 30);
        DrawHorizontalRect(image, x: 53, y: 29, width: 32, height: 2, r: 220, g: 220, b: 220);

        OcrWorkerLineDto left = new(
            "类词",
            [new OcrWorkerWordDto("类词", new OcrWorkerRectDto(10, 18, 40, 24))],
            new OcrWorkerRectDto(10, 18, 40, 24));
        OcrWorkerLineDto right = new(
            "只要不写下半身裸露，只画腿和鞋。",
            [
                new OcrWorkerWordDto("只要不写下半身裸露，", new OcrWorkerRectDto(88, 18, 132, 24)),
                new OcrWorkerWordDto("只画腿和鞋。", new OcrWorkerRectDto(220, 18, 100, 24))
            ],
            new OcrWorkerRectDto(88, 18, 232, 24));

        // 故意乱序输入，验证按视觉阅读序还原
        OcrWorkerResponseDto input = new("Success", "zh-Hans", [right, left]);

        OcrWorkerResponseDto output = EmDashGapRestorer.Restore(input, image);

        Assert.Equal("Success", output.Status);
        OcrWorkerLineDto merged = Assert.Single(output.Lines);
        Assert.Equal("类词——只要不写下半身裸露，只画腿和鞋。", merged.Text);
        Assert.Equal(new OcrWorkerRectDto(10, 18, 310, 24), merged.Bounds);
        Assert.Equal(4, merged.Words.Count);
        Assert.Equal("类词", merged.Words[0].Text);
        Assert.Equal("——", merged.Words[1].Text);
        Assert.Equal(new OcrWorkerRectDto(50, 18, 38, 24), merged.Words[1].Bounds);
        Assert.Equal("只要不写下半身裸露，", merged.Words[2].Text);
        Assert.Equal("只画腿和鞋。", merged.Words[3].Text);
    }

    [Fact]
    public void Restore_LightThemeAndTwoPixelSeamDash_RestoresEmDashAndHandlesMultipleDashesInOneRow()
    {
        // 亮底暗线，且模拟等宽字体两个 — 中间有 2px 细缝；同一行含两处 ——
        OcrWorkerImageFrame image = CreateSolidBgraImage(420, 64, r: 255, g: 255, b: 255);
        // 第 1 个 ——（间隙 70..108）
        DrawHorizontalRect(image, x: 73, y: 29, width: 15, height: 2, r: 36, g: 36, b: 36);
        DrawHorizontalRect(image, x: 90, y: 29, width: 15, height: 2, r: 36, g: 36, b: 36);
        // 第 2 个 ——（间隙 208..246）
        DrawHorizontalRect(image, x: 211, y: 29, width: 32, height: 2, r: 36, g: 36, b: 36);

        OcrWorkerLineDto part1 = new("高自由度", [new OcrWorkerWordDto("高自由度", new OcrWorkerRectDto(10, 18, 60, 24))], new OcrWorkerRectDto(10, 18, 60, 24));
        OcrWorkerLineDto part2 = new("给每张图选", [new OcrWorkerWordDto("给每张图选", new OcrWorkerRectDto(108, 18, 100, 24))], new OcrWorkerRectDto(108, 18, 100, 24));
        OcrWorkerLineDto part3 = new("按不同规则", [new OcrWorkerWordDto("按不同规则", new OcrWorkerRectDto(246, 18, 100, 24))], new OcrWorkerRectDto(246, 18, 100, 24));

        OcrWorkerResponseDto output = EmDashGapRestorer.Restore(
            new OcrWorkerResponseDto("Success", "zh-Hans", [part1, part2, part3]),
            image);

        OcrWorkerLineDto merged = Assert.Single(output.Lines);
        Assert.Equal("高自由度——给每张图选——按不同规则", merged.Text);
        Assert.Equal(5, merged.Words.Count);
        Assert.Equal("——", merged.Words[1].Text);
        Assert.Equal("——", merged.Words[3].Text);
    }

    [Fact]
    public void Restore_DbNetUnclipPaddedBlockBounds_UsesActualWordEdgesToRestoreEmDash()
    {
        // 还原真实 14px DBNet unclip 场景：右侧块 Bounds.X=138 向左多扩了 9px 盖住破折号右端，而实际首字词框从 X=147 开始
        OcrWorkerImageFrame image = CreateSolidBgraImage(320, 56, r: 30, g: 30, b: 30);
        DrawHorizontalRect(image, x: 121, y: 26, width: 24, height: 2, r: 220, g: 220, b: 220);

        OcrWorkerLineDto left = new(
            "高自由度",
            [new OcrWorkerWordDto("度", new OcrWorkerRectDto(105, 13, 14, 28))],
            new OcrWorkerRectDto(10, 13, 109, 28));
        OcrWorkerLineDto right = new(
            "给每张图",
            [new OcrWorkerWordDto("给", new OcrWorkerRectDto(147, 13, 15, 28))],
            new OcrWorkerRectDto(138, 13, 143, 29));

        OcrWorkerResponseDto output = EmDashGapRestorer.Restore(
            new OcrWorkerResponseDto("Success", "zh-Hans", [left, right]),
            image);

        OcrWorkerLineDto merged = Assert.Single(output.Lines);
        Assert.Equal("高自由度——给每张图", merged.Text);
        Assert.Equal("——", merged.Words[1].Text);
        Assert.Equal(new OcrWorkerRectDto(119, 13, 28, 28), merged.Words[1].Bounds);
    }

    [Fact]
    public void Restore_BlankTableGapVerticalDividerSolidIconAndUnderline_NeverInsertsFalseEmDash()
    {
        // 1. 纯空白表格列间隙（宽度正好落入 0.85H~3.2H 区间）-> 绝不误插 ——
        OcrWorkerImageFrame blankDark = CreateSolidBgraImage(300, 64, r: 30, g: 30, b: 30);
        OcrWorkerLineDto left = new("密码", [new OcrWorkerWordDto("密码", new OcrWorkerRectDto(10, 18, 40, 24))], new OcrWorkerRectDto(10, 18, 40, 24));
        OcrWorkerLineDto right = new("xK9mPq2a", [new OcrWorkerWordDto("xK9mPq2a", new OcrWorkerRectDto(92, 18, 100, 24))], new OcrWorkerRectDto(92, 18, 100, 24));
        OcrWorkerResponseDto blankOutput = EmDashGapRestorer.Restore(new("Success", "zh-Hans", [left, right]), blankDark);
        Assert.Equal(2, blankOutput.Lines.Count);
        Assert.DoesNotContain(blankOutput.Lines, l => l.Text.Contains('—'));

        // 2. 间隙内有竖向分割线 |（覆盖全高）-> 绝不误插 ——
        OcrWorkerImageFrame dividerImage = CreateSolidBgraImage(300, 64, r: 30, g: 30, b: 30);
        DrawHorizontalRect(dividerImage, x: 70, y: 18, width: 2, height: 24, r: 220, g: 220, b: 220);
        OcrWorkerResponseDto dividerOutput = EmDashGapRestorer.Restore(new("Success", "zh-Hans", [left, right]), dividerImage);
        Assert.Equal(2, dividerOutput.Lines.Count);

        // 3. 间隙内有实心方块图标（上下留白带均含前景像素）-> 绝不误插 ——
        OcrWorkerImageFrame iconImage = CreateSolidBgraImage(300, 64, r: 255, g: 255, b: 255);
        DrawHorizontalRect(iconImage, x: 56, y: 20, width: 30, height: 20, r: 30, g: 30, b: 30);
        OcrWorkerResponseDto iconOutput = EmDashGapRestorer.Restore(new("Success", "zh-Hans", [left, right]), iconImage);
        Assert.Equal(2, iconOutput.Lines.Count);

        // 4. 间隙内仅有底部下划线（位于 85%~95% 底部，中线带无笔画）-> 绝不误插 ——
        OcrWorkerImageFrame underlineImage = CreateSolidBgraImage(300, 64, r: 255, g: 255, b: 255);
        DrawHorizontalRect(underlineImage, x: 53, y: 39, width: 36, height: 2, r: 30, g: 30, b: 30);
        OcrWorkerResponseDto underlineOutput = EmDashGapRestorer.Restore(new("Success", "zh-Hans", [left, right]), underlineImage);
        Assert.Equal(2, underlineOutput.Lines.Count);

        // 5. 已有 —— 时绝不重复插入
        OcrWorkerImageFrame alreadyHasDashImage = CreateSolidBgraImage(300, 64, r: 30, g: 30, b: 30);
        DrawHorizontalRect(alreadyHasDashImage, x: 53, y: 29, width: 36, height: 2, r: 220, g: 220, b: 220);
        OcrWorkerLineDto leftWithDash = left with { Text = "类词——" };
        OcrWorkerResponseDto existingOutput = EmDashGapRestorer.Restore(new("Success", "zh-Hans", [leftWithDash, right]), alreadyHasDashImage);
        Assert.Equal(2, existingOutput.Lines.Count);
    }

    private static OcrWorkerImageFrame CreateSolidBgraImage(int width, int height, byte r, byte g, byte b)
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

        return new OcrWorkerImageFrame(width, height, stride, pixels);
    }

    private static void DrawHorizontalRect(
        OcrWorkerImageFrame image,
        int x,
        int y,
        int width,
        int height,
        byte r,
        byte g,
        byte b)
    {
        for (int dy = 0; dy < height; dy++)
        {
            int py = y + dy;
            if (py < 0 || py >= image.Height)
            {
                continue;
            }

            for (int dx = 0; dx < width; dx++)
            {
                int px = x + dx;
                if (px < 0 || px >= image.Width)
                {
                    continue;
                }

                int idx = (py * image.Stride) + (px * 4);
                image.BgraPixels[idx] = b;
                image.BgraPixels[idx + 1] = g;
                image.BgraPixels[idx + 2] = r;
                image.BgraPixels[idx + 3] = 255;
            }
        }
    }
}
