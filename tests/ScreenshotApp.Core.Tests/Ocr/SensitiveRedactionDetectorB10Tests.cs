using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class SensitiveRedactionDetectorB10Tests
{
    private static readonly PixelRect Selection = new(100, 50, 900, 700);

    private static readonly SensitiveRedactionOptions ZeroPadDefault = new()
    {
        HorizontalPaddingPixels = 0,
        VerticalPaddingPixels = 0,
        MergeGapPixels = 4
    };

    private static readonly SensitiveRedactionOptions ZeroPadStrict = ZeroPadDefault with
    {
        DetectAccountAndServerFields = true
    };

    [Theory]
    [InlineData("备用代码")]
    [InlineData("恢复代码")]
    [InlineData("验证代码")]
    [InlineData("安全代码")]
    [InlineData("一次性代码")]
    public void Detect_TwoFactorBackupCodeCardWithHelperAndActionButtons_MasksAllTenCodes(string headerText)
    {
        // 模拟 Google 新版备用代码卡片（标题 + 2 行说明 + 打印代码/下载代码按钮 + 5x2 共 10 组 4+4 虚构备用码）
        List<OcrLine> lines =
        [
            SingleLine(headerText, 20, 10, 90, 20),
            SingleLine("请把这些代码保存在安全的地方，方便随时取用。", 20, 40, 360, 20),
            SingleLine("每个代码只能使用一次。", 20, 68, 180, 20),
            new OcrLine(
                "打印代码 下载代码",
                [
                    new OcrWord("打印代码", new PixelRect(20, 100, 80, 20)),
                    new OcrWord("下载代码", new PixelRect(140, 100, 80, 20))
                ],
                new PixelRect(20, 100, 200, 20))
        ];

        string[,] fakeCodes =
        {
            { "1024 3048", "2048 4096" },
            { "3141 5926", "2718 2818" },
            { "4201 8812", "5319 7742" },
            { "6428 1935", "7531 9246" },
            { "8642 1357", "9753 2468" }
        };

        for (int r = 0; r < 5; r++)
        {
            int y = 140 + (r * 32);
            lines.Add(SingleLine(fakeCodes[r, 0], 20, y, 96, 20));
            lines.Add(SingleLine(fakeCodes[r, 1], 220, y, 96, 20));
        }

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", lines),
            Selection,
            ZeroPadDefault);

        Assert.Equal(10, plan.TotalMatches);
        Assert.Equal(10, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(10, plan.Regions.Count);
    }

    [Fact]
    public void Detect_TwoFactorWrappedTrailingFourDigitGroup_MasksWrappedTailWithoutChainingOrYearFalsePositives()
    {
        // 行 0 末尾刚命中 4 组 2FA 码，紧邻行 1（gap=8px <= 1.6*20）独立尾组 `5555` 应打码；
        // 行 2 的 `2026` 绝不可被链式续接；另行测试 `2026年` / 远距行均放行
        OcrLine line0 = new(
            "两步验证已用：1111 2222 3333 4444",
            [
                new OcrWord("两步验证已用：", new PixelRect(20, 20, 120, 20)),
                new OcrWord("1111", new PixelRect(144, 20, 40, 20)),
                new OcrWord("2222", new PixelRect(190, 20, 40, 20)),
                new OcrWord("3333", new PixelRect(236, 20, 40, 20)),
                new OcrWord("4444", new PixelRect(282, 20, 40, 20))
            ],
            new PixelRect(20, 20, 302, 20));
        OcrLine wrappedTail = SingleLine("5555", 20, 48, 42, 20);
        OcrLine nonChainedYear = SingleLine("2026", 20, 76, 42, 20);

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line0, wrappedTail, nonChainedYear]),
            Selection,
            ZeroPadDefault);

        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(2, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Contains(new PixelRect(Selection.Left + 144, Selection.Top + 20, 178, 20), plan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 20, Selection.Top + 48, 42, 20), plan.Regions);

        // 垂直间距 > 1.6x 行高（gap=40px > 32px）或日期后缀 `2026年11月` 不得触发
        OcrLine farLine = SingleLine("5555", 20, 80, 42, 20);
        SensitiveRedactionPlan farPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line0, farLine]),
            Selection,
            ZeroPadDefault);
        Assert.Equal(1, farPlan.TotalMatches);

        OcrLine yearSuffixLine = SingleLine("2026年11月29日", 20, 48, 120, 20);
        SensitiveRedactionPlan yearPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line0, yearSuffixLine]),
            Selection,
            ZeroPadDefault);
        Assert.Equal(1, yearPlan.TotalMatches);
    }

    [Fact]
    public void Detect_TwoFactorWrappedTailInTwoColumnRow_MasksOnlyLeftCellWithoutSpanningRightColumn()
    {
        OcrLine line0 = new(
            "两步验证已用：1111 2222 3333 4444",
            [
                new OcrWord("两步验证已用：", new PixelRect(20, 20, 120, 20)),
                new OcrWord("1111", new PixelRect(144, 20, 40, 20)),
                new OcrWord("2222", new PixelRect(190, 20, 40, 20)),
                new OcrWord("3333", new PixelRect(236, 20, 40, 20)),
                new OcrWord("4444", new PixelRect(282, 20, 40, 20))
            ],
            new PixelRect(20, 20, 302, 20));

        // 1. 左列折行尾组 `5555` + 右列远端无关 4 位数字 `2026`：只打左列 `5555`，绝不跨列把中间空白与右列 `2026` 糊成一整条
        OcrLine leftTail = SingleLine("5555", 20, 48, 42, 20);
        OcrLine rightUnrelatedYear = SingleLine("2026", 280, 48, 42, 20);
        SensitiveRedactionPlan numericRightPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line0, leftTail, rightUnrelatedYear]),
            Selection,
            ZeroPadDefault);

        Assert.Equal(2, numericRightPlan.TotalMatches);
        Assert.Contains(new PixelRect(Selection.Left + 144, Selection.Top + 20, 178, 20), numericRightPlan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 20, Selection.Top + 48, 42, 20), numericRightPlan.Regions);
        Assert.DoesNotContain(numericRightPlan.Regions, r => r.Top == Selection.Top + 48 && r.Right > Selection.Left + 62);

        // 2. 左列折行尾组 `5555` + 右列无关中文状态 `已启用`：正常命中左列 `5555` 且不侵入右列
        OcrLine rightStatus = SingleLine("已启用", 280, 48, 60, 20);
        SensitiveRedactionPlan textRightPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line0, leftTail, rightStatus]),
            Selection,
            ZeroPadDefault);

        Assert.Equal(2, textRightPlan.TotalMatches);
        Assert.Contains(new PixelRect(Selection.Left + 20, Selection.Top + 48, 42, 20), textRightPlan.Regions);
        Assert.DoesNotContain(textRightPlan.Regions, r => r.Top == Selection.Top + 48 && r.Right > Selection.Left + 62);
    }

    [Theory]
    [InlineData("密码abc123456")]
    [InlineData("密码Abc407920")]
    [InlineData("登录密码a1b2c3d4")]
    [InlineData("口令Kp9mX2qR")]
    [InlineData("密钥sec987654")]
    [InlineData("秘钥tok2026ab")]
    [InlineData("密码\"Abc407920\"")]
    [InlineData("密码abc123456备注")]
    public void Detect_ZeroSpaceChineseCredential_MasksOnlyAsciiValueAndPreservesKey(string text)
    {
        OcrLine line = SingleLine(text, 20, 20, text.Length * 14, 20);
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line]),
            Selection,
            ZeroPadDefault);

        Assert.True(plan.HasSensitiveData, $"Expected zero-space credential detection for '{text}'.");
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        PixelRect masked = Assert.Single(plan.Regions);
        Assert.True(masked.Left > Selection.Left + 20, $"Key prefix must remain unmasked for '{text}'.");
    }

    [Theory]
    [InlineData("密码规则如下")]
    [InlineData("密码不正确")]
    [InlineData("密码不能为空")]
    [InlineData("密码规则abc123456")]
    [InlineData("密码12345678")]
    [InlineData("密码a1a1a1a1")]
    [InlineData("密码mysecretpass")]
    [InlineData("密码v3.0.1")]
    [InlineData("密码SHA256")]
    [InlineData("密码2026-11-28")]
    [InlineData("密码GetPasswordHash")]
    [InlineData("密码(abc123456)")]
    public void Detect_ZeroSpaceChineseFalsePositives_ProduceZeroMatches(string safeText)
    {
        OcrLine line = SingleLine(safeText, 20, 20, 280, 20);
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line]),
            Selection);

        Assert.False(plan.HasSensitiveData, $"Unexpected redaction for safe text: '{safeText}'.");
    }

    [Fact]
    public void Detect_DefaultHorizontalPaddingFive_CoversCtcOffsetWithoutIntrudingPrecedingKeyOrFollowingText()
    {
        Assert.Equal(5, SensitiveRedactionOptions.Default.HorizontalPaddingPixels);

        // 1. 间距 8px（码 Right=58, a Left=66）：默认 padX=5 向左完整扩至 61，向右完整扩 5px，绝不侵入 `码`
        OcrLine wideCtc = BuildCtcPasswordLine("密码 a1b2c3d45", "a1b2c3d45", keyRight: 58, valueStartX: 66, y: 20);
        SensitiveRedactionPlan widePlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [wideCtc]),
            Selection);
        PixelRect wideRect = Assert.Single(widePlan.Regions);
        Assert.Equal(Selection.Left + 61, wideRect.Left);
        Assert.Equal(Selection.Left + 66 + (9 * 10) + 5, wideRect.Right);

        // 2. 窄间距 3px（码 Right=58, A Left=61）：向左扩展钳位到 59（保留 >=1px 清晰间隙），绝不糊住 `码`
        OcrLine tightCtc = BuildCtcPasswordLine("密码Abc407920", "Abc407920", keyRight: 58, valueStartX: 61, y: 60);
        SensitiveRedactionPlan tightPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [tightCtc]),
            Selection);
        PixelRect tightRect = Assert.Single(tightPlan.Regions);
        Assert.Equal(Selection.Left + 59, tightRect.Left);
        Assert.True(tightRect.Left >= Selection.Left + 58 + 1);
        Assert.Equal(Selection.Left + 61 + (9 * 10) + 5, tightRect.Right);

        // 3. 零间距紧贴（码 Right=58, A Left=58）：既不侵入 `码` 也不向内裁切首字 `A`
        OcrLine touchCtc = BuildCtcPasswordLine("密码Abc407920", "Abc407920", keyRight: 58, valueStartX: 58, y: 100);
        SensitiveRedactionPlan touchPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [touchCtc]),
            Selection);
        PixelRect touchRect = Assert.Single(touchPlan.Regions);
        Assert.Equal(Selection.Left + 58, touchRect.Left);

        // 4. 右侧紧邻未命中词框 `备注`（间隙仅 3px）时，右扩自动钳位保留 >=1px 清晰间隙不糊 `备`
        OcrLine withTrailingNote = new(
            "密码Abc407920备注",
            [
                new OcrWord("密码", new PixelRect(20, 140, 38, 20)),
                new OcrWord("Abc407920", new PixelRect(62, 140, 90, 20)),
                new OcrWord("备注", new PixelRect(155, 140, 38, 20))
            ],
            new PixelRect(20, 140, 173, 20));
        SensitiveRedactionPlan trailingPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [withTrailingNote]),
            Selection);
        PixelRect trailingRect = Assert.Single(trailingPlan.Regions);
        Assert.Equal(Selection.Left + 59, trailingRect.Left);
        Assert.Equal(Selection.Left + 154, trailingRect.Right);
    }

    [Fact]
    public void Detect_StrictModePrivateKeyFileNameAndServerContextUserLabel_MasksAccuratelyWithoutFalsePositives()
    {
        OcrLine[] serverTable =
        [
            SingleLine("服务器连接信息", 20, 10, 140, 20),
            SingleLine("SSH 端口", 20, 44, 80, 20),
            SingleLine("22022", 260, 44, 56, 20),
            SingleLine("用户", 20, 78, 40, 20),
            SingleLine("root", 260, 78, 44, 20),
            SingleLine("私钥文件名", 20, 112, 100, 20),
            SingleLine("prod_tokyo_bastion", 260, 112, 170, 20),
            SingleLine("密钥文件名: custom_deploy_key", 20, 146, 260, 20),
            SingleLine("私钥文件: id_rsa.pub", 20, 180, 180, 20),
            SingleLine("私钥文件名: cacert.pem", 20, 214, 200, 20)
        ];

        // 默认模式：严格账号/运维字段关闭 -> 0 命中
        Assert.False(SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", serverTable),
            Selection,
            ZeroPadDefault).HasSensitiveData);

        // 严格模式：命中 22022、root、prod_tokyo_bastion、custom_deploy_key（共 4 处），放行 .pub 与 cacert.pem
        SensitiveRedactionPlan strictPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", serverTable),
            Selection,
            ZeroPadStrict);
        Assert.Equal(4, strictPlan.TotalMatches);
        Assert.Equal(4, strictPlan.GetCategoryCount(SensitiveDataCategory.AccountOrServerField));
        Assert.Contains(new PixelRect(Selection.Left + 260, Selection.Top + 44, 56, 20), strictPlan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 260, Selection.Top + 78, 44, 20), strictPlan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 260, Selection.Top + 112, 170, 20), strictPlan.Regions);

        // 无服务器/SSH 语境时，`用户 | alice_01` 不得被严格模式误打
        OcrLine[] nonServerTable =
        [
            SingleLine("用户", 20, 20, 40, 20),
            SingleLine("alice_01", 220, 20, 72, 20)
        ];
        Assert.False(SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", nonServerTable),
            Selection,
            ZeroPadStrict).HasSensitiveData);
    }

    [Fact]
    public void Detect_MachineTranslatedOpsPanelHighEntropyTablePassword_MasksRandomPasswordAndExcludesSafeTokens()
    {
        // 机翻 VPS 面板（`Pass` 被译为 `经过`，绝不把 `经过` 加入密码关键字；依靠运维上下文 + 双列表格高熵 3 类随机串安全兜底）
        OcrLine[] opsPanel =
        [
            SingleLine("登录详细信息", 20, 10, 120, 20),
            SingleLine("主 IP", 20, 44, 54, 20),
            SingleLine("203.0.113.42", 260, 44, 120, 20),
            SingleLine("经过", 20, 78, 40, 20),
            new OcrLine(
                "kP9mX2qR7vB4 复制",
                [
                    new OcrWord("kP9mX2qR7vB4", new PixelRect(260, 78, 124, 20)),
                    new OcrWord("复制", new PixelRect(396, 78, 36, 20))
                ],
                new PixelRect(260, 78, 172, 20)),
            // 以下均为反误报对照行，即使在运维面板右列也必须全部放行
            SingleLine("标记1", 20, 112, 50, 20),
            SingleLine("Release2026A", 260, 112, 120, 20),
            SingleLine("标记2", 20, 146, 50, 20),
            SingleLine("MyAppV2Beta", 260, 146, 110, 20),
            SingleLine("标记3", 20, 180, 50, 20),
            SingleLine("host-9a8b7c6", 260, 180, 110, 20),
            SingleLine("标记4", 20, 214, 50, 20),
            SingleLine("Host-9a8b7c6", 260, 214, 110, 20),
            SingleLine("标记5", 20, 248, 50, 20),
            SingleLine("0x5aAeb6053F3E94C9", 260, 248, 170, 20),
            SingleLine("标记6", 20, 282, 50, 20),
            SingleLine("v3.0.1-Beta2", 260, 282, 110, 20),
            SingleLine("标记7", 20, 316, 50, 20),
            SingleLine("/opt/App2/Run", 260, 316, 120, 20),
            SingleLine("主机名", 20, 350, 60, 20),
            SingleLine("aB3dE7gH2jK9", 260, 350, 124, 20)
        ];

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", opsPanel),
            Selection,
            ZeroPadDefault);

        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.IpAddress));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Contains(new PixelRect(Selection.Left + 260, Selection.Top + 44, 120, 20), plan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 260, Selection.Top + 78, 124, 20), plan.Regions);

        // 无服务器/SSH/密码页面上下文时，双列表格 `经过 | kP9mX2qR7vB4` 绝不触发兜底
        OcrLine[] noContextTable =
        [
            SingleLine("字段名", 20, 10, 60, 20),
            SingleLine("样例值", 260, 10, 60, 20),
            SingleLine("经过", 20, 44, 40, 20),
            SingleLine("kP9mX2qR7vB4", 260, 44, 124, 20)
        ];
        Assert.False(SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", noContextTable),
            Selection,
            ZeroPadDefault).HasSensitiveData);
    }

    private static OcrLine SingleLine(string text, int x, int y, int width, int height)
    {
        PixelRect rect = new(x, y, width, height);
        return new OcrLine(text, [new OcrWord(text, rect)], rect);
    }

    private static OcrLine BuildCtcPasswordLine(
        string lineText,
        string pwd,
        int keyRight,
        int valueStartX,
        int y)
    {
        List<OcrWord> words =
        [
            new OcrWord("密", new PixelRect(keyRight - 38, y, 18, 20)),
            new OcrWord("码", new PixelRect(keyRight - 18, y, 18, 20))
        ];

        for (int i = 0; i < pwd.Length; i++)
        {
            words.Add(new OcrWord(pwd[i].ToString(), new PixelRect(valueStartX + (i * 10), y, 10, 20)));
        }

        int totalRight = valueStartX + (pwd.Length * 10);
        int left = keyRight - 38;
        return new OcrLine(lineText, words, new PixelRect(left, y, totalRight - left, 20));
    }
}
