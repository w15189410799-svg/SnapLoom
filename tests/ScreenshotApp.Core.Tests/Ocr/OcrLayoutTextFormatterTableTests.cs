using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class OcrLayoutTextFormatterTableTests
{
    [Fact]
    public void Format_B9CompactTwoColumnMarkdownTableWithWrappedCells_SeparatesColumnsAndUnwrapsWithoutInterleaving()
    {
        // 复现 B9-2 Obsidian `2. OUTPUT PROTOCOL` 紧凑两列表格（含标题行、单行键值、左/右列折行及左列孤立续行 `式`）
        List<OcrLine> lines =
        [
            Line("2. OUTPUT PROTOCOL", 10, 8, 220, 22),

            // 表头与单行记录（跨表格行间距 = 20px）
            Line("规则", 10, 52, 40, 20),
            Line("说明", 100, 52, 40, 20),

            Line("行数", 10, 92, 40, 20),
            Line("仅 1 行，无换行", 100, 92, 150, 20),

            Line("分隔", 10, 132, 40, 20),
            Line("标签间用 ,（逗号+空格）", 100, 132, 220, 20),

            // 禁止输 / 出 + 右列两行（单元格内折行间距 = 6px）
            Line("禁止输", 10, 172, 60, 20),
            Line("质量词(masterpiece/best quality/score_X等)、画师", 100, 172, 420, 20),
            Line("出", 10, 198, 20, 20),
            Line("名(@artist)、光线/光影/色调标签", 100, 198, 290, 20),

            // 输出形 / 式 + 右列单行（`式` 在右列空白处无新右侧文本块）
            Line("输出形", 10, 238, 60, 20),
            Line("纯文本一行，无 code fence、无 markdown、无引导语", 100, 238, 410, 20),
            Line("式", 10, 264, 20, 20),

            // 单行权重
            Line("权重", 10, 304, 40, 20),
            Line("禁止写权重 (tag:1.2)，字段顺序即隐式权重", 100, 304, 370, 20),

            // 自然语 / 言补充 + 右列两行
            Line("自然语", 10, 344, 60, 20),
            Line("标签无法准确描述时(例如复杂动作、", 100, 344, 330, 20),
            Line("言补充", 10, 370, 60, 20),
            Line("姿势、分镜关系)，必须用英文自然语言短句补充。", 100, 370, 420, 20)
        ];

        // 故意逆序乱序输入，验证几何阅读序与表格还原不依赖输入顺序
        lines.Reverse();
        OcrRecognitionResult result = OcrRecognitionResult.Success("zh-Hans", lines);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        string[] actualRows = formatted.Split('\n');

        string[] expectedRows =
        [
            "2. OUTPUT PROTOCOL",
            "规则\t说明",
            "行数\t仅 1 行，无换行",
            "分隔\t标签间用 ,（逗号+空格）",
            "禁止输出\t质量词(masterpiece/best quality/score_X等)、画师名(@artist)、光线/光影/色调标签",
            "输出形式\t纯文本一行，无 code fence、无 markdown、无引导语",
            "权重\t禁止写权重 (tag:1.2)，字段顺序即隐式权重",
            "自然语言补充\t标签无法准确描述时(例如复杂动作、姿势、分镜关系)，必须用英文自然语言短句补充。"
        ];

        Assert.Equal(expectedRows, actualRows);
    }

    [Fact]
    public void Format_CjkBlocksWithWideHorizontalGap_InsertsSpaceInsteadOfHardGluingEvenBelowTableThreshold()
    {
        // 仅 2 行（不触发多行表格探测），CJK 水平间距 = 30px > 0.75 * 20 = 15px -> 绝不可硬贴成 `规则说明`
        OcrLine row1Left = Line("规则", 10, 20, 40, 20);
        OcrLine row1Right = Line("说明", 80, 20, 40, 20);
        OcrLine row2Left = Line("行数", 10, 56, 40, 20);
        OcrLine row2Right = Line("仅 1 行", 80, 56, 70, 20);

        OcrRecognitionResult result = OcrRecognitionResult.Success("zh-Hans", [row1Left, row1Right, row2Left, row2Right]);
        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");

        Assert.Equal("规则 说明\n行数 仅 1 行", formatted);
    }

    [Fact]
    public void Format_TableWithHeaderExtraDividerPaddingAndNoWrappedCells_NeverMergesBodyRows()
    {
        // 表头下方间距 26px，正文跨行间距均一致为 10px（无折行），绝不可把正文行误合并
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("参数", 10, 10, 40, 20),
                Line("含义", 100, 10, 40, 20),

                Line("行数", 10, 56, 40, 20),
                Line("仅 1 行", 100, 56, 70, 20),

                Line("分隔", 10, 86, 40, 20),
                Line("逗号分隔", 100, 86, 80, 20),

                Line("权重", 10, 116, 40, 20),
                Line("禁止写权重", 100, 116, 100, 20)
            ]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        Assert.Equal("参数\t含义\n行数\t仅 1 行\n分隔\t逗号分隔\n权重\t禁止写权重", formatted);
    }

    [Fact]
    public void Format_TableWithUniformSpacingAndTrailingLeftOrRightWrap_UnwrapsCleanlyUsingWrapBoundary()
    {
        // 均匀紧凑行距（6px），验证信号②（左列触及右边界折行 `输出形`+`式` 与右列续行）同样稳定还原
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("规则", 10, 10, 40, 20),
                Line("说明", 96, 10, 40, 20),

                Line("输出形", 10, 36, 62, 20),
                Line("纯文本一行，无 code fence、无 markdown", 96, 36, 360, 20),

                Line("式", 10, 62, 20, 20),

                Line("权重", 10, 88, 40, 20),
                Line("禁止写权重 (tag:1.2)，字段顺序即", 96, 88, 320, 20),

                Line("隐式权重", 96, 114, 80, 20)
            ]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        string[] expected =
        [
            "规则\t说明",
            "输出形式\t纯文本一行，无 code fence、无 markdown",
            "权重\t禁止写权重 (tag:1.2)，字段顺序即隐式权重"
        ];
        Assert.Equal(expected, formatted.Split('\n'));
    }

    [Fact]
    public void Format_OrdinaryParagraphsBulletsEmDashAndCardTitles_NeverMisclassifiedAsTable()
    {
        // 1. 普通中英日多行段落 + `——` 破折号
        OcrRecognitionResult prose = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("类词", 10, 20, 40, 22),
                Line("——", 52, 20, 36, 22),
                Line("只要不写下半身裸露，只画腿和鞋。", 90, 21, 260, 22),
                Line("日本語テストと English mixed paragraph line.", 10, 54, 340, 22),
                Line("第三行普通中文结论，不应出现制表符。", 10, 88, 300, 22)
            ]);
        string proseText = OcrTextFormatter.Format(prose, lineSeparator: "\n");
        Assert.DoesNotContain('\t', proseText);
        Assert.Equal(
            "类词——只要不写下半身裸露，只画腿和鞋。\n日本語テストと English mixed paragraph line.\n第三行普通中文结论，不应出现制表符。",
            proseText);

        // 2. 无序/有序列表符号（间距 12px < 1.2 * 20）绝不误判为双列表格
        OcrRecognitionResult bullets = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("1.", 10, 20, 16, 20),
                Line("第一条说明文本", 38, 20, 140, 20),
                Line("2.", 10, 52, 16, 20),
                Line("第二条说明文本", 38, 52, 140, 20),
                Line("3.", 10, 84, 16, 20),
                Line("第三条说明文本", 38, 84, 140, 20)
            ]);
        string bulletText = OcrTextFormatter.Format(bullets, lineSeparator: "\n");
        Assert.DoesNotContain('\t', bulletText);
        Assert.Equal("1. 第一条说明文本\n2. 第二条说明文本\n3. 第三条说明文本", bulletText);

        // 3. 浏览器卡片标题 + 不对齐的行尾短版本号
        OcrRecognitionResult cards = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("ScreenshotApp", 12, 10, 130, 20),
                Line("v1.3.2", 156, 12, 50, 18),
                Line("Quick Capture Tool", 12, 46, 175, 20),
                Line("v1.0.0", 200, 48, 50, 18),
                Line("OCR Engine", 12, 82, 100, 20),
                Line("v2.0", 124, 84, 38, 18)
            ]);
        string cardsText = OcrTextFormatter.Format(cards, lineSeparator: "\n");
        Assert.DoesNotContain('\t', cardsText);
        Assert.Equal("ScreenshotApp v1.3.2\nQuick Capture Tool v1.0.0\nOCR Engine v2.0", cardsText);
    }

    [Fact]
    public void Format_TableWithThreeLineRightCellAndFooterParagraph_KeepsFooterSeparateAndUnwrapsAllLines()
    {
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("规则", 10, 10, 40, 20),
                Line("说明", 100, 10, 40, 20),

                Line("行数", 10, 50, 40, 20),
                Line("仅 1 行", 100, 50, 70, 20),

                Line("自然语", 10, 90, 60, 20),
                Line("标签无法准确描述时(例如复杂动作、", 100, 90, 320, 20),
                Line("言补充", 10, 116, 60, 20),
                Line("姿势、分镜关系)，必须用英文自然语言短句补充。", 100, 116, 400, 20),
                Line("tag 保持简洁", 100, 142, 120, 20),

                // 表格下方跨越列沟的普通尾注段落，绝不可被吸入表格
                Line("注：以上规则仅影响最终输出，不改变原始上下文。", 10, 186, 410, 20)
            ]);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        string[] expected =
        [
            "规则\t说明",
            "行数\t仅 1 行",
            "自然语言补充\t标签无法准确描述时(例如复杂动作、姿势、分镜关系)，必须用英文自然语言短句补充。tag 保持简洁",
            "注：以上规则仅影响最终输出，不改变原始上下文。"
        ];
        Assert.Equal(expected, formatted.Split('\n'));
    }

    private static OcrLine Line(string text, int x, int y, int width, int height)
    {
        PixelRect rect = new(x, y, width, height);
        return new OcrLine(text, [new OcrWord(text, rect)], rect);
    }
}
