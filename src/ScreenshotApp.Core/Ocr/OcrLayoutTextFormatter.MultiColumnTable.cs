using System.Text;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

public static partial class OcrLayoutTextFormatter
{
    private const int MinMultiColumnCount = 3;
    private const int MinMultiColumnSupportRows = 3;
    private const double MultiColMinGutterWidthRatio = 0.35;
    private const double MultiColMinMedianGutterRatio = 0.45;
    private const double MultiColMinPrimaryGutterRatio = 0.65;
    private const double MultiColAnchorClusterToleranceRatio = 0.55;
    private const double MultiColMinColumnPitchRatio = 1.2;

    private readonly record struct MultiColCellSlot(
        bool HasValue,
        string Text,
        PixelRect Bounds);

    private sealed record MultiColRowSplit(
        bool IsValid,
        int RowIndex,
        double AverageTop,
        double AverageBottom,
        double AverageHeight,
        MultiColCellSlot[] Slots,
        int FilledCount);

    private sealed record MultiColTableBand(
        int StartRow,
        int EndRowInclusive,
        int ColumnCount,
        List<MultiColRowSplit> Splits,
        int MultiColumnRowCount,
        int[] MaxColRight,
        int[] MaxColWidth,
        double TotalEdgeSpread);

    private static MultiColTableBand? TryFindBestMultiColumnTableBand(
        List<VisualRow> rows,
        int startRow,
        int endRowExclusive,
        double medianHeight)
    {
        if (endRowExclusive - startRow < MinTableVisualRows)
        {
            return null;
        }

        List<int[]> candidateLayouts = CollectCandidateMultiColumnLayouts(rows, startRow, endRowExclusive, medianHeight);
        if (candidateLayouts.Count == 0)
        {
            return null;
        }

        MultiColTableBand? best = null;
        for (int i = 0; i < candidateLayouts.Count; i++)
        {
            MultiColTableBand? candidate = EvaluateMultiColumnLayout(
                rows,
                startRow,
                endRowExclusive,
                candidateLayouts[i],
                medianHeight);
            if (candidate is null)
            {
                continue;
            }

            if (best is null || IsBetterMultiColumnBand(candidate, best))
            {
                best = candidate;
            }
        }

        return best;
    }

    private static List<int[]> CollectCandidateMultiColumnLayouts(
        List<VisualRow> rows,
        int startRow,
        int endRowExclusive,
        double medianHeight)
    {
        double minChunkGap = Math.Max(4.0, medianHeight * MultiColMinGutterWidthRatio);
        List<List<PixelRect>> rowChunks = new(endRowExclusive - startRow);
        List<int> rawAnchorLefts = [];

        for (int r = startRow; r < endRowExclusive; r++)
        {
            List<PixelRect> chunks = SplitRowIntoHorizontalChunks(rows[r].Members, minChunkGap);
            rowChunks.Add(chunks);
            for (int c = 1; c < chunks.Count; c++)
            {
                rawAnchorLefts.Add(chunks[c].Left);
            }
        }

        if (rawAnchorLefts.Count < MinMultiColumnSupportRows * 2)
        {
            return [];
        }

        List<int> clusteredAnchors = ClusterAnchorPositions(
            rawAnchorLefts,
            Math.Max(5.0, medianHeight * MultiColAnchorClusterToleranceRatio),
            minCount: 2);
        if (clusteredAnchors.Count < MinMultiColumnCount - 1)
        {
            return [];
        }

        double alignTol = Math.Max(6.0, medianHeight * TableColumnAlignToleranceRatio);
        double minPitch = Math.Max(12.0, medianHeight * MultiColMinColumnPitchRatio);
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<int[]> layouts = [];

        for (int r = 0; r < rowChunks.Count; r++)
        {
            List<PixelRect> chunks = rowChunks[r];
            if (chunks.Count < MinMultiColumnCount)
            {
                continue;
            }

            List<int> mapped = [];
            for (int c = 1; c < chunks.Count; c++)
            {
                int matched = FindNearestAnchor(clusteredAnchors, chunks[c].Left, alignTol);
                if (matched >= 0 &&
                    (mapped.Count == 0 || matched - mapped[^1] >= minPitch))
                {
                    mapped.Add(matched);
                }
            }

            if (mapped.Count >= MinMultiColumnCount - 1)
            {
                AddDistinctLayout(mapped, seen, layouts);
                if (mapped.Count >= MinMultiColumnCount)
                {
                    AddDistinctLayout(mapped.GetRange(1, mapped.Count - 1), seen, layouts);
                }
            }
        }

        List<int> strongAnchors = ClusterAnchorPositions(
            rawAnchorLefts,
            Math.Max(5.0, medianHeight * MultiColAnchorClusterToleranceRatio),
            minCount: MinMultiColumnSupportRows);
        if (strongAnchors.Count >= MinMultiColumnCount - 1 && strongAnchors.Count <= 8)
        {
            List<int> filteredStrong = FilterAnchorsByMinPitch(strongAnchors, minPitch);
            if (filteredStrong.Count >= MinMultiColumnCount - 1)
            {
                AddDistinctLayout(filteredStrong, seen, layouts);
            }
        }

        return layouts;
    }

