using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

public static partial class OcrLayoutTextFormatter
{
    private static bool IsMultiColIsolatedSubheadingBreak(
        MultiColRowSplit[] classified,
        int runStart,
        int index,
        double medianHeight)
    {
        MultiColRowSplit current = classified[index];
        if (current.FilledCount != 1 || !current.Slots[0].HasValue || index <= runStart)
        {
            return false;
        }

        MultiColRowSplit prev = classified[index - 1];
        if (prev.FilledCount < 2)
        {
            return false;
        }

        double gapBefore = current.AverageTop - prev.AverageBottom;
        if (gapBefore < medianHeight * 1.35)
        {
            return false;
        }

        if (index - 1 > runStart)
        {
            double prevGap = prev.AverageTop - classified[index - 2].AverageBottom;
            if (prevGap >= 0 && gapBefore > prevGap * 1.45)
            {
                return true;
            }
        }

        if (index + 1 < classified.Length && classified[index + 1].IsValid && classified[index + 1].FilledCount >= 2)
        {
            double gapAfter = classified[index + 1].AverageTop - current.AverageBottom;
            if (gapAfter >= medianHeight * 1.0)
            {
                return true;
            }
        }

        return false;
    }

    private static MultiColTableBand? ValidateMultiColumnRun(
        MultiColRowSplit[] classified,
        int runStart,
        int runEnd,
        int colCount,
        double alignTol,
        double minClearance,
        double medianHeight)
    {
        while (runStart <= runEnd && classified[runStart].FilledCount < 2)
        {
            if (runStart < runEnd &&
                IsMultiColLeadingCenteredStart(classified[runStart], classified[runStart + 1], medianHeight))
            {
                break;
            }

            runStart++;
        }

        while (runEnd > runStart &&
               classified[runEnd].FilledCount < 2 &&
               classified[runEnd].AverageTop - classified[runEnd - 1].AverageBottom > medianHeight * 0.85)
        {
            runEnd--;
        }

        int totalRows = runEnd - runStart + 1;
        if (totalRows < MinTableVisualRows)
        {
            return null;
        }

        List<MultiColRowSplit> splits = new(totalRows);
        List<int>[] colLeftEdges = new List<int>[colCount];
        List<int>[] gutterGaps = new List<int>[colCount - 1];
        int[] minColLeft = new int[colCount];
        int[] maxColRight = new int[colCount];
        int[] maxColWidth = new int[colCount];

        for (int c = 0; c < colCount; c++)
        {
            colLeftEdges[c] = new List<int>(totalRows);
            minColLeft[c] = int.MaxValue;
            maxColRight[c] = int.MinValue;
            if (c < colCount - 1)
            {
                gutterGaps[c] = new List<int>(totalRows);
            }
        }

        int multiColRowCount = 0;
        int fullRowCount = 0;
        bool allCol0AreBullets = true;

        for (int i = runStart; i <= runEnd; i++)
        {
            MultiColRowSplit split = classified[i];
            splits.Add(split);

            if (split.FilledCount >= MinMultiColumnCount)
            {
                multiColRowCount++;
            }

            if (split.FilledCount == colCount)
            {
                fullRowCount++;
            }

            for (int c = 0; c < colCount; c++)
            {
                MultiColCellSlot slot = split.Slots[c];
                if (!slot.HasValue)
                {
                    continue;
                }

                PixelRect b = slot.Bounds;
                colLeftEdges[c].Add(b.Left);
                if (b.Left < minColLeft[c])
                {
                    minColLeft[c] = b.Left;
                }

                if (b.Right > maxColRight[c])
                {
                    maxColRight[c] = b.Right;
                }

                if (b.Width > maxColWidth[c])
                {
                    maxColWidth[c] = b.Width;
                }

                if (c == 0 && !IsBulletOrListMarker(slot.Text))
                {
                    allCol0AreBullets = false;
                }

                if (c < colCount - 1 && split.Slots[c + 1].HasValue)
                {
                    gutterGaps[c].Add(split.Slots[c + 1].Bounds.Left - b.Right);
                }
            }
        }

        if (multiColRowCount < MinMultiColumnSupportRows)
        {
            return null;
        }

        if (colCount >= 4 && fullRowCount < 2)
        {
            return null;
        }

        int minColOccurrences = colCount == 3 ? MinMultiColumnSupportRows : (totalRows >= 4 ? 3 : 2);
        for (int c = 0; c < colCount; c++)
        {
            if (colLeftEdges[c].Count < minColOccurrences)
            {
                return null;
            }
        }

        double maxMedianGutter = 0;
        double firstGutterMedian = 0;
        for (int g = 0; g < colCount - 1; g++)
        {
            if (minColLeft[g + 1] - maxColRight[g] < minClearance || gutterGaps[g].Count < 2)
            {
                return null;
            }

            double medianGap = ComputeMedianInt(gutterGaps[g]);
            if (medianGap < Math.Max(6.0, medianHeight * MultiColMinMedianGutterRatio))
            {
                return null;
            }

            if (g == 0)
            {
                firstGutterMedian = medianGap;
            }

            if (medianGap > maxMedianGutter)
            {
                maxMedianGutter = medianGap;
            }
        }

        if (maxMedianGutter < Math.Max(8.0, medianHeight * MultiColMinPrimaryGutterRatio))
        {
            return null;
        }

        if (allCol0AreBullets && firstGutterMedian < medianHeight * 1.2)
        {
            return null;
        }

        double totalEdgeSpread = 0;
        for (int c = 0; c < colCount; c++)
        {
            List<int> edges = colLeftEdges[c];
            double medianLeft = ComputeMedianInt(edges);
            int alignedCount = 0;
            int minEdge = int.MaxValue;
            int maxEdge = int.MinValue;

            for (int i = 0; i < edges.Count; i++)
            {
                int left = edges[i];
                if (left < medianLeft - alignTol)
                {
                    return null;
                }

                if (Math.Abs(left - medianLeft) <= alignTol)
                {
                    alignedCount++;
                }

                if (left < minEdge)
                {
                    minEdge = left;
                }

                if (left > maxEdge)
                {
                    maxEdge = left;
                }
            }

            bool aligned = edges.Count <= 3
                ? alignedCount >= 2
                : alignedCount * 4 >= edges.Count * 3;
            if (!aligned)
            {
                return null;
            }

            if (c >= 1)
            {
                totalEdgeSpread += maxEdge - minEdge;
            }
        }

        return new MultiColTableBand(
            splits[0].RowIndex,
            splits[^1].RowIndex,
            colCount,
            splits,
            multiColRowCount,
            maxColRight,
            maxColWidth,
            totalEdgeSpread);
    }

