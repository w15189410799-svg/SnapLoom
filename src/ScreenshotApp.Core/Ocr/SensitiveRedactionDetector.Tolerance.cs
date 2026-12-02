using System.Text.RegularExpressions;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 高价值 OCR 噪点容错脱敏规则：
/// - 宽容分隔符（无冒号 1~3 空白）中英文密码/密钥检测（强制启用分段熵 + 5 层防火墙，保键打值）；
/// - 断空 11 位手机号恢复（如 1 5123456789）与同行语境限定单字符形近纠偏（S->5 / O,o->0 / l,I->1 / B->8 / Z->2）；
/// - 表单上下行轻量几何上下文（值位于 密码 / Secret Key 标签正下方且垂直间距 <= 1.8x 行高，仅打码值框）。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private const double CrossLineMaxVerticalGapRatio = 1.8;
    private const double CrossLineTouchOverlapToleranceRatio = 0.25;
    private const double MultiColumnGapRatio = 1.5;

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{0,6})?(?:密码|口令|密钥|秘钥))[""'\u201D\u2019]?[ \t\u3000]{1,3}(?<quote>[""'\u201C\u2018]?)(?![:\uFF1A=])(?<value>[^\s""'`,;)}\]&\uFF0C\u3002\uFF1B\uFF09\u3011\u300D\u300B\u201D\u2019]{6,})",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex LooseChineseKeyValueSecretRegex();

    [GeneratedRegex(
        @"(?<key>(?:[\u4E00-\u9FFF]{0,6})?(?:密码|口令|密钥|秘钥))(?<quote>[""'\u201C\u2018]?)(?=[A-Za-z0-9!@#$%^&*_+\-~?])(?<value>[A-Za-z0-9!@#$%^&*_+\-=./\\|~?]{6,})",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex TightChineseKeyValueSecretRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])(?<key>(?:[A-Za-z0-9_-]{1,24}[ _-])?(?:api[ _-]?key|access[ _-]?key|secret[ _-]?key|client[ _-]?secret|access[ _-]?token|refresh[ _-]?token|auth[ _-]?token|private[ _-]?key|password|passwd|pwd|passcode|pin|secret|token))[""']?[ \t\u3000]{1,3}(?<quote>[""'\u201C\u2018]?)(?![:\uFF1A=])(?<value>[^\s""'`,;)}\]&\uFF0C\u3002\uFF1B\uFF09\u3011\u300D\u300B\u201D\u2019]{6,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex LooseEnglishKeyValueSecretRegex();

    [GeneratedRegex(
        @"(?:手机|电话|联系|(?<![A-Za-z])(?:tel|telephone|phone|mobile)(?![A-Za-z]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex PhoneContextKeywordRegex();

    [GeneratedRegex(
        @"(?<![0-9A-Za-z])(?<!\d-)(?:\+86[ -]?|86[ -])?(?<body>1[ ][3-9]\d(?<sep2>[ -])\d{4}\k<sep2>\d{4}|1[3-9]\d(?<sep>[ -])\d{4}\k<sep>\d{4}|1[ -][3-9]\d{9}|1[3-9]\d{9})(?![0-9A-Za-z])(?!-\d)",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex TolerantDigitPhoneRegex();

    [GeneratedRegex(
        @"(?<![0-9A-Za-z])(?<!\d-)(?:\+86[ -]?|86[ -])?(?<body>[1lI][ ][3-9SB][0-9SOolIBZ](?<sep2>[ -])[0-9SOolIBZ]{4}\k<sep2>[0-9SOolIBZ]{4}|[1lI][3-9SB][0-9SOolIBZ](?<sep>[ -])[0-9SOolIBZ]{4}\k<sep>[0-9SOolIBZ]{4}|[1lI][ -][3-9SB][0-9SOolIBZ]{9}|[1lI][3-9SB][0-9SOolIBZ]{9})(?![0-9A-Za-z])(?!-\d)",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex ContextConfusablePhoneRegex();

    [GeneratedRegex(
        @"^(?:(?:[A-Za-z0-9_-]{1,12}[ ]?)?[\u4E00-\u9FFF]{0,6})?(?:密码|口令|密钥|秘钥)$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex StandaloneChineseCredentialLabelRegex();

    [GeneratedRegex(
        @"^(?:[A-Za-z0-9_-]{1,20}[ _-]){0,2}(?:api[ _-]?key|access[ _-]?key|secret[ _-]?key|client[ _-]?secret|access[ _-]?token|refresh[ _-]?token|auth[ _-]?token|private[ _-]?key|password|passwd|pwd|passcode|pin|secret|token)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex StandaloneEnglishCredentialLabelRegex();

    internal static void CollectLooseSeparatorKeyValueMatches(
        string normLine,
        List<SensitiveSpanMatch> matches)
    {
        CollectKeyValueMatchesCore(
            LooseChineseKeyValueSecretRegex(),
            normLine,
            hasExplicitSeparator: false,
            matches);
        CollectKeyValueMatchesCore(
            TightChineseKeyValueSecretRegex(),
            normLine,
            hasExplicitSeparator: false,
            matches);
        CollectKeyValueMatchesCore(
            LooseEnglishKeyValueSecretRegex(),
            normLine,
            hasExplicitSeparator: false,
            matches);
    }

    internal static void CollectTolerantPhoneMatches(
        string normLine,
        List<SensitiveSpanMatch> matches)
    {
        bool hasContext = PhoneContextKeywordRegex().IsMatch(normLine);
        Regex regex = hasContext ? ContextConfusablePhoneRegex() : TolerantDigitPhoneRegex();
        int maxConfusableCount = hasContext ? 1 : 0;

        int searchIndex = 0;
        while (searchIndex < normLine.Length)
        {
            Match match = regex.Match(normLine, searchIndex);
            if (!match.Success)
            {
                break;
            }

            string body = match.Groups["body"].Value;
            if (IsValidChinaMobileBody(body, maxConfusableCount))
            {
                matches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.PhoneNumber,
                    match.Index,
                    match.Index + match.Length));
                searchIndex = Math.Max(searchIndex + 1, match.Index + match.Length);
            }
            else
            {
                searchIndex = Math.Max(searchIndex + 1, match.Index + 1);
            }
        }
    }

    internal static void CollectCrossLineFormSecretMatches(
        IReadOnlyList<ReconstructedLine> lines,
        List<SensitiveSpanMatch>[] rawMatchesPerLine)
    {
        if (lines.Count < 2)
        {
            return;
        }

        PixelRect[] lineBoundsCache = new PixelRect[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            lineBoundsCache[i] = ComputeReconstructedLineBounds(lines[i]);
        }

        for (int i = 0; i < lines.Count - 1; i++)
        {
            if (lineBoundsCache[i].IsEmpty)
            {
                continue;
            }

            List<(string Label, PixelRect Bounds)> labels = FindStandaloneCredentialLabels(lines[i], lineBoundsCache[i]);
            if (labels.Count == 0)
            {
                continue;
            }

            for (int l = 0; l < labels.Count; l++)
            {
                (string labelText, PixelRect labelBounds) = labels[l];
                MatchLabelWithBelowLine(
                    lines,
                    lineBoundsCache,
                    rawMatchesPerLine,
                    labelLineIndex: i,
                    labelText,
                    labelBounds);
            }
        }
    }

    private static void MatchLabelWithBelowLine(
        IReadOnlyList<ReconstructedLine> lines,
        PixelRect[] lineBoundsCache,
        List<SensitiveSpanMatch>[] rawMatchesPerLine,
        int labelLineIndex,
        string labelText,
        PixelRect labelBounds)
    {
        double labelCenterY = labelBounds.Top + (labelBounds.Height * 0.5);

        for (int j = labelLineIndex + 1; j < lines.Count; j++)
        {
            PixelRect candidateLineBounds = lineBoundsCache[j];
            if (candidateLineBounds.IsEmpty)
            {
                continue;
            }

            double refHeight = Math.Max(1.0, (labelBounds.Height + candidateLineBounds.Height) * 0.5);
            int verticalGap = candidateLineBounds.Top - labelBounds.Bottom;
            if (verticalGap > refHeight * CrossLineMaxVerticalGapRatio)
            {
                break;
            }

            double candidateCenterY = candidateLineBounds.Top + (candidateLineBounds.Height * 0.5);
            if (candidateCenterY <= labelCenterY ||
                verticalGap < -(int)Math.Ceiling(refHeight * CrossLineTouchOverlapToleranceRatio))
            {
                continue;
            }

            if (!HorizontallyOverlaps(labelBounds, candidateLineBounds))
            {
                continue;
            }

            ReconstructedLine belowLine = lines[j];
            TryAddBelowLineCredentialTokens(
                belowLine,
                rawMatchesPerLine[j],
                labelText,
                labelBounds);
            break;
        }
    }

    private static void TryAddBelowLineCredentialTokens(
        ReconstructedLine belowLine,
        List<SensitiveSpanMatch> existingRawMatches,
        string labelText,
        PixelRect labelBounds)
    {
        string text = belowLine.NormText;
        int pos = 0;

        while (pos < text.Length)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            {
                pos++;
            }

            if (pos >= text.Length)
            {
                break;
            }

            int tokenStart = pos;
            while (pos < text.Length && !char.IsWhiteSpace(text[pos]))
            {
                pos++;
            }

            int tokenEnd = pos;
            bool isQuoted = false;

            if (tokenEnd - tokenStart >= 2 && IsOpeningQuote(text[tokenStart]))
            {
                tokenStart++;
                isQuoted = true;
                if (tokenEnd > tokenStart && IsClosingQuote(text[tokenEnd - 1]))
                {
                    tokenEnd--;
                }
            }

            if (!isQuoted)
            {
                while (tokenEnd > tokenStart && IsTrailingDelimiter(text[tokenEnd - 1]))
                {
                    tokenEnd--;
                }
            }

            if (tokenEnd - tokenStart < ShortCredentialMinLength)
            {
                continue;
            }

            string candidateValue = text[tokenStart..tokenEnd];
            (int rawStart, int rawEnd) = belowLine.MapNormSpanToRawSpan(tokenStart, tokenEnd);
            if (rawEnd <= rawStart || OverlapsExistingSpan(existingRawMatches, rawStart, rawEnd))
            {
                continue;
            }

            PixelRect tokenRect = MapSpanToImageRect(belowLine, rawStart, rawEnd);
            if (tokenRect.IsEmpty || !HorizontallyOverlaps(labelBounds, tokenRect))
            {
                continue;
            }

            if (PassesFiveLayerAntiFalsePositiveFirewall(labelText, candidateValue, isQuoted, hasExplicitSeparator: false) &&
                MeetsContextCredentialEntropyGate(candidateValue, hasExplicitSeparator: false))
            {
                existingRawMatches.Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    rawStart,
                    rawEnd));
            }
        }
    }

    private static List<(string Label, PixelRect Bounds)> FindStandaloneCredentialLabels(
        ReconstructedLine line,
        PixelRect lineBounds)
    {
        List<(string Label, PixelRect Bounds)> results = [];
        string wholeTrimmed = TrimLabelPunctuation(line.NormText);
        if (IsStandaloneCredentialLabel(wholeTrimmed))
        {
            results.Add((wholeTrimmed, lineBounds));
            return results;
        }

        if (line.Segments.Count <= 1)
        {
            return results;
        }

        // 多列表单表头场景（列间距 > 1.5x 行高）按列分段识别独立标签
        int chunkStartSeg = 0;
        for (int i = 1; i <= line.Segments.Count; i++)
        {
            bool isColumnBreak = i == line.Segments.Count;
            if (!isColumnBreak)
            {
                WordSegment prev = line.Segments[i - 1];
                WordSegment curr = line.Segments[i];
                int gap = curr.Word.Bounds.Left - prev.Word.Bounds.Right;
                int refH = Math.Max(1, Math.Max(prev.Word.Bounds.Height, curr.Word.Bounds.Height));
                isColumnBreak = gap > refH * MultiColumnGapRatio;
            }

            if (!isColumnBreak)
            {
                continue;
            }

            if (chunkStartSeg > 0 || i < line.Segments.Count)
            {
                int rawStart = line.Segments[chunkStartSeg].StartIndex;
                int rawEnd = line.Segments[i - 1].EndIndex;
                string chunkText = TrimLabelPunctuation(line.RawText[rawStart..rawEnd]);
                if (IsStandaloneCredentialLabel(chunkText))
                {
                    PixelRect chunkRect = MapSpanToImageRect(line, rawStart, rawEnd);
                    if (!chunkRect.IsEmpty)
                    {
                        results.Add((chunkText, chunkRect));
                    }
                }
            }

            chunkStartSeg = i;
        }

        return results;
    }

    private static bool IsStandaloneCredentialLabel(string trimmedLabel)
    {
        if (string.IsNullOrWhiteSpace(trimmedLabel) || IsBlacklistedKeyName(trimmedLabel))
        {
            return false;
        }

        return StandaloneChineseCredentialLabelRegex().IsMatch(trimmedLabel) ||
               StandaloneEnglishCredentialLabelRegex().IsMatch(trimmedLabel);
    }

    private static string TrimLabelPunctuation(string text)
    {
        return text.Trim().TrimEnd(':', '\uFF1A', '=', '*', ' ', '\t', '\u3000');
    }

    private static bool IsValidChinaMobileBody(string body, int maxConfusableCount)
    {
        Span<char> digits = stackalloc char[11];
        int digitCount = 0;
        int confusableCount = 0;

        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c is ' ' or '-')
            {
                continue;
            }

            if (digitCount >= 11)
            {
                return false;
            }

            if (char.IsAsciiDigit(c))
            {
                digits[digitCount++] = c;
            }
            else if (TryRepairConfusableDigit(c, out char repaired))
            {
                confusableCount++;
                if (confusableCount > maxConfusableCount)
                {
                    return false;
                }

                digits[digitCount++] = repaired;
            }
            else
            {
                return false;
            }
        }

        return digitCount == 11 &&
               digits[0] == '1' &&
               digits[1] >= '3' &&
               digits[1] <= '9';
    }

    private static bool TryRepairConfusableDigit(char c, out char repaired)
    {
        switch (c)
        {
            case 'S':
                repaired = '5';
                return true;
            case 'O':
            case 'o':
                repaired = '0';
                return true;
            case 'l':
            case 'I':
                repaired = '1';
                return true;
            case 'B':
                repaired = '8';
                return true;
            case 'Z':
                repaired = '2';
                return true;
            default:
                repaired = '\0';
                return false;
        }
    }

    private static PixelRect ComputeReconstructedLineBounds(ReconstructedLine line)
    {
        return line.Segments.Count == 0
            ? PixelRect.Empty
            : MapSpanToImageRect(line, 0, line.RawText.Length);
    }

    private static bool HorizontallyOverlaps(PixelRect a, PixelRect b)
    {
        return Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left);
    }

    private static bool OverlapsExistingSpan(List<SensitiveSpanMatch> existing, int start, int end)
    {
        for (int i = 0; i < existing.Count; i++)
        {
            if (Math.Min(existing[i].EndIndex, end) > Math.Max(existing[i].StartIndex, start))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOpeningQuote(char c) => c is '"' or '\'' or '\u201C' or '\u2018';

    private static bool IsClosingQuote(char c) => c is '"' or '\'' or '\u201D' or '\u2019';

    private static bool IsTrailingDelimiter(char c) => c is '.' or ',' or ';' or '\uFF0C' or '\u3002' or '\uFF1B';
}
