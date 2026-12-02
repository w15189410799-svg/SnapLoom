using System.Text;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

public static partial class OcrLayoutTextFormatter
{
    private sealed class MultiColLogicalRow
    {
        public StringBuilder[] Cells { get; }
        public PixelRect[] LastBounds { get; }
        public string[] LastTexts { get; }
        public bool[] HasCol { get; }
        public int FilledCount { get; set; }
        public double LastRowBottom { get; set; }

        public MultiColLogicalRow(int colCount)
        {
            Cells = new StringBuilder[colCount];
            LastBounds = new PixelRect[colCount];
            LastTexts = new string[colCount];
            HasCol = new bool[colCount];
            for (int c = 0; c < colCount; c++)
            {
                Cells[c] = new StringBuilder();
                LastBounds[c] = PixelRect.Empty;
                LastTexts[c] = string.Empty;
            }
        }
    }

    private static void AppendFormattedMultiColumnTableBand(
        MultiColTableBand band,
        double medianHeight,
        List<string> outputLines)
    {
        List<MultiColRowSplit> splits = band.Splits;
        List<(int SplitIndex, double Gap)> gapSamples = CollectMultiColSameColumnGaps(splits, band.ColumnCount);

        bool hasBimodalSpacing = TryDetectMultiColIntraCellGapThreshold(
            splits,
            gapSamples,
            band,
            medianHeight,
            out double intraCellThreshold,
            out double highClusterMin);

        MultiColLogicalRow current = CreateMultiColLogicalRow(splits[0], band.ColumnCount);
        for (int i = 1; i < splits.Count; i++)
        {
            MultiColRowSplit curr = splits[i];
            bool merge = ShouldMergeMultiColVisualRow(
                current,
                curr,
                hasBimodalSpacing,
                intraCellThreshold,
                highClusterMin,
                band,
                medianHeight);

            if (merge)
            {
                MergeIntoMultiColLogicalRow(current, curr);
            }
            else
            {
                FlushMultiColLogicalRow(current, outputLines);
                current = CreateMultiColLogicalRow(curr, band.ColumnCount);
            }
        }

        FlushMultiColLogicalRow(current, outputLines);
    }

    private static List<(int SplitIndex, double Gap)> CollectMultiColSameColumnGaps(
        List<MultiColRowSplit> splits,
        int colCount)
    {
        List<(int SplitIndex, double Gap)> samples = new(splits.Count);
        if (splits.Count < 2)
        {
            return samples;
        }

        PixelRect[] lastBounds = new PixelRect[colCount];
        for (int c = 0; c < colCount; c++)
        {
            lastBounds[c] = splits[0].Slots[c].HasValue ? splits[0].Slots[c].Bounds : PixelRect.Empty;
        }

        for (int i = 1; i < splits.Count; i++)
        {
            MultiColRowSplit curr = splits[i];
            double minGap = double.MaxValue;
            bool hasSample = false;

            for (int c = 0; c < colCount; c++)
            {
                if (!curr.Slots[c].HasValue)
                {
                    continue;
                }

                if (!lastBounds[c].IsEmpty)
                {
                    double gap = curr.Slots[c].Bounds.Top - lastBounds[c].Bottom;
                    if (!hasSample || gap < minGap)
                    {
                        minGap = gap;
                        hasSample = true;
                    }
                }

                lastBounds[c] = curr.Slots[c].Bounds;
            }

            if (hasSample)
            {
                samples.Add((i, minGap));
            }
        }

        return samples;
    }

