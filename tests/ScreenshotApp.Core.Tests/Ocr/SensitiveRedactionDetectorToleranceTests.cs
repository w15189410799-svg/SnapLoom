using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class SensitiveRedactionDetectorToleranceTests
{
    private static readonly PixelRect StandardSelection = new(100, 50, 800, 600);
    private static readonly PixelRect NegativeMonitorSelection = new(-1920, -400, 800, 600);

    private static readonly SensitiveRedactionOptions ZeroPadOptions = new()
    {
        HorizontalPaddingPixels = 0,
        VerticalPaddingPixels = 0,
        MergeGapPixels = 4
    };

    [Fact]
    public void Detect_LooseSeparatorPasswordWithoutColon_MasksOnlyValueAndPreservesKey()
    {
        // B7-2 核心真实样本：暗色界面下 `密码:a1b2c3d4` 漏识半角冒号变成 `密码 a1b2c3d4`
        OcrLine multiWordLine = new(
            "密码 a1b2c3d4",
            [
                new OcrWord("密码", new PixelRect(10, 20, 44, 22)),
                new OcrWord("a1b2c3d4", new PixelRect(60, 20, 96, 22))
            ],
            new PixelRect(10, 20, 146, 22));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [multiWordLine]),
            StandardSelection,
            ZeroPadOptions);

        Assert.True(plan.HasSensitiveData);
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(
            new PixelRect(StandardSelection.Left + 60, StandardSelection.Top + 20, 96, 22),
            Assert.Single(plan.Regions));

        // 单词框内无冒号密码同样应横向切片保键打值
        OcrRecognitionResult singleWord = SingleWordResult("密码 a1b2c3d4", new PixelRect(10, 20, 130, 22));
        SensitiveRedactionPlan singlePlan = SensitiveRedactionDetector.Detect(singleWord, StandardSelection, ZeroPadOptions);
        Assert.Equal(1, singlePlan.TotalMatches);
        PixelRect singleRegion = Assert.Single(singlePlan.Regions);
        Assert.True(singleRegion.Left > StandardSelection.Left + 10);
        Assert.Equal(StandardSelection.Left + 140, singleRegion.Right);
    }

    [Fact]
    public void Detect_FragmentedSameLineOcrBoxes_MergesByYCenterAndMasksOnlyValue()
    {
        // OCR 将同一行的 `测试密码` 与 `a1b2c3d4` 拆成两个独立 OcrLine（故意乱序输入验证按 X 排序）
        OcrLine valueLine = new(
            "a1b2c3d4",
            [new OcrWord("a1b2c3d4", new PixelRect(110, 22, 96, 20))],
            new PixelRect(110, 22, 96, 20));
        OcrLine labelLine = new(
            "测试密码",
            [new OcrWord("测试密码", new PixelRect(16, 20, 80, 20))],
            new PixelRect(16, 20, 80, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [valueLine, labelLine]),
            StandardSelection,
            ZeroPadOptions);

        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(
            new PixelRect(StandardSelection.Left + 110, StandardSelection.Top + 22, 96, 20),
            Assert.Single(plan.Regions));
    }

    [Fact]
    public void Detect_VerticalFormLayout_LabelAboveValue_MasksOnlyValueWhenAlignedAndWithinGap()
    {
        // 表单上下行：`密码` 在上、`a1b2c3d4` 在正下方（水平重合且垂直间距 12px <= 1.8 * 20 = 36px）
        OcrLine labelLine = new(
            "密码",
            [new OcrWord("密码", new PixelRect(20, 20, 44, 20))],
            new PixelRect(20, 20, 44, 20));
        OcrLine valueLine = new(
            "a1b2c3d4",
            [new OcrWord("a1b2c3d4", new PixelRect(20, 52, 96, 20))],
            new PixelRect(20, 52, 96, 20));

        SensitiveRedactionPlan cnFormPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [labelLine, valueLine]),
            StandardSelection,
            ZeroPadOptions);

        Assert.Equal(1, cnFormPlan.TotalMatches);
        Assert.Equal(1, cnFormPlan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(
            new PixelRect(StandardSelection.Left + 20, StandardSelection.Top + 52, 96, 20),
            Assert.Single(cnFormPlan.Regions));

        // 英文 `Secret Key` 标签正下方值同样命中
        OcrLine enLabel = new(
            "Secret Key",
            [
                new OcrWord("Secret", new PixelRect(20, 20, 52, 20)),
                new OcrWord("Key", new PixelRect(76, 20, 30, 20))
            ],
            new PixelRect(20, 20, 86, 20));
        OcrLine enValue = new(
            "xK9mPqR2vL8n",
            [new OcrWord("xK9mPqR2vL8n", new PixelRect(24, 56, 120, 20))],
            new PixelRect(24, 56, 120, 20));

        SensitiveRedactionPlan enFormPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("en-US", [enLabel, enValue]),
            StandardSelection,
            ZeroPadOptions);
        Assert.Equal(1, enFormPlan.TotalMatches);
        Assert.Equal(
            new PixelRect(StandardSelection.Left + 24, StandardSelection.Top + 56, 120, 20),
            Assert.Single(enFormPlan.Regions));

        // 垂直间距超过 1.8x 行高或水平不重合时不得误触发
        OcrLine farValue = new(
            "a1b2c3d4",
            [new OcrWord("a1b2c3d4", new PixelRect(20, 90, 96, 20))],
            new PixelRect(20, 90, 96, 20));
        Assert.False(SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [labelLine, farValue]),
            StandardSelection,
            ZeroPadOptions).HasSensitiveData);

        OcrLine unalignedValue = new(
            "a1b2c3d4",
            [new OcrWord("a1b2c3d4", new PixelRect(220, 52, 96, 20))],
            new PixelRect(220, 52, 96, 20));
        Assert.False(SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [labelLine, unalignedValue]),
            StandardSelection,
            ZeroPadOptions).HasSensitiveData);
    }

    [Theory]
    [InlineData("1 5123456789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("1-5123456789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("手机 1 51234S6789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("电话: 1 51234O6789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("tel l 5123456789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("phone 1 51234B6789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("mobile 1 51234Z6789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("联系方式 1 51234o6789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("1 5123456789@163 ℃ om", SensitiveDataCategory.Email)]
    [InlineData("user@163 £ om", SensitiveDataCategory.Email)]
    [InlineData("user@163 · com", SensitiveDataCategory.Email)]
    [InlineData("user@163 . com", SensitiveDataCategory.Email)]
    [InlineData("user@163 om", SensitiveDataCategory.Email)]
    [InlineData("user@company . cn", SensitiveDataCategory.Email)]
    [InlineData("user@company. net", SensitiveDataCategory.Email)]
    [InlineData("user@company . org", SensitiveDataCategory.Email)]
    [InlineData("user@company. io", SensitiveDataCategory.Email)]
    [InlineData("sk-proj 一 abc1234567890xyz", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("sk-ant · abc1234567890xyz", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("glpat 一 1234567890abcdef", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("password a1b2c3d4", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("Secret Key a1b2c3d4e5f6g7", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("admin_password=RootPass2026", SensitiveDataCategory.ApiKeyOrToken)]
    public void Detect_B7OcrNoiseSamples_DetectsExpectedCategoryAccurately(
        string text,
        SensitiveDataCategory expectedCategory)
    {
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(10, 10, 320, 22));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.True(plan.HasSensitiveData, $"Expected sensitive detection for '{text}'.");
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(expectedCategory));
        Assert.Single(plan.Regions);
    }

    [Fact]
    public void Detect_NormalizedLengthDiffersFromRaw_MapsBackToExactOriginalWordBoundsIncludingNegativeMonitor()
    {
        // 1. 邮箱归一化前后长度变化：Raw 含断空与 `℃ om` (21 字符) -> Norm `15123456789@163.com` (19 字符)
        OcrLine emailLine = new(
            "邮箱 1 5123456789@163 ℃ om 备注",
            [
                new OcrWord("邮箱", new PixelRect(10, 20, 36, 20)),
                new OcrWord("1", new PixelRect(52, 20, 10, 20)),
                new OcrWord("5123456789", new PixelRect(66, 20, 100, 20)),
                new OcrWord("@", new PixelRect(167, 20, 14, 20)),
                new OcrWord("163", new PixelRect(182, 20, 30, 20)),
                new OcrWord("℃", new PixelRect(216, 20, 16, 20)),
                new OcrWord("om", new PixelRect(236, 20, 24, 20)),
                new OcrWord("备注", new PixelRect(270, 20, 36, 20))
            ],
            new PixelRect(10, 20, 296, 20));

        // 2. 厂商前缀归一化前后长度变化：Raw `sk-proj 一 abc1234567890xyz` (26 字符) -> Norm (24 字符)
        OcrLine vendorLine = new(
            "key sk-proj 一 abc1234567890xyz ok",
            [
                new OcrWord("key", new PixelRect(10, 70, 30, 20)),
                new OcrWord("sk-proj", new PixelRect(46, 70, 70, 20)),
                new OcrWord("一", new PixelRect(120, 78, 12, 4)),
                new OcrWord("abc1234567890xyz", new PixelRect(136, 70, 160, 20)),
                new OcrWord("ok", new PixelRect(306, 70, 24, 20))
            ],
            new PixelRect(10, 70, 320, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [emailLine, vendorLine]),
            NegativeMonitorSelection,
            ZeroPadOptions);

        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.Email));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(2, plan.Regions.Count);

        // Email 必须精准覆盖 `"1"` (Left=52) 到 `"om"` (Right=260)，绝不侵入 `"邮箱"` 或 `"备注"`
        Assert.Equal(
            new PixelRect(NegativeMonitorSelection.Left + 52, NegativeMonitorSelection.Top + 20, 208, 20),
            plan.Regions[0]);

        // Vendor Key 必须精准覆盖 `"sk-proj"` (Left=46) 到 `"abc1234567890xyz"` (Right=296)，绝不侵入 `"key"` 或 `"ok"`
        Assert.Equal(
            new PixelRect(NegativeMonitorSelection.Left + 46, NegativeMonitorSelection.Top + 70, 250, 20),
            plan.Regions[1]);
        // 单 OcrWord 内部归一化长度变化时横向切片同样精准（排除前缀 "联系 " 与后缀 " 完"）
        const string singleWordEmail = "联系 1 5123456789@163 ℃ om 完";
        SensitiveRedactionPlan singleWordPlan = SensitiveRedactionDetector.Detect(
            SingleWordResult(singleWordEmail, new PixelRect(10, 120, 290, 20)),
            NegativeMonitorSelection,
            ZeroPadOptions);
        Assert.Equal(1, singleWordPlan.TotalMatches);
        Assert.Equal(1, singleWordPlan.GetCategoryCount(SensitiveDataCategory.Email));
        PixelRect slicedEmailRect = Assert.Single(singleWordPlan.Regions);
        Assert.True(slicedEmailRect.Left > NegativeMonitorSelection.Left + 10);
        Assert.True(slicedEmailRect.Right < NegativeMonitorSelection.Left + 300);
    }

    [Theory]
    [InlineData("密码 a1b2c3d4", true)]
    [InlineData("密码 abc123", true)]
    [InlineData("密码 12345678", false)]
    [InlineData("密码 a1a1a1a1", false)]
    [InlineData("密码 ab12", false)]
    [InlineData("密码 a1b2c3d4e5f6g7", true)]
    [InlineData("密码 a1a1a1a1a1a1a1", false)]
    [InlineData("密码 151234567890123", false)]
    [InlineData("secret aBcDeFgHiJkLmNoPqRsTuVwXyZ", true)]
    public void Detect_SegmentedEntropyAndComplexityGate_MatchesSpecThresholds(string text, bool shouldDetect)
    {
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(10, 10, 320, 22));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.Equal(shouldDetect, plan.HasSensitiveData);
        if (shouldDetect)
        {
            Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        }
    }

    [Theory]
    [InlineData("const userPasswordHint = \"please_enter_code\";")]
    [InlineData("PublicKeyToken=b77a5c561934e089")]
    [InlineData("api_version=v3.0.1")]
    [InlineData("密码规则如下")]
    [InlineData("密码不能为空")]
    [InlineData("密码错误")]
    [InlineData("忘记密码请点击")]
    [InlineData("密码 规则如下")]
    [InlineData("密码 不能为空")]
    [InlineData("普通中文说明：今天下午三点讨论权限重构方案。")]
    [InlineData("151234567890123")]
    [InlineData("1 51234S6789")]
    [InlineData("手机 1 51234SO789")]
    [InlineData("password=your_password_here")]
    [InlineData("password=GetPasswordHash")]
    [InlineData("password=MAX_PASSWORD_LEN")]
    [InlineData("secret=/api/v1/auth/login")]
    [InlineData("password=v3.0.1-beta")]
    [InlineData("password=2026-11-28")]
    [InlineData("password=#1E1E1E")]
    [InlineData("public_key=abcd1234efgh5678")]
    [InlineData("primary_key=abcd1234efgh5678")]
    [InlineData("foreign_key=abcd1234efgh5678")]
    [InlineData("password_policy=min8chars1")]
    [InlineData("secret_endpoint=https://api.example.com/v1")]
    [InlineData("token_url=https://auth.example.com/token")]
    [InlineData("min_password_length=12a1b2")]
    [InlineData("password please_enter_code")]
    [InlineData("token 184930294857392014")]
    [InlineData("199 20261128")]
    [InlineData("1500 1234567")]
    [InlineData("1380-2026112")]
    [InlineData("Password SHA256: e3b0c44298fc1c14")]
    [InlineData("Token Base64: abcdef1234567890")]
    [InlineData("Token OAuth2: abcdef1234567890")]
    [InlineData("密码规则：a1b2c3d4")]
    [InlineData("密码提示：a1b2c3d4")]
    [InlineData("密码 mysecretpass")]
    [InlineData("password=\"please_enter_code\"")]
    [InlineData("secret=\"/api/v1/auth/login\"")]
    public void Detect_FiveLayerAntiFalsePositiveFirewall_ProducesZeroFalsePositives(string safeText)
    {
        OcrRecognitionResult ocr = SingleWordResult(safeText, new PixelRect(10, 10, 360, 22));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection);

        Assert.False(plan.HasSensitiveData, $"Unexpected redaction for safe text: '{safeText}'.");
        Assert.Equal(0, plan.TotalMatches);
        Assert.Empty(plan.Regions);
    }

    [Theory]
    [InlineData("11:30 138 1234 5678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("2026/11/28 1 5123456789", SensitiveDataCategory.PhoneNumber)]
    [InlineData("电话 1 138 1234 5678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("Phone IS 138 1234 5678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("手机 IOS 138 1234 5678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("Access Key Secret a1b2c3d4e5f6g7", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("API Key Secret a1b2c3d4e5f6g7", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("Secret Password a1b2c3d4", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("Your secret api_key a1b2c3d4", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("点击重置密码 用户登录密码 a1b2c3d4", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("分享链接密码：a1b2c3d4", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("旧版本密码：MyPass2026", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("邮箱地址密码：a1b2c3d4", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("错误密码：MyPass2026", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("密码：mysecretpass", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("password: \"SuperSecretPass\"", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("密码: xKmPqRvLnWtY", SensitiveDataCategory.ApiKeyOrToken)]
    [InlineData("密码: mypasslO", SensitiveDataCategory.ApiKeyOrToken)]
    public void Detect_ReviewerRegressions_SwallowChineseModifierAndExplicitPureLetter_DetectsAccurately(
        string text,
        SensitiveDataCategory expectedCategory)
    {
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(10, 10, 420, 22));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.True(plan.HasSensitiveData, $"Expected sensitive detection for '{text}'.");
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(expectedCategory));
        PixelRect region = Assert.Single(plan.Regions);
        Assert.True(region.Left > StandardSelection.Left + 10, $"Expected prefix/key to remain unmasked for '{text}'.");
    }

    [Fact]
    public void Detect_SplitEmailLocalPrecededByTimestampOrLeadingDigit_NormalizesAndCoversExactEmailBounds()
    {
        // "11:30 138 12345678@163.com" 与 "1 138 12345678@163.com" 均不得因前置数字吞词导致漏归一化
        OcrLine timestampEmail = new(
            "11:30 138 12345678@163.com",
            [
                new OcrWord("11:30", new PixelRect(10, 20, 45, 20)),
                new OcrWord("138", new PixelRect(62, 20, 30, 20)),
                new OcrWord("12345678@163.com", new PixelRect(96, 20, 160, 20))
            ],
            new PixelRect(10, 20, 246, 20));

        OcrLine leadingDigitEmail = new(
            "1 138 12345678@163.com",
            [
                new OcrWord("1", new PixelRect(10, 60, 10, 20)),
                new OcrWord("138", new PixelRect(26, 60, 30, 20)),
                new OcrWord("12345678@163.com", new PixelRect(60, 60, 160, 20))
            ],
            new PixelRect(10, 60, 210, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [timestampEmail, leadingDigitEmail]),
            StandardSelection,
            ZeroPadOptions);

        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(2, plan.GetCategoryCount(SensitiveDataCategory.Email));
        Assert.Equal(2, plan.Regions.Count);
        Assert.Equal(new PixelRect(StandardSelection.Left + 62, StandardSelection.Top + 20, 194, 20), plan.Regions[0]);
        Assert.Equal(new PixelRect(StandardSelection.Left + 26, StandardSelection.Top + 60, 194, 20), plan.Regions[1]);
    }

    private static OcrRecognitionResult SingleWordResult(string text, PixelRect bounds)
    {
        OcrLine line = new(text, [new OcrWord(text, bounds)], bounds);
        return OcrRecognitionResult.Success("zh-Hans-CN", [line]);
    }
}
