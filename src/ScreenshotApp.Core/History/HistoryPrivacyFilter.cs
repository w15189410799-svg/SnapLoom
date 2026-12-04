using System.Text;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.Core.History;

public enum HistoryPrivacySkipReason
{
    None,
    SensitiveProcess,
    UserExcludedProcess,
    PrivateBrowserWindow,
    SensitiveWindowTitleFallback
}

/// <summary>
/// 隐私过滤结构化判定结果（含净化后的标题/进程名与跳过原因摘要，便于单测与诊断）。
/// </summary>
public sealed record HistoryPrivacyDecision(
    bool ShouldSkip,
    HistoryPrivacySkipReason Reason,
    string? ReasonSummary,
    string SanitizedWindowTitle,
    string NormalizedProcessName)
{
    public static HistoryPrivacyDecision Allow(string sanitizedTitle, string normalizedProcess) =>
        new(false, HistoryPrivacySkipReason.None, null, sanitizedTitle, normalizedProcess);

    public static HistoryPrivacyDecision Skip(
        HistoryPrivacySkipReason reason,
        string reasonSummary,
        string sanitizedTitle,
        string normalizedProcess) =>
        new(true, reason, reasonSummary, sanitizedTitle, normalizedProcess);
}

/// <summary>
/// 本地截屏历史隐私过滤器：
/// - 剥离 Edge \u200B 零宽空格、\uFEFF 与控制字符；
/// - 精确匹配默认敏感进程黑名单与用户自定义排除进程；
/// - 仅在进程名命中主流浏览器白名单时触发无痕标题匹配（防误杀普通文档）；
/// - 当无权限获取进程名（null/空）时，按高置信品牌后缀/系统凭据标题平滑回退。
/// </summary>
public static class HistoryPrivacyFilter
{
    public const int MaxWindowTitleLength = 256;
    public const int MaxOcrTextLength = 4000;

