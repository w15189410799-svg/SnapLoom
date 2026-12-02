using System.Text;
using System.Text.RegularExpressions;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 双轨行文本规范化与同行拆框合并：
/// - 将视觉上同行但被 OCR 拆散的多个 OcrLine 逻辑合并并按 X 排序；
/// - 保留 RawText 与 WordSegment 精确映射，构建 NormText 与逐字符 [rawStart, rawEnd) 反向索引；
/// - 专项归一化邮箱域名 OCR 错识（℃ om / £ om / · com / . com / 163 om / 断空手机号邮箱）及厂商密钥破折号错识（一 / ·）。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private const double SameLineYCenterThresholdRatio = 0.45;

    private readonly record struct TextNormalizationEdit(int RawStart, int RawEnd, string Replacement);

    private sealed class SameLineCluster
    {
        public List<(OcrLine Line, PixelRect Bounds)> Members { get; } = [];
        public double YCenterSum { get; set; }
        public double HeightSum { get; set; }

        public double AverageYCenter => YCenterSum / Members.Count;
        public double AverageHeight => HeightSum / Members.Count;
    }

    [GeneratedRegex(
        @"(?<=[A-Za-z0-9._%+-]@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)(?<noise>\s*(?:\u2103|\u00B0[Cc]|\u00A3)\s*om)(?![A-Za-z0-9_-])(?!\.[A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex EmailDomainCelsiusOrPoundRegex();

    [GeneratedRegex(
        @"(?<=[A-Za-z0-9._%+-]@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)(?<noise>(?:\s*[\u00B7\u2022\u3002]\s*|\s+\.\s*|\.\s+)(?<tld>com|cn|net|org|io))(?![A-Za-z0-9_-])(?!\.[A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex EmailDomainSpacedDotTldRegex();

    [GeneratedRegex(
        @"(?<=[A-Za-z0-9._%+-]@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)(?<noise>[ ]{1,2}(?:om|com))(?![A-Za-z0-9_-])(?!\.[A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex EmailDomainDroppedDotComRegex();

    [GeneratedRegex(
        @"(?<![0-9A-Za-z])(?<local>1(?:\d{0,9}(?: \d{1,10}){1,3}))(?=@[A-Za-z0-9-]+)",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex EmailSplitPhoneLocalRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_])(?:sk(?:-|(?:\s*[\u4E00\u00B7\u2014\u2013\uFF0D]\s*))(?:(?:proj|ant|svcacct|or(?:-|(?:\s*[\u4E00\u00B7\u2014\u2013\uFF0D]\s*))v1)(?:-|(?:\s*[\u4E00\u00B7\u2014\u2013\uFF0D]\s*))(?=[A-Za-z0-9_-]{10,})|(?=[A-Za-z0-9_-]{16,}))|(?:glpat(?:\s*[\u4E00\u00B7\u2014\u2013\uFF0D]\s*)(?=[A-Za-z0-9_-]{16,}))|(?:xox[baprs](?:\s*[\u4E00\u00B7\u2014\u2013\uFF0D]\s*)(?=[A-Za-z0-9_-]{10,})))",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex VendorPrefixNoisyDashRegex();

    [GeneratedRegex(
        @"\s*[\u4E00\u00B7\u2014\u2013\uFF0D]\s*",
        RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex NoisyDashTokenRegex();

    internal static IReadOnlyList<OcrLine> MergeFragmentedSameLineOcrLines(IReadOnlyList<OcrLine> lines)
    {
        if (lines.Count <= 1)
        {
            return lines;
        }

        List<(OcrLine Line, PixelRect Bounds, double YCenter)> valid = new(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            PixelRect bounds = ResolveEffectiveLineBounds(lines[i]);
            if (bounds.IsEmpty)
            {
                continue;
            }

            valid.Add((lines[i], bounds, bounds.Top + (bounds.Height * 0.5)));
        }

        if (valid.Count <= 1)
        {
            return valid.Count == 0 ? [] : [valid[0].Line];
        }

        valid.Sort(static (a, b) =>
        {
            int yCmp = a.YCenter.CompareTo(b.YCenter);
            return yCmp != 0 ? yCmp : a.Bounds.Left.CompareTo(b.Bounds.Left);
        });

        List<SameLineCluster> clusters = new(valid.Count);
        for (int i = 0; i < valid.Count; i++)
        {
            (OcrLine line, PixelRect bounds, double yCenter) = valid[i];
            SameLineCluster? bestCluster = null;
            double bestDelta = double.MaxValue;

            for (int c = 0; c < clusters.Count; c++)
            {
                SameLineCluster cluster = clusters[c];
                double avgHeight = Math.Max(1.0, (cluster.AverageHeight + bounds.Height) * 0.5);
                double delta = Math.Abs(yCenter - cluster.AverageYCenter);
                if (delta >= SameLineYCenterThresholdRatio * avgHeight || delta >= bestDelta)
                {
                    continue;
                }

                if (HasHorizontalOverlapWithCluster(cluster, bounds))
                {
                    continue;
                }

                bestCluster = cluster;
                bestDelta = delta;
            }

            if (bestCluster is null)
            {
                SameLineCluster created = new();
                created.Members.Add((line, bounds));
                created.YCenterSum = yCenter;
                created.HeightSum = bounds.Height;
                clusters.Add(created);
            }
            else
            {
                bestCluster.Members.Add((line, bounds));
                bestCluster.YCenterSum += yCenter;
                bestCluster.HeightSum += bounds.Height;
            }
        }

        List<(OcrLine Line, PixelRect Bounds)> merged = new(clusters.Count);
        for (int c = 0; c < clusters.Count; c++)
        {
            SameLineCluster cluster = clusters[c];
            if (cluster.Members.Count == 1)
            {
                merged.Add(cluster.Members[0]);
                continue;
            }

            cluster.Members.Sort(static (a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
            List<OcrWord> words = [];
            StringBuilder textBuilder = new();
            bool allMembersHaveText = true;
            int minLeft = int.MaxValue;
            int minTop = int.MaxValue;
            int maxRight = int.MinValue;
            int maxBottom = int.MinValue;

            for (int m = 0; m < cluster.Members.Count; m++)
            {
                (OcrLine memberLine, PixelRect memberBounds) = cluster.Members[m];
                bool memberHasValidWords = false;
                for (int w = 0; w < memberLine.Words.Count; w++)
                {
                    OcrWord word = memberLine.Words[w];
                    if (!word.Bounds.IsEmpty && !string.IsNullOrWhiteSpace(word.Text))
                    {
                        words.Add(word);
                        memberHasValidWords = true;
                    }
                }

                if (!string.IsNullOrWhiteSpace(memberLine.Text))
                {
                    if (textBuilder.Length > 0)
                    {
                        textBuilder.Append(' ');
                    }

                    textBuilder.Append(memberLine.Text.Trim());
                }
                else if (memberHasValidWords)
                {
                    allMembersHaveText = false;
                }

                minLeft = Math.Min(minLeft, memberBounds.Left);
                minTop = Math.Min(minTop, memberBounds.Top);
                maxRight = Math.Max(maxRight, memberBounds.Right);
                maxBottom = Math.Max(maxBottom, memberBounds.Bottom);
            }

            PixelRect unionBounds = maxRight > minLeft && maxBottom > minTop
                ? new PixelRect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop)
                : PixelRect.Empty;

            string mergedText = allMembersHaveText ? textBuilder.ToString() : string.Empty;
            merged.Add((new OcrLine(mergedText, words, unionBounds), unionBounds));
        }

        merged.Sort(static (a, b) =>
        {
            int topCmp = a.Bounds.Top.CompareTo(b.Bounds.Top);
            return topCmp != 0 ? topCmp : a.Bounds.Left.CompareTo(b.Bounds.Left);
        });

        List<OcrLine> result = new(merged.Count);
        for (int i = 0; i < merged.Count; i++)
        {
            result.Add(merged[i].Line);
        }

        return result;
    }

    internal static (string NormText, int[] NormToRawStart, int[] NormToRawEnd) BuildNormalizedTrack(string rawText)
    {
        if (string.IsNullOrEmpty(rawText))
        {
            return (string.Empty, [], []);
        }

        List<TextNormalizationEdit>? edits = CollectNormalizationEdits(rawText);
        if (edits is null || edits.Count == 0)
        {
            int[] identityStart = new int[rawText.Length];
            int[] identityEnd = new int[rawText.Length];
            for (int i = 0; i < rawText.Length; i++)
            {
                identityStart[i] = i;
                identityEnd[i] = i + 1;
            }

            return (rawText, identityStart, identityEnd);
        }

        edits.Sort(static (a, b) =>
        {
            int startCmp = a.RawStart.CompareTo(b.RawStart);
            return startCmp != 0 ? startCmp : b.RawEnd.CompareTo(a.RawEnd);
        });

        StringBuilder builder = new(rawText.Length);
        List<int> mapStart = new(rawText.Length);
        List<int> mapEnd = new(rawText.Length);
        int cursor = 0;

        for (int e = 0; e < edits.Count; e++)
        {
            TextNormalizationEdit edit = edits[e];
            if (edit.RawStart < cursor || edit.RawEnd < edit.RawStart || edit.RawEnd > rawText.Length)
            {
                continue;
            }

            for (int i = cursor; i < edit.RawStart; i++)
            {
                builder.Append(rawText[i]);
                mapStart.Add(i);
                mapEnd.Add(i + 1);
            }

            if (edit.Replacement.Length > 0)
            {
                int mappedStart = edit.RawStart;
                int mappedEnd = edit.RawEnd;
                while (mappedStart < mappedEnd && rawText[mappedStart] == ' ')
                {
                    mappedStart++;
                }

                while (mappedEnd > mappedStart && rawText[mappedEnd - 1] == ' ')
                {
                    mappedEnd--;
                }

                if (mappedEnd <= mappedStart)
                {
                    mappedStart = edit.RawStart;
                    mappedEnd = edit.RawEnd;
                }

                for (int r = 0; r < edit.Replacement.Length; r++)
                {
                    builder.Append(edit.Replacement[r]);
                    mapStart.Add(mappedStart);
                    mapEnd.Add(mappedEnd);
                }
            }

            cursor = edit.RawEnd;
        }

        for (int i = cursor; i < rawText.Length; i++)
        {
            builder.Append(rawText[i]);
            mapStart.Add(i);
            mapEnd.Add(i + 1);
        }

        return (builder.ToString(), mapStart.ToArray(), mapEnd.ToArray());
    }

    private static List<TextNormalizationEdit>? CollectNormalizationEdits(string rawText)
    {
        List<TextNormalizationEdit>? edits = null;

        if (rawText.Contains('@', StringComparison.Ordinal))
        {
            foreach (Match match in EmailDomainCelsiusOrPoundRegex().Matches(rawText))
            {
                Group noise = match.Groups["noise"];
                edits ??= [];
                edits.Add(new TextNormalizationEdit(noise.Index, noise.Index + noise.Length, ".com"));
            }

            foreach (Match match in EmailDomainSpacedDotTldRegex().Matches(rawText))
            {
                Group noise = match.Groups["noise"];
                string tld = match.Groups["tld"].Value.ToLowerInvariant();
                edits ??= [];
                edits.Add(new TextNormalizationEdit(noise.Index, noise.Index + noise.Length, "." + tld));
            }

            foreach (Match match in EmailDomainDroppedDotComRegex().Matches(rawText))
            {
                Group noise = match.Groups["noise"];
                edits ??= [];
                edits.Add(new TextNormalizationEdit(noise.Index, noise.Index + noise.Length, ".com"));
            }

            Regex splitLocalRegex = EmailSplitPhoneLocalRegex();
            int localSearchIndex = 0;
            while (localSearchIndex < rawText.Length)
            {
                Match match = splitLocalRegex.Match(rawText, localSearchIndex);
                if (!match.Success)
                {
                    break;
                }

                Group localGroup = match.Groups["local"];
                string localVal = localGroup.Value;
                int digitCount = 0;
                char secondDigit = '\0';

                for (int k = 0; k < localVal.Length; k++)
                {
                    char c = localVal[k];
                    if (char.IsAsciiDigit(c))
                    {
                        digitCount++;
                        if (digitCount == 2)
                        {
                            secondDigit = c;
                        }
                    }
                }

                if (digitCount != 11 || secondDigit < '3' || secondDigit > '9')
                {
                    localSearchIndex = Math.Max(localSearchIndex + 1, match.Index + 1);
                    continue;
                }

                edits ??= [];
                for (int k = 0; k < localVal.Length; k++)
                {
                    if (localVal[k] == ' ')
                    {
                        int spaceIndex = localGroup.Index + k;
                        edits.Add(new TextNormalizationEdit(spaceIndex, spaceIndex + 1, string.Empty));
                    }
                }

                localSearchIndex = Math.Max(localSearchIndex + 1, match.Index + match.Length);
            }
        }

        if (ContainsNoisyDashChar(rawText))
        {
            foreach (Match match in VendorPrefixNoisyDashRegex().Matches(rawText))
            {
                if (!ContainsNoisyDashChar(match.Value))
                {
                    continue;
                }

                foreach (Match dashMatch in NoisyDashTokenRegex().Matches(match.Value))
                {
                    edits ??= [];
                    int rawStart = match.Index + dashMatch.Index;
                    edits.Add(new TextNormalizationEdit(rawStart, rawStart + dashMatch.Length, "-"));
                }
            }
        }

        return edits;
    }

    private static bool ContainsNoisyDashChar(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is '\u4E00' or '\u00B7' or '\u2014' or '\u2013' or '\uFF0D')
            {
                return true;
            }
        }

        return false;
    }

    private static PixelRect ResolveEffectiveLineBounds(OcrLine line)
    {
        if (!line.Bounds.IsEmpty)
        {
            return line.Bounds;
        }

        bool hasBounds = false;
        int minLeft = 0;
        int minTop = 0;
        int maxRight = 0;
        int maxBottom = 0;

        for (int i = 0; i < line.Words.Count; i++)
        {
            PixelRect wordBounds = line.Words[i].Bounds;
            if (wordBounds.IsEmpty || string.IsNullOrWhiteSpace(line.Words[i].Text))
            {
                continue;
            }

            if (!hasBounds)
            {
                minLeft = wordBounds.Left;
                minTop = wordBounds.Top;
                maxRight = wordBounds.Right;
                maxBottom = wordBounds.Bottom;
                hasBounds = true;
            }
            else
            {
                minLeft = Math.Min(minLeft, wordBounds.Left);
                minTop = Math.Min(minTop, wordBounds.Top);
                maxRight = Math.Max(maxRight, wordBounds.Right);
                maxBottom = Math.Max(maxBottom, wordBounds.Bottom);
            }
        }

        return hasBounds && maxRight > minLeft && maxBottom > minTop
            ? new PixelRect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop)
            : PixelRect.Empty;
    }

    private static bool HasHorizontalOverlapWithCluster(SameLineCluster cluster, PixelRect candidate)
    {
        for (int i = 0; i < cluster.Members.Count; i++)
        {
            PixelRect existing = cluster.Members[i].Bounds;
            if (Math.Min(existing.Right, candidate.Right) > Math.Max(existing.Left, candidate.Left))
            {
                return true;
            }
        }

        return false;
    }
}
