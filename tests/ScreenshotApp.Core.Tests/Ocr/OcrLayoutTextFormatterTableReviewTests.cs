using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class OcrLayoutTextFormatterTableReviewTests
{
    [Fact]
    public void Format_TwoStackedAlignedCompactTables_WithGapOrLeftSubheading_NeverMergesRowsAcrossOrInsideTables()
    {
        // 1. 上下两张列对齐紧凑表（行距 10px、两表间隔 60px）
        OcrRecognitionResult stackedByGap = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("规则", 10, 10, 40, 20),
                Line("说明", 100, 10, 40, 20),
                Line("行数", 10, 40, 40, 20),
                Line("仅 1 行", 100, 40, 70, 20),
                Line("分隔", 10, 70, 40, 20),
                Line("逗号分隔", 100, 70, 80, 20),

                // 间隔 60px（Bottom=90 -> Top=150）
                Line("参数", 10, 150, 40, 20),
                Line("默认值", 100, 150, 60, 20),
                Line("超时", 10, 180, 40, 20),
                Line("45 秒", 100, 180, 50, 20),
                Line("引擎", 10, 210, 40, 20),
                Line("本地离线", 100, 210, 80, 20)
            ]);

        string[] expectedGap =
        [
            "规则\t说明",
            "行数\t仅 1 行",
            "分隔\t逗号分隔",
            "参数\t默认值",
            "超时\t45 秒",
            "引擎\t本地离线"
        ];
        Assert.Equal(expectedGap, OcrTextFormatter.Format(stackedByGap, "\n").Split('\n'));

        // 2. 上下两张紧凑表（行距 8px）中间夹一行左列短标题（间距 28px）
        OcrRecognitionResult stackedWithSubheading = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("规则", 10, 10, 40, 20),
                Line("说明", 100, 10, 40, 20),
                Line("行数", 10, 38, 40, 20),
                Line("仅 1 行", 100, 38, 70, 20),
                Line("分隔", 10, 66, 40, 20),
                Line("逗号分隔", 100, 66, 80, 20),

                Line("次表", 10, 114, 40, 20),

                Line("参数", 10, 162, 40, 20),
                Line("默认值", 100, 162, 60, 20),
                Line("超时", 10, 190, 40, 20),
                Line("45 秒", 100, 190, 50, 20),
                Line("引擎", 10, 218, 40, 20),
                Line("本地离线", 100, 218, 80, 20)
            ]);

        string[] expectedSubheading =
        [
            "规则\t说明",
            "行数\t仅 1 行",
            "分隔\t逗号分隔",
            "次表",
            "参数\t默认值",
            "超时\t45 秒",
            "引擎\t本地离线"
        ];
        Assert.Equal(expectedSubheading, OcrTextFormatter.Format(stackedWithSubheading, "\n").Split('\n'));
    }

    [Theory]
    [InlineData(10, 22)]
    [InlineData(8, 24)]
    public void Format_UnwrappedCompactTableWithSingleSectionDividerGap_NeverMergesNormalBodyRows(
        int normalRowGap,
        int dividerGap)
    {
        // 无折行紧凑表正文出现 1 处分组大间距，绝不可将整张表的正常行距划入折行簇并粘连成单行
        int y0 = 10;
        int y1 = y0 + 20 + normalRowGap;
        int y2 = y1 + 20 + normalRowGap;
        int y3 = y2 + 20 + dividerGap;
        int y4 = y3 + 20 + normalRowGap;

        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("规则", 10, y0, 40, 20),
                Line("说明", 100, y0, 40, 20),
                Line("行数", 10, y1, 40, 20),
                Line("仅 1 行，无换行", 100, y1, 140, 20),
                Line("分隔", 10, y2, 40, 20),
                Line("逗号加空格", 100, y2, 100, 20),
                Line("权重", 10, y3, 40, 20),
                Line("禁止写权重", 100, y3, 100, 20),
                Line("顺序", 10, y4, 40, 20),
                Line("字段顺序即权重", 100, y4, 140, 20)
            ]);

        string[] expected =
        [
            "规则\t说明",
            "行数\t仅 1 行，无换行",
            "分隔\t逗号加空格",
            "权重\t禁止写权重",
            "顺序\t字段顺序即权重"
        ];
        Assert.Equal(expected, OcrTextFormatter.Format(result, "\n").Split('\n'));
    }

    [Fact]
    public void Format_MixedTableWithRealWrapNormalRowAndLargeSectionDivider_UsesLowermostBimodalCutOnlyForWraps()
    {
        // 真实折行 4px + 正常行距 11px + 正文分组分隔 26px：必须优先取 4px|11px 切点，而非 11px|26px 离群最大 jump
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("规则", 10, 10, 40, 20),
                Line("说明", 100, 10, 40, 20),

                // +11px 正常跨行（Bottom=30 -> Top=41）
                Line("禁止输", 10, 41, 60, 20),
                Line("质量词(masterpiece/best quality)、画师", 100, 41, 360, 20),
                // +4px 真实折行（Bottom=61 -> Top=65）
                Line("出", 10, 65, 20, 20),
                Line("名(@artist)、光线/色调标签", 100, 65, 260, 20),

                // +11px 正常跨行（Bottom=85 -> Top=96）
                Line("行数", 10, 96, 40, 20),
                Line("仅 1 行，无换行", 100, 96, 150, 20),

                // +26px 分组大间距（Bottom=116 -> Top=142）
                Line("权重", 10, 142, 40, 20),
                Line("禁止写权重 (tag:1.2)", 100, 142, 190, 20),

                // +11px 正常跨行（Bottom=162 -> Top=173）
                Line("自然语", 10, 173, 60, 20),
                Line("标签无法准确描述时(例如复杂动作、", 100, 173, 330, 20),
                // +4px 真实折行（Bottom=193 -> Top=197）
                Line("言补充", 10, 197, 60, 20),
                Line("姿势、分镜关系)，用英文短句补充。", 100, 197, 320, 20)
            ]);

        string[] expected =
        [
            "规则\t说明",
            "禁止输出\t质量词(masterpiece/best quality)、画师名(@artist)、光线/色调标签",
            "行数\t仅 1 行，无换行",
            "权重\t禁止写权重 (tag:1.2)",
            "自然语言补充\t标签无法准确描述时(例如复杂动作、姿势、分镜关系)，用英文短句补充。"
        ];
        Assert.Equal(expected, OcrTextFormatter.Format(result, "\n").Split('\n'));
    }

    [Fact]
    public void Format_VerticallyCenteredMiddleAlignedCells_2x1_1x2_And_1x3_ReconstructsCompleteRowsWithoutSplitting()
    {
        // 模拟 HTML / Markdown / Notion 默认 vertical-align: middle 垂直居中单元格：
        // - 2x1: [LeftOnly("输出形",100..120), RightOnly("纯文本一行",113..133), LeftOnly("式",126..146)]
        // - 1x2: [RightOnly("质量词、画师",166..186), LeftOnly("禁止输出",179..199), RightOnly("名(@artist)",192..212)]
        // - 1x3: [RightOnly("第一行、",232..252), Both("自然语言补充","第二行、",258..278), RightOnly("第三行。",284..304)]
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("规则", 10, 20, 40, 20),
                Line("说明", 130, 20, 40, 20),

                Line("行数", 10, 60, 40, 20),
                Line("仅 1 行", 130, 60, 70, 20),

                // 2x1 垂直居中
                Line("输出形", 10, 100, 60, 20),
                Line("纯文本一行，无引导语", 130, 113, 200, 20),
                Line("式", 10, 126, 20, 20),

                // 1x2 垂直居中
                Line("质量词(masterpiece)、画师", 130, 166, 240, 20),
                Line("禁止输出", 10, 179, 80, 20),
                Line("名(@artist)、光影标签", 130, 192, 200, 20),

                // 1x3 垂直居中
                Line("标签无法准确描述时、", 130, 232, 200, 20),
                Line("自然语言补充", 10, 258, 100, 20),
                Line("例如复杂动作与分镜关系、", 130, 258, 220, 20),
                Line("必须用英文短句补充。", 130, 284, 200, 20),

                // 尾行普通单行
                Line("权重", 10, 324, 40, 20),
                Line("禁止写权重", 130, 324, 100, 20)
            ]);

        string[] expected =
        [
            "规则\t说明",
            "行数\t仅 1 行",
            "输出形式\t纯文本一行，无引导语",
            "禁止输出\t质量词(masterpiece)、画师名(@artist)、光影标签",
            "自然语言补充\t标签无法准确描述时、例如复杂动作与分镜关系、必须用英文短句补充。",
            "权重\t禁止写权重"
        ];
        Assert.Equal(expected, OcrTextFormatter.Format(result, "\n").Split('\n'));
    }

    private static OcrLine Line(string text, int x, int y, int width, int height)
    {
        PixelRect rect = new(x, y, width, height);
        return new OcrLine(text, [new OcrWord(text, rect)], rect);
    }
}
