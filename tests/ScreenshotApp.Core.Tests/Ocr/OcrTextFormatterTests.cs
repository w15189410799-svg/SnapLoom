using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class OcrTextFormatterTests
{
    [Fact]
    public void FormatLine_RemovesInjectedSingleSpacesBetweenCjkCharactersAndPunctuation()
    {
        string formatted = OcrTextFormatter.FormatLine("你 好 ， 世 界 ！ 今 天 完 成 任 务 。");
        Assert.Equal("你好，世界！今天完成任务。", formatted);
    }

    [Fact]
    public void FormatLine_PreservesSpacesInMixedCjkAndEnglishDigits()
    {
        string formatted = OcrTextFormatter.FormatLine("使 用 OpenAI API 密 钥 完 成 第 1 步 ： 离 线 OCR 测 试 （ v1.2 ） 。");
        Assert.Equal("使用 OpenAI API 密钥完成第 1 步：离线 OCR 测试（v1.2）。", formatted);
    }

    [Fact]
    public void FormatLine_PreservesPureEnglishAndNumberSpacing()
    {
        const string input = "Hello world 2026: foo, bar - baz 123.";
        Assert.Equal(input, OcrTextFormatter.FormatLine(input));
    }

    [Fact]
    public void FormatLine_HandlesSharedCurlyQuotesWithoutBreakingEnglish()
    {
        Assert.Equal("“你好”——测试", OcrTextFormatter.FormatLine("“ 你 好 ” —— 测 试"));
        Assert.Equal("Hello “world” test", OcrTextFormatter.FormatLine("Hello “world” test"));
    }

    [Fact]
    public void Format_PreservesMultiLineStructureAndFallsBackToWordsWhenLineTextEmpty()
    {
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans-CN",
            [
                new OcrLine("第 一 行 文 字", [], new PixelRect(0, 0, 100, 20)),
                new OcrLine("   ", [], new PixelRect(0, 20, 10, 10)),
                new OcrLine(
                    string.Empty,
                    [
                        new OcrWord("Hello", new PixelRect(0, 30, 40, 20)),
                        new OcrWord("World", new PixelRect(45, 30, 45, 20))
                    ],
                    new PixelRect(0, 30, 90, 20))
            ]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        Assert.Equal("第一行文字\nHello World", formatted);
    }

    [Theory]
    [InlineData(OcrStatus.NoTextFound)]
    [InlineData(OcrStatus.NoLanguageInstalled)]
    [InlineData(OcrStatus.UnsupportedPlatform)]
    [InlineData(OcrStatus.Failed)]
    public void Format_NonSuccessStatuses_ReturnEmptyString(OcrStatus status)
    {
        OcrRecognitionResult result = new(status, null, [], "status");
        Assert.Equal(string.Empty, OcrTextFormatter.Format(result));
        Assert.Equal(string.Empty, OcrTextFormatter.Format(null));
    }

    [Fact]
    public void OcrImageInput_ValidatesDimensionsStrideAndBufferLength()
    {
        byte[] valid = new byte[4 * 4 * 2];
        OcrImageInput ok = new(4, 2, 16, valid);
        Assert.Equal(4, ok.Width);
        Assert.Equal(2, ok.Height);
        Assert.Equal(16, ok.Stride);

        // Tightly packed last row with padded preceding stride is also valid.
        byte[] tightLastRow = new byte[20 + 16];
        OcrImageInput okPadded = new(4, 2, 20, tightLastRow);
        Assert.Equal(20, okPadded.Stride);

        Assert.Throws<ArgumentOutOfRangeException>(() => new OcrImageInput(0, 2, 16, valid));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OcrImageInput(4, 0, 16, valid));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OcrImageInput(4, 2, 12, valid));
        Assert.Throws<ArgumentException>(() => new OcrImageInput(4, 2, 16, new byte[31]));
    }
}