    private static bool TryDetectMultiColIntraCellGapThreshold(
        List<MultiColRowSplit> splits,
        List<(int SplitIndex, double Gap)> gapSamples,
        MultiColTableBand band,
        double medianHeight,
        out double threshold,
        out double highClusterMin)
    {
        threshold = 0;
        highClusterMin = 0;
        int gapCount = gapSamples.Count;
        if (gapCount < 2)
        {
            return false;
        }

        double[] sorted = new double[gapCount];
        for (int i = 0; i < gapCount; i++)
        {
            sorted[i] = gapSamples[i].Gap;
        }

        Array.Sort(sorted);

        double maxIntraGap = medianHeight * TableIntraCellMaxGapRatio;
        double maxCrossRowHighMin = medianHeight * TableBimodalMaxCrossRowGapRatio;
        double minJump = Math.Max(3.0, medianHeight * TableBimodalMinJumpRatio);

        for (int s = 1; s < gapCount; s++)
        {
            double lowMax = sorted[s - 1];
            double highMin = sorted[s];
            double jump = highMin - lowMax;
            if (lowMax > maxIntraGap || highMin > maxCrossRowHighMin || jump < minJump)
            {
                continue;
            }

            int highCount = gapCount - s;
            if (gapCount >= 3 && highCount < 2)
            {
                continue;
            }

            double lowSum = 0;
            for (int i = 0; i < s; i++)
            {
                lowSum += sorted[i];
            }

            double lowMean = lowSum / s;
            double highMedian = ComputeMedianDouble(sorted, s, highCount);
            double clampedLowMean = Math.Max(1.0, lowMean);
            if (highMedian < Math.Max(clampedLowMean * TableBimodalMinRelativeRatio, lowMean + (medianHeight * 0.30)))
            {
                continue;
            }

            if (splits.Count >= 4)
            {
                bool hasBodyHighGap = false;
                for (int k = 0; k < gapCount; k++)
                {
                    if (gapSamples[k].SplitIndex >= 2 && gapSamples[k].Gap >= highMin - 0.001)
                    {
                        hasBodyHighGap = true;
                        break;
                    }
                }

                if (!hasBodyHighGap)
                {
                    continue;
                }
            }
            else if (splits.Count == 3 && gapCount == 2 && gapSamples[1].Gap < highMin - 0.001)
            {
                bool tailIsTightWrap = gapSamples[1].Gap <= maxIntraGap &&
                                       splits[2].FilledCount < band.ColumnCount;
                if (!tailIsTightWrap)
                {
                    continue;
                }
            }

            threshold = (lowMax + highMin) * 0.5;
            highClusterMin = highMin;
            return true;
        }

        return false;
    }

    private static bool ShouldMergeMultiColVisualRow(
        MultiColLogicalRow current,
        MultiColRowSplit curr,
        bool hasBimodalSpacing,
        double intraCellThreshold,
        double highClusterMin,
        MultiColTableBand band,
        double medianHeight)
    {
        int colCount = band.ColumnCount;
        int sharedCount = 0;
        int newColCount = 0;
        double maxSharedGap = double.MinValue;
        bool anyCrossColumnOverlap = false;

        for (int c = 0; c < colCount; c++)
        {
            if (!curr.Slots[c].HasValue)
            {
                continue;
            }

            if (current.HasCol[c])
            {
                sharedCount++;
                double gap = curr.Slots[c].Bounds.Top - current.LastBounds[c].Bottom;
                if (gap > maxSharedGap)
                {
                    maxSharedGap = gap;
                }
            }
            else
            {
                newColCount++;
            }

            for (int other = 0; other < colCount; other++)
            {
                if (other != c && current.HasCol[other] &&
                    OverlapsVertically(curr.Slots[c].Bounds, current.LastBounds[other]))
                {
                    anyCrossColumnOverlap = true;
                }
            }
        }

        if (sharedCount == 0)
        {
            if (newColCount == 0)
            {
                return false;
            }

            double crossGap = curr.AverageTop - current.LastRowBottom;
            return crossGap <= medianHeight * 0.45;
        }

        if (curr.FilledCount < colCount)
        {
            if (newColCount > 0)
            {
                if (hasBimodalSpacing && maxSharedGap <= intraCellThreshold)
                {
                    return true;
                }

                if (hasBimodalSpacing)
                {
                    return false;
                }

                if (anyCrossColumnOverlap || !curr.Slots[0].HasValue || current.FilledCount == 1)
                {
                    return maxSharedGap <= medianHeight * 0.65 &&
                           (anyCrossColumnOverlap ||
                            !curr.Slots[0].HasValue ||
                            ReachedMultiColWrapBoundaryOrUnclosed(current, 0, band, medianHeight));
                }

                return MatchesUniformPartialWithNewColumnsWrapSignals(current, curr, maxSharedGap, band, medianHeight);
            }

            if (!curr.Slots[0].HasValue)
            {
                if (anyCrossColumnOverlap && maxSharedGap <= medianHeight * 0.85)
                {
                    return true;
                }

                if (hasBimodalSpacing)
                {
                    return maxSharedGap <= intraCellThreshold || maxSharedGap < highClusterMin * 0.85;
                }

                return maxSharedGap <= medianHeight * 0.85;
            }

            if (hasBimodalSpacing)
            {
                if (maxSharedGap <= intraCellThreshold)
                {
                    return true;
                }

                return curr.FilledCount == 1 &&
                       ReachedMultiColWrapBoundaryOrUnclosed(current, 0, band, medianHeight) &&
                       maxSharedGap < highClusterMin * 0.85;
            }

            if (anyCrossColumnOverlap && maxSharedGap <= medianHeight * 0.65)
            {
                return true;
            }

            if (maxSharedGap <= medianHeight * 0.65 &&
                ReachedMultiColWrapBoundaryOrUnclosed(current, 0, band, medianHeight))
            {
                if (curr.FilledCount == 1)
                {
                    return true;
                }

                return OtherSharedColumnsSupportUniformWrap(current, curr, band, medianHeight);
            }

            return false;
        }

        if (current.FilledCount < colCount)
        {
            if (hasBimodalSpacing && maxSharedGap <= intraCellThreshold)
            {
                return true;
            }

            if (hasBimodalSpacing)
            {
                return false;
            }

            if (current.FilledCount == 1 || anyCrossColumnOverlap)
            {
                return maxSharedGap <= medianHeight * 0.65 &&
                       (!current.HasCol[0] || ReachedMultiColWrapBoundaryOrUnclosed(current, 0, band, medianHeight));
            }

            return MatchesUniformPartialWithNewColumnsWrapSignals(current, curr, maxSharedGap, band, medianHeight);
        }

        if (hasBimodalSpacing)
        {
            return maxSharedGap <= intraCellThreshold &&
                   CanFullMultiColRowWrapIntoNext(current, band, medianHeight);
        }

        return MatchesUniformFullMultiColWrapSignals(current, maxSharedGap, band, medianHeight);
    }

