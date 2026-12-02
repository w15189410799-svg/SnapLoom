using System.Text.RegularExpressions;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 敏感信息检测的 5 大高置信规则集（API Key/Token/JWT/保键打值/连接串、邮箱、手机号、IPv4、GB 11643-1999 身份证号）。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private const int RegexTimeoutMs = 250;

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_])(?<prefix>sk-(?:proj|ant|svcacct|or-v1)-|sk-|sk_live_|rk_live_|gh[pousr]_|github_pat_|glpat-|AKIA|ASIA|AIza|LTAI|AKID|xox[baprs]-|hf_)(?<suffix>[A-Za-z0-9_-]+)(?![A-Za-z0-9_-])",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex VendorSecretRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}(?![A-Za-z0-9_-])",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex JwtTokenRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_])Bearer\s+(?<quote>[""']?)(?<value>[A-Za-z0-9._~+/=-]{8,})\k<quote>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex BearerAuthRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])(?<key>(?:[A-Za-z0-9_-]{1,32}[_-])?(?:api[ _-]?key|access[ _-]?key|secret[ _-]?key|client[ _-]?secret|access[ _-]?token|refresh[ _-]?token|auth[ _-]?token|private[ _-]?key|password|passwd|pwd|passcode|pin|token|secret))[""']?\s*[:\uFF1A=]\s*(?<quote>[""'\u201C\u2018]?)(?<value>[^\s""'`,;)}\]&\uFF0C\u3002\uFF1B\uFF09\u3011\u300D\u300B\u201D\u2019]{4,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{0,6})?(?:密码|口令|密钥|秘钥))[""'\u201D\u2019]?\s*[:\uFF1A=]\s*(?<quote>[""'\u201C\u2018]?)(?<value>[^\s""'`,;)}\]&\uFF0C\u3002\uFF1B\uFF09\u3011\u300D\u300B\u201D\u2019]{4,})",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ChineseKeyValueSecretRegex();

    [GeneratedRegex(
        @"://(?<user>[^\s:@/]{0,64}):(?<password>[^\s@/]{2,128})(?<at>@)(?=[A-Za-z0-9.\-\[\]:]+)",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ConnectionStringCredentialRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9._%+-])(?<local>[A-Za-z0-9](?:[A-Za-z0-9._%+-]{0,62}[A-Za-z0-9])?)(?<at>@)(?<domain>(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+(?<tld>[A-Za-z]{2,24}))(?![A-Za-z0-9_-])(?!\.[A-Za-z0-9])",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(
        @"(?<![0-9A-Za-z.])(?<o1>\d{1,3})\.(?<o2>\d{1,3})\.(?<o3>\d{1,3})\.(?<o4>\d{1,3})(?![0-9A-Za-z])(?!\.[0-9A-Za-z])",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex IPv4Regex();

    [GeneratedRegex(
        @"(?:^|[^A-Za-z0-9])(?:v|ver\.?|[A-Za-z0-9_-]*version)\s*[:=]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex VersionPrefixRegex();

    [GeneratedRegex(
        @"(?<![0-9A-Za-z])(?<id>[1-9]\d{5}(?<year>19\d{2}|20\d{2})(?<month>0[1-9]|1[0-2])(?<day>0[1-9]|[12]\d|3[01])\d{3}[0-9Xx])(?![0-9A-Za-z])",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ChinaIdCardRegex();

    internal static List<SensitiveSpanMatch> FindMatchesInLine(
        string normalizedLine,
        SensitiveRedactionOptions options)
    {
        List<SensitiveSpanMatch> matches = [];
        HashSet<int>? uriAtIndices = null;

        foreach (Match connMatch in ConnectionStringCredentialRegex().Matches(normalizedLine))
        {
            uriAtIndices ??= [];
            uriAtIndices.Add(connMatch.Groups["at"].Index);

            if (!options.DetectApiKeyOrToken)
            {
                continue;
            }

            Group passGroup = connMatch.Groups["password"];
            if (passGroup.Success &&
                !IsObviousPlaceholder(passGroup.Value) &&
                !IsCodeTypeOrTemplate(passGroup.Value, isQuoted: false))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    passGroup.Index,
                    passGroup.Index + passGroup.Length));
            }
        }

        if (options.DetectApiKeyOrToken)
        {
            CollectApiKeyAndTokenMatches(normalizedLine, matches);
        }

        if (options.DetectEmail)
        {
            CollectEmailMatches(normalizedLine, uriAtIndices, matches);
        }

        if (options.DetectIdCard)
        {
            CollectIdCardMatches(normalizedLine, matches);
        }

        if (options.DetectPhoneNumber)
        {
            CollectTolerantPhoneMatches(normalizedLine, matches);
        }

        if (options.DetectIpAddress)
        {
            CollectIpAddressMatches(normalizedLine, matches);
        }

        return matches;
    }

    private static void CollectApiKeyAndTokenMatches(string line, List<SensitiveSpanMatch> matches)
    {
        foreach (Match match in VendorSecretRegex().Matches(line))
        {
            string prefix = match.Groups["prefix"].Value;
            string suffix = match.Groups["suffix"].Value;
            if (IsValidVendorSecret(prefix, suffix))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    match.Index,
                    match.Index + match.Length));
            }
        }

        foreach (Match match in JwtTokenRegex().Matches(line))
        {
            if (!IsObviousPlaceholder(match.Value))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    match.Index,
                    match.Index + match.Length));
            }
        }

        foreach (Match match in BearerAuthRegex().Matches(line))
        {
            Group valGroup = match.Groups["value"];
            if (valGroup.Success &&
                !IsObviousPlaceholder(valGroup.Value) &&
                !IsCodeTypeOrTemplate(valGroup.Value, match.Groups["quote"].Length > 0))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    valGroup.Index,
                    valGroup.Index + valGroup.Length));
            }
        }

        CollectKeyValueMatchesCore(KeyValueSecretRegex(), line, hasExplicitSeparator: true, matches);
        CollectKeyValueMatchesCore(ChineseKeyValueSecretRegex(), line, hasExplicitSeparator: true, matches);
        CollectLooseSeparatorKeyValueMatches(line, matches);
    }

    internal static void CollectKeyValueMatchesCore(
        Regex regex,
        string line,
        bool hasExplicitSeparator,
        List<SensitiveSpanMatch> matches)
    {
        int minLen = hasExplicitSeparator ? 4 : ShortCredentialMinLength;
        int searchIndex = 0;

        while (searchIndex < line.Length)
        {
            Match match = regex.Match(line, searchIndex);
            if (!match.Success)
            {
                break;
            }

            Group valGroup = match.Groups["value"];
            if (!valGroup.Success)
            {
                searchIndex = Math.Max(searchIndex + 1, match.Index + 1);
                continue;
            }

            bool isQuoted = match.Groups["quote"].Length > 0;
            string key = match.Groups["key"].Value;
            string rawVal = valGroup.Value;

            // 无冒号模式下，若候选值以 : / ： / = 结尾（如 "Password SHA256: ..."），属后续键值标签而非凭据值，回退至 valGroup.Index 重试
            if (!hasExplicitSeparator &&
                !isQuoted &&
                rawVal.Length > 0 &&
                rawVal[^1] is ':' or '\uFF1A' or '=')
            {
                searchIndex = Math.Max(searchIndex + 1, valGroup.Index);
                continue;
            }

            int length = rawVal.Length;
            if (!isQuoted)
            {
                while (length > 0 && rawVal[length - 1] == '.')
                {
                    length--;
                }
            }

            if (length < minLen)
            {
                searchIndex = Math.Max(searchIndex + 1, valGroup.Index);
                continue;
            }

            string effectiveVal = length == rawVal.Length ? rawVal : rawVal[..length];
            if (!IsKeyValueFalsePositive(key, effectiveVal, isQuoted) &&
                PassesFiveLayerAntiFalsePositiveFirewall(key, effectiveVal, isQuoted, hasExplicitSeparator) &&
                MeetsContextCredentialEntropyGate(effectiveVal, hasExplicitSeparator))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    valGroup.Index,
                    valGroup.Index + length));
                searchIndex = Math.Max(searchIndex + 1, valGroup.Index + length);
            }
            else
            {
                searchIndex = Math.Max(searchIndex + 1, valGroup.Index);
            }
        }
    }

    private static void CollectEmailMatches(
        string line,
        HashSet<int>? uriAtIndices,
        List<SensitiveSpanMatch> matches)
    {
        foreach (Match match in EmailRegex().Matches(line))
        {
            if (uriAtIndices is not null && uriAtIndices.Contains(match.Groups["at"].Index))
            {
                continue;
            }

            string local = match.Groups["local"].Value;
            string domain = match.Groups["domain"].Value;
            string tld = match.Groups["tld"].Value;

            if (IsValidEmailCandidate(local, domain, tld))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.Email,
                    match.Index,
                    match.Index + match.Length));
            }
        }
    }

    private static void CollectIpAddressMatches(string line, List<SensitiveSpanMatch> matches)
    {
        foreach (Match match in IPv4Regex().Matches(line))
        {
            if (!TryParseStrictOctet(match.Groups["o1"].Value, out byte o1) ||
                !TryParseStrictOctet(match.Groups["o2"].Value, out byte o2) ||
                !TryParseStrictOctet(match.Groups["o3"].Value, out byte o3) ||
                !TryParseStrictOctet(match.Groups["o4"].Value, out byte o4))
            {
                continue;
            }

            if (IsExcludedIpAddress(o1, o2, o3, o4))
            {
                continue;
            }

            if (match.Index > 0 && VersionPrefixRegex().IsMatch(line[..match.Index]))
            {
                continue;
            }

            matches.Add(new SensitiveSpanMatch(
                SensitiveDataCategory.IpAddress,
                match.Index,
                match.Index + match.Length));
        }
    }

    private static void CollectIdCardMatches(string line, List<SensitiveSpanMatch> matches)
    {
        foreach (Match match in ChinaIdCardRegex().Matches(line))
        {
            if (IsValidChinaIdCard(match.Groups["id"].Value))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.IdCard,
                    match.Index,
                    match.Index + match.Length));
            }
        }
    }
}
