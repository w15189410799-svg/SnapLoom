using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using Xunit;

namespace ScreenshotApp.Core.Tests.History;

public sealed class HistoryPreferencesAndFilterTests
{
    [Fact]
    public void HistoryPreferences_DefaultsAndLegacyConfigJson_AreBackwardCompatible()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"snaploom_hist_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string legacyConfigPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(legacyConfigPath, """
                {
                  "schemaVersion": 1,
                  "idleDestroyTimeoutSeconds": 300
                }
                """);

            JsonAppConfigStore store = new(legacyConfigPath);
            AppConfigLoadResult result = store.Load();

            Assert.True(result.LoadedFromDisk);
            Assert.False(result.RecoveredFromCorruption);
            Assert.True(result.Config.History.Enabled);
            Assert.Equal(100, result.Config.History.MaxItems);
            Assert.Equal(150, result.Config.History.MaxTotalMegabytes);
            Assert.True(result.Config.History.SkipSensitiveWindows);
            Assert.Empty(result.Config.History.ExcludedProcessNames);
            Assert.False(result.Config.History.HasShownFirstCaptureNotice);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HistoryPreferences_Normalize_ClampsLimitsAndSanitizesExcludedProcessNames()
    {
        HistoryPreferences rawLow = new()
        {
            Enabled = true,
            MaxItems = 5,
            MaxTotalMegabytes = 10,
            SkipSensitiveWindows = true,
            ExcludedProcessNames =
            [
                @"C:\Program Files\MyApp\SecretApp.exe",
                "secretapp.exe",
                "  /usr/local/bin/CustomTool.exe\u200B\r\n ",
                "\"QuotedApp.exe\"",
                "..",
                "   "
            ],
            HasShownFirstCaptureNotice = true
        };

        HistoryPreferences normalizedLow = rawLow.Normalize();
        Assert.Equal(20, normalizedLow.MaxItems);
        Assert.Equal(50, normalizedLow.MaxTotalMegabytes);
        Assert.Equal(50L * 1024L * 1024L, normalizedLow.GetMaxTotalBytes());
        Assert.Equal(["SecretApp.exe", "CustomTool.exe", "QuotedApp.exe"], normalizedLow.ExcludedProcessNames);
        Assert.True(normalizedLow.HasShownFirstCaptureNotice);

        HistoryPreferences normalizedHigh = new HistoryPreferences
        {
            MaxItems = 999,
            MaxTotalMegabytes = 5000
        }.Normalize();

        Assert.Equal(500, normalizedHigh.MaxItems);
        Assert.Equal(1000, normalizedHigh.MaxTotalMegabytes);

        // 值语义相等性校验（含大小写无关的进程列表比较）
        HistoryPreferences equivalent = normalizedLow with
        {
            ExcludedProcessNames = ["SECRETAPP.EXE", "customtool.exe", "quotedapp.exe"]
        };
        Assert.Equal(normalizedLow, equivalent);
        Assert.Equal(normalizedLow.GetHashCode(), equivalent.GetHashCode());
    }

    [Theory]
    [InlineData("1Password.exe")]
    [InlineData("1password.exe")]
    [InlineData(@"C:\Program Files\Bitwarden\Bitwarden.exe")]
    [InlineData("KeePass.exe")]
    [InlineData("KeePassXC.exe")]
    [InlineData("Enpass.exe")]
    [InlineData("RoboForm.exe")]
    [InlineData("robotaskbaricon.exe")]
    [InlineData("ProtonPass.exe")]
    [InlineData("NordPass.exe")]
    [InlineData("Dashlane.exe")]
    [InlineData("LastPass.exe")]
    [InlineData("KeeWeb.exe")]
    [InlineData("CredentialUIBroker.exe")]
    [InlineData("Consent.exe")]
    [InlineData("LockApp.exe")]
    public void PrivacyFilter_SkipsAllDefaultSensitiveProcesses(string processName)
    {
        HistoryPrivacyDecision decision = HistoryPrivacyFilter.Evaluate("Main Window", processName);

        Assert.True(decision.ShouldSkip);
        Assert.Equal(HistoryPrivacySkipReason.SensitiveProcess, decision.Reason);
        Assert.False(string.IsNullOrWhiteSpace(decision.ReasonSummary));
    }

    [Theory]
    [InlineData("msedge.exe", "New Tab - [InPrivate] - Microsoft\u200B Edge\uFEFF\r\n")]
    [InlineData("msedge.exe", "新建 InPrivate 窗口 - Microsoft\u200B Edge")]
    [InlineData("firefox.exe", "Mozilla Firefox (Private Browsing)")]
    [InlineData("firefox.exe", "隐私浏览 - Mozilla Firefox")]
    [InlineData("firefox.exe", "隱私瀏覽 - Mozilla Firefox")]
    [InlineData("chrome.exe", "New Incognito Tab - Google Chrome")]
    [InlineData("chrome.exe", "无痕式标签页 - Google Chrome")]
    [InlineData("chrome.exe", "無痕式分頁 - Google Chrome")]
    [InlineData("brave.exe", "New Private Window - Brave")]
    [InlineData("opera.exe", "隐私窗口 - Opera")]
    [InlineData("vivaldi.exe", "Private Window - Vivaldi")]
    [InlineData("Arc.exe", "Incognito - Arc")]
    public void PrivacyFilter_SkipsSupportedBrowserPrivateWindowsAndStripsZeroWidthChars(
        string browserProcess,
        string rawTitle)
    {
        HistoryPrivacyDecision decision = HistoryPrivacyFilter.Evaluate(rawTitle, browserProcess);

        Assert.True(decision.ShouldSkip);
        Assert.Equal(HistoryPrivacySkipReason.PrivateBrowserWindow, decision.Reason);
        Assert.DoesNotContain('\u200B', decision.SanitizedWindowTitle);
        Assert.DoesNotContain('\uFEFF', decision.SanitizedWindowTitle);
        Assert.DoesNotContain('\r', decision.SanitizedWindowTitle);
        Assert.DoesNotContain('\n', decision.SanitizedWindowTitle);
    }

    [Theory]
    [InlineData("Code.exe", "InPrivate-design.md - Visual Studio Code")]
    [InlineData("notepad.exe", "How Incognito and 1Password work.txt - Notepad")]
    [InlineData("WINWORD.EXE", "隐私浏览架构说明.docx - Word")]
    [InlineData("msedge.exe", "GitHub - SnapLoom - Microsoft\u200B Edge")]
    [InlineData(null, "InPrivate architecture notes.md")]
    public void PrivacyFilter_DoesNotFalsePositiveNormalDocumentsOrRegularBrowserTabs(
        string? processName,
        string rawTitle)
    {
        HistoryPrivacyDecision decision = HistoryPrivacyFilter.Evaluate(rawTitle, processName);

        Assert.False(decision.ShouldSkip);
        Assert.Equal(HistoryPrivacySkipReason.None, decision.Reason);
        Assert.DoesNotContain('\u200B', decision.SanitizedWindowTitle);
    }

    [Theory]
    [InlineData("New Tab - [InPrivate] - Microsoft\u200B Edge", HistoryPrivacySkipReason.PrivateBrowserWindow)]
    [InlineData("Mozilla Firefox (Private Browsing)", HistoryPrivacySkipReason.PrivateBrowserWindow)]
    [InlineData("Windows 安全中心", HistoryPrivacySkipReason.SensitiveWindowTitleFallback)]
    [InlineData("Vault - KeePassXC", HistoryPrivacySkipReason.SensitiveWindowTitleFallback)]
    public void PrivacyFilter_WhenProcessNameUnavailable_FallsBackToHighConfidenceTitles(
        string rawTitle,
        HistoryPrivacySkipReason expectedReason)
    {
        HistoryPrivacyDecision decision = HistoryPrivacyFilter.Evaluate(rawTitle, rawProcessName: null);

        Assert.True(decision.ShouldSkip);
        Assert.Equal(expectedReason, decision.Reason);
    }

    [Fact]
    public void PrivacyFilter_RespectsCustomExcludedProcessesAndSkipSensitiveToggle()
    {
        HistoryPreferences prefs = new()
        {
            SkipSensitiveWindows = false,
            ExcludedProcessNames = [@"C:\Tools\MyBankClient.exe"]
        };

        HistoryPrivacyDecision customDecision = HistoryPrivacyFilter.Evaluate("Account", "mybankclient.exe", prefs);
        Assert.True(customDecision.ShouldSkip);
        Assert.Equal(HistoryPrivacySkipReason.UserExcludedProcess, customDecision.Reason);

        HistoryPrivacyDecision builtInBypassed = HistoryPrivacyFilter.Evaluate("Vault", "1Password.exe", prefs);
        Assert.False(builtInBypassed.ShouldSkip);

        HistoryPrivacyDecision incognitoBypassed = HistoryPrivacyFilter.Evaluate("InPrivate - Microsoft Edge", "msedge.exe", prefs);
        Assert.False(incognitoBypassed.ShouldSkip);
    }
}