    private static bool IsMultiColLeadingCenteredStart(
        MultiColRowSplit first,
        MultiColRowSplit second,
        double medianHeight)
    {
        if (first.FilledCount != 1 || second.FilledCount < 1)
        {
            return false;
        }

        int onlyCol = -1;
        for (int c = 0; c < first.Slots.Length; c++)
        {
            if (first.Slots[c].HasValue)
            {
                onlyCol = c;
                break;
            }
        }

        if (onlyCol < 0)
        {
            return false;
        }

        if (!second.Slots[onlyCol].HasValue)
        {
            return second.AverageTop - first.AverageBottom <= 0;
        }

        double sameColGap = second.Slots[onlyCol].Bounds.Top - first.Slots[onlyCol].Bounds.Bottom;
        if (sameColGap > medianHeight * TableIntraCellMaxGapRatio)
        {
            return false;
        }

        return onlyCol > 0 || first.Slots[0].Bounds.Width >= medianHeight * 2.0;
    }

    private static bool IsBetterMultiColumnBand(MultiColTableBand candidate, MultiColTableBand best)
    {
        if (candidate.EndRowInclusive < best.StartRow)
        {
            return true;
        }

        if (best.EndRowInclusive < candidate.StartRow)
        {
            return false;
        }

        if (Math.Abs(candidate.MultiColumnRowCount - best.MultiColumnRowCount) > 1)
        {
            return candidate.MultiColumnRowCount > best.MultiColumnRowCount;
        }

        if (candidate.ColumnCount != best.ColumnCount)
        {
            return candidate.ColumnCount > best.ColumnCount;
        }

        if (candidate.MultiColumnRowCount != best.MultiColumnRowCount)
        {
            return candidate.MultiColumnRowCount > best.MultiColumnRowCount;
        }

        if (candidate.Splits.Count != best.Splits.Count)
        {
            return candidate.Splits.Count > best.Splits.Count;
        }

        if (Math.Abs(candidate.TotalEdgeSpread - best.TotalEdgeSpread) > 0.5)
        {
            return candidate.TotalEdgeSpread < best.TotalEdgeSpread;
        }

        return candidate.StartRow < best.StartRow;
    }
}
