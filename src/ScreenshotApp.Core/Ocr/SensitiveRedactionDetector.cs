using System.Collections.ObjectModel;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 纯 Core 高置信敏感信息检测与打码规划引擎：
/// - 在单行内跨 OcrWord 重构规范化文本并维护字符级反向映射；
/// - 执行 5 大高置信规则与严格误报抑制（保键打值）；
/// - 将命中区间精准映射为物理像素打码矩形（兼容负坐标副屏），自动合并同行重叠/紧邻区域。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    internal readonly record struct WordSegment(OcrWord Word, string Text, int StartIndex, int EndIndex);

    internal sealed record ReconstructedLine(
        string RawText,
        IReadOnlyList<WordSegment> Segments,
        string NormText,
        int[] NormToRawStart,
        int[] NormToRawEnd)
    {
        public (int RawStart, int RawEnd) MapNormSpanToRawSpan(int normStart, int normEnd)
        {
            if (normEnd <= normStart || NormText.Length == 0)
            {
                return (0, 0);
            }

            int clampedStart = Math.Clamp(normStart, 0, NormText.Length - 1);
            int clampedEndExclusive = Math.Clamp(normEnd, clampedStart + 1, NormText.Length);

            int rawStart = NormToRawStart[clampedStart];
            int rawEnd = NormToRawEnd[clampedEndExclusive - 1];
            for (int i = clampedStart; i < clampedEndExclusive; i++)
            {
                if (NormToRawStart[i] < rawStart)
                {
                    rawStart = NormToRawStart[i];
                }

                if (NormToRawEnd[i] > rawEnd)
                {
                    rawEnd = NormToRawEnd[i];
                }
            }

            return (rawStart, rawEnd);
        }
    }

    internal readonly record struct SensitiveSpanMatch(SensitiveDataCategory Category, int StartIndex, int EndIndex);

    public static SensitiveRedactionPlan Detect(
        OcrRecognitionResult? ocrResult,
        PixelRect selectionBounds,
        SensitiveRedactionOptions? options = null)
    {
        if (ocrResult is null || !ocrResult.HasText || selectionBounds.IsEmpty)
        {
            return SensitiveRedactionPlan.Empty;
        }

        SensitiveRedactionOptions effectiveOptions = options ?? SensitiveRedactionOptions.Default;
        int padX = Math.Max(0, effectiveOptions.HorizontalPaddingPixels);
        int padY = Math.Max(0, effectiveOptions.VerticalPaddingPixels);
        int mergeGap = Math.Max(0, effectiveOptions.MergeGapPixels);

        IReadOnlyList<OcrLine> logicalLines = MergeFragmentedSameLineOcrLines(ocrResult.Lines);
        List<ReconstructedLine> reconstructedLines = new(logicalLines.Count);
        for (int i = 0; i < logicalLines.Count; i++)
        {
            ReconstructedLine reconstructed = BuildReconstructedLine(logicalLines[i]);
            if (reconstructed.RawText.Length == 0 || reconstructed.Segments.Count == 0)
            {
                continue;
            }

            reconstructedLines.Add(reconstructed);
        }

        if (reconstructedLines.Count == 0)
        {
            return SensitiveRedactionPlan.Empty;
        }

        List<SensitiveSpanMatch>[] rawMatchesPerLine = new List<SensitiveSpanMatch>[reconstructedLines.Count];
        for (int i = 0; i < reconstructedLines.Count; i++)
        {
            ReconstructedLine reconstructed = reconstructedLines[i];
            List<SensitiveSpanMatch> normMatches = FindMatchesInLine(reconstructed.NormText, effectiveOptions);
            List<SensitiveSpanMatch> rawMatches = new(normMatches.Count);

            for (int m = 0; m < normMatches.Count; m++)
            {
                SensitiveSpanMatch normMatch = normMatches[m];
                (int rawStart, int rawEnd) = reconstructed.MapNormSpanToRawSpan(normMatch.StartIndex, normMatch.EndIndex);
                if (rawEnd > rawStart)
                {
                    rawMatches.Add(new SensitiveSpanMatch(normMatch.Category, rawStart, rawEnd));
                }
            }

            rawMatchesPerLine[i] = rawMatches;
        }

        if (effectiveOptions.DetectApiKeyOrToken)
        {
            CollectSameRowTableSecretMatches(reconstructedLines, rawMatchesPerLine);
            CollectServerPanelHighEntropyTablePasswordMatches(reconstructedLines, rawMatchesPerLine);
            if (reconstructedLines.Count >= 2)
            {
                CollectCrossLineFormSecretMatches(reconstructedLines, rawMatchesPerLine);
            }

            CollectTwoFactorAndBackupCodeMatches(reconstructedLines, rawMatchesPerLine);
        }

        if (effectiveOptions.DetectAccountAndServerFields)
        {
            CollectAccountAndServerFieldMatches(reconstructedLines, rawMatchesPerLine);
        }

        List<SensitiveRedactionRegion> labeledRegions = [];
        Dictionary<SensitiveDataCategory, int> categoryCounts = [];
        int totalMatches = 0;

        for (int i = 0; i < reconstructedLines.Count; i++)
        {
            List<SensitiveSpanMatch> rawMatches = rawMatchesPerLine[i];
            if (rawMatches.Count == 0)
            {
                continue;
            }

            ReconstructedLine reconstructed = reconstructedLines[i];
            List<SensitiveSpanMatch> deduplicated = DeduplicateSpans(rawMatches);
            for (int m = 0; m < deduplicated.Count; m++)
            {
                SensitiveSpanMatch span = deduplicated[m];
                PixelRect relativeRect = MapSpanToImageRect(reconstructed, span.StartIndex, span.EndIndex);
                if (relativeRect.IsEmpty)
                {
                    continue;
                }

                ComputeSafeHorizontalPaddings(
                    reconstructed,
                    deduplicated,
                    span,
                    relativeRect,
                    padX,
                    out int safePadLeft,
                    out int safePadRight);
                PixelRect physicalRect = TranslatePadAndClamp(
                    relativeRect,
                    selectionBounds,
                    safePadLeft,
                    safePadRight,
                    padY);
                if (physicalRect.IsEmpty)
                {
                    continue;
                }

                labeledRegions.Add(new SensitiveRedactionRegion(physicalRect, span.Category));
                totalMatches++;
                categoryCounts[span.Category] = categoryCounts.TryGetValue(span.Category, out int count)
                    ? count + 1
                    : 1;
            }
        }

        if (labeledRegions.Count == 0)
        {
            return SensitiveRedactionPlan.Empty;
        }

        IReadOnlyList<SensitiveRedactionRegion> mergedLabeledRegions = MergeAdjacentOrOverlappingLabeledRegions(
            labeledRegions,
            selectionBounds,
            mergeGap);
        PixelRect[] mergedRegions = new PixelRect[mergedLabeledRegions.Count];
        for (int i = 0; i < mergedLabeledRegions.Count; i++)
        {
            mergedRegions[i] = mergedLabeledRegions[i].Bounds;
        }

        return new SensitiveRedactionPlan(
            Array.AsReadOnly(mergedRegions),
            new ReadOnlyDictionary<SensitiveDataCategory, int>(categoryCounts),
            totalMatches,
            mergedLabeledRegions);
    }

    internal static ReconstructedLine BuildReconstructedLine(OcrLine line)
    {
        if (line.Words.Count == 0)
        {
            return new ReconstructedLine(string.Empty, [], string.Empty, [], []);
        }

        List<(OcrWord Word, string Trimmed)> validWords = new(line.Words.Count);
        int lineHeight = line.Bounds.IsEmpty ? 0 : line.Bounds.Height;

        for (int i = 0; i < line.Words.Count; i++)
        {
            OcrWord word = line.Words[i];
            if (word.Bounds.IsEmpty || string.IsNullOrWhiteSpace(word.Text))
            {
                continue;
            }

            string trimmed = word.Text.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            validWords.Add((word, trimmed));
            if (word.Bounds.Height > lineHeight)
            {
                lineHeight = word.Bounds.Height;
            }
        }

        if (validWords.Count == 0)
        {
            return new ReconstructedLine(string.Empty, [], string.Empty, [], []);
        }

        bool[]? hasLineTextWhitespaceBefore = TryAlignWordsWhitespaceWithLineText(line.Text, validWords);

        StringBuilder builder = new();
        List<WordSegment> segments = new(validWords.Count);

        for (int i = 0; i < validWords.Count; i++)
        {
            (OcrWord word, string text) = validWords[i];
            if (i > 0)
            {
                (OcrWord prevWord, string prevText) = validWords[i - 1];
                // 第一优先级：对齐 line.Text 原文空白结构
                // 原文零空白（如 RapidOcrNet 逐字 CTC 框 ["u","s","e","r"]）通常直接相连；
                // 但若相邻词框存在明显跨词/跨列宽间距（> maxConnectorGap），仍回退插空格防原文漏空格导致漏检；
                // 原文有空白时继续复用紧连接符规则（保留对 WinRT 在 @/./-/汉字间误插空格的容错）。
                bool insertSpace = hasLineTextWhitespaceBefore is not null
                    ? HasWideInterWordGap(prevWord, word, lineHeight) ||
                      (hasLineTextWhitespaceBefore[i] &&
                       ShouldInsertSpaceBetweenWords(
                           prevWord,
                           prevText,
                           word,
                           text,
                           lineHeight,
                           allowTightSingleCharFallback: false))
                    : ShouldInsertSpaceBetweenWords(
                        prevWord,
                        prevText,
                        word,
                        text,
                        lineHeight,
                        allowTightSingleCharFallback: true);

                if (insertSpace)
                {
                    builder.Append(' ');
                }
            }

            int startIndex = builder.Length;
            builder.Append(text);
            segments.Add(new WordSegment(word, text, startIndex, startIndex + text.Length));
        }

        string rawText = builder.ToString();
        (string normText, int[] normToRawStart, int[] normToRawEnd) = BuildNormalizedTrack(rawText);
        return new ReconstructedLine(rawText, segments, normText, normToRawStart, normToRawEnd);
    }

    private static bool[]? TryAlignWordsWhitespaceWithLineText(
        string? lineText,
        List<(OcrWord Word, string Trimmed)> validWords)
    {
        if (string.IsNullOrWhiteSpace(lineText) || validWords.Count <= 1)
        {
            return null;
        }

        bool[] hasWhitespaceBefore = new bool[validWords.Count];
        int cursor = 0;

        for (int i = 0; i < validWords.Count; i++)
        {
            int wsStart = cursor;
            while (cursor < lineText.Length && char.IsWhiteSpace(lineText[cursor]))
            {
                cursor++;
            }

            bool hadWhitespace = cursor > wsStart;
            string token = validWords[i].Trimmed;
            if (cursor + token.Length > lineText.Length ||
                !lineText.AsSpan(cursor, token.Length).Equals(token.AsSpan(), StringComparison.Ordinal))
            {
                if (!TryResyncAlignmentCursor(lineText, validWords, i, ref cursor, out bool resyncHadWhitespace))
                {
                    return null;
                }

                hadWhitespace = hadWhitespace || resyncHadWhitespace;
            }

            hasWhitespaceBefore[i] = i > 0 && hadWhitespace;
            cursor += token.Length;
        }

        return hasWhitespaceBefore;
    }

    private static bool TryResyncAlignmentCursor(
        string lineText,
        List<(OcrWord Word, string Trimmed)> validWords,
        int wordIndex,
        ref int cursor,
        out bool skippedWhitespace)
    {
        skippedWhitespace = false;
        string token = validWords[wordIndex].Trimmed;
        const int maxSkippedChars = 4;
        int maxProbe = Math.Min(lineText.Length - token.Length, cursor + maxSkippedChars);
        bool sawWhitespace = false;

        for (int probe = cursor + 1; probe <= maxProbe; probe++)
        {
            char skippedChar = lineText[probe - 1];
            if (char.IsWhiteSpace(skippedChar) || skippedChar is ':' or '\uFF1A' or '=')
            {
                sawWhitespace = true;
            }

            if (!lineText.AsSpan(probe, token.Length).Equals(token.AsSpan(), StringComparison.Ordinal))
            {
                continue;
            }

            bool nextConfirmed = wordIndex == validWords.Count - 1;
            if (!nextConfirmed)
            {
                int afterToken = probe + token.Length;
                while (afterToken < lineText.Length && char.IsWhiteSpace(lineText[afterToken]))
                {
                    afterToken++;
                }

                string nextToken = validWords[wordIndex + 1].Trimmed;
                nextConfirmed = afterToken + nextToken.Length <= lineText.Length &&
                                lineText.AsSpan(afterToken, nextToken.Length).Equals(nextToken.AsSpan(), StringComparison.Ordinal);
            }

            if (nextConfirmed)
            {
                cursor = probe;
                skippedWhitespace = sawWhitespace;
                return true;
            }
        }

        return false;
    }

    private static bool HasWideInterWordGap(OcrWord previousWord, OcrWord currentWord, int lineHeight)
    {
        int gap = currentWord.Bounds.Left - previousWord.Bounds.Right;
        int refHeight = Math.Max(1, Math.Max(lineHeight, Math.Max(previousWord.Bounds.Height, currentWord.Bounds.Height)));
        int maxConnectorGap = Math.Max(8, (int)Math.Ceiling(refHeight * 0.65));
        return gap > maxConnectorGap;
    }

    private static bool ShouldInsertSpaceBetweenWords(
        OcrWord previousWord,
        string previousText,
        OcrWord currentWord,
        string currentText,
        int lineHeight,
        bool allowTightSingleCharFallback)
    {
        int gap = currentWord.Bounds.Left - previousWord.Bounds.Right;
        int refHeight = Math.Max(1, Math.Max(lineHeight, Math.Max(previousWord.Bounds.Height, currentWord.Bounds.Height)));
        int maxConnectorGap = Math.Max(8, (int)Math.Ceiling(refHeight * 0.65));
        if (gap > maxConnectorGap)
        {
            return true;
        }

        char prevLast = previousText[^1];
        char nextFirst = currentText[0];

        if (prevLast == '@' || nextFirst == '@')
        {
            return false;
        }

        if (OcrTextFormatter.IsCjkCharacter(prevLast) && OcrTextFormatter.IsCjkCharacter(nextFirst))
        {
            return false;
        }

        if (IsTightConnector(prevLast) || IsTightConnector(nextFirst))
        {
            return false;
        }

        if (previousText == "+" && char.IsAsciiDigit(nextFirst))
        {
            return false;
        }

        if (nextFirst == '.' || previousText == ".")
        {
            return false;
        }

        if (prevLast == '.')
        {
            int tightGap = Math.Max(3, (int)Math.Ceiling(refHeight * 0.25));
            if (gap <= tightGap)
            {
                return false;
            }

            if (IsDigitsAndDotsOnly(previousText) && char.IsAsciiDigit(nextFirst))
            {
                return false;
            }
        }

        if (allowTightSingleCharFallback &&
            previousText.Length == 1 &&
            currentText.Length == 1 &&
            IsSingleCharAsciiOrSymbol(prevLast) &&
            IsSingleCharAsciiOrSymbol(nextFirst))
        {
            int tightCharGap = Math.Max(2, (int)Math.Floor(refHeight * 0.18));
            if (gap <= tightCharGap)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSingleCharAsciiOrSymbol(char c)
    {
        if (char.IsWhiteSpace(c) ||
            OcrTextFormatter.IsCjkCharacter(c) ||
            OcrTextFormatter.IsFullwidthCjkPunctuation(c))
        {
            return false;
        }

        return (c >= '\u0021' && c <= '\u007E') ||
               char.IsPunctuation(c) ||
               char.IsSymbol(c);
    }

    private static bool IsTightConnector(char c)
    {
        return c is '-' or '_' or '/' or ':' or '\uFF1A' or '=' or '?' or '&';
    }

    private static bool IsDigitsAndDotsOnly(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!char.IsAsciiDigit(c) && c != '.')
            {
                return false;
            }
        }

        return text.Length > 0;
    }

    private static List<SensitiveSpanMatch> DeduplicateSpans(List<SensitiveSpanMatch> rawMatches)
    {
        rawMatches.Sort(static (a, b) =>
        {
            int startCmp = a.StartIndex.CompareTo(b.StartIndex);
            if (startCmp != 0)
            {
                return startCmp;
            }

            int lenCmp = (b.EndIndex - b.StartIndex).CompareTo(a.EndIndex - a.StartIndex);
            if (lenCmp != 0)
            {
                return lenCmp;
            }

            return GetCategoryPriority(a.Category).CompareTo(GetCategoryPriority(b.Category));
        });

        List<SensitiveSpanMatch> accepted = new(rawMatches.Count);
        for (int i = 0; i < rawMatches.Count; i++)
        {
            SensitiveSpanMatch candidate = rawMatches[i];
            if (candidate.EndIndex <= candidate.StartIndex)
            {
                continue;
            }

            if (accepted.Count == 0)
            {
                accepted.Add(candidate);
                continue;
            }

            SensitiveSpanMatch last = accepted[^1];
            if (candidate.StartIndex >= last.EndIndex)
            {
                accepted.Add(candidate);
                continue;
            }

            if (candidate.EndIndex <= last.EndIndex)
            {
                continue;
            }

            if (candidate.Category == last.Category)
            {
                accepted[^1] = last with { EndIndex = candidate.EndIndex };
            }
            else
            {
                accepted.Add(candidate with { StartIndex = last.EndIndex });
            }
        }

        return accepted;
    }

    private static int GetCategoryPriority(SensitiveDataCategory category)
    {
        return category switch
        {
            SensitiveDataCategory.ApiKeyOrToken => 0,
            SensitiveDataCategory.IdCard => 1,
            SensitiveDataCategory.Email => 2,
            SensitiveDataCategory.PhoneNumber => 3,
            SensitiveDataCategory.IpAddress => 4,
            SensitiveDataCategory.AccountOrServerField => 5,
            _ => 6
        };
    }
}
