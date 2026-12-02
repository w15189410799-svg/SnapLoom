using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class OcrLayoutTextFormatterMultiColumnTests
{
    [Fact]
    public void Format_B10ThreeColumnMarkdownTableWithCompactGutterAndMultiColWraps_AlignsTabsAndFoldsWraps()
    {
        // 复现 B10-1 暗色 Obsidian 三列表格：
        // - 列 0 [20..221]、列 1 [254..332]（列沟 33px）、列 2 [344..680]（紧凑列沟 12px）
        // - 表头 `适用`/`输出` 紧凑中文列不得粘连或退化为单空格
        // - 含第 1+3 列同时折行（中列为空）、仅第 3 列折行、仅第 1 列折行，以及表前标题与表后尾注
        List<OcrLine> lines =
        [
            Line("3. 镜头与视线对照", 20, 8, 220, 22),

            // 表头（跨逻辑行间距 = 18px）
            Line("用户意图", 20, 48, 80, 20),
            Line("适用", 254, 48, 40, 20),
            Line("输出", 344, 48, 40, 20),

            // 逻辑行 1：第 1 列与第 3 列同时折行，第 2 列为空（折行间距 = 5px）
            Line("未指定/正面（单", 20, 86, 201, 20),
            Line("默认单人", 254, 86, 78, 20),
            Line("front view, facing", 344, 86, 240, 20),
            Line("人）", 20, 111, 36, 20),
            Line("viewer", 344, 111, 70, 20),

            // 逻辑行 2：仅第 3 列折行（`contact` 绝不得顶格另起新行）
            Line("看镜头", 20, 149, 64, 20),
            Line("常规", 254, 149, 44, 20),
            Line("looking at viewer, direct eye", 344, 149, 300, 20),
            Line("contact", 344, 174, 78, 20),

            // 逻辑行 3：仅第 1 列折行（`人）` 合并回第 1 列）
            Line("多人互动场景（双", 20, 212, 200, 20),
            Line("双人", 254, 212, 44, 20),
            Line("two people, eye contact", 344, 212, 240, 20),
            Line("人）", 20, 237, 36, 20),

            // 逻辑行 4：正常单行（含末尾仅第 3 列折行，验证尾部不被误修剪）
            Line("侧脸特写", 20, 275, 84, 20),
            Line("单人", 254, 275, 44, 20),
            Line("from side, upper body", 344, 275, 230, 20),
            Line("portrait", 344, 300, 76, 20),

            // 表后跨越列沟的普通尾注段落
            Line("注：未命中规则时回退默认单人正面视角，不自动追加画质词。", 20, 344, 520, 20)
        ];

        // 故意乱序输入，验证几何排序与三列还原完全稳定
        lines.Reverse();
        OcrRecognitionResult result = OcrRecognitionResult.Success("zh-Hans", lines);

        string formatted = OcrTextFormatter.Format(result, lineSeparator: "\n");
        string[] expected =
        [
            "3. 镜头与视线对照",
            "用户意图\t适用\t输出",
            "未指定/正面（单人）\t默认单人\tfront view, facing viewer",
            "看镜头\t常规\tlooking at viewer, direct eye contact",
            "多人互动场景（双人）\t双人\ttwo people, eye contact",
            "侧脸特写\t单人\tfrom side, upper body portrait",
            "注：未命中规则时回退默认单人正面视角，不自动追加画质词。"
        ];

        Assert.Equal(expected, formatted.Split('\n'));
    }

    [Fact]
    public void Format_FourColumnTableWithEmptyCellRowAndWrappedCells_PreservesAllFourTabSlots()
    {
        // 4 列表格：验证 4 列均按 \t 对齐、空单元格新行保留 `\t\t` 槽位且不被误合并、折行续行精准回折
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("参数", 10, 10, 40, 20),
                Line("类型", 140, 10, 40, 20),
                Line("默认值", 240, 10, 60, 20),
                Line("说明", 360, 10, 40, 20),

                // 行 1：满 4 列 + 第 4 列折行
                Line("timeout", 10, 48, 72, 20),
                Line("int", 140, 48, 30, 20),
                Line("30s", 240, 48, 36, 20),
                Line("请求最大等待", 360, 48, 120, 20),
                Line("超时时间", 360, 73, 80, 20),

                // 行 2：第 3 列为空单元格的新逻辑行（跨行间距 18px，绝不可被合并到行 1）
                Line("proxy", 10, 111, 56, 20),
                Line("string", 140, 111, 56, 20),
                Line("可选代理地址", 360, 111, 120, 20),

                // 行 3：第 1 列与第 4 列同时折行
                Line("retry_max_", 10, 149, 100, 20),
                Line("int", 140, 149, 30, 20),
                Line("3", 240, 149, 14, 20),
                Line("失败后允许的", 360, 149, 120, 20),
                Line("count", 10, 174, 52, 20),
                Line("最大重试次数", 360, 174, 120, 20)
            ]);

        string[] expected =
        [
            "参数\t类型\t默认值\t说明",
            "timeout\tint\t30s\t请求最大等待超时时间",
            "proxy\tstring\t\t可选代理地址",
            "retry_max_ count\tint\t3\t失败后允许的最大重试次数"
        ];

        Assert.Equal(expected, OcrTextFormatter.Format(result, "\n").Split('\n'));
    }

    [Fact]
    public void Format_ThreeColumnUnwrappedTableWithHeaderPaddingOrSectionDivider_NeverMergesDataRows()
    {
        // 表头下方间距 26px，正文行距均匀 10px，另有一处正文分组间距 24px：无折行时绝不误合并
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("字段", 10, 10, 40, 20),
                Line("范围", 130, 10, 40, 20),
                Line("含义", 230, 10, 40, 20),

                Line("宽", 10, 56, 20, 20),
                Line("全局", 130, 56, 40, 20),
                Line("画面水平像素", 230, 56, 120, 20),

                Line("高", 10, 86, 20, 20),
                Line("全局", 130, 86, 40, 20),
                Line("画面垂直像素", 230, 86, 120, 20),

                Line("比例", 10, 130, 40, 20),
                Line("局部", 130, 130, 40, 20),
                Line("DPI 缩放倍率", 230, 130, 120, 20),

                Line("格式", 10, 160, 40, 20),
                Line("导出", 130, 160, 40, 20),
                Line("无损 PNG 输出", 230, 160, 130, 20)
            ]);

        string[] expected =
        [
            "字段\t范围\t含义",
            "宽\t全局\t画面水平像素",
            "高\t全局\t画面垂直像素",
            "比例\t局部\tDPI 缩放倍率",
            "格式\t导出\t无损 PNG 输出"
        ];

        Assert.Equal(expected, OcrTextFormatter.Format(result, "\n").Split('\n'));
    }

    [Fact]
    public void Format_StackedTwoColumnAndThreeColumnTables_FormatsEachWithExactColumnCount()
    {
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                // 上方 2 列表格
                Line("规则", 10, 10, 40, 20),
                Line("说明", 110, 10, 40, 20),
                Line("行数", 10, 44, 40, 20),
                Line("仅 1 行", 110, 44, 70, 20),
                Line("分隔", 10, 78, 40, 20),
                Line("逗号分隔", 110, 78, 80, 20),

                // 中间标题
                Line("三列明细", 10, 132, 80, 20),

                // 下方 3 列表格
                Line("意图", 10, 178, 40, 20),
                Line("适用", 130, 178, 40, 20),
                Line("输出", 210, 178, 40, 20),
                Line("正面", 10, 214, 40, 20),
                Line("单人", 130, 214, 40, 20),
                Line("facing viewer", 210, 214, 120, 20),
                Line("侧面", 10, 250, 40, 20),
                Line("单人", 130, 250, 40, 20),
                Line("from side", 210, 250, 90, 20)
            ]);

        string[] expected =
        [
            "规则\t说明",
            "行数\t仅 1 行",
            "分隔\t逗号分隔",
            "三列明细",
            "意图\t适用\t输出",
            "正面\t单人\tfacing viewer",
            "侧面\t单人\tfrom side"
        ];

        Assert.Equal(expected, OcrTextFormatter.Format(result, "\n").Split('\n'));
    }

    [Fact]
    public void Format_ProseWithInlineSpacedWordsAndBulletLists_NeverMisclassifiedAsMultiColumnTable()
    {
        // 普通散文（即便多行被拆成 3 个相邻碎片块，但间隙属正常词距 ~6px 且无清晰主列沟）不得出现制表符
        OcrRecognitionResult prose = OcrRecognitionResult.Success(
            "en-US",
            [
                Line("This", 10, 10, 38, 20),
                Line("module", 54, 10, 62, 20),
                Line("formats plain sentences cleanly.", 122, 10, 240, 20),
                Line("Each", 10, 40, 40, 20),
                Line("block", 56, 40, 50, 20),
                Line("stays separated by single spaces.", 112, 40, 250, 20),
                Line("Only", 10, 70, 38, 20),
                Line("clear", 54, 70, 46, 20),
                Line("tables emit tab delimiters.", 106, 70, 210, 20)
            ]);
        string proseText = OcrTextFormatter.Format(prose, "\n");
        Assert.DoesNotContain('\t', proseText);

        // 带数字序号列表 + 后方短间距文本（列 0 全为列表符号且间距 < 1.2x 行高）不得误判为三列表格
        OcrRecognitionResult numberedList = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("1.", 10, 10, 16, 20),
                Line("安装依赖", 36, 10, 80, 20),
                Line("执行还原命令", 128, 10, 120, 20),
                Line("2.", 10, 42, 16, 20),
                Line("运行测试", 36, 42, 80, 20),
                Line("检查全部单测", 128, 42, 120, 20),
                Line("3.", 10, 74, 16, 20),
                Line("打包发布", 36, 74, 80, 20),
                Line("确认零膨胀门禁", 128, 74, 140, 20)
            ]);
        string listText = OcrTextFormatter.Format(numberedList, "\n");
        Assert.DoesNotContain("1.\t", listText, StringComparison.Ordinal);
        Assert.DoesNotContain("2.\t", listText, StringComparison.Ordinal);
        Assert.DoesNotContain("3.\t", listText, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_ThreeColumnUniformSpacingWithCenteredHeaderAndWrappedCells_UnwrapsWithoutMergingNormalRows()
    {
        // 均匀紧凑行距（6px，无双峰）+ 居中表头 + 第 1+3 列折行 + 仅第 3 列折行
        OcrRecognitionResult result = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                // 居中表头（第 1 列与第 2 列均相对数据左边界轻微偏右，仍在各自列槽内）
                Line("意图", 50, 10, 40, 20),
                Line("适用", 230, 10, 40, 20),
                Line("输出", 380, 10, 40, 20),

                // 数据行 1：第 1 列与第 3 列均触边且折行
                Line("未指定/正面（单", 20, 36, 175, 20),
                Line("默认", 220, 36, 40, 20),
                Line("front view, facing", 310, 36, 200, 20),
                Line("人）", 20, 62, 36, 20),
                Line("viewer", 310, 62, 68, 20),

                // 数据行 2：仅第 3 列折行
                Line("看镜头", 20, 88, 60, 20),
                Line("常规", 220, 88, 40, 20),
                Line("looking at viewer, direct eye", 310, 88, 240, 20),
                Line("contact", 310, 114, 72, 20),

                // 数据行 3：正常单行（绝不误合并）
                Line("背影", 20, 140, 40, 20),
                Line("单人", 220, 140, 40, 20),
                Line("from behind", 310, 140, 110, 20)
            ]);

        string[] expected =
        [
            "意图\t适用\t输出",
            "未指定/正面（单人）\t默认\tfront view, facing viewer",
            "看镜头\t常规\tlooking at viewer, direct eye contact",
            "背影\t单人\tfrom behind"
        ];

        Assert.Equal(expected, OcrTextFormatter.Format(result, "\n").Split('\n'));
    }

    [Fact]
    public void Format_UniformCompactThreeAndFourColumnTablesWithEmptyCells_NeverMergesIndependentRows()
    {
        // 1. 均匀紧凑行距（10px = 0.5x 行高）4 列表格：含空列数据行后紧跟满列行及另一空不同列行，绝不误合并
        OcrRecognitionResult fourCol = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("参数", 10, 10, 40, 20),
                Line("类型", 140, 10, 40, 20),
                Line("默认值", 240, 10, 60, 20),
                Line("说明", 360, 10, 40, 20),

                Line("timeout", 10, 40, 72, 20),
                Line("int", 140, 40, 30, 20),
                Line("30s", 240, 40, 36, 20),
                Line("请求最大等待超时时间设置", 360, 40, 220, 20),

                // 列 0 宽触边、列 2 为空
                Line("proxy_url", 10, 70, 90, 20),
                Line("string", 140, 70, 56, 20),
                Line("可选代理地址", 360, 70, 120, 20),

                // 紧随其后的另一空不同列数据行（列 1 为空、列 2 有值）
                Line("retry_opt", 10, 100, 90, 20),
                Line("3", 240, 100, 14, 20),
                Line("重试开关配置", 360, 100, 120, 20),

                // 紧随其后的满 4 列独立数据行
                Line("retries", 10, 130, 64, 20),
                Line("int", 140, 130, 30, 20),
                Line("5", 240, 130, 14, 20),
                Line("最大重试次数", 360, 130, 120, 20)
            ]);

        string[] expectedFourCol =
        [
            "参数\t类型\t默认值\t说明",
            "timeout\tint\t30s\t请求最大等待超时时间设置",
            "proxy_url\tstring\t\t可选代理地址",
            "retry_opt\t\t3\t重试开关配置",
            "retries\tint\t5\t最大重试次数"
        ];
        Assert.Equal(expectedFourCol, OcrTextFormatter.Format(fourCol, "\n").Split('\n'));

        // 2. 均匀紧凑行距（12px = 0.6x 行高）3 列表格：中列为空的数据行后紧跟满 3 列数据行，绝不吞并
        OcrRecognitionResult threeCol = OcrRecognitionResult.Success(
            "zh-Hans",
            [
                Line("字段", 10, 10, 40, 20),
                Line("备注", 120, 10, 40, 20),
                Line("值", 220, 10, 20, 20),

                Line("host", 10, 42, 40, 20),
                Line("10.0.0.1", 220, 42, 80, 20),

                Line("port", 10, 74, 40, 20),
                Line("必填", 120, 74, 40, 20),
                Line("8080", 220, 74, 44, 20),

                Line("user", 10, 106, 40, 20),
                Line("必填", 120, 106, 40, 20),
                Line("root", 220, 106, 40, 20)
            ]);

        string[] expectedThreeCol =
        [
            "字段\t备注\t值",
            "host\t\t10.0.0.1",
            "port\t必填\t8080",
            "user\t必填\troot"
        ];
        Assert.Equal(expectedThreeCol, OcrTextFormatter.Format(threeCol, "\n").Split('\n'));
    }

    private static OcrLine Line(string text, int x, int y, int width, int height)
    {
        PixelRect rect = new(x, y, width, height);
        return new OcrLine(text, [new OcrWord(text, rect)], rect);
    }
}
