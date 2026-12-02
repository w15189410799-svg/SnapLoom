using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class SensitiveRedactionDetectorV2Tests
{
    private static readonly PixelRect Selection = new(100, 50, 900, 600);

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

    [Fact]
    public void Detect_WideTwoColumnTablePassword_MasksOnlyRightValueBoxAndPreservesLeftLabel()
    {
        // 左列 密码 (X=20..80, H=18, Y=100..118) + 右列远端随机密码 (X=360..460, H=26, Y=106..132)
        // Y 重叠 = 12 / 18 = 66.7% >= 45%，间距 280px 跨列远端匹配
        OcrLine leftLabel = new(
            "密码",
            [new OcrWord("密码", new PixelRect(20, 100, 60, 18))],
            new PixelRect(20, 100, 60, 18));
        OcrLine rightValue = new(
            "xK9mPq2aR8vL",
            [new OcrWord("xK9mPq2aR8vL", new PixelRect(360, 106, 100, 26))],
            new PixelRect(360, 106, 100, 26));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [leftLabel, rightValue]),
            Selection,
            ZeroPadDefault);

        Assert.True(plan.HasSensitiveData);
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(
            new PixelRect(Selection.Left + 360, Selection.Top + 106, 100, 26),
            Assert.Single(plan.Regions));
    }

    [Fact]
    public void Detect_WideTwoColumnTable_HandlesEnglishLabelsQuotedValuesAndTrailingCopyButtonWithoutFalsePositives()
    {
        OcrLine row1Left = new("Access Key *", [new OcrWord("Access", new PixelRect(20, 20, 56, 20)), new OcrWord("Key", new PixelRect(80, 20, 30, 20)), new OcrWord("*", new PixelRect(114, 20, 10, 20))], new PixelRect(20, 20, 104, 20));
        OcrLine row1Right = new("\"Kp9!mQ2xR\" 复制", [new OcrWord("\"Kp9!mQ2xR\"", new PixelRect(380, 20, 110, 20)), new OcrWord("复制", new PixelRect(496, 20, 32, 20))], new PixelRect(380, 20, 148, 20));

        OcrLine row2Left = new("Client Secret", [new OcrWord("Client", new PixelRect(20, 60, 48, 20)), new OcrWord("Secret", new PixelRect(72, 60, 52, 20))], new PixelRect(20, 60, 104, 20));
        OcrLine row2Right = new("未设置", [new OcrWord("未设置", new PixelRect(380, 60, 56, 20))], new PixelRect(380, 60, 56, 20));

        OcrLine row3Left = new("Password", [new OcrWord("Password", new PixelRect(20, 100, 80, 20))], new PixelRect(20, 100, 80, 20));
        OcrLine row3Right = new("********", [new OcrWord("********", new PixelRect(380, 100, 80, 20))], new PixelRect(380, 100, 80, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [row1Left, row1Right, row2Left, row2Right, row3Left, row3Right]),
            Selection,
            ZeroPadDefault);

        Assert.Equal(1, plan.TotalMatches);
        PixelRect masked = Assert.Single(plan.Regions);
        Assert.True(masked.Left >= Selection.Left + 380);
        Assert.True(masked.Right <= Selection.Left + 490);
    }

    [Fact]
    public void Detect_TwoFactorAndBackupCodesWithContext_MasksGroupedCodesAndMultiRowGridSeparately()
    {
        OcrLine anchorInline = new(
            "两步验证：1234 5678 9012 3456",
            [
                new OcrWord("两步验证：", new PixelRect(20, 20, 84, 20)),
                new OcrWord("1234", new PixelRect(108, 20, 40, 20)),
                new OcrWord("5678", new PixelRect(154, 20, 40, 20)),
                new OcrWord("9012", new PixelRect(200, 20, 40, 20)),
                new OcrWord("3456", new PixelRect(246, 20, 40, 20))
            ],
            new PixelRect(20, 20, 266, 20));

        OcrLine appPassLine = new(
            "2FA Recovery Code: abcd efgh ijkl mnop",
            [new OcrWord("2FA Recovery Code: abcd efgh ijkl mnop", new PixelRect(20, 56, 360, 20))],
            new PixelRect(20, 56, 360, 20));

        OcrLine backupHeader = new(
            "备用验证码",
            [new OcrWord("备用验证码", new PixelRect(20, 100, 90, 20))],
            new PixelRect(20, 100, 90, 20));
        OcrLine hintLine = new(
            "每个备用码仅可使用一次",
            [new OcrWord("每个备用码仅可使用一次", new PixelRect(20, 128, 190, 20))],
            new PixelRect(20, 128, 190, 20));

        // 两列网格 4+4 备用码：左列 X=20..110、右列 X=240..330，应各自精准打码不连糊中间空白
        OcrLine gridRow1Left = new(
            "1234 5678",
            [new OcrWord("1234", new PixelRect(20, 160, 40, 20)), new OcrWord("5678", new PixelRect(66, 160, 44, 20))],
            new PixelRect(20, 160, 90, 20));
        OcrLine gridRow1Right = new(
            "ab12-cd34",
            [new OcrWord("ab12-cd34", new PixelRect(240, 160, 90, 20))],
            new PixelRect(240, 160, 90, 20));

        OcrLine gridRow2Left = new(
            "a1b2 c3d4",
            [new OcrWord("a1b2", new PixelRect(20, 190, 40, 20)), new OcrWord("c3d4", new PixelRect(66, 190, 44, 20))],
            new PixelRect(20, 190, 90, 20));
        OcrLine gridRow2Right = new(
            "1234-5678-9012-3456",
            [new OcrWord("1234-5678-9012-3456", new PixelRect(240, 190, 180, 20))],
            new PixelRect(240, 190, 180, 20));

        // 明显年份日期 2026 1129 与英文说明句绝不可误打
        OcrLine dateLine = new(
            "生成日期 2026 1129 this code will only work once",
            [new OcrWord("生成日期 2026 1129 this code will only work once", new PixelRect(20, 220, 420, 20))],
            new PixelRect(20, 220, 420, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success(
                "zh-Hans",
                [anchorInline, appPassLine, backupHeader, hintLine, gridRow1Left, gridRow1Right, gridRow2Left, gridRow2Right, dateLine]),
            Selection,
            ZeroPadDefault);

        Assert.Equal(6, plan.TotalMatches);
        Assert.Equal(6, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(6, plan.Regions.Count);

        // 第一行保键打值：保留 "两步验证：" (20..104)，打码 108..286
        Assert.Equal(new PixelRect(Selection.Left + 108, Selection.Top + 20, 178, 20), plan.Regions[0]);
        // 网格左列与右列分别打码（绝不跨空白合并成宽矩形）
        Assert.Contains(new PixelRect(Selection.Left + 20, Selection.Top + 160, 90, 20), plan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 240, Selection.Top + 160, 90, 20), plan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 20, Selection.Top + 190, 90, 20), plan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 240, Selection.Top + 190, 180, 20), plan.Regions);
    }

    [Theory]
    [InlineData("1234 5678 9012 3456")]
    [InlineData("abcd efgh ijkl mnop")]
    [InlineData("1234-5678-9012-3456")]
    [InlineData("1234 5678")]
    [InlineData("ab12-cd34")]
    [InlineData("a1b2 c3d4")]
    public void Detect_GroupedCodesWithoutTwoFactorContext_ProducesZeroFalsePositives(string text)
    {
        OcrLine line = new(text, [new OcrWord(text, new PixelRect(20, 20, 220, 20))], new PixelRect(20, 20, 220, 20));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("en-US", [line]),
            Selection,
            ZeroPadDefault);

        Assert.False(plan.HasSensitiveData);
        Assert.Equal(0, plan.TotalMatches);
    }

    [Fact]
    public void Detect_AccountAndServerFields_DisabledByDefaultAndKeyPreservingWhenEnabled()
    {
        OcrLine accountColon = new(
            "账号:123456789",
            [new OcrWord("账号:123456789", new PixelRect(20, 20, 140, 20))],
            new PixelRect(20, 20, 140, 20));
        OcrLine accountSpace = new(
            "账号 987654321",
            [new OcrWord("账号", new PixelRect(20, 50, 40, 20)), new OcrWord("987654321", new PixelRect(68, 50, 90, 20))],
            new PixelRect(20, 50, 138, 20));
        OcrLine userWideLeft = new("用户名", [new OcrWord("用户名", new PixelRect(20, 80, 56, 20))], new PixelRect(20, 80, 56, 20));
        OcrLine userWideRight = new("root_admin", [new OcrWord("root_admin", new PixelRect(320, 80, 96, 20))], new PixelRect(320, 80, 96, 20));
        OcrLine sshPort = new(
            "SSH 端口: 2222",
            [new OcrWord("SSH", new PixelRect(20, 110, 34, 20)), new OcrWord("端口:", new PixelRect(58, 110, 42, 20)), new OcrWord("2222", new PixelRect(106, 110, 40, 20))],
            new PixelRect(20, 110, 126, 20));
        OcrLine keyPath = new(
            "私钥: ~/.ssh/prod.pem",
            [new OcrWord("私钥:", new PixelRect(20, 140, 42, 20)), new OcrWord("~/.ssh/prod.pem", new PixelRect(70, 140, 140, 20))],
            new PixelRect(20, 140, 190, 20));
        OcrLine winKeyPath = new(
            @"C:\Users\admin\.ssh\id_ed25519",
            [new OcrWord(@"C:\Users\admin\.ssh\id_ed25519", new PixelRect(20, 170, 240, 20))],
            new PixelRect(20, 170, 240, 20));

        OcrRecognitionResult ocr = OcrRecognitionResult.Success(
            "zh-Hans",
            [accountColon, accountSpace, userWideLeft, userWideRight, sshPort, keyPath, winKeyPath]);

        // 默认关闭：零打码
        SensitiveRedactionPlan defaultPlan = SensitiveRedactionDetector.Detect(ocr, Selection, ZeroPadDefault);
        Assert.False(defaultPlan.HasSensitiveData);
        Assert.Equal(0, defaultPlan.TotalMatches);

        // 开启严格模式：全部 6 项精准保键打值
        SensitiveRedactionPlan strictPlan = SensitiveRedactionDetector.Detect(ocr, Selection, ZeroPadStrict);
        Assert.True(strictPlan.HasSensitiveData);
        Assert.Equal(6, strictPlan.TotalMatches);
        Assert.Equal(6, strictPlan.GetCategoryCount(SensitiveDataCategory.AccountOrServerField));

        // 校验保键打值精确边界
        Assert.True(strictPlan.Regions[0].Left > Selection.Left + 20);
        Assert.Contains(new PixelRect(Selection.Left + 68, Selection.Top + 50, 90, 20), strictPlan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 320, Selection.Top + 80, 96, 20), strictPlan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 106, Selection.Top + 110, 40, 20), strictPlan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 70, Selection.Top + 140, 140, 20), strictPlan.Regions);
        Assert.Contains(new PixelRect(Selection.Left + 20, Selection.Top + 170, 240, 20), strictPlan.Regions);

        string summary = SensitiveRedactionSummaryFormatter.FormatRedactionResult(strictPlan, strictPlan.Regions.Count);
        Assert.Contains("6 账号/运维", summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SSH 端口: 0")]
    [InlineData("SSH 端口: 65536")]
    [InlineData("SSH 端口: 0222")]
    [InlineData("Port: 8080")]
    [InlineData("公钥: ~/.ssh/id_rsa.pub")]
    [InlineData("证书: /etc/ssl/cacert.pem")]
    [InlineData("下载 https://example.com/server.pem")]
    [InlineData("账号: 未设置")]
    [InlineData("username_hint: your_username")]
    [InlineData("QQMusic")]
    [InlineData("QQMail")]
    [InlineData("QQBrowser")]
    [InlineData("QQZone")]
    [InlineData("qqconnect")]
    [InlineData("qqguild")]
    [InlineData("fooQQ: 123456")]
    [InlineData("myQQ 123456")]
    [InlineData("myQQ123456")]
    [InlineData("Your account has been verified")]
    [InlineData("Account recovery codes")]
    [InlineData("Manage your account settings")]
    [InlineData("Enter your username and password")]
    [InlineData("The username must be unique")]
    public void Detect_StrictAccountAndServerFields_ExcludesInvalidPortsPublicKeysAndPlaceholders(string safeText)
    {
        OcrLine line = new(safeText, [new OcrWord(safeText, new PixelRect(20, 20, 320, 20))], new PixelRect(20, 20, 320, 20));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line]),
            Selection,
            ZeroPadStrict);

        Assert.False(plan.HasSensitiveData, $"Unexpected strict redaction for: '{safeText}'.");
    }

    [Fact]
    public void Detect_WideTwoColumnCodeExpressions_ProducesZeroFalsePositivesWhileKeepingRealSymbolPasswords()
    {
        OcrLine[] codeRows =
        [
            // 不同行高使两列不被 MergeFragmentedSameLineOcrLines 预合并，直接覆盖 CollectSameRowTableSecretMatches 路径
            new("Password", [new OcrWord("Password", new PixelRect(20, 20, 80, 18))], new PixelRect(20, 20, 80, 18)),
            new("getPassword(user1)", [new OcrWord("getPassword(user1)", new PixelRect(340, 26, 160, 26))], new PixelRect(340, 26, 160, 26)),
            new("Secret", [new OcrWord("Secret", new PixelRect(20, 60, 60, 18))], new PixelRect(20, 60, 60, 18)),
            new("readEnv()", [new OcrWord("readEnv()", new PixelRect(340, 66, 90, 26))], new PixelRect(340, 66, 90, 26)),
            new("Secret", [new OcrWord("Secret", new PixelRect(20, 100, 60, 18))], new PixelRect(20, 100, 60, 18)),
            new("Auth.SecretKey", [new OcrWord("Auth.SecretKey", new PixelRect(340, 106, 130, 26))], new PixelRect(340, 106, 130, 26)),
            // 同高行覆盖预合并后走 FindMatchesInLine 的路径
            new("Secret", [new OcrWord("Secret", new PixelRect(20, 144, 60, 20))], new PixelRect(20, 144, 60, 20)),
            new("Config.ApiSecret", [new OcrWord("Config.ApiSecret", new PixelRect(340, 144, 140, 20))], new PixelRect(340, 144, 140, 20))
        ];

        SensitiveRedactionPlan codePlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("en-US", codeRows),
            Selection,
            ZeroPadDefault);
        Assert.False(codePlan.HasSensitiveData);
        Assert.Equal(0, codePlan.TotalMatches);

        // 真实强符号密码（无数字但含真实密码符号 !@#）仍精准打码右列
        OcrLine pwLabel = new("Password", [new OcrWord("Password", new PixelRect(20, 190, 80, 18))], new PixelRect(20, 190, 80, 18));
        OcrLine pwValue = new("Kp!mQ@xR#z", [new OcrWord("Kp!mQ@xR#z", new PixelRect(340, 196, 110, 26))], new PixelRect(340, 196, 110, 26));
        SensitiveRedactionPlan realPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("en-US", [pwLabel, pwValue]),
            Selection,
            ZeroPadDefault);
        Assert.Equal(1, realPlan.TotalMatches);
        Assert.Equal(new PixelRect(Selection.Left + 340, Selection.Top + 196, 110, 26), Assert.Single(realPlan.Regions));
    }

    [Theory]
    [InlineData("QQ123456789")]
    [InlineData("小QQ123456789")]
    [InlineData("QQ: 123456789")]
    [InlineData("QQ 123456789")]
    [InlineData("QQ号123456789")]
    [InlineData("账号admin_01")]
    [InlineData("Username root_admin")]
    [InlineData("Username root")]
    [InlineData("Account 123456789")]
    [InlineData("Username: alice")]
    public void Detect_StrictAccountAndServerFields_PreservesValidQqAndEnglishAccountMatches(string validText)
    {
        OcrLine line = new(validText, [new OcrWord(validText, new PixelRect(20, 20, 260, 20))], new PixelRect(20, 20, 260, 20));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line]),
            Selection,
            ZeroPadStrict);

        Assert.True(plan.HasSensitiveData, $"Expected strict account detection for: '{validText}'.");
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.AccountOrServerField));
        PixelRect masked = Assert.Single(plan.Regions);
        Assert.True(masked.Left > Selection.Left + 20, $"Expected key to remain unmasked for: '{validText}'.");
    }
}
