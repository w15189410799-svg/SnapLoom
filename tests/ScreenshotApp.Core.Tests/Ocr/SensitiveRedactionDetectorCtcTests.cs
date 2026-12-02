using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class SensitiveRedactionDetectorCtcTests
{
    private static readonly PixelRect Selection = new(100, 50, 458, 128);

    private static readonly SensitiveRedactionOptions ZeroPadOptions = new()
    {
        HorizontalPaddingPixels = 0,
        VerticalPaddingPixels = 0,
        MergeGapPixels = 4
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Detect_RapidOcrCtcPerCharWords_WithAndWithoutSpaceWord_MasksExactValuesAndPreservesLabels(
        bool includeExplicitSpaceWord)
    {
        // 模拟 B9-1 RapidOcrNet 真实输出：纯英文行为单词框，含中文行为逐字 CTC 框
        OcrLine titleLine = new(
            "Google",
            [new OcrWord("Google", new PixelRect(20, 12, 72, 24))],
            new PixelRect(20, 12, 72, 24));

        // 第 2 行：邮件 user@gmail.com（模拟 g 与 m 之间 CTC 宽抖动 5px）
        List<OcrWord> emailWords =
        [
            new OcrWord("邮", new PixelRect(20, 48, 18, 24)),
            new OcrWord("件", new PixelRect(40, 48, 18, 24))
        ];
        if (includeExplicitSpaceWord)
        {
            emailWords.Add(new OcrWord(" ", new PixelRect(58, 48, 8, 24)));
        }

        int[] emailXs = [66, 76, 85, 95, 103, 118, 134, 149, 159, 165, 171, 177, 186, 196];
        int[] emailWs = [10, 9, 10, 8, 15, 11, 15, 10, 6, 6, 6, 9, 10, 14];
        string emailChars = "user@gmail.com";
        for (int i = 0; i < emailChars.Length; i++)
        {
            emailWords.Add(new OcrWord(emailChars[i].ToString(), new PixelRect(emailXs[i], 48, emailWs[i], 24)));
        }

        OcrLine emailLine = new("邮件 user@gmail.com", emailWords, new PixelRect(20, 48, 190, 24));

        // 第 3 行：密码 a1b2c3d45（9 位小写字母数字混合无冒号，码与 a 紧贴 0px）
        List<OcrWord> passwordWords =
        [
            new OcrWord("密", new PixelRect(20, 86, 18, 24)),
            new OcrWord("码", new PixelRect(40, 86, 18, 24))
        ];
        if (includeExplicitSpaceWord)
        {
            passwordWords.Add(new OcrWord(" ", new PixelRect(58, 86, 2, 24)));
        }

        string pwdChars = "a1b2c3d45";
        int pwdStartX = includeExplicitSpaceWord ? 60 : 58;
        for (int i = 0; i < pwdChars.Length; i++)
        {
            passwordWords.Add(new OcrWord(pwdChars[i].ToString(), new PixelRect(pwdStartX + (i * 10), 86, 10, 24)));
        }

        OcrLine passwordLine = new(
            "密码 a1b2c3d45",
            passwordWords,
            new PixelRect(20, 86, pwdStartX + (pwdChars.Length * 10) - 20, 24));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [titleLine, emailLine, passwordLine]),
            Selection,
            ZeroPadOptions);

        Assert.True(plan.HasSensitiveData);
        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.Email));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(2, plan.Regions.Count);

        // 邮箱精准覆盖 u(66)..m(210)，绝不覆盖左侧 `邮件` (20..58)
        PixelRect expectedEmailRect = new(Selection.Left + 66, Selection.Top + 48, 210 - 66, 24);
        // 密码精准覆盖 a(pwdStartX)..5(pwdStartX + 90)，绝不覆盖左侧 `密码` (20..58)
        PixelRect expectedPwdRect = new(Selection.Left + pwdStartX, Selection.Top + 86, 90, 24);

        Assert.Equal(expectedEmailRect, plan.Regions[0]);
        Assert.Equal(expectedPwdRect, plan.Regions[1]);
    }

    [Fact]
    public void Detect_CtcPerCharWordsWithEmptyLineText_UsesTightSingleCharGeometryFallback()
    {
        // 第二优先级兜底：line.Text 为空时，单字符 ASCII 紧邻框（gap <= floor(20 * 0.18) = 3）不插空格
        List<OcrWord> emailWords =
        [
            new OcrWord("邮", new PixelRect(10, 20, 18, 20)),
            new OcrWord("件", new PixelRect(29, 20, 18, 20))
        ];
        string email = "user@gmail.com";
        for (int i = 0; i < email.Length; i++)
        {
            emailWords.Add(new OcrWord(email[i].ToString(), new PixelRect(56 + (i * 11), 20, 10, 20)));
        }

        List<OcrWord> pwdWords =
        [
            new OcrWord("密", new PixelRect(10, 56, 18, 20)),
            new OcrWord("码", new PixelRect(29, 56, 18, 20))
        ];
        string pwd = "a1b2c3d45";
        for (int i = 0; i < pwd.Length; i++)
        {
            pwdWords.Add(new OcrWord(pwd[i].ToString(), new PixelRect(56 + (i * 11), 56, 10, 20)));
        }

        OcrLine emailLine = new(string.Empty, emailWords, new PixelRect(10, 20, 200, 20));
        OcrLine pwdLine = new(string.Empty, pwdWords, new PixelRect(10, 56, 145, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [emailLine, pwdLine]),
            Selection,
            ZeroPadOptions);

        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.Email));
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(new PixelRect(Selection.Left + 56, Selection.Top + 20, (email.Length * 11) - 1, 20), plan.Regions[0]);
        Assert.Equal(new PixelRect(Selection.Left + 56, Selection.Top + 56, (pwd.Length * 11) - 1, 20), plan.Regions[1]);
    }

    [Fact]
    public void Detect_FragmentedSameLineCtcOcrLinesAndDroppedColonResync_ReconstructsAccurately()
    {
        // 同行拆成两个 OcrLine（故意乱序输入），合并后 line.Text 对齐应保留词间空格并拼合逐字值
        OcrLine valuePart = new(
            "a1b2c3d45",
            [
                new OcrWord("a", new PixelRect(80, 20, 9, 20)),
                new OcrWord("1", new PixelRect(89, 20, 9, 20)),
                new OcrWord("b", new PixelRect(98, 20, 9, 20)),
                new OcrWord("2", new PixelRect(107, 20, 9, 20)),
                new OcrWord("c", new PixelRect(116, 20, 9, 20)),
                new OcrWord("3", new PixelRect(125, 20, 9, 20)),
                new OcrWord("d", new PixelRect(134, 20, 9, 20)),
                new OcrWord("4", new PixelRect(143, 20, 9, 20)),
                new OcrWord("5", new PixelRect(152, 20, 9, 20))
            ],
            new PixelRect(80, 20, 81, 20));
        OcrLine keyPart = new(
            "密码",
            [
                new OcrWord("密", new PixelRect(16, 20, 18, 20)),
                new OcrWord("码", new PixelRect(35, 20, 18, 20))
            ],
            new PixelRect(16, 20, 37, 20));

        // 显式空格的相邻单字符词在 line.Text 对齐下不得被第二优先级单字几何兜底误粘连
        OcrLine explicitSpacedLine = new(
            "密码 a 1 b 2 c 3 d 4 5",
            [
                new OcrWord("密", new PixelRect(16, 60, 18, 20)),
                new OcrWord("码", new PixelRect(35, 60, 18, 20)),
                new OcrWord("a", new PixelRect(60, 60, 9, 20)),
                new OcrWord("1", new PixelRect(70, 60, 9, 20)),
                new OcrWord("b", new PixelRect(80, 60, 9, 20)),
                new OcrWord("2", new PixelRect(90, 60, 9, 20)),
                new OcrWord("c", new PixelRect(100, 60, 9, 20)),
                new OcrWord("3", new PixelRect(110, 60, 9, 20)),
                new OcrWord("d", new PixelRect(120, 60, 9, 20)),
                new OcrWord("4", new PixelRect(130, 60, 9, 20)),
                new OcrWord("5", new PixelRect(140, 60, 9, 20))
            ],
            new PixelRect(16, 60, 133, 20));
        SensitiveRedactionPlan explicitSpacedPlan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [explicitSpacedLine]),
            Selection,
            ZeroPadOptions);
        Assert.False(explicitSpacedPlan.HasSensitiveData);

        // line.Text 含冒号但冒号词框缺失时，重同步游标仍应准确拼合密码值
        OcrLine droppedColonLine = new(
            "密码: a1b2c3d45",
            [
                new OcrWord("密", new PixelRect(16, 90, 18, 20)),
                new OcrWord("码", new PixelRect(35, 90, 18, 20)),
                new OcrWord("a", new PixelRect(70, 90, 9, 20)),
                new OcrWord("1", new PixelRect(79, 90, 9, 20)),
                new OcrWord("b", new PixelRect(88, 90, 9, 20)),
                new OcrWord("2", new PixelRect(97, 90, 9, 20)),
                new OcrWord("c", new PixelRect(106, 90, 9, 20)),
                new OcrWord("3", new PixelRect(115, 90, 9, 20)),
                new OcrWord("d", new PixelRect(124, 90, 9, 20)),
                new OcrWord("4", new PixelRect(133, 90, 9, 20)),
                new OcrWord("5", new PixelRect(142, 90, 9, 20))
            ],
            new PixelRect(16, 90, 135, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [valuePart, keyPart, droppedColonLine]),
            Selection,
            ZeroPadOptions);

        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(2, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(new PixelRect(Selection.Left + 80, Selection.Top + 20, 81, 20), plan.Regions[0]);
        Assert.Equal(new PixelRect(Selection.Left + 70, Selection.Top + 90, 81, 20), plan.Regions[1]);
    }

    [Fact]
    public void Detect_MissingSpaceInLineTextWithWideInterWordGap_FallsBackToSpaceAndMasksOnlyValue()
    {
        // line.Text 漏空格（"密码a1b2c3d45"），但 `码`(Right=54) 与 `a`(Left=74) 间距 20px > maxConnectorGap(13px) 且 < 1.5*H(30px)
        OcrLine ctcWideGapLine = new(
            "密码a1b2c3d45",
            [
                new OcrWord("密", new PixelRect(16, 20, 18, 20)),
                new OcrWord("码", new PixelRect(36, 20, 18, 20)),
                new OcrWord("a", new PixelRect(74, 20, 9, 20)),
                new OcrWord("1", new PixelRect(83, 20, 9, 20)),
                new OcrWord("b", new PixelRect(92, 20, 9, 20)),
                new OcrWord("2", new PixelRect(101, 20, 9, 20)),
                new OcrWord("c", new PixelRect(110, 20, 9, 20)),
                new OcrWord("3", new PixelRect(119, 20, 9, 20)),
                new OcrWord("d", new PixelRect(128, 20, 9, 20)),
                new OcrWord("4", new PixelRect(137, 20, 9, 20)),
                new OcrWord("5", new PixelRect(146, 20, 9, 20))
            ],
            new PixelRect(16, 20, 139, 20));

        // 词级 OCR 同样漏空格但存在宽间距
        OcrLine wordWideGapLine = new(
            "密码a1b2c3d45",
            [
                new OcrWord("密码", new PixelRect(16, 60, 38, 20)),
                new OcrWord("a1b2c3d45", new PixelRect(74, 60, 81, 20))
            ],
            new PixelRect(16, 60, 139, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [ctcWideGapLine, wordWideGapLine]),
            Selection,
            ZeroPadOptions);

        Assert.Equal(2, plan.TotalMatches);
        Assert.Equal(2, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(new PixelRect(Selection.Left + 74, Selection.Top + 20, 81, 20), plan.Regions[0]);
        Assert.Equal(new PixelRect(Selection.Left + 74, Selection.Top + 60, 81, 20), plan.Regions[1]);
    }

    [Theory]
    [InlineData("密码:a1b2c3d45", "密", "码")]
    [InlineData("密码：a1b2c3d45", "密", "码")]
    [InlineData("pwd=a1b2c3d45", "p", "wd")]
    public void Detect_DroppedExplicitSeparatorWithoutSpacesInLineText_ResyncsAndMasksOnlyValue(
        string lineText,
        string keyPart1,
        string keyPart2)
    {
        // 窄分隔符 `:` / `：` / `=` 词框缺失且无伴随空格时，重同步必须保留键值分隔并仅打码值段
        OcrLine line = new(
            lineText,
            [
                new OcrWord(keyPart1, new PixelRect(16, 20, 18, 20)),
                new OcrWord(keyPart2, new PixelRect(35, 20, 18, 20)),
                new OcrWord("a", new PixelRect(58, 20, 9, 20)),
                new OcrWord("1", new PixelRect(67, 20, 9, 20)),
                new OcrWord("b", new PixelRect(76, 20, 9, 20)),
                new OcrWord("2", new PixelRect(85, 20, 9, 20)),
                new OcrWord("c", new PixelRect(94, 20, 9, 20)),
                new OcrWord("3", new PixelRect(103, 20, 9, 20)),
                new OcrWord("d", new PixelRect(112, 20, 9, 20)),
                new OcrWord("4", new PixelRect(121, 20, 9, 20)),
                new OcrWord("5", new PixelRect(130, 20, 9, 20))
            ],
            new PixelRect(16, 20, 123, 20));

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            OcrRecognitionResult.Success("zh-Hans", [line]),
            Selection,
            ZeroPadOptions);

        Assert.Equal(1, plan.TotalMatches);
        Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
        Assert.Equal(new PixelRect(Selection.Left + 58, Selection.Top + 20, 81, 20), Assert.Single(plan.Regions));
    }
}
