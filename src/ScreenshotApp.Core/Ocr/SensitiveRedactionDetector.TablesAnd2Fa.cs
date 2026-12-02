using System.Globalization;
using System.Text.RegularExpressions;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 宽间距两列表格凭据匹配与 2FA / 备用验证码区段规则（纯 Core，高置信防误伤）：
/// - CollectSameRowTableSecretMatches：同一视觉横行（Y 重叠 >= 45% 或中心 Y 差 <= 0.45 * minHeight，无水平距离上限）
///   左侧独立高危凭据标签 -> 右侧紧邻独立值列精准“保键打值”；
/// - CollectTwoFactorAndBackupCodeMatches：仅在存在 2FA / 备用验证码明确语境锚点时，
///   识别同行与下方连续多行内的 4×N 分组码及 4+4 成对备用码，按列单元格精准打码。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private const int SameRowVerticalOverlapPercent = 45;
    private const double TwoFactorMaxSectionVerticalGapRatio = 4.5;
    private const double TwoFactorWrappedTailMaxVerticalGapRatio = 1.6;
    private const int TwoFactorMaxLinesPerAnchor = 24;
    private const int TwoFactorMaxPreCodeNonMatchingLines = 4;

    private static readonly HashSet<string> TableTrailingUiActionTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "复制", "显示", "隐藏", "查看", "重置", "编辑", "修改",
        "copy", "show", "hide", "view", "reset", "edit", "✓", "✔"
    };

    private static readonly HashSet<string> CommonFourLetterEnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "this", "that", "with", "from", "your", "code", "will", "only", "once", "used",
        "each", "time", "keep", "safe", "save", "lost", "here", "have", "been", "more",
        "than", "when", "they", "them", "then", "into", "also", "some", "make", "sure",
        "must", "need", "sign", "copy", "next", "back", "step", "list", "note", "page",
        "info", "data", "user", "name", "pass", "keys", "auth", "auto", "open", "lock",
        "mode", "test", "demo", "fake", "none", "null", "true", "work", "port", "host",
        "year", "date", "line", "item", "part", "word", "text", "link", "file", "view"
    };

    internal readonly record struct TableColumnCell(
        int LineIndex,
        int RawStart,
        int RawEnd,
        string RawText,
        PixelRect Bounds);

    [GeneratedRegex(
        @"(?:两步验证|二次验证|双重验证|备用验证码|备用代码|恢复代码|验证代码|安全代码|一次性代码|备用码|恢复码|安全码|(?<![A-Za-z0-9])(?:2fa|totp|backup[ _-]?codes?|recovery[ _-]?codes?|authenticator)(?![A-Za-z0-9]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex TwoFactorContextAnchorRegex();

    [GeneratedRegex(
        @"(?:打印代码|下载代码|获取新代码|生成新代码|复制代码|只能使用一次|仅可使用一次|安全的地方|(?<![A-Za-z])(?:print\s+codes?|download\s+codes?|get\s+new\s+codes?)(?![A-Za-z]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex TwoFactorUiHelperLineRegex();

    [GeneratedRegex(
        @"^\s*(?<tail>\d{4})(?<after>.*)$",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex WrappedTwoFactorTailRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9])(?<g1>[A-Za-z0-9]{4})(?<sep>[ -])(?:[A-Za-z0-9]{4}\k<sep>){1,6}[A-Za-z0-9]{4}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex FourByNCodeRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9])(?<g1>[A-Za-z0-9]{4})(?<sep>[ -])(?<g2>[A-Za-z0-9]{4})(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex FourByTwoBackupCodeRegex();

    internal static void CollectSameRowTableSecretMatches(
        IReadOnlyList<ReconstructedLine> lines,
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
            if (!IsStandaloneCredentialLabel(trimmedLabel))
            {
                continue;
            }

            TableColumnCell? rightCell = FindImmediateRightCell(allCells, i);
            if (rightCell is null)
            {
                continue;
            }

            TableColumnCell valueCell = rightCell.Value;
            if (!TryExtractTableValueToken(
                    valueCell.RawText,
                    ShortCredentialMinLength,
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
            if (!IsKeyValueFalsePositive(trimmedLabel, candidateValue, isQuoted) &&
                (isQuoted || !DottedCodeMemberAccessRegex().IsMatch(candidateValue)) &&
                PassesFiveLayerAntiFalsePositiveFirewall(trimmedLabel, candidateValue, isQuoted, hasExplicitSeparator: false) &&
                (MeetsContextCredentialEntropyGate(candidateValue, hasExplicitSeparator: false) ||
                 IsStrongSymbolTablePassword(candidateValue, isQuoted)))
            {
                rawMatchesPerLine[valueCell.LineIndex].Add(new SensitiveSpanMatch(
                    SensitiveDataCategory.ApiKeyOrToken,
                    rawStart,
                    rawEnd));
            }
        }
    }

    internal static void CollectTwoFactorAndBackupCodeMatches(
        IReadOnlyList<ReconstructedLine> lines,
        List<SensitiveSpanMatch>[] rawMatchesPerLine)
    {
        if (lines.Count == 0)
        {
            return;
        }

        List<int>? anchorIndices = null;
        for (int i = 0; i < lines.Count; i++)
        {
            if (TwoFactorContextAnchorRegex().IsMatch(lines[i].RawText))
            {
                anchorIndices ??= [];
                anchorIndices.Add(i);
            }
        }

        if (anchorIndices is null)
        {
            return;
        }

        PixelRect[] lineBounds = new PixelRect[lines.Count];
        List<TableColumnCell>[] cellsByLine = new List<TableColumnCell>[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            lineBounds[i] = ComputeReconstructedLineBounds(lines[i]);
            cellsByLine[i] = ExtractLineColumnCells(lines[i], i);
        }

        HashSet<int> anchorSet = [.. anchorIndices];
        bool[] scannedLines = new bool[lines.Count];
        bool[] endedWithTrailingMultiGroup = new bool[lines.Count];

        for (int a = 0; a < anchorIndices.Count; a++)
        {
            int anchorIndex = anchorIndices[a];
            if (!scannedLines[anchorIndex])
            {
                scannedLines[anchorIndex] = true;
                _ = ScanLineCellsForTwoFactorCodes(
                    cellsByLine[anchorIndex],
                    rawMatchesPerLine[anchorIndex],
                    out endedWithTrailingMultiGroup[anchorIndex]);
            }

            PixelRect previousBounds = lineBounds[anchorIndex];
            bool foundCodeBelow = false;
            int nonMatchingStreak = 0;
            int maxLine = Math.Min(lines.Count, anchorIndex + 1 + TwoFactorMaxLinesPerAnchor);

            for (int j = anchorIndex + 1; j < maxLine; j++)
            {
                if (anchorSet.Contains(j))
                {
                    break;
                }

                PixelRect currentBounds = lineBounds[j];
                if (!previousBounds.IsEmpty && !currentBounds.IsEmpty)
                {
                    double refHeight = Math.Max(1.0, (previousBounds.Height + currentBounds.Height) * 0.5);
                    int verticalGap = currentBounds.Top - previousBounds.Bottom;
                    if (verticalGap > refHeight * TwoFactorMaxSectionVerticalGapRatio)
                    {
                        break;
                    }
                }

                int matchedOnLine = 0;
                if (!scannedLines[j])
                {
                    scannedLines[j] = true;
                    matchedOnLine = ScanLineCellsForTwoFactorCodes(
                        cellsByLine[j],
                        rawMatchesPerLine[j],
                        out endedWithTrailingMultiGroup[j]);

                    if (matchedOnLine == 0 &&
                        j > 0 &&
                        endedWithTrailingMultiGroup[j - 1] &&
                        TryMatchWrappedTwoFactorTail(
                            lineBounds[j - 1],
                            lines[j],
                            cellsByLine[j],
                            currentBounds,
                            rawMatchesPerLine[j]))
                    {
                        matchedOnLine = 1;
                    }
                }

                if (matchedOnLine > 0)
                {
                    foundCodeBelow = true;
                    nonMatchingStreak = 0;
                }
                else
                {
                    bool isPreCodeUiHelper = !foundCodeBelow && TwoFactorUiHelperLineRegex().IsMatch(lines[j].RawText);
                    if (!isPreCodeUiHelper)
                    {
                        nonMatchingStreak++;
                    }

                    if ((foundCodeBelow && nonMatchingStreak >= 1) ||
                        (!foundCodeBelow && nonMatchingStreak >= TwoFactorMaxPreCodeNonMatchingLines))
                    {
                        break;
                    }
                }

                if (!currentBounds.IsEmpty)
                {
                    previousBounds = currentBounds;
                }
            }
        }
    }

    internal static List<TableColumnCell> ExtractTableColumnCells(IReadOnlyList<ReconstructedLine> lines)
    {
        List<TableColumnCell> cells = new(lines.Count * 2);
        for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            cells.AddRange(ExtractLineColumnCells(lines[lineIndex], lineIndex));
        }

        return cells;
    }

    internal static List<TableColumnCell> ExtractLineColumnCells(ReconstructedLine line, int lineIndex)
    {
        List<TableColumnCell> cells = [];
        if (line.Segments.Count == 0 || string.IsNullOrWhiteSpace(line.RawText))
        {
            return cells;
        }

        int chunkStartSeg = 0;
        for (int i = 1; i <= line.Segments.Count; i++)
        {
            bool isBreak = i == line.Segments.Count;
            if (!isBreak)
            {
                WordSegment prev = line.Segments[i - 1];
                WordSegment curr = line.Segments[i];
                int gap = curr.Word.Bounds.Left - prev.Word.Bounds.Right;
                int refH = Math.Max(1, Math.Max(prev.Word.Bounds.Height, curr.Word.Bounds.Height));
                isBreak = gap > refH * MultiColumnGapRatio;
            }

            if (!isBreak)
            {
                continue;
            }

            int rawStart = line.Segments[chunkStartSeg].StartIndex;
            int rawEnd = line.Segments[i - 1].EndIndex;
            AddSplitMultiSpaceCells(line, lineIndex, rawStart, rawEnd, cells);
            chunkStartSeg = i;
        }

        return cells;
    }

    internal static TableColumnCell? FindImmediateRightCell(
        IReadOnlyList<TableColumnCell> allCells,
        int labelCellIndex)
    {
        TableColumnCell labelCell = allCells[labelCellIndex];
        List<TableColumnCell>? candidates = null;

        for (int i = 0; i < allCells.Count; i++)
        {
            if (i == labelCellIndex)
            {
                continue;
            }

            TableColumnCell candidate = allCells[i];
            if (candidate.Bounds.Left <= labelCell.Bounds.Left ||
                candidate.Bounds.Left < labelCell.Bounds.Right - 4)
            {
                continue;
            }

            if (!AreCellsOnSameVisualRow(labelCell.Bounds, candidate.Bounds))
            {
                continue;
            }

            candidates ??= [];
            candidates.Add(candidate);
        }

        if (candidates is null || candidates.Count == 0)
        {
            return null;
        }

        candidates.Sort(static (a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
        for (int i = 0; i < candidates.Count; i++)
        {
            if (!IsPureSeparatorCell(candidates[i].RawText))
            {
                return candidates[i];
            }
        }

        return null;
    }

    internal static bool AreCellsOnSameVisualRow(PixelRect a, PixelRect b)
    {
        if (a.IsEmpty || b.IsEmpty)
        {
            return false;
        }

        int overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        int minHeight = Math.Max(1, Math.Min(a.Height, b.Height));
        if (overlap * 100 >= minHeight * SameRowVerticalOverlapPercent)
        {
            return true;
        }

        double centerA = a.Top + (a.Height * 0.5);
        double centerB = b.Top + (b.Height * 0.5);
        return Math.Abs(centerA - centerB) <= minHeight * 0.45;
    }

    internal static bool TryExtractTableValueToken(
        string cellText,
        int minLength,
        out int tokenStart,
        out int tokenEnd,
        out bool isQuoted)
    {
        tokenStart = 0;
        tokenEnd = 0;
        isQuoted = false;
        if (string.IsNullOrWhiteSpace(cellText))
        {
            return false;
        }

        List<(int Start, int End)> tokens = [];
        int pos = 0;
        while (pos < cellText.Length)
        {
            while (pos < cellText.Length && char.IsWhiteSpace(cellText[pos]))
            {
                pos++;
            }

            if (pos >= cellText.Length)
            {
                break;
            }

            int start = pos;
            while (pos < cellText.Length && !char.IsWhiteSpace(cellText[pos]))
            {
                pos++;
            }

            tokens.Add((start, pos));
        }

        if (tokens.Count == 0 || tokens.Count > 2)
        {
            return false;
        }

        if (tokens.Count == 2)
        {
            string secondToken = cellText[tokens[1].Start..tokens[1].End];
            if (!TableTrailingUiActionTokens.Contains(secondToken))
            {
                return false;
            }
        }

        int startIdx = tokens[0].Start;
        int endIdx = tokens[0].End;
        if (endIdx - startIdx >= 2 && IsOpeningQuote(cellText[startIdx]))
        {
            startIdx++;
            isQuoted = true;
            if (endIdx > startIdx && IsClosingQuote(cellText[endIdx - 1]))
            {
                endIdx--;
            }
        }

        if (!isQuoted)
        {
            while (endIdx > startIdx && IsTrailingDelimiter(cellText[endIdx - 1]))
            {
                endIdx--;
            }
        }

        if (endIdx - startIdx < minLength)
        {
            return false;
        }

        tokenStart = startIdx;
        tokenEnd = endIdx;
        return true;
    }

    private static void AddSplitMultiSpaceCells(
        ReconstructedLine line,
        int lineIndex,
        int chunkRawStart,
        int chunkRawEnd,
        List<TableColumnCell> output)
    {
        string chunkText = line.RawText[chunkRawStart..chunkRawEnd];
        int subStart = 0;
        int i = 0;

        while (i < chunkText.Length)
        {
            if (chunkText[i] == '\t' ||
                (chunkText[i] == ' ' && i + 1 < chunkText.Length && chunkText[i + 1] == ' '))
            {
                TryAddTrimmedCell(line, lineIndex, chunkRawStart + subStart, chunkRawStart + i, output);
                while (i < chunkText.Length && chunkText[i] is ' ' or '\t')
                {
                    i++;
                }

                subStart = i;
                continue;
            }

            i++;
        }

        TryAddTrimmedCell(line, lineIndex, chunkRawStart + subStart, chunkRawEnd, output);
    }

    private static void TryAddTrimmedCell(
        ReconstructedLine line,
        int lineIndex,
        int rawStart,
        int rawEnd,
        List<TableColumnCell> output)
    {
        while (rawStart < rawEnd && char.IsWhiteSpace(line.RawText[rawStart]))
        {
            rawStart++;
        }

        while (rawEnd > rawStart && char.IsWhiteSpace(line.RawText[rawEnd - 1]))
        {
            rawEnd--;
        }

        if (rawEnd <= rawStart)
        {
            return;
        }

        PixelRect bounds = MapSpanToImageRect(line, rawStart, rawEnd);
        if (!bounds.IsEmpty)
        {
            output.Add(new TableColumnCell(lineIndex, rawStart, rawEnd, line.RawText[rawStart..rawEnd], bounds));
        }
    }

    private static int ScanLineCellsForTwoFactorCodes(
        List<TableColumnCell> cells,
        List<SensitiveSpanMatch> existingRawMatches,
        out bool endedWithTrailingMultiGroup)
    {
        endedWithTrailingMultiGroup = false;
        int addedCount = 0;
        for (int c = 0; c < cells.Count; c++)
        {
            TableColumnCell cell = cells[c];
            string text = cell.RawText;
            bool isLastCell = c == cells.Count - 1;

            foreach (Match match in FourByNCodeRegex().Matches(text))
            {
                int rawStart = cell.RawStart + match.Index;
                int rawEnd = rawStart + match.Length;
                if (OverlapsExistingSpan(existingRawMatches, rawStart, rawEnd))
                {
                    continue;
                }

                char separator = match.Groups["sep"].Value[0];
                if (IsValidFourByNCode(match.Value, separator))
                {
                    existingRawMatches.Add(new SensitiveSpanMatch(
                        SensitiveDataCategory.ApiKeyOrToken,
                        rawStart,
                        rawEnd));
                    addedCount++;

                    if (isLastCell &&
                        IsTrailingMultiGroupDigitCode(text, match.Index + match.Length, match.Value, separator))
                    {
                        endedWithTrailingMultiGroup = true;
                    }
                }
            }

            foreach (Match match in FourByTwoBackupCodeRegex().Matches(text))
            {
                int rawStart = cell.RawStart + match.Index;
                int rawEnd = rawStart + match.Length;
                if (OverlapsExistingSpan(existingRawMatches, rawStart, rawEnd))
                {
                    continue;
                }

                string g1 = match.Groups["g1"].Value;
                string g2 = match.Groups["g2"].Value;
                if (IsValidFourByTwoBackupCode(g1, g2))
                {
                    existingRawMatches.Add(new SensitiveSpanMatch(
                        SensitiveDataCategory.ApiKeyOrToken,
                        rawStart,
                        rawEnd));
                    addedCount++;
                }
            }
        }

        return addedCount;
    }

    private static bool IsTrailingMultiGroupDigitCode(string cellText, int matchEnd, string matchedValue, char separator)
    {
        ReadOnlySpan<char> trailing = cellText.AsSpan(matchEnd).Trim();
        for (int i = 0; i < trailing.Length; i++)
        {
            if (trailing[i] is not (',' or '\uFF0C' or '.' or '\u3002' or ';' or '\uFF1B'))
            {
                return false;
            }
        }

        string[] groups = matchedValue.Split(separator);
        if (groups.Length < 3)
        {
            return false;
        }

        int digitGroupCount = 0;
        for (int i = 0; i < groups.Length; i++)
        {
            if (IsAllAsciiDigits(groups[i]))
            {
                digitGroupCount++;
            }
        }

        return digitGroupCount >= 2 && IsAllAsciiDigits(groups[^1]);
    }

    private static bool TryMatchWrappedTwoFactorTail(
        PixelRect previousLineBounds,
        ReconstructedLine currentLine,
        List<TableColumnCell> currentCells,
        PixelRect currentLineBounds,
        List<SensitiveSpanMatch> existingRawMatches)
    {
        if (currentCells.Count == 0 || string.IsNullOrWhiteSpace(currentLine.RawText))
        {
            return false;
        }

        TableColumnCell firstCell = currentCells[0];
        PixelRect targetBounds = firstCell.Bounds.IsEmpty ? currentLineBounds : firstCell.Bounds;
        if (!previousLineBounds.IsEmpty && !targetBounds.IsEmpty)
        {
            double refHeight = Math.Max(1.0, (previousLineBounds.Height + targetBounds.Height) * 0.5);
            int verticalGap = targetBounds.Top - previousLineBounds.Bottom;
            if (verticalGap > refHeight * TwoFactorWrappedTailMaxVerticalGapRatio ||
                verticalGap < -(int)Math.Ceiling(refHeight * CrossLineTouchOverlapToleranceRatio))
            {
                return false;
            }
        }

        Match match = WrappedTwoFactorTailRegex().Match(firstCell.RawText);
        if (!match.Success)
        {
            return false;
        }

        Group tailGroup = match.Groups["tail"];
        string after = match.Groups["after"].Value;
        if (!IsValidWrappedTwoFactorTailSuffix(after))
        {
            return false;
        }

        int rawStart = firstCell.RawStart + tailGroup.Index;
        int rawEnd = rawStart + tailGroup.Length;
        if (OverlapsExistingSpan(existingRawMatches, rawStart, rawEnd))
        {
            return false;
        }

        PixelRect tailBounds = MapSpanToImageRect(currentLine, rawStart, rawEnd);
        if (!previousLineBounds.IsEmpty && !tailBounds.IsEmpty && !HorizontallyOverlaps(previousLineBounds, tailBounds))
        {
            return false;
        }

        existingRawMatches.Add(new SensitiveSpanMatch(
            SensitiveDataCategory.ApiKeyOrToken,
            rawStart,
            rawEnd));
        return true;
    }

    private static bool IsValidWrappedTwoFactorTailSuffix(string after)
    {
        if (string.IsNullOrEmpty(after))
        {
            return true;
        }

        char first = after[0];
        if (char.IsAsciiLetterOrDigit(first) || first is '年' or '-' or '/' or '.' or ':')
        {
            return false;
        }

        string trimmed = after.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (trimmed[0] is '年' or '-' or '/' or '.' or ':')
        {
            return false;
        }

        if (trimmed.Length == 1 && trimmed[0] is ',' or '\uFF0C' or '\u3002' or ';' or '\uFF1B')
        {
            return true;
        }

        return (trimmed[0] == '(' && trimmed[^1] == ')' && trimmed.Length <= 10) ||
               (trimmed[0] == '\uFF08' && trimmed[^1] == '\uFF09' && trimmed.Length <= 10);
    }

    private static bool IsValidFourByNCode(string candidate, char separator)
    {
        string[] groups = candidate.Split(separator);
        if (groups.Length < 3)
        {
            return false;
        }

        string compact = string.Concat(groups);
        if (IsObviousPlaceholder(compact))
        {
            return false;
        }

        bool allSameGroup = true;
        int stopwordCount = 0;

        for (int i = 0; i < groups.Length; i++)
        {
            if (i > 0 && !groups[i].Equals(groups[0], StringComparison.OrdinalIgnoreCase))
            {
                allSameGroup = false;
            }

            if (CommonFourLetterEnglishWords.Contains(groups[i]))
            {
                stopwordCount++;
            }
        }

        if (allSameGroup || stopwordCount >= 2)
        {
            return false;
        }

        if (stopwordCount >= 1 &&
            IsAllAsciiDigits(groups[0]) &&
            IsAllAsciiDigits(groups[1]) &&
            IsYearAndMonthDayPair(groups[0], groups[1]))
        {
            return false;
        }

        return true;
    }

    private static bool IsValidFourByTwoBackupCode(string g1, string g2)
    {
        string compact = g1 + g2;
        if (IsObviousPlaceholder(compact))
        {
            return false;
        }

        bool g1AllDigits = IsAllAsciiDigits(g1);
        bool g2AllDigits = IsAllAsciiDigits(g2);
        bool hasDigit = g1AllDigits || g2AllDigits || ContainsAsciiDigit(compact);
        if (!hasDigit)
        {
            return false;
        }

        if (g1AllDigits && g2AllDigits && IsYearAndMonthDayPair(g1, g2))
        {
            return false;
        }

        if (CommonFourLetterEnglishWords.Contains(g1) || CommonFourLetterEnglishWords.Contains(g2))
        {
            return false;
        }

        return true;
    }

    private static bool IsYearAndMonthDayPair(string g1, string g2)
    {
        if (!int.TryParse(g1, NumberStyles.None, CultureInfo.InvariantCulture, out int year) ||
            year < 1900 ||
            year > 2099)
        {
            return false;
        }

        if (!int.TryParse(g2.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int month) ||
            !int.TryParse(g2.AsSpan(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int day))
        {
            return false;
        }

        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);
    }

    private static bool IsStrongSymbolTablePassword(string value, bool isQuoted)
    {
        if (value.Length < 8 || (!isQuoted && DottedCodeMemberAccessRegex().IsMatch(value)))
        {
            return false;
        }

        if (!ContainsStrongPasswordSymbol(value))
        {
            return false;
        }

        int classes = CountCharacterClasses(value, out _, out _, out _, out _);
        return classes >= 3 && ComputeShannonEntropy(value) >= 2.8;
    }

    private static bool ContainsStrongPasswordSymbol(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] is '!' or '@' or '#' or '$' or '%' or '^' or '&' or '*' or '+' or '=' or '?' or '~' or '/' or '\\' or '|' or ';' or ':' or '<' or '>')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPureSeparatorCell(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 2)
        {
            return false;
        }

        for (int i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] is not (':' or '\uFF1A' or '=' or '|' or '-' or '\u2014' or '*' or '\u2022'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAllAsciiDigits(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]))
            {
                return false;
            }
        }

        return text.Length > 0;
    }

    private static bool ContainsAsciiDigit(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsAsciiDigit(text[i]))
            {
                return true;
            }
        }

        return false;
    }
}
