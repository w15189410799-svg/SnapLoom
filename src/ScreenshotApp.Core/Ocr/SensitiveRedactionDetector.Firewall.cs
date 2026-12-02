using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// Gitleaks 级 5 层反误报白名单防火墙（纯 Core，零外部依赖）：
/// - L1 纯字母一票否决（无高危厂商前缀、无数字且非超高熵 H >= 4.2 的纯字母/标识符放行）；
/// - L2 代码词法保护（驼峰/帕斯卡命名、全大写常量、普通代码/API 路径放行）；
/// - L3 中文自然句保护（候选值含 >= 2 个汉字放行）；
/// - L4 词缀与占位黑名单（键名按词法切分拦截 hint/placeholder/length/len/min/max/policy/rule/regex/error/msg/label/title/version/endpoint/url/public_key/primary_key/foreign_key/PublicKeyToken 等）；
/// - L5 版本号 / 日期 / 色值排重（v3.0.1-beta / 2026-11-28 / #1E1E1E）。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private static readonly HashSet<string> BlacklistedKeyTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "hint", "placeholder", "length", "len", "min", "max",
        "policy", "rule", "rules", "regex", "regexp",
        "error", "msg", "message", "label", "title",
        "version", "endpoint", "url"
    };

    private static readonly string[] BlacklistedCompactKeyPatterns =
    [
        "publickeytoken",
        "publickey",
        "primarykey",
        "foreignkey"
    ];

    private static readonly string[] ChineseCredentialKeywords =
    [
        "密码", "口令", "密钥", "秘钥"
    ];

    private static readonly string[] BlacklistedChineseKeyAffixes =
    [
        "规则", "长度", "提示", "策略", "错误", "标题", "标签",
        "说明", "格式", "正则", "版本", "地址", "链接", "占位"
    ];

    private static readonly HashSet<string> SafeTechnicalTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "sha1", "sha256", "sha512", "md5", "utf8", "utf-8",
        "base64", "oauth2", "http2", "tls1.2", "tls1.3"
    };

    [GeneratedRegex(
        @"^(?:[a-z]{2,}|[A-Z][a-z]{2,})(?:[A-Z][a-z]{2,})+$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex CamelOrPascalIdentifierRegex();

    [GeneratedRegex(
        @"^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ScreamingSnakeConstantRegex();

    [GeneratedRegex(
        @"^[A-Za-z_][A-Za-z_]*(?:\.[A-Za-z_][A-Za-z_]*)+$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex DottedCodeMemberAccessRegex();

    [GeneratedRegex(
        @"^(?:\.\.?|~)?(?:/[A-Za-z0-9._-]+)+/?$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex PosixCodePathRegex();

    [GeneratedRegex(
        @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+\.[A-Za-z]{1,6}$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex RelativeCodeFilePathRegex();

    [GeneratedRegex(
        @"^[vV]?\d+\.\d+(?:\.\d+){0,2}(?:[-+][A-Za-z0-9.-]+)?$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex SemVerValueRegex();

    [GeneratedRegex(
        @"^(?:19|20)\d{2}[-/.](?:0?[1-9]|1[0-2])[-/.](?:0?[1-9]|[12]\d|3[01])(?:[T_ ]\d{2}:\d{2}(?::\d{2})?(?:Z|[+-]\d{2}:?\d{2})?)?$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex IsoDateValueRegex();

    [GeneratedRegex(
        @"^#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{4}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex HexColorValueRegex();

    internal static bool PassesFiveLayerAntiFalsePositiveFirewall(
        string key,
        string value,
        bool isQuoted,
        bool hasExplicitSeparator)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        // L4: 键名词缀与值占位黑名单
        if (IsBlacklistedKeyName(key) ||
            IsObviousPlaceholder(value) ||
            IsCodeTypeOrTemplate(value, isQuoted) ||
            SafeTechnicalTokens.Contains(value))
        {
            return false;
        }

        // L3: 中文自然句保护（候选值含 >= 2 个汉字直接放行）
        if (CountCjkCharacters(value) >= 2)
        {
            return false;
        }

        // L5: 版本号 / 日期 / 色值排重
        if (IsVersionDateOrColorValue(value))
        {
            return false;
        }

        // L2: 代码词法保护（代码/URL 路径恒拦；驼峰/帕斯卡/全大写常量仅拦截未加引号标识符）
        if (LooksLikeCodePathOrUrl(value) ||
            (!isQuoted && IsCodeLexicalIdentifier(value)))
        {
            return false;
        }

        // L1: 纯字母一票否决（无显式高危厂商前缀、不含数字且 H < 4.2；
        // 仅约束无显式分隔符或非引号英文赋值，避免误杀显式 `密码：...` 与带引号真实密码字面量）
        bool isChineseKey = CountCjkCharacters(key) > 0;
        bool enforcePureLetterEntropyVeto = !hasExplicitSeparator || (!isQuoted && !isChineseKey);
        if (enforcePureLetterEntropyVeto &&
            !HasKnownHighRiskVendorPrefix(value) &&
            IsPureLettersOrIdentifier(value) &&
            ComputeShannonEntropy(value) < PureLetterHighEntropyOverride)
        {
            return false;
        }

        return true;
    }

    internal static bool IsBlacklistedKeyName(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (HasBlacklistedChineseKeyAffix(key))
        {
            return true;
        }

        StringBuilder compact = new(key.Length);
        for (int i = 0; i < key.Length; i++)
        {
            char c = key[i];
            if (char.IsAsciiLetterOrDigit(c))
            {
                compact.Append(char.ToLowerInvariant(c));
            }
        }

        string compactKey = compact.ToString();
        for (int i = 0; i < BlacklistedCompactKeyPatterns.Length; i++)
        {
            if (compactKey.Contains(BlacklistedCompactKeyPatterns[i], StringComparison.Ordinal))
            {
                return true;
            }
        }

        // 按非字母数字及驼峰/帕斯卡边界切分键名，避免 "admin" 误中 "min"
        int tokenStart = -1;
        for (int i = 0; i <= key.Length; i++)
        {
            bool atEnd = i == key.Length;
            char c = atEnd ? '\0' : key[i];
            bool isWordChar = !atEnd && char.IsAsciiLetterOrDigit(c);

            if (!isWordChar)
            {
                if (tokenStart >= 0)
                {
                    if (IsBlacklistedToken(key.AsSpan(tokenStart, i - tokenStart)))
                    {
                        return true;
                    }

                    tokenStart = -1;
                }

                continue;
            }

            if (tokenStart < 0)
            {
                tokenStart = i;
                continue;
            }

            char prev = key[i - 1];
            bool lowerToUpper = char.IsAsciiLetterLower(prev) && char.IsAsciiLetterUpper(c);
            bool acronymBoundary = char.IsAsciiLetterUpper(prev) &&
                                   char.IsAsciiLetterUpper(c) &&
                                   i + 1 < key.Length &&
                                   char.IsAsciiLetterLower(key[i + 1]);

            if (lowerToUpper || acronymBoundary)
            {
                if (IsBlacklistedToken(key.AsSpan(tokenStart, i - tokenStart)))
                {
                    return true;
                }

                tokenStart = i;
            }
        }

        return false;
    }

    internal static bool IsVersionDateOrColorValue(string value)
    {
        return SemVerValueRegex().IsMatch(value) ||
               IsoDateValueRegex().IsMatch(value) ||
               HexColorValueRegex().IsMatch(value);
    }

    internal static bool IsCodeLexicalIdentifier(string value)
    {
        if (CamelOrPascalIdentifierRegex().IsMatch(value) ||
            DottedCodeMemberAccessRegex().IsMatch(value))
        {
            return true;
        }

        return ScreamingSnakeConstantRegex().IsMatch(value) && !HasLongNumericSegment(value);
    }

    internal static bool LooksLikeCodePathOrUrl(string value)
    {
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\')
        {
            return true;
        }

        return PosixCodePathRegex().IsMatch(value) || RelativeCodeFilePathRegex().IsMatch(value);
    }

    private static bool HasBlacklistedChineseKeyAffix(string key)
    {
        int lastKeywordEnd = -1;
        for (int i = 0; i < ChineseCredentialKeywords.Length; i++)
        {
            int idx = key.LastIndexOf(ChineseCredentialKeywords[i], StringComparison.Ordinal);
            if (idx >= 0)
            {
                int end = idx + ChineseCredentialKeywords[i].Length;
                if (end > lastKeywordEnd)
                {
                    lastKeywordEnd = end;
                }
            }
        }

        // 仅拦截出现在凭据词之后的黑名单词缀（如 "密码规则"/"密码提示"），避免误杀 "分享链接密码"/"旧版本密码"/"邮箱地址密码"
        ReadOnlySpan<char> scope = lastKeywordEnd >= 0
            ? key.AsSpan(lastKeywordEnd)
            : key.AsSpan();
        if (scope.IsEmpty)
        {
            return false;
        }

        for (int i = 0; i < BlacklistedChineseKeyAffixes.Length; i++)
        {
            if (scope.Contains(BlacklistedChineseKeyAffixes[i].AsSpan(), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsPureLettersOrIdentifier(string value)
    {
        bool hasLetter = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsAsciiLetter(c))
            {
                hasLetter = true;
            }
            else if (c is not ('_' or '-'))
            {
                return false;
            }
        }

        return hasLetter;
    }

    private static bool HasKnownHighRiskVendorPrefix(string value)
    {
        return value.StartsWith("sk-", StringComparison.Ordinal) ||
               value.StartsWith("sk_live_", StringComparison.Ordinal) ||
               value.StartsWith("rk_live_", StringComparison.Ordinal) ||
               value.StartsWith("ghp_", StringComparison.Ordinal) ||
               value.StartsWith("gho_", StringComparison.Ordinal) ||
               value.StartsWith("ghu_", StringComparison.Ordinal) ||
               value.StartsWith("ghs_", StringComparison.Ordinal) ||
               value.StartsWith("ghr_", StringComparison.Ordinal) ||
               value.StartsWith("github_pat_", StringComparison.Ordinal) ||
               value.StartsWith("glpat-", StringComparison.Ordinal) ||
               value.StartsWith("AKIA", StringComparison.Ordinal) ||
               value.StartsWith("ASIA", StringComparison.Ordinal) ||
               value.StartsWith("AIza", StringComparison.Ordinal) ||
               value.StartsWith("LTAI", StringComparison.Ordinal) ||
               value.StartsWith("AKID", StringComparison.Ordinal) ||
               value.StartsWith("xox", StringComparison.Ordinal) ||
               value.StartsWith("hf_", StringComparison.Ordinal) ||
               value.StartsWith("eyJ", StringComparison.Ordinal);
    }

    private static bool IsBlacklistedToken(ReadOnlySpan<char> token)
    {
        return token.Length > 0 && BlacklistedKeyTokens.Contains(token.ToString());
    }

    private static int CountCjkCharacters(string value)
    {
        int count = 0;
        for (int i = 0; i < value.Length; i++)
        {
            if (OcrTextFormatter.IsCjkCharacter(value[i]))
            {
                count++;
            }
        }

        return count;
    }

    private static bool HasLongNumericSegment(string value)
    {
        int consecutiveDigits = 0;
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsAsciiDigit(value[i]))
            {
                consecutiveDigits++;
                if (consecutiveDigits >= 4)
                {
                    return true;
                }
            }
            else
            {
                consecutiveDigits = 0;
            }
        }

        return false;
    }
}
