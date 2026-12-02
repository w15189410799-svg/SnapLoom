using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class OcrLayoutTextFormatterTests
{
    [Fact]
    public void Format_SameVisualRowCardTitleAndVersionBadge_MergesIntoSingleLineWithoutUnexpectedWrap()
    {
        // 模拟 DBNet 将浏览器卡片标题与行尾版本号拆成两个同横行块（且故意乱序输入 + 轻微 Y 抖动）
        OcrLine versionBlock = new(
            "v1.3.1",
            [new OcrWord("v1.3.1", new PixelRect(216, 14, 52, 16))],
            new PixelRect(216, 14, 52, 16));
        OcrLine titleBlock = new(
            "ScreenshotApp 离 线 截 图",
            [new OcrWord("ScreenshotApp 离 线 截 图", new PixelRect(12, 10, 192, 24))],
            new PixelRect(12, 10, 192, 24));

        OcrRecognitionResult result = OcrRecognitionResult.Success("zh-Hans", [versionBlock, titleBlock]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        Assert.Equal("ScreenshotApp 离线截图 v1.3.1", formatted);
    }

    [Fact]
    public void Format_FragmentedChineseSentenceAndEmDash_JoinsDirectlyWithoutExtraSpacesOrBreaks()
    {
        OcrLine part1 = new(
            "类词",
            [new OcrWord("类词", new PixelRect(10, 20, 40, 22))],
            new PixelRect(10, 20, 40, 22));
        OcrLine dash = new(
            "——",
            [new OcrWord("——", new PixelRect(52, 20, 36, 22))],
            new PixelRect(52, 20, 36, 22));
        OcrLine part2 = new(
            "只要不写下半身裸露，只画腿和鞋。",
            [new OcrWord("只要不写下半身裸露，只画腿和鞋。", new PixelRect(90, 22, 260, 22))],
            new PixelRect(90, 22, 260, 22));

        OcrRecognitionResult result = OcrRecognitionResult.Success("zh-Hans", [part2, part1, dash]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        Assert.Equal("类词——只要不写下半身裸露，只画腿和鞋。", formatted);
    }

    [Fact]
    public void Format_WideTwoColumnTable_PreservesTabSeparatorBetweenLeftAndRightColumns()
    {
        // 两列间距 = 260 - 80 = 180px >= 2.5 * 20 = 50px -> 保留制表符 \t
        OcrLine row1Left = new("IP 地址", [], new PixelRect(20, 20, 60, 20));
        OcrLine row1Right = new("203.0.113.10", [], new PixelRect(260, 20, 110, 20));
        OcrLine row2Left = new("密 码", [], new PixelRect(20, 56, 60, 20));
        OcrLine row2Right = new("xK9mPq2a", [], new PixelRect(260, 58, 90, 20));

        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [row2Right, row1Left, row2Left, row1Right]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        Assert.Equal("IP 地址\t203.0.113.10\n密码\txK9mPq2a", formatted);
    }

    [Fact]
    public void Format_MultiLineParagraphsWithTightLineSpacing_OutputsReadingOrderWithoutMergingAdjacentRows()
    {
        // 紧邻上下行（轻微 2px 垂直重叠，重叠率 2/20 = 10% < 45%）绝不可误合并
        OcrLine row3 = new("第三行总结", [], new PixelRect(10, 56, 100, 20));
        OcrLine row1Left = new("第一行前半", [], new PixelRect(10, 20, 90, 20));
        OcrLine row1Right = new("后半段。", [], new PixelRect(106, 21, 70, 20));
        OcrLine row2 = new("第二行说明", [], new PixelRect(10, 38, 100, 20));

        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [row3, row2, row1Right, row1Left]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        Assert.Equal("第一行前半后半段。\n第二行说明\n第三行总结", formatted);
    }

    [Fact]
    public void Format_EmptyGeometryBounds_FallsBackToOriginalLineOrder()
    {
        OcrLine line1 = new("第 一 行", [], PixelRect.Empty);
        OcrLine line2 = new("Second Line", [], PixelRect.Empty);
        OcrLine line3 = new("第 三 行", [], PixelRect.Empty);

        OcrRecognitionResult result = OcrRecognitionResult.Success("zh-Hans", [line1, line2, line3]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        Assert.Equal("第一行\nSecond Line\n第三行", formatted);
    }
}