    private static List<PixelRect> SplitRowIntoHorizontalChunks(List<PositionedBlock> members, double minChunkGap)
    {
        List<PixelRect> chunks = [];
        if (members.Count == 0)
        {
            return chunks;
        }

        int curLeft = members[0].Bounds.Left;
        int curTop = members[0].Bounds.Top;
        int curRight = members[0].Bounds.Right;
        int curBottom = members[0].Bounds.Bottom;

        for (int i = 1; i < members.Count; i++)
        {
            PixelRect b = members[i].Bounds;
            double pairGapThreshold = Math.Max(
                4.0,
                Math.Min(minChunkGap, ((curBottom - curTop) + b.Height) * 0.5 * MultiColMinGutterWidthRatio));
            if (b.Left - curRight >= pairGapThreshold)
            {
                chunks.Add(new PixelRect(curLeft, curTop, curRight - curLeft, curBottom - curTop));
                curLeft = b.Left;
                curTop = b.Top;
                curRight = b.Right;
                curBottom = b.Bottom;
            }
            else
            {
                curTop = Math.Min(curTop, b.Top);
                curRight = Math.Max(curRight, b.Right);
                curBottom = Math.Max(curBottom, b.Bottom);
            }
        }

        chunks.Add(new PixelRect(curLeft, curTop, curRight - curLeft, curBottom - curTop));
        return chunks;
    }

    private static List<int> ClusterAnchorPositions(List<int> rawPositions, double clusterTol, int minCount)
    {
        List<int> sorted = [.. rawPositions];
        sorted.Sort();

        List<int> anchors = [];
        int start = 0;
        while (start < sorted.Count)
        {
            int end = start + 1;
            while (end < sorted.Count && sorted[end] - sorted[end - 1] <= clusterTol)
            {
                end++;
            }

            int count = end - start;
            if (count >= minCount)
            {
                int mid = start + (count / 2);
                int median = count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
                anchors.Add(median);
            }

            start = end;
        }

        return anchors;
    }

    private static int FindNearestAnchor(List<int> anchors, int x, double alignTol)
    {
        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < anchors.Count; i++)
        {
            double dist = Math.Abs(anchors[i] - x);
            if (dist <= alignTol && dist < bestDist)
            {
                best = anchors[i];
                bestDist = dist;
            }
        }