    private static bool OtherSharedColumnsSupportUniformWrap(
        MultiColLogicalRow current,
        MultiColRowSplit curr,
        MultiColTableBand band,
        double medianHeight)
    {
        for (int c = 1; c < band.ColumnCount; c++)
        {
            if (!curr.Slots[c].HasValue || !current.HasCol[c])
            {
                continue;
            }

            bool hitBoundary = ReachedMultiColWrapBoundaryOrUnclosed(current, c, band, medianHeight);
            bool substantial = current.LastBounds[c].Width >= band.MaxColWidth[c] * 0.50 ||
                               current.LastBounds[c].Right >= band.MaxColRight[c] - (medianHeight * 2.5);
            if (!hitBoundary && (!substantial || EndsWithSentenceTerminator(current.LastTexts[c])))
            {
                return false;
            }
        }

        return true;
    }

    private static bool CanFullMultiColRowWrapIntoNext(
        MultiColLogicalRow current,
        MultiColTableBand band,
        double medianHeight)
    {
        double minCol0WrapWidth = Math.Min(band.MaxColWidth[0] * 0.50, medianHeight * 1.6);
        if (current.LastBounds[0].Width < minCol0WrapWidth)
        {
            return false;
        }

        if (band.MaxColWidth[0] >= medianHeight * 2.5 && current.LastBounds[0].Width < band.MaxColWidth[0] * 0.55)
        {
            return false;
        }

        int lastCol = band.ColumnCount - 1;
        return current.LastBounds[lastCol].Width >= band.MaxColWidth[lastCol] * 0.50 ||
               current.LastBounds[lastCol].Right >= band.MaxColRight[lastCol] - (medianHeight * 3.5);
    }

    private static bool MatchesUniformFullMultiColWrapSignals(
        MultiColLogicalRow current,
        double verticalGap,
        MultiColTableBand band,
        double medianHeight)
    {
        if (verticalGap > medianHeight * 0.50)
        {
            return false;
        }

        if (!ReachedMultiColWrapBoundaryOrUnclosed(current, 0, band, medianHeight) ||
            current.LastBounds[0].Width < medianHeight * 2.2)
        {
            return false;
        }

        int lastCol = band.ColumnCount - 1;
        if (current.LastBounds[lastCol].Right < band.MaxColRight[lastCol] - (medianHeight * 1.5))
        {
            return false;
        }

        return !EndsWithSentenceTerminator(current.LastTexts[lastCol]);
    }

