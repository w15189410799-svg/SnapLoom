using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class SensitiveRedactionDetectorTests
{
    private static readonly PixelRect StandardSelection = new(100, 50, 800, 600);

    private static readonly SensitiveRedactionOptions ZeroPadOptions = new()
    {
        HorizontalPaddingPixels = 0,
        VerticalPaddingPixels = 0,
        MergeGapPixels = 4
    };

    [Theory]
    [InlineData("sk-proj-", "abc123def456ghi789")]
    [InlineData("sk-ant-", "api03-abc123def456ghi789")]
    [InlineData("sk-", "1234567890abcdef1234")]
    [InlineData("sk_live_", "51Nx9876543210abcdef")]
    [InlineData("rk_live_", "51Nx9876543210abcdef")]
    [InlineData("ghp_", "1234567890abcdef1234567890abcdef1234")]
    [InlineData("github_pat_", "11ABCDEFG_0123456789abcdef")]
    [InlineData("glpat-", "1234567890abcdefghij")]
    [InlineData("AKIA", "IOSFODNN7EXAMPLE")]
    [InlineData("ASIA", "IOSFODNN7EXAMPLE")]
    [InlineData("AIza", "SyD-1234567890abcdefghij12345")]
    [InlineData("xoxb-", "123456789012-123456789012-aBcDeFgHiJkL")]
    [InlineData("hf_", "aBcDeFgHiJkLmNoPqRsTuVwXyZ123456")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.", "eyJzdWIiOiIxMjM0NTY3ODkwIn0.SflKxwRJSMeKKF2QT4fwpMeJf36")]
    public void Detect_VendorKeysAndJwt_DetectsAsApiKeyOrToken(string prefix, string suffix)
    {
        string secret = prefix + suffix;
        OcrRecognitionResult ocr = SingleWordResult(secret, new PixelRect(20, 20, 320, 24));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.True(plan.HasSensitiveData);
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Single(plan.Regions);
    }

    [Theory]
    [InlineData("Authorization: Bearer mySuperSecretToken_998877")]
    [InlineData("api_key = prod_key_8877665544")]
    [InlineData("apikey: my_secret_987654321")]
    [InlineData("AWS_ACCESS_KEY=my_access_val_9988")]
    [InlineData("secret_key: \"s3cr3t_v@lue_2026\"")]
    [InlineData("\"client_secret\": \"cs_prod_9988776655\"")]
    [InlineData("DB_PASSWORD=MyP@ssw0rd!23")]
    [InlineData("passwd: superSecretPass9")]
    [InlineData("pwd=myDbPass1234")]
    [InlineData("token: tok_real_99887766")]
    [InlineData("secret=my_app_secret_2026")]
    [InlineData("postgres://admin:SuperSecret99@db.prod.com:5432/app")]
    public void Detect_AuthHeadersKeyValuesAndConnStrings_PreservesKeyAndMasksOnlyValue(string lineText)
    {
        OcrRecognitionResult ocr = SingleWordResult(lineText, new PixelRect(10, 20, 400, 24));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.True(plan.HasSensitiveData);
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(0, plan.GetCategoryCount(SensitiveDataCategory.Email));

        PixelRect region = Assert.Single(plan.Regions);
        int wordLeftInDesktop = StandardSelection.Left + 10;
        Assert.True(region.Left > wordLeftInDesktop, $"Expected key prefix to remain unmasked for '{lineText}', got region {region}.");
    }

    [Theory]
    [InlineData("api_key=your_api_key")]
    [InlineData("api_key=xxx")]
    [InlineData("password=********")]
    [InlineData("secret=placeholder")]
    [InlineData("token=null")]
    [InlineData("secret=true")]
    [InlineData("password=false")]
    [InlineData("API_KEY=${OPENAI_API_KEY}")]
    [InlineData("password=<your_password>")]
    [InlineData("sk-proj-" + "xxxxxxxxxxxx")]
    [InlineData("password: string")]
    [InlineData("token: CancellationToken")]
    [InlineData("api_key = process.env.API_KEY")]
    [InlineData("max_token: 4096")]
    [InlineData("@Override")]
    [InlineData("@path/to/component.ts")]
    [InlineData("logo@2x.png")]
    [InlineData("user@localhost")]
    [InlineData("timestamp 1712345678901")]
    [InlineData("order 138123456789")]
    [InlineData("serial 999-138-1234-5678")]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("255.255.255.0")]
    [InlineData("999.1.1.1")]
    [InlineData("v1.2.3.4")]
    [InlineData("V1.2.3.4")]
    [InlineData("version 1.2.3.4")]
    [InlineData("app_version=1.2.3.4")]
    [InlineData("snowflake 184930294857392014")]
    [InlineData("badcheck 110105194912310029")]
    [InlineData("baddate 11010519900230002X")]
    [InlineData("badprov 99010519491231002X")]
    public void Detect_FalsePositivesAndPlaceholders_ProduceEmptyPlan(string text)
    {
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(10, 10, 300, 24));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection);

        Assert.False(plan.HasSensitiveData, $"Unexpected redaction for safe text: '{text}'.");
        Assert.Equal(0, plan.TotalMatches);
        Assert.Empty(plan.Regions);
    }

    [Theory]
    [InlineData("user@company.com", SensitiveDataCategory.Email)]
    [InlineData("alice.smith+dev@sub.example.co.uk", SensitiveDataCategory.Email)]
    [InlineData("13812345678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("138-1234-5678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("138 1234 5678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("+86 13812345678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("+86-138-1234-5678", SensitiveDataCategory.PhoneNumber)]
    [InlineData("192.168.1.10", SensitiveDataCategory.IpAddress)]
    [InlineData("http://10.0.12.34:8080/api", SensitiveDataCategory.IpAddress)]
    [InlineData("11010519491231002X", SensitiveDataCategory.IdCard)]
    [InlineData("11010519491231002x", SensitiveDataCategory.IdCard)]
    [InlineData("110101199003077758", SensitiveDataCategory.IdCard)]
    public void Detect_EmailPhoneIpAndIdCard_DetectsExpectedCategory(string text, SensitiveDataCategory expected)
    {
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(15, 15, 280, 24));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.True(plan.HasSensitiveData);
        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(expected));
        Assert.Single(plan.Regions);
    }

    [Fact]
    public void Detect_CrossOcrWordPunctuationSplits_ReconstructsAndUnionsBounds()
    {
        OcrLine emailLine = new(
            "user @ company . com",
            [
                new OcrWord("user", new PixelRect(10, 10, 40, 20)),
                new OcrWord("@", new PixelRect(52, 10, 14, 20)),
                new OcrWord("company", new PixelRect(68, 10, 70, 20)),
                new OcrWord(".", new PixelRect(140, 24, 6, 6)),
                new OcrWord("com", new PixelRect(148, 10, 32, 20))
            ],
            new PixelRect(10, 10, 170, 20));

        OcrLine keyLine = new(
            "sk - proj - abcd1234efgh5678",
            [
                new OcrWord("sk", new PixelRect(10, 50, 20, 20)),
                new OcrWord("-", new PixelRect(32, 58, 8, 4)),
                new OcrWord("proj", new PixelRect(42, 50, 36, 20)),
                new OcrWord("-", new PixelRect(80, 58, 8, 4)),
                new OcrWord("abcd1234efgh5678", new PixelRect(90, 50, 140, 20))
            ],
            new PixelRect(10, 50, 220, 20));

        OcrLine ipLine = new(
            "192 . 168 . 1 . 10",
            [
                new OcrWord("192", new PixelRect(10, 90, 28, 20)),
                new OcrWord(".", new PixelRect(40, 104, 4, 4)),
                new OcrWord("168", new PixelRect(46, 90, 28, 20)),
                new OcrWord(".", new PixelRect(76, 104, 4, 4)),
                new OcrWord("1", new PixelRect(82, 90, 10, 20)),
                new OcrWord(".", new PixelRect(94, 104, 4, 4)),
                new OcrWord("10", new PixelRect(100, 90, 20, 20))
            ],
            new PixelRect(10, 90, 110, 20));

        OcrRecognitionResult ocr = OcrRecognitionResult.Success("en-US", [emailLine, keyLine, ipLine]);
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.Equal(3, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.Email));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.IpAddress));
        Assert.Equal(3, plan.Regions.Count);

        Assert.Equal(new PixelRect(110, 60, 170, 20), plan.Regions[0]);
        Assert.Equal(new PixelRect(110, 100, 220, 20), plan.Regions[1]);
        Assert.Equal(new PixelRect(110, 140, 110, 20), plan.Regions[2]);
    }

    [Fact]
    public void Detect_SingleWordKeyValue_ProportionallySlicesOnlyValueSegment()
    {
        // "API_KEY=" (8 chars) + synthetic vendor key (20 chars) = 28 chars, width = 280px -> 10px/char
        OcrRecognitionResult ocr = SingleWordResult(
            "API_KEY=" + "sk-proj-" + "abcd1234efgh",
            new PixelRect(10, 20, 280, 24));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.Equal(1, plan.TotalMatches);
        PixelRect region = Assert.Single(plan.Regions);
        Assert.Equal(new PixelRect(100 + 10 + 80, 50 + 20, 200, 24), region);
    }

    [Fact]
    public void Detect_NegativeMonitorOffsetClampingAndSameLineMerge_BehavesAccurately()
    {
        PixelRect negativeMonitorSelection = new(-1920, -400, 400, 120);
        OcrLine sameLineTwoSecrets = new(
            "192.168.1.10 13812345678",
            [
                new OcrWord("192.168.1.10", new PixelRect(0, 1, 100, 20)),
                new OcrWord("13812345678", new PixelRect(102, 1, 110, 20))
            ],
            new PixelRect(0, 1, 212, 20));

        OcrLine secondLine = new(
            "user@company.com",
            [
                new OcrWord("user@company.com", new PixelRect(300, 60, 120, 20))
            ],
            new PixelRect(300, 60, 120, 20));

        OcrRecognitionResult ocr = OcrRecognitionResult.Success("en-US", [sameLineTwoSecrets, secondLine]);
        SensitiveRedactionOptions options = new()
        {
            HorizontalPaddingPixels = 3,
            VerticalPaddingPixels = 2,
            MergeGapPixels = 4
        };

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, negativeMonitorSelection, options);

        Assert.Equal(3, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.IpAddress));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.PhoneNumber));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.Email));

        // First line's two adjacent hits merge into 1 clamped region; second line stays separate & clamped to Right.
        Assert.Equal(2, plan.Regions.Count);
        Assert.Equal(new PixelRect(-1920, -400, 215, 23), plan.Regions[0]);
        Assert.Equal(new PixelRect(-1623, -342, 103, 24), plan.Regions[1]);

        foreach (PixelRect region in plan.Regions)
        {
            Assert.True(region.Left >= negativeMonitorSelection.Left);
            Assert.True(region.Top >= negativeMonitorSelection.Top);
            Assert.True(region.Right <= negativeMonitorSelection.Right);
            Assert.True(region.Bottom <= negativeMonitorSelection.Bottom);
        }
    }

    [Fact]
    public void Detect_CrossCategoryPartialOverlap_PreservesUncoveredTailAndCountsBothCategories()
    {
        // "secret=a+86 13812345678": KeyValue hits "a+86" [7..11), Phone hits "+86 13812345678" [8..23).
        OcrLine line1 = new(
            "secret=a+86 13812345678",
            [
                new OcrWord("secret=a+86", new PixelRect(10, 10, 110, 20)),
                new OcrWord("13812345678", new PixelRect(122, 10, 110, 20))
            ],
            new PixelRect(10, 10, 222, 20));

        SensitiveRedactionPlan plan1 = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("en-US", [line1]),
            StandardSelection,
            ZeroPadOptions);

        Assert.Equal(2, plan1.TotalMatches);
        Assert.Equal(1, plan1.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(1, plan1.GetCategoryCount(SensitiveDataCategory.PhoneNumber));
        PixelRect merged1 = Assert.Single(plan1.Regions);
        Assert.Equal(StandardSelection.Left + 80, merged1.Left);
        Assert.Equal(StandardSelection.Left + 232, merged1.Right);

        // "password=my_138 1234 5678": KeyValue hits "my_138" [9..15), Phone hits "138 1234 5678" [12..25).
        OcrLine line2 = new(
            "password=my_138 1234 5678",
            [
                new OcrWord("password=my_138", new PixelRect(10, 40, 150, 20)),
                new OcrWord("1234", new PixelRect(162, 40, 40, 20)),
                new OcrWord("5678", new PixelRect(204, 40, 40, 20))
            ],
            new PixelRect(10, 40, 234, 20));

        SensitiveRedactionPlan plan2 = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("en-US", [line2]),
            StandardSelection,
            ZeroPadOptions);

        Assert.Equal(2, plan2.TotalMatches);
        Assert.Equal(1, plan2.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(1, plan2.GetCategoryCount(SensitiveDataCategory.PhoneNumber));
        PixelRect merged2 = Assert.Single(plan2.Regions);
        Assert.Equal(StandardSelection.Left + 100, merged2.Left);
        Assert.Equal(StandardSelection.Left + 244, merged2.Right);
    }

    [Theory]
    [InlineData("Contact user@company.com.", SensitiveDataCategory.Email, 240)]
    [InlineData("Server is 192.168.1.10.", SensitiveDataCategory.IpAddress, 220)]
    public void Detect_SentenceEndingPeriod_MatchesEmailAndIpWithoutTrailingPeriod(
        string text,
        SensitiveDataCategory expectedCategory,
        int expectedRightBeforeDot)
    {
        // 10px per char starting at X=0 -> trailing period occupies the last 10px and must remain excluded.
        int wordWidth = text.Length * 10;
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(0, 10, wordWidth, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(expectedCategory));
        PixelRect region = Assert.Single(plan.Regions);
        Assert.Equal(StandardSelection.Left + expectedRightBeforeDot, region.Right);
    }

    [Theory]
    [InlineData("1.2.3.4.5")]
    [InlineData("192.168.1.10.foo")]
    [InlineData("user@company.com.123")]
    public void Detect_DottedMultiSegmentSuffixes_RemainExcluded(string text)
    {
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(10, 10, 260, 20));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection);

        Assert.False(plan.HasSensitiveData);
        Assert.Empty(plan.Regions);
    }

    [Theory]
    [InlineData("LTAI", "5tAbCdEf123456789012", true)]
    [InlineData("LTAI", "1234567890abcdef", true)]
    [InlineData("AKID", "aBcDeFgHiJkLmNoPqRsTuVwXyZ012345", true)]
    [InlineData("AKID", "1234567890abcdef12345678", true)]
    [InlineData("sk-or-v1-", "0123456789abcdef0123456789abcdef", true)]
    [InlineData("LTAI", "short123", false)]
    [InlineData("LTAI", "xxxxxxxxxxxxxxxx", false)]
    [InlineData("AKID", "1234567890short", false)]
    [InlineData("AKID", "aaaaaaaaaaaaaaaaaaaaaaaa", false)]
    [InlineData("sk-or-v1-", "xxxxxxxxxxxxxxxx", false)]
    public void Detect_CloudAndAiVendorPrefixes_DetectsValidAndRejectsShortOrPlaceholder(
        string prefix,
        string suffix,
        bool shouldDetect)
    {
        string text = prefix + suffix;
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(10, 10, 360, 24));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.Equal(shouldDetect, plan.HasSensitiveData);
        if (shouldDetect)
        {
            Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        }
    }

    [Fact]
    public void Detect_UrlQueryStringAccessToken_StopsBeforeAmpersandAndPreservesFollowingParams()
    {
        const string url = "https://oapi.dingtalk.com/robot/send?access_token=abcd1234567890&timestamp=123";
        int wordWidth = url.Length * 10;
        OcrRecognitionResult ocr = SingleWordResult(url, new PixelRect(0, 20, wordWidth, 24));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        PixelRect region = Assert.Single(plan.Regions);

        int tokenStart = url.IndexOf("abcd1234567890", StringComparison.Ordinal);
        int tokenEnd = tokenStart + "abcd1234567890".Length;
        Assert.Equal(StandardSelection.Left + (tokenStart * 10), region.Left);
        Assert.Equal(StandardSelection.Left + (tokenEnd * 10), region.Right);
    }

    [Fact]
    public void Detect_RealDeveloperSamples_JsonCurlInternalIpAndChineseKeyValue_BehaveAccurately()
    {
        // JSON "apiKey": "..."
        const string jsonLine = "\"apiKey\": \"prod_json_key_998877\"";
        SensitiveRedactionPlan jsonPlan = SensitiveRedactionDetector.Detect(
            SingleWordResult(jsonLine, new PixelRect(0, 10, jsonLine.Length * 10, 22)),
            StandardSelection,
            ZeroPadOptions);
        Assert.Equal(1, jsonPlan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        PixelRect jsonRegion = Assert.Single(jsonPlan.Regions);
        int jsonValStart = jsonLine.IndexOf("prod_json_key_998877", StringComparison.Ordinal);
        Assert.Equal(StandardSelection.Left + (jsonValStart * 10), jsonRegion.Left);
        Assert.Equal(StandardSelection.Left + ((jsonValStart + "prod_json_key_998877".Length) * 10), jsonRegion.Right);

        // curl -H "Authorization: Bearer ..."
        const string curlLine = "curl -H \"Authorization: Bearer mySuperSecretToken_998877\"";
        SensitiveRedactionPlan curlPlan = SensitiveRedactionDetector.Detect(
            SingleWordResult(curlLine, new PixelRect(0, 10, curlLine.Length * 10, 22)),
            StandardSelection,
            ZeroPadOptions);
        Assert.Equal(1, curlPlan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        PixelRect curlRegion = Assert.Single(curlPlan.Regions);
        int bearerStart = curlLine.IndexOf("mySuperSecretToken_998877", StringComparison.Ordinal);
        Assert.Equal(StandardSelection.Left + (bearerStart * 10), curlRegion.Left);
        Assert.Equal(StandardSelection.Left + ((bearerStart + "mySuperSecretToken_998877".Length) * 10), curlRegion.Right);

        // 带端口内网 IP 10.20.30.40:8080
        const string ipPort = "10.20.30.40:8080";
        SensitiveRedactionPlan ipPlan = SensitiveRedactionDetector.Detect(
            SingleWordResult(ipPort, new PixelRect(0, 10, ipPort.Length * 10, 22)),
            StandardSelection,
            ZeroPadOptions);
        Assert.Equal(1, ipPlan.GetCategoryCount(SensitiveDataCategory.IpAddress));
        PixelRect ipRegion = Assert.Single(ipPlan.Regions);
        Assert.Equal(StandardSelection.Left, ipRegion.Left);
        Assert.Equal(StandardSelection.Left + ("10.20.30.40".Length * 10), ipRegion.Right);

        // 跨 OcrWord 的中文键名 + 全角冒号（模拟 Windows 中文 OCR 按字分词）
        OcrLine splitChineseLine = new(
            "密 码 ： MyPass#2026",
            [
                new OcrWord("密", new PixelRect(10, 10, 18, 22)),
                new OcrWord("码", new PixelRect(29, 10, 18, 22)),
                new OcrWord("：", new PixelRect(48, 10, 14, 22)),
                new OcrWord("MyPass#2026", new PixelRect(64, 10, 110, 22))
            ],
            new PixelRect(10, 10, 164, 22));
        SensitiveRedactionPlan splitCnPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [splitChineseLine]),
            StandardSelection,
            ZeroPadOptions);
        Assert.Equal(1, splitCnPlan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(new PixelRect(StandardSelection.Left + 64, StandardSelection.Top + 10, 110, 22), Assert.Single(splitCnPlan.Regions));

        // 中文占位词按字拆分同样必须被排除
        OcrLine splitPlaceholderLine = new(
            "密 码 ： 未 设 置",
            [
                new OcrWord("密", new PixelRect(10, 10, 18, 22)),
                new OcrWord("码", new PixelRect(29, 10, 18, 22)),
                new OcrWord("：", new PixelRect(48, 10, 14, 22)),
                new OcrWord("未", new PixelRect(64, 10, 18, 22)),
                new OcrWord("设", new PixelRect(83, 10, 18, 22)),
                new OcrWord("置", new PixelRect(102, 10, 18, 22))
            ],
            new PixelRect(10, 10, 110, 22));
        SensitiveRedactionPlan splitPlaceholderPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans-CN", [splitPlaceholderLine]),
            StandardSelection,
            ZeroPadOptions);
        Assert.False(splitPlaceholderPlan.HasSensitiveData);
    }

    [Theory]
    [InlineData("密码：MyPass#2026", true)]
    [InlineData("数据库密码: DbSecret9988", true)]
    [InlineData("管理员口令=RootPass2026", true)]
    [InlineData("访问密钥：ak_real_998877", true)]
    [InlineData("应用秘钥：sec_val_123456", true)]
    [InlineData("api_key：prod_fullwidth_9988", true)]
    [InlineData("（密码：MyPass1234，请妥善保管）", true)]
    [InlineData("密码：未设置", false)]
    [InlineData("密码：已隐藏", false)]
    [InlineData("密码：无", false)]
    [InlineData("密码：***", false)]
    [InlineData("密码：******", false)]
    [InlineData("口令：暂未设置", false)]
    [InlineData("密钥：点击查看", false)]
    [InlineData("秘钥：请输入密钥", false)]
    public void Detect_ChineseKeysAndFullwidthColon_MasksCredentialsAndSkipsPlaceholders(string text, bool shouldDetect)
    {
        OcrRecognitionResult ocr = SingleWordResult(text, new PixelRect(10, 10, 320, 24));
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, StandardSelection, ZeroPadOptions);

        Assert.Equal(shouldDetect, plan.HasSensitiveData);
        if (shouldDetect)
        {
            Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
            PixelRect region = Assert.Single(plan.Regions);
            Assert.True(region.Left > StandardSelection.Left + 10);
        }
    }

    private static OcrRecognitionResult SingleWordResult(string text, PixelRect bounds)
    {
        OcrLine line = new(text, [new OcrWord(text, bounds)], bounds);
        return OcrRecognitionResult.Success("en-US", [line]);
    }
}
