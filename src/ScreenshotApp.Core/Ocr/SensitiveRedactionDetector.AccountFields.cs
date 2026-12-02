using System.Globalization;
using System.Text.RegularExpressions;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 可选「账号与运维字段（严格模式）」脱敏规则（仅当 DetectAccountAndServerFields == true 时启用，默认关闭）：
/// - 带显式前缀或宽两列标签的 账号/账户/用户名/登录名/QQ/QQ号/Username/Account（严格保键打值）；
/// - 带显式前缀或宽两列标签的 SSH 端口/SSH端口/Port 合法端口号（1..65535，且具明确 SSH/端口语境）；
/// - 私钥文件路径（*.pem / *.ppk / id_rsa / id_ed25519 等，自动排除 *.pub 公钥与公共 CA 证书名）。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private static readonly string[] BlacklistedAccountKeyAffixes =
    [
        "安全", "设置", "状态", "类型", "权限", "余额", "等级", "有效期", "绑定", "注册", "找回", "切换"
    ];

    private static readonly HashSet<string> BlacklistedEnglishAccountTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "type", "status", "state", "role", "balance", "tier", "level", "setting", "settings",
        "security", "policy", "rule", "rules", "hint", "label", "title", "error", "msg", "message"
    };

    private static readonly HashSet<string> PublicCertificateFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cacert.pem", "ca-bundle.pem", "ca-certificates.pem", "root-ca.pem", "fullchain.pem", "chain.pem"
    };

    private static readonly HashSet<string> KnownSystemAccountNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "root", "admin", "administrator", "ubuntu", "debian", "centos", "alpine", "fedora",
        "oracle", "postgres", "mysql", "redis", "nginx"
    };

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{0,4})?(?:账号|账户|用户名|登录名)|(?:[\u4E00-\u9FFF]{1,4}|(?<![A-Za-z0-9_-]))(?:QQ号|QQ(?![A-Za-z0-9_-])))[""'\u201D\u2019]?\s*[:\uFF1A=]\s*(?<quote>[""'\u201C\u2018]?)(?<value>[^\s""'`,;)}\]&\uFF0C\u3002\uFF1B\uFF09\u3011\u300D\u300B\u201D\u2019]{2,64})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ExplicitChineseAccountRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])(?<key>(?:[A-Za-z0-9_-]{1,16}[ _-])?(?:username|user[ _-]?name|account|login[ _-]?name))[""']?\s*[:\uFF1A=]\s*(?<quote>[""'\u201C\u2018]?)(?<value>[^\s""'`,;)}\]&\uFF0C\u3002\uFF1B\uFF09\u3011\u300D\u300B\u201D\u2019]{2,64})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ExplicitEnglishAccountRegex();

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{0,4})?(?:账号|账户|用户名|登录名)|(?:[\u4E00-\u9FFF]{1,4}|(?<![A-Za-z0-9_-]))(?:QQ号|QQ(?![A-Za-z0-9_-])))[ \t\u3000]{1,4}(?<quote>[""'\u201C\u2018]?)(?![:\uFF1A=])(?<value>[A-Za-z0-9][A-Za-z0-9._@+\-]{2,63})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex LooseChineseAccountRegex();

    [GeneratedRegex(
        @"(?:^|[ \t\u3000]{2,})[ \t]*(?<key>(?:[A-Za-z0-9_-]{1,16}[ _-])?(?:username|user[ _-]?name|account|login[ _-]?name))[ \t\u3000]{1,4}(?<quote>[""'\u201C\u2018]?)(?![:\uFF1A=])(?<value>[A-Za-z0-9][A-Za-z0-9._@+\-]{2,63})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex LooseEnglishAccountRegex();

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{0,4})?(?:账号|账户)|(?:[\u4E00-\u9FFF]{1,4}|(?<![A-Za-z0-9_-]))QQ号)(?<value>\d{5,15}|[A-Za-z][A-Za-z0-9._@+\-]{3,31})(?![A-Za-z0-9._@+\-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex TightChineseAccountRegex();

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{1,4}|(?<![A-Za-z0-9_-]))QQ)(?<value>\d{5,15})(?![0-9A-Za-z._@+\-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex TightQqDigitAccountRegex();

    [GeneratedRegex(
        @"^(?:(?:[A-Za-z0-9_-]{1,12}[ ]?)?[\u4E00-\u9FFF]{0,4})?(?:账号|账户|用户名|登录名|QQ号|QQ)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex StandaloneChineseAccountLabelRegex();

    [GeneratedRegex(
        @"^(?:[A-Za-z0-9_-]{1,16}[ _-])?(?:username|user[ _-]?name|account|login[ _-]?name|login)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex StandaloneEnglishAccountLabelRegex();

    [GeneratedRegex(
        @"(?:(?<![A-Za-z0-9_-])(?<key>ssh[ _-]?(?:端口|port))|(?:(?<key>(?:远程|登录|连接|服务器|管理)?端口)))\s*[:\uFF1A=]?\s*(?<port>\d{1,5})(?![0-9A-Za-z.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ExplicitSshOrChinesePortRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])(?<key>port)(?:\s*[:\uFF1A=]\s*|[ \t\u3000]{1,4})(?<port>\d{1,5})(?![0-9A-Za-z.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex BareEnglishPortRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9])ssh\b[^\r\n]{0,40}\s-p\s+(?<port>\d{1,5})(?![0-9A-Za-z.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex SshCommandPortRegex();

    [GeneratedRegex(
        @"^(?:ssh[ _-]?(?:端口|port)|(?:远程|登录|连接|服务器|管理)?端口)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex StandaloneExplicitPortLabelRegex();

    [GeneratedRegex(
        @"(?:ssh|sftp|scp|vps|服务器|主机|端口|私钥|用户名|ip\s*地址|\.(?:pem|ppk)\b|\bid_(?:rsa|ed25519|ecdsa|dsa)\b|\b(?:root|ubuntu|debian|centos|host|hostname)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ServerOrSshContextRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_\\/.~-])(?<path>(?:[A-Za-z]:\\|~[/\\]|\.{1,2}[/\\]|[/\\])?(?:[A-Za-z0-9._-]+[/\\])*(?:[A-Za-z0-9._-]+\.(?:pem|ppk)|id_(?:rsa|ed25519|ecdsa|dsa)(?:[._-][A-Za-z0-9-]+)?))(?![A-Za-z0-9_.-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex PrivateKeyFilePathRegex();

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{0,4})?(?:私钥文件名|私钥文件|私钥名|密钥文件名))[""'\u201D\u2019]?(?:\s*[:\uFF1A=]\s*|[ \t\u3000]{1,4})(?<quote>[""'\u201C\u2018]?)(?![:\uFF1A=])(?<value>[^\s""'`,;)}\]&\uFF0C\u3002\uFF1B\uFF09\u3011\u300D\u300B\u201D\u2019]{2,128})",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex InlinePrivateKeyFileNameRegex();

    [GeneratedRegex(
        @"^(?:(?:[A-Za-z0-9_-]{1,12}[ ]?)?[\u4E00-\u9FFF]{0,4})?(?:私钥文件名|私钥文件|私钥名|密钥文件名)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex StandalonePrivateKeyFileNameLabelRegex();

    internal static void CollectAccountAndServerFieldMatches(
        IReadOnlyList<ReconstructedLine> lines,
        List<SensitiveSpanMatch>[] rawMatchesPerLine)
    {
        if (lines.Count == 0)
        {
            return;
        }

        bool hasServerOrSshContext = HasServerOrSshContext(lines);

        for (int i = 0; i < lines.Count; i++)
        {
            string rawLine = lines[i].RawText;
            List<SensitiveSpanMatch> lineMatches = rawMatchesPerLine[i];

            CollectInlineAccountMatches(ExplicitChineseAccountRegex(), rawLine, lineMatches);
            CollectInlineAccountMatches(ExplicitEnglishAccountRegex(), rawLine, lineMatches);
            CollectInlineAccountMatches(LooseChineseAccountRegex(), rawLine, lineMatches);
            CollectInlineAccountMatches(
                LooseEnglishAccountRegex(),
                rawLine,
                lineMatches,
                requireHighConfidenceLooseEnglishValue: true);
            CollectInlineAccountMatches(TightChineseAccountRegex(), rawLine, lineMatches);
            CollectInlineAccountMatches(TightQqDigitAccountRegex(), rawLine, lineMatches);

            CollectInlinePortMatches(rawLine, hasServerOrSshContext, lineMatches);
            CollectPrivateKeyPathMatches(rawLine, lineMatches);
            CollectInlinePrivateKeyFileNameMatches(rawLine, lineMatches);
        }

        CollectSameRowTableAccountAndPortMatches(lines, hasServerOrSshContext, rawMatchesPerLine);
    }

    private static void CollectInlineAccountMatches(
        Regex regex,
        string rawLine,
        List<SensitiveSpanMatch> lineMatches,
        bool requireHighConfidenceLooseEnglishValue = false)
    {
        foreach (Match match in regex.Matches(rawLine))
        {
            Group valGroup = match.Groups["value"];
            if (!valGroup.Success)
            {
                continue;
            }

            string key = match.Groups["key"].Value;
            bool isQuoted = match.Groups["quote"].Success && match.Groups["quote"].Length > 0;
            string rawVal = valGroup.Value;

            int length = rawVal.Length;
            if (!isQuoted)
            {
                while (length > 0 && IsTrailingDelimiter(rawVal[length - 1]))
                {
                    length--;
                }
            }

            if (length < 2)
            {
                continue;
            }

            int start = valGroup.Index;
            int end = start + length;
            if (OverlapsExistingSpan(lineMatches, start, end))
            {
                continue;
            }

            string value = length == rawVal.Length ? rawVal : rawVal[..length];
            if (IsValidAccountFieldValue(key, value, isQuoted) &&
                (!requireHighConfidenceLooseEnglishValue || isQuoted || IsHighConfidenceLooseEnglishAccountValue(value)))
            {
                lineMatches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.AccountOrServerField,
                    start,
                    end));
            }
        }
    }

    private static void CollectInlinePortMatches(
        string rawLine,
        bool hasServerOrSshContext,
        List<SensitiveSpanMatch> lineMatches)
    {
        CollectPortRegexMatches(ExplicitSshOrChinesePortRegex(), rawLine, lineMatches);
        CollectPortRegexMatches(SshCommandPortRegex(), rawLine, lineMatches);

        if (hasServerOrSshContext)
        {
            CollectPortRegexMatches(BareEnglishPortRegex(), rawLine, lineMatches);
        }
    }

    private static void CollectPortRegexMatches(
        Regex regex,
        string rawLine,
        List<SensitiveSpanMatch> lineMatches)
    {
        foreach (Match match in regex.Matches(rawLine))
        {
            Group portGroup = match.Groups["port"];
            if (!portGroup.Success || !TryParseValidPort(portGroup.Value))
            {
                continue;
            }

            int start = portGroup.Index;
            int end = start + portGroup.Length;
            if (!OverlapsExistingSpan(lineMatches, start, end))
            {
                lineMatches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.AccountOrServerField,
                    start,
                    end));
            }
        }
    }

    private static void CollectPrivateKeyPathMatches(
        string rawLine,
        List<SensitiveSpanMatch> lineMatches)
    {
        foreach (Match match in PrivateKeyFilePathRegex().Matches(rawLine))
        {
            Group pathGroup = match.Groups["path"];
            if (!pathGroup.Success)
            {
                continue;
            }

            string path = pathGroup.Value;
            if (!IsValidPrivateKeyPath(rawLine, pathGroup.Index, path))
            {
                continue;
            }

            int start = pathGroup.Index;
            int end = start + pathGroup.Length;
            if (!OverlapsExistingSpan(lineMatches, start, end))
            {
                lineMatches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.AccountOrServerField,
                    start,
                    end));
            }
        }
    }

    private static void CollectInlinePrivateKeyFileNameMatches(
        string rawLine,
        List<SensitiveSpanMatch> lineMatches)
    {
        foreach (Match match in InlinePrivateKeyFileNameRegex().Matches(rawLine))
        {
            Group valGroup = match.Groups["value"];
            if (!valGroup.Success)
            {
                continue;
            }

            bool isQuoted = match.Groups["quote"].Success && match.Groups["quote"].Length > 0;
            string rawVal = valGroup.Value;
            int length = rawVal.Length;
            if (!isQuoted)
            {
                while (length > 0 && IsTrailingDelimiter(rawVal[length - 1]))
                {
                    length--;
                }
            }

            if (length < 2)
            {
                continue;
            }

            int start = valGroup.Index;
            int end = start + length;
            if (OverlapsExistingSpan(lineMatches, start, end))
            {
                continue;
            }

            string value = length == rawVal.Length ? rawVal : rawVal[..length];
            if (IsValidPrivateKeyFileNameValue(value, isQuoted))
            {
                lineMatches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.AccountOrServerField,
                    start,
                    end));
            }
        }
    }

    private static void CollectSameRowTableAccountAndPortMatches(
        IReadOnlyList<ReconstructedLine> lines,
        bool hasServerOrSshContext,
        List<SensitiveSpanMatch>[] rawMatchesPerLine)
    {
        List<TableColumnCell> allCells = ExtractTableColumnCells(lines);
        if (allCells.Count < 2)
        {
            return;
        }

        for (int i = 0; i < allCells.Count; i++)
        {
            TableColumnCell labelCell = allCells[i];
            string trimmedLabel = TrimLabelPunctuation(labelCell.RawText);
            if (string.IsNullOrWhiteSpace(trimmedLabel))
            {
                continue;
            }

            bool isPrivateKeyFileLabel = StandalonePrivateKeyFileNameLabelRegex().IsMatch(trimmedLabel);
            bool isAccountLabel = !isPrivateKeyFileLabel && IsStandaloneAccountLabel(trimmedLabel, hasServerOrSshContext);
            bool isPortLabel = !isPrivateKeyFileLabel && !isAccountLabel && IsStandalonePortLabel(trimmedLabel, hasServerOrSshContext);
            if (!isPrivateKeyFileLabel && !isAccountLabel && !isPortLabel)
            {
                continue;
            }

            TableColumnCell? rightCell = FindImmediateRightCell(allCells, i);
            if (rightCell is null)
            {
                continue;
            }

            TableColumnCell valueCell = rightCell.Value;
            int minLength = isPortLabel ? 1 : 2;
            if (!TryExtractTableValueToken(
                    valueCell.RawText,
                    minLength,
                    out int relStart,
                    out int relEnd,
                    out bool isQuoted))
            {
                continue;
            }

            int rawStart = valueCell.RawStart + relStart;
            int rawEnd = valueCell.RawStart + relEnd;
            if (OverlapsExistingSpan(rawMatchesPerLine[valueCell.LineIndex], rawStart, rawEnd))
            {
                continue;
            }

            string candidateValue = valueCell.RawText[relStart..relEnd];
            bool accepted = isPrivateKeyFileLabel
                ? IsValidPrivateKeyFileNameValue(candidateValue, isQuoted)
                : isPortLabel
                    ? TryParseValidPort(candidateValue)
                    : IsValidAccountFieldValue(trimmedLabel, candidateValue, isQuoted);

            if (accepted)
            {
                rawMatchesPerLine[valueCell.LineIndex].Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.AccountOrServerField,
                    rawStart,
                    rawEnd));
            }
        }
    }

    private static bool IsStandaloneAccountLabel(string trimmedLabel, bool hasServerOrSshContext)
    {
        if (IsBlacklistedAccountKey(trimmedLabel))
        {
            return false;
        }

        if (hasServerOrSshContext && trimmedLabel.Equals("用户", StringComparison.Ordinal))
        {
            return true;
        }

        return StandaloneChineseAccountLabelRegex().IsMatch(trimmedLabel) ||
               StandaloneEnglishAccountLabelRegex().IsMatch(trimmedLabel);
    }

    private static bool IsValidPrivateKeyFileNameValue(string value, bool isQuoted)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 2)
        {
            return false;
        }

        if (IsObviousPlaceholder(value) ||
            IsCodeTypeOrTemplate(value, isQuoted) ||
            TableTrailingUiActionTokens.Contains(value) ||
            CountCjkCharacters(value) >= 2 ||
            IsVersionDateOrColorValue(value) ||
            (!isQuoted && LooksLikeFunctionCall(value)))
        {
            return false;
        }

        if (!isQuoted && value[^1] is ':' or '\uFF1A' or '=')
        {
            return false;
        }

        if (value.Contains("://", StringComparison.Ordinal) ||
            value.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int lastSlash = value.LastIndexOfAny(['/', '\\']);
        string fileName = lastSlash >= 0 ? value[(lastSlash + 1)..] : value;
        return fileName.Length >= 2 && !PublicCertificateFileNames.Contains(fileName);
    }

    private static bool IsStandalonePortLabel(string trimmedLabel, bool hasServerOrSshContext)
    {
        if (StandaloneExplicitPortLabelRegex().IsMatch(trimmedLabel))
        {
            return true;
        }

        return hasServerOrSshContext &&
               trimmedLabel.Equals("port", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidAccountFieldValue(string key, string value, bool isQuoted)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 2)
        {
            return false;
        }

        if (IsBlacklistedAccountKey(key) ||
            IsObviousPlaceholder(value) ||
            IsCodeTypeOrTemplate(value, isQuoted) ||
            TableTrailingUiActionTokens.Contains(value))
        {
            return false;
        }

        if (!isQuoted && value[^1] is ':' or '\uFF1A' or '=')
        {
            return false;
        }

        if (CountCjkCharacters(value) >= 2 ||
            IsVersionDateOrColorValue(value) ||
            LooksLikeCodePathOrUrl(value) ||
            (!isQuoted && LooksLikeFunctionCall(value)))
        {
            return false;
        }

        return true;
    }

    private static bool IsHighConfidenceLooseEnglishAccountValue(string value)
    {
        if (KnownSystemAccountNames.Contains(value))
        {
            return true;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsAsciiDigit(c) || c is '_' or '-' or '.' or '@')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBlacklistedAccountKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || IsBlacklistedKeyName(key))
        {
            return true;
        }

        for (int i = 0; i < BlacklistedAccountKeyAffixes.Length; i++)
        {
            if (key.Contains(BlacklistedAccountKeyAffixes[i], StringComparison.Ordinal))
            {
                return true;
            }
        }

        int tokenStart = -1;
        for (int i = 0; i <= key.Length; i++)
        {
            bool atEnd = i == key.Length;
            bool isWordChar = !atEnd && char.IsAsciiLetter(key[i]);
            if (!isWordChar)
            {
                if (tokenStart >= 0)
                {
                    string token = key[tokenStart..i];
                    if (BlacklistedEnglishAccountTokens.Contains(token))
                    {
                        return true;
                    }

                    tokenStart = -1;
                }
            }
            else if (tokenStart < 0)
            {
                tokenStart = i;
            }
        }

        return false;
    }

    private static bool TryParseValidPort(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 5 || text[0] == '0')
        {
            return false;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int port) &&
               port is >= 1 and <= 65535;
    }

    private static bool IsValidPrivateKeyPath(string rawLine, int matchIndex, string path)
    {
        if (path.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (PrecededByUrlScheme(rawLine, matchIndex))
        {
            return false;
        }

        int lastSlash = path.LastIndexOfAny(['/', '\\']);
        string fileName = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
        return !PublicCertificateFileNames.Contains(fileName);
    }

    private static bool PrecededByUrlScheme(string rawLine, int matchIndex)
    {
        int tokenStart = matchIndex;
        while (tokenStart > 0 && !char.IsWhiteSpace(rawLine[tokenStart - 1]))
        {
            tokenStart--;
        }

        return rawLine.AsSpan(tokenStart, matchIndex - tokenStart).Contains("://".AsSpan(), StringComparison.Ordinal);
    }

    private static bool HasServerOrSshContext(IReadOnlyList<ReconstructedLine> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            if (ServerOrSshContextRegex().IsMatch(lines[i].RawText))
            {
                return true;
            }
        }

        return false;
    }
}