    public static readonly IReadOnlySet<string> DefaultSensitiveProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "1Password.exe",
        "Bitwarden.exe",
        "KeePass.exe",
        "KeePassXC.exe",
        "Enpass.exe",
        "RoboForm.exe",
        "robotaskbaricon.exe",
        "ProtonPass.exe",
        "NordPass.exe",
        "Dashlane.exe",
        "LastPass.exe",
        "KeeWeb.exe",
        "CredentialUIBroker.exe",
        "Consent.exe",
        "LockApp.exe"
    };

    public static readonly IReadOnlySet<string> SupportedBrowserProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "msedge.exe",
        "firefox.exe",
        "chrome.exe",
        "brave.exe",
        "Arc.exe",
        "opera.exe",
        "vivaldi.exe"
    };

    private static readonly string[] PrivateBrowserTitleKeywords =
    [
        "InPrivate",
        "Private Browsing",
        "隐私浏览",
        "隱私瀏覽",
        "New Incognito",
        "无痕式标签页",
        "無痕式分頁",
        "Private Window",
        "隐私窗口",
        "Incognito"
    ];

    private static readonly string[] FullBrowserBrandMarkers =
    [
        "Microsoft Edge",
        "Mozilla Firefox",
        "Google Chrome"
    ];

    private static readonly string[] SuffixBrowserBrandMarkers =
    [
        "Brave",
        "Vivaldi",
        "Opera",
        "Arc"
    ];

    private static readonly string[] FallbackSensitiveAppTitles =
    [
        "Windows 安全中心",
        "Windows Security",
        "用户帐户控制",
        "User Account Control",
        "1Password",
        "Bitwarden",
        "KeePass",
        "KeePassXC",
        "Enpass",
        "Proton Pass",
        "NordPass",
        "Dashlane",
        "LastPass",
        "KeeWeb",
        "RoboForm"
    ];

    public static string SanitizeWindowTitle(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return string.Empty;
        }

        StringBuilder sb = new(Math.Min(rawTitle.Length, MaxWindowTitleLength + 16));
        for (int i = 0; i < rawTitle.Length; i++)
        {
            char c = rawTitle[i];
            if (char.IsControl(c) || c == '\u200B' || c == '\uFEFF')
            {
                continue;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        return CustomActionConfig.TruncateCodeUnitsSafe(cleaned, MaxWindowTitleLength);
    }

    public static string SanitizeOcrText(string? rawText, int maxLength = MaxOcrTextLength)
    {
        if (string.IsNullOrWhiteSpace(rawText) || maxLength <= 0)
        {
            return string.Empty;
        }

        StringBuilder sb = new(Math.Min(rawText.Length, maxLength + 16));
        for (int i = 0; i < rawText.Length; i++)
        {
            char c = rawText[i];
            if (c == '\u200B' || c == '\uFEFF' || c == '\0')
            {
                continue;
            }

            if (c == '\r')
            {
                if (i + 1 < rawText.Length && rawText[i + 1] == '\n')
                {
                    i++;
                }

                sb.Append('\n');
                continue;
            }

            if (c != '\n' && c != '\t' && char.IsControl(c))
            {
                continue;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        return CustomActionConfig.TruncateCodeUnitsSafe(cleaned, maxLength);
    }

    public static HistoryPrivacyDecision Evaluate(
        string? rawWindowTitle,
        string? rawProcessName,
        HistoryPreferences? preferences = null)
    {
        HistoryPreferences effectivePrefs = (preferences ?? new HistoryPreferences()).Normalize();
        string sanitizedTitle = SanitizeWindowTitle(rawWindowTitle);
        string normalizedProcess = HistoryPreferences.NormalizeProcessFileName(rawProcessName);

        // 用户显式配置的自定义排除进程始终生效，不受默认启发式总开关影响。
        if (!string.IsNullOrEmpty(normalizedProcess) && IsUserExcludedProcess(normalizedProcess, effectivePrefs.ExcludedProcessNames))
        {
            return HistoryPrivacyDecision.Skip(
                HistoryPrivacySkipReason.UserExcludedProcess,
                $"Matched user excluded process: {normalizedProcess}",
                sanitizedTitle,
                normalizedProcess);
        }

        if (!effectivePrefs.SkipSensitiveWindows)
        {
            return HistoryPrivacyDecision.Allow(sanitizedTitle, normalizedProcess);
        }

        if (!string.IsNullOrEmpty(normalizedProcess))
        {
            if (DefaultSensitiveProcessNames.Contains(normalizedProcess))
            {
                return HistoryPrivacyDecision.Skip(
                    HistoryPrivacySkipReason.SensitiveProcess,
                    $"Matched sensitive process: {normalizedProcess}",
                    sanitizedTitle,
                    normalizedProcess);
            }

            if (SupportedBrowserProcessNames.Contains(normalizedProcess) &&
                TryMatchPrivateBrowserKeyword(sanitizedTitle, out string? keyword))
            {
                return HistoryPrivacyDecision.Skip(
                    HistoryPrivacySkipReason.PrivateBrowserWindow,
                    $"Matched private browser title keyword '{keyword}' for {normalizedProcess}",
                    sanitizedTitle,
                    normalizedProcess);
            }

            return HistoryPrivacyDecision.Allow(sanitizedTitle, normalizedProcess);
        }

        // 无权限读取进程名（如高权限/受保护窗口）时，仅对高置信品牌无痕窗或系统凭据窗标题平滑回退。
        if (!string.IsNullOrEmpty(sanitizedTitle))
        {
            if (ContainsBrowserBrand(sanitizedTitle) && TryMatchPrivateBrowserKeyword(sanitizedTitle, out string? keyword))
            {
                return HistoryPrivacyDecision.Skip(
                    HistoryPrivacySkipReason.PrivateBrowserWindow,
                    $"Fallback matched branded private browser title keyword '{keyword}'",
                    sanitizedTitle,
                    normalizedProcess);
            }

            if (TryMatchFallbackSensitiveTitle(sanitizedTitle, out string? sensitiveTitle))
            {
                return HistoryPrivacyDecision.Skip(
                    HistoryPrivacySkipReason.SensitiveWindowTitleFallback,
                    $"Fallback matched sensitive window title '{sensitiveTitle}'",
                    sanitizedTitle,
                    normalizedProcess);
            }
        }

        return HistoryPrivacyDecision.Allow(sanitizedTitle, normalizedProcess);
    }

    private static bool IsUserExcludedProcess(string normalizedProcess, IReadOnlyList<string>? excludedList)
    {
        if (excludedList is null || excludedList.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < excludedList.Count; i++)
        {
            if (string.Equals(normalizedProcess, excludedList[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMatchPrivateBrowserKeyword(string sanitizedTitle, out string? matchedKeyword)
    {
        matchedKeyword = null;
        if (string.IsNullOrEmpty(sanitizedTitle))
        {
            return false;
        }

        for (int i = 0; i < PrivateBrowserTitleKeywords.Length; i++)
        {
            string keyword = PrivateBrowserTitleKeywords[i];
            if (sanitizedTitle.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                matchedKeyword = keyword;
                return true;
            }
        }

        return false;
    }

    private static bool ContainsBrowserBrand(string sanitizedTitle)
    {
        for (int i = 0; i < FullBrowserBrandMarkers.Length; i++)
        {
            if (sanitizedTitle.Contains(FullBrowserBrandMarkers[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        for (int i = 0; i < SuffixBrowserBrandMarkers.Length; i++)
        {
            string marker = SuffixBrowserBrandMarkers[i];
            if (sanitizedTitle.EndsWith(" - " + marker, StringComparison.OrdinalIgnoreCase) ||
                sanitizedTitle.EndsWith(" — " + marker, StringComparison.OrdinalIgnoreCase) ||
                sanitizedTitle.StartsWith(marker + " ", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMatchFallbackSensitiveTitle(string sanitizedTitle, out string? matchedTitle)
    {
        matchedTitle = null;
        for (int i = 0; i < FallbackSensitiveAppTitles.Length; i++)
        {
            string marker = FallbackSensitiveAppTitles[i];
            if (string.Equals(sanitizedTitle, marker, StringComparison.OrdinalIgnoreCase) ||
                sanitizedTitle.EndsWith(" - " + marker, StringComparison.OrdinalIgnoreCase) ||
                sanitizedTitle.EndsWith(" — " + marker, StringComparison.OrdinalIgnoreCase))
            {
                matchedTitle = marker;
                return true;
            }
        }

        return false;
    }
}