    private static bool MatchesUniformPartialWithNewColumnsWrapSignals(
        MultiColLogicalRow current,
        MultiColRowSplit curr,
        double verticalGap,
        MultiColTableBand band,
        double medianHeight)
    {
        if (verticalGap > medianHeight * 0.50)
        {
            return false;
        }

        if (current.HasCol[0] && curr.Slots[0].HasValue)
        {
            if (!ReachedMultiColWrapBoundaryOrUnclosed(current, 0, band, medianHeight) ||
                current.LastBounds[0].Width < medianHeight * 2.2)
            {
                return false;
            }
        }

        int lastSharedCol = -1;
        for (int c = band.ColumnCount - 1; c >= 1; c--)
        {
            if (current.HasCol[c] && curr.Slots[c].HasValue)
            {
                lastSharedCol = c;
                break;
            }
        }

        if (lastSharedCol < 0 || !OtherSharedColumnsSupportUniformWrap(current, curr, band, medianHeight))
        {
            return false;
        }

        if (current.LastBounds[lastSharedCol].Width < medianHeight * 2.2 ||
            current.LastBounds[lastSharedCol].Right < band.MaxColRight[lastSharedCol] - (medianHeight * 1.5))
        {
            return false;
        }

        return !EndsWithSentenceTerminator(current.LastTexts[lastSharedCol]);
    }

    private static bool ReachedMultiColWrapBoundaryOrUnclosed(
        MultiColLogicalRow current,
        int colIndex,
        MultiColTableBand band,
        double medianHeight)
    {
        if (!current.HasCol[colIndex])
        {
            return false;
        }

        PixelRect last = current.LastBounds[colIndex];
        bool reachedBoundary = last.Right >= band.MaxColRight[colIndex] - (medianHeight * 0.65) &&
                               last.Width >= band.MaxColWidth[colIndex] * 0.65;
        return reachedBoundary || HasUnclosedBracketOrWrapConnector(current.LastTexts[colIndex]);
    }

    private static bool HasUnclosedBracketOrWrapConnector(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        char last = text[^1];
        if (last is '(' or '\uFF08' or '[' or '\u3010' or '/' or '\u3001' or '\u2014')
        {
            return true;
        }

        int parenDepth = 0;
        int fullParenDepth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth = Math.Max(0, parenDepth - 1);
                    break;
                case '\uFF08':
                    fullParenDepth++;
                    break;
                case '\uFF09':
                    fullParenDepth = Math.Max(0, fullParenDepth - 1);
                    break;
            }
        }

        return parenDepth > 0 || fullParenDepth > 0;
    }

    private static MultiColLogicalRow CreateMultiColLogicalRow(MultiColRowSplit split, int colCount)
    {
        MultiColLogicalRow row = new(colCount);
        MergeIntoMultiColLogicalRow(row, split);
        return row;
    }

    private static void MergeIntoMultiColLogicalRow(MultiColLogicalRow target, MultiColRowSplit split)
    {
        for (int c = 0; c < split.Slots.Length; c++)
        {
            MultiColCellSlot slot = split.Slots[c];
            if (!slot.HasValue)
            {
                continue;
            }

            if (!target.HasCol[c])
            {
                target.HasCol[c] = true;
                target.FilledCount++;
            }

            AppendWrappedCellLine(target.Cells[c], slot.Text);
            target.LastBounds[c] = slot.Bounds;
            target.LastTexts[c] = slot.Text;
        }

        target.LastRowBottom = split.AverageBottom;
    }

    private static void FlushMultiColLogicalRow(MultiColLogicalRow row, List<string> outputLines)
    {
        int lastFilledCol = -1;
        for (int c = row.HasCol.Length - 1; c >= 0; c--)
        {
            if (row.HasCol[c])
            {
                lastFilledCol = c;
                break;
            }
        }

        if (lastFilledCol < 0)
        {
            return;
        }

        if (lastFilledCol == 0)
        {
            outputLines.Add(row.Cells[0].ToString());
            return;
        }

        StringBuilder builder = new();
        for (int c = 0; c <= lastFilledCol; c++)
        {
            if (c > 0)
            {
                builder.Append('\t');
            }

            if (row.HasCol[c])
            {
                builder.Append(row.Cells[c]);
            }
        }

        outputLines.Add(builder.ToString());
    }
}