        return best;
    }

    private static List<int> FilterAnchorsByMinPitch(List<int> anchors, double minPitch)
    {
        List<int> filtered = [];
        for (int i = 0; i < anchors.Count; i++)
        {
            if (filtered.Count == 0 || anchors[i] - filtered[^1] >= minPitch)
            {
                filtered.Add(anchors[i]);
            }
        }

        return filtered;
    }

    private static void AddDistinctLayout(List<int> anchors, HashSet<string> seen, List<int[]> layouts)
    {
        string key = string.Join(',', anchors);
        if (seen.Add(key))
        {
            layouts.Add([.. anchors]);
        }
    }

    private static MultiColTableBand? EvaluateMultiColumnLayout(
        List<VisualRow> rows,
        int startRow,
        int endRowExclusive,
        int[] rightAnchors,
        double medianHeight)
    {
        int colCount = rightAnchors.Length + 1;
        double alignTol = Math.Max(6.0, medianHeight * TableColumnAlignToleranceRatio);
        double minClearance = Math.Max(4.0, medianHeight * MultiColMinGutterWidthRatio);
        int count = endRowExclusive - startRow;
        MultiColRowSplit[] classified = new MultiColRowSplit[count];

        for (int i = 0; i < count; i++)
        {
            classified[i] = ClassifyRowForMultiColumn(
                rows[startRow + i],
                startRow + i,
                rightAnchors,
                alignTol,
                minClearance);
        }

        double maxAdjacentRowGap = medianHeight * TableMaxAdjacentRowGapRatio;
        MultiColTableBand? best = null;
        int idx = 0;
        while (idx < count)
        {
            if (!classified[idx].IsValid)
            {
                idx++;
                continue;
            }

            int runStart = idx;
            idx++;
            while (idx < count &&
                   classified[idx].IsValid &&
                   classified[idx].AverageTop - classified[idx - 1].AverageBottom <= maxAdjacentRowGap &&
                   !IsMultiColIsolatedSubheadingBreak(classified, runStart, idx, medianHeight))
            {
                idx++;
            }

            int runEnd = idx - 1;
            MultiColTableBand? validated = ValidateMultiColumnRun(
                classified,
                runStart,
                runEnd,
                colCount,
                alignTol,
                minClearance,
                medianHeight);
            if (validated is not null && (best is null || IsBetterMultiColumnBand(validated, best)))
            {
                best = validated;
            }
        }

        return best;
    }

    private static MultiColRowSplit ClassifyRowForMultiColumn(
        VisualRow row,
        int rowIndex,
        int[] rightAnchors,
        double alignTol,
        double minClearance)
    {
        int colCount = rightAnchors.Length + 1;
        List<PositionedBlock>?[] colBlocks = new List<PositionedBlock>?[colCount];

        for (int m = 0; m < row.Members.Count; m++)
        {
            PositionedBlock block = row.Members[m];
            int targetCol = 0;
            for (int a = 0; a < rightAnchors.Length; a++)
            {
                if (block.Bounds.Left >= rightAnchors[a] - alignTol)
                {
                    targetCol = a + 1;
                }
                else
                {
                    break;
                }
            }

            if (targetCol < colCount - 1 && block.Bounds.Right > rightAnchors[targetCol] - minClearance)
            {
                return InvalidMultiColSplit(row, rowIndex, colCount);
            }

            colBlocks[targetCol] ??= [];
            colBlocks[targetCol]!.Add(block);
        }

        MultiColCellSlot[] slots = new MultiColCellSlot[colCount];
        int filledCount = 0;
        for (int c = 0; c < colCount; c++)
        {
            List<PositionedBlock>? blocks = colBlocks[c];
            if (blocks is null || blocks.Count == 0)
            {
                continue;
            }

            slots[c] = new MultiColCellSlot(true, JoinCellBlocks(blocks), UnionBlockBounds(blocks));
            filledCount++;
        }

        if (filledCount == 0)
        {
            return InvalidMultiColSplit(row, rowIndex, colCount);
        }

        double rowMinClearance = Math.Max(4.0, row.AverageHeight * MultiColMinGutterWidthRatio);
        int prevFilledCol = -1;
        for (int c = 0; c < colCount; c++)
        {
            if (!slots[c].HasValue)
            {
                continue;
            }

            if (c >= 1)
            {
                int anchorX = rightAnchors[c - 1];
                int left = slots[c].Bounds.Left;
                if (left < anchorX - alignTol)
                {
                    return InvalidMultiColSplit(row, rowIndex, colCount);
                }

                if (left > anchorX + alignTol)
                {
                    // 单列续行或部分列末列必须严格左对齐于列锚点；满列居中表头及中间列短单元格由后续整列对齐率统一把关
                    if (filledCount == 1 || (c == colCount - 1 && filledCount < colCount))
                    {
                        return InvalidMultiColSplit(row, rowIndex, colCount);
                    }
                }
            }

            if (prevFilledCol >= 0)
            {
                int gap = slots[c].Bounds.Left - slots[prevFilledCol].Bounds.Right;
                if (gap < rowMinClearance)
                {
                    return InvalidMultiColSplit(row, rowIndex, colCount);
                }
            }

            prevFilledCol = c;
        }

        return new MultiColRowSplit(
            true,
            rowIndex,
            row.AverageTop,
            row.AverageBottom,
            row.AverageHeight,
            slots,
            filledCount);
    }

    private static string JoinCellBlocks(List<PositionedBlock> members)
    {
        if (members.Count == 1)
        {
            return members[0].Text;
        }

        StringBuilder builder = new();
        builder.Append(members[0].Text);
        for (int i = 1; i < members.Count; i++)
        {
            PositionedBlock previous = members[i - 1];
            PositionedBlock current = members[i];
            int gap = current.Bounds.Left - previous.Bounds.Right;
            double refHeight = Math.Max(1.0, (previous.Bounds.Height + current.Bounds.Height) * 0.5);
            if (!ShouldJoinDirectly(previous.Text, current.Text, gap, refHeight))
            {
                builder.Append(' ');
            }

            builder.Append(current.Text);
        }

        return builder.ToString();
    }

    private static MultiColRowSplit InvalidMultiColSplit(VisualRow row, int rowIndex, int colCount)
    {
        return new MultiColRowSplit(
            false,
            rowIndex,
            row.AverageTop,
            row.AverageBottom,
            row.AverageHeight,
            new MultiColCellSlot[colCount],
            0);
    }
}
