using System.Text.RegularExpressions;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 运维/服务器/密码面板上下文下的双列表格右列高熵随机密码安全兜底（纯 Core，不污染密码关键字词表）：
/// - 仅在页面明确存在 SSH / VPS / 登录详细信息 / 密码等上下文时触发；
/// - 仅针对独立双列表格的右列单 Token（非中文、长度 >= 10、同时含大写+小写+数字、香农熵 H >= 3.2、
///   字符类别切换次数 >= 4），并严格排除驼峰版本标识符、十六进制哈希、主机名、版本号、路径与占位符。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private const int FallbackTablePasswordMinLength = 10;
    private const int FallbackTablePasswordMaxLength = 64;
    private const double FallbackTablePasswordMinEntropy = 3.2;
    private const int FallbackTablePasswordMinClassTransitions = 4;

    [GeneratedRegex(
        @"(?:登录详细信息|连接信息|服务器信息|主机信息|root\s*密码|ssh|sftp|vps|服务器|主机名|主\s*ip|ip\s*地址|公网\s*ip|密码|口令|密钥|秘钥|(?<![A-Za-z0-9])(?:password|passwd|login\s+details|server\s+info|hostname|ipv4)(?![A-Za-z0-9]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ServerOpsOrPasswordPanelContextRegex();

    [GeneratedRegex(
        @"(?:主机名|主机|镜像|系统|版本|内核|架构|地域|区域|实例|型号|规格|状态|时间|日期|哈希|摘要|路径|目录|文件名|私钥|用户名|账号|账户|端口|(?<![A-Za-z0-9])(?:hostname|host|image|os|version|kernel|arch|region|zone|instance|model|spec|status|hash|sha1|sha256|sha512|md5|commit|build|uuid|guid|id|path|url|ip|ipv4|ipv6|port|user|username|account)(?![A-Za-z0-9]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex NonPasswordOpsTableLabelRegex();

    internal static void CollectServerPanelHighEntropyTablePasswordMatches(
        IReadOnlyList<ReconstructedLine> lines,
        List<SensitiveSpanMatch>[] rawMatchesPerLine)
    {
        if (lines.Count < 2 || !HasServerOpsOrPasswordPanelContext(lines))
        {
            return;
        }

        List<TableColumnCell> allCells = ExtractTableColumnCells(lines);
        if (allCells.Count < 2)
        {
            return;
        }

        for (int i = 0; i < allCells.Count; i++)
        {
            TableColumnCell labelCell = allCells[i];
            if (!IsLeftmostCellOnVisualRow(allCells, i))
            {
                continue;
            }

            string trimmedLabel = TrimLabelPunctuation(labelCell.RawText);
            if (!IsEligibleFallbackTableLabel(trimmedLabel))
            {
                continue;
            }

            TableColumnCell? rightCell = FindImmediateRightCell(allCells, i);
            if (rightCell is null)
            {
                continue;
            }

            TableColumnCell valueCell = rightCell.Value;
            int minRowHeight = Math.Max(1, Math.Min(labelCell.Bounds.Height, valueCell.Bounds.Height));
            int columnGap = valueCell.Bounds.Left - labelCell.Bounds.Right;
            if (columnGap < Math.Max(8, (int)(minRowHeight * 0.8)))
            {
                continue;
            }

            if (!TryExtractTableValueToken(
                    valueCell.RawText,
                    FallbackTablePasswordMinLength,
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
            if (IsHighEntropyOpsTablePassword(candidateValue, isQuoted))
            {
                rawMatchesPerLine[valueCell.LineIndex].Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    rawStart,
                    rawEnd));
            }
        }
    }

    private static bool HasServerOpsOrPasswordPanelContext(IReadOnlyList<ReconstructedLine> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            if (ServerOpsOrPasswordPanelContextRegex().IsMatch(lines[i].RawText))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLeftmostCellOnVisualRow(IReadOnlyList<TableColumnCell> allCells, int candidateIndex)
    {
        TableColumnCell cell = allCells[candidateIndex];
        for (int i = 0; i < allCells.Count; i++)
        {
            if (i == candidateIndex)
            {
                continue;
            }

            TableColumnCell other = allCells[i];
            if (other.Bounds.Right <= cell.Bounds.Left + 4 &&
                AreCellsOnSameVisualRow(cell.Bounds, other.Bounds))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsEligibleFallbackTableLabel(string trimmedLabel)
    {
        if (string.IsNullOrWhiteSpace(trimmedLabel) ||
            trimmedLabel.Length > 24 ||
            trimmedLabel.Contains('\u3002', StringComparison.Ordinal) ||
            IsBlacklistedKeyName(trimmedLabel) ||
            NonPasswordOpsTableLabelRegex().IsMatch(trimmedLabel))
        {
            return false;
        }

        bool hasLetterOrCjk = false;
        for (int i = 0; i < trimmedLabel.Length; i++)
        {
            char c = trimmedLabel[i];
            if (char.IsAsciiLetter(c) || OcrTextFormatter.IsCjkCharacter(c))
            {
                hasLetterOrCjk = true;
                break;
            }
        }

        return hasLetterOrCjk && !LooksLikeCodePathOrUrl(trimmedLabel);
    }

    internal static bool IsHighEntropyOpsTablePassword(string value, bool isQuoted)
    {
        if (string.IsNullOrEmpty(value) ||
            value.Length < FallbackTablePasswordMinLength ||
            value.Length > FallbackTablePasswordMaxLength)
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c <= '\u0020' || c > '\u007E')
            {
                return false;
            }
        }

        int classes = CountCharacterClasses(
            value,
            out bool hasUpper,
            out bool hasLower,
            out bool hasDigit,
            out bool hasSpecial);
        if (classes < 3 || !hasUpper || !hasLower || !hasDigit)
        {
            return false;
        }

        if (IsHexOnlyToken(value) ||
            LooksLikeHyphenatedHostOrIdentifier(value, hasSpecial) ||
            LooksLikeHumanCamelVersionIdentifier(value, hasSpecial))
        {
            return false;
        }

        if (ComputeShannonEntropy(value) < FallbackTablePasswordMinEntropy ||
            CountCharClassTransitions(value) < FallbackTablePasswordMinClassTransitions)
        {
            return false;
        }

        return !IsKeyValueFalsePositive(string.Empty, value, isQuoted) &&
               (isQuoted || !DottedCodeMemberAccessRegex().IsMatch(value)) &&
               PassesFiveLayerAntiFalsePositiveFirewall(string.Empty, value, isQuoted, hasExplicitSeparator: false);
    }

    private static int CountCharClassTransitions(ReadOnlySpan<char> value)
    {
        int transitions = 0;
        int prevClass = -1;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            int currClass = c switch
            {
                >= 'A' and <= 'Z' => 0,
                >= 'a' and <= 'z' => 1,
                >= '0' and <= '9' => 2,
                _ => 3
            };

            if (prevClass >= 0 && currClass != prevClass)
            {
                transitions++;
            }

            prevClass = currClass;
        }

        return transitions;
    }

    private static bool IsHexOnlyToken(string value)
    {
        ReadOnlySpan<char> span = value.AsSpan();
        if (span.Length > 2 && span[0] == '0' && span[1] is 'x' or 'X')
        {
            span = span[2..];
        }

        if (span.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            bool isHex = char.IsAsciiDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    private static bool LooksLikeHyphenatedHostOrIdentifier(string value, bool hasSpecial)
    {
        if (!hasSpecial || !value.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c != '-')
            {
                return false;
            }
        }

        string[] parts = value.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        for (int i = 0; i < parts.Length; i++)
        {
            CountCharacterClasses(parts[i], out bool u, out bool l, out bool d, out _);
            if (u && l && d)
            {
                return false;
            }
        }

        return true;
    }

    private static bool LooksLikeHumanCamelVersionIdentifier(string value, bool hasSpecial)
    {
        if (hasSpecial)
        {
            return false;
        }

        int pos = 0;
        int wordSegmentsLen3Plus = 0;
        int longWordSegmentsLen5Plus = 0;
        int digitRunCount = 0;

        while (pos < value.Length)
        {
            char c = value[pos];
            if (char.IsAsciiDigit(c))
            {
                int start = pos;
                while (pos < value.Length && char.IsAsciiDigit(value[pos]))
                {
                    pos++;
                }

                if (pos - start > 4)
                {
                    return false;
                }

                digitRunCount++;
                continue;
            }

            if (char.IsAsciiLetterUpper(c))
            {
                int start = pos;
                pos++;
                if (pos < value.Length && char.IsAsciiDigit(value[pos]))
                {
                    int digitStart = pos;
                    while (pos < value.Length && char.IsAsciiDigit(value[pos]))
                    {
                        pos++;
                    }

                    if (pos - digitStart > 2)
                    {
                        return false;
                    }

                    digitRunCount++;
                    continue;
                }

                while (pos < value.Length && char.IsAsciiLetterLower(value[pos]))
                {
                    pos++;
                }

                int segLen = pos - start;
                if (segLen < 2)
                {
                    return false;
                }

                if (segLen >= 3)
                {
                    wordSegmentsLen3Plus++;
                }

                if (segLen >= 5)
                {
                    longWordSegmentsLen5Plus++;
                }

                continue;
            }

            if (pos == 0 && char.IsAsciiLetterLower(c))
            {
                int start = pos;
                while (pos < value.Length && char.IsAsciiLetterLower(value[pos]))
                {
                    pos++;
                }

                int segLen = pos - start;
                if (segLen < 2)
                {
                    return false;
                }

                if (segLen >= 3)
                {
                    wordSegmentsLen3Plus++;
                }

                if (segLen >= 5)
                {
                    longWordSegmentsLen5Plus++;
                }

                continue;
            }

            return false;
        }

        return digitRunCount <= 2 && (wordSegmentsLen3Plus >= 2 || longWordSegmentsLen5Plus >= 1);
    }
}
