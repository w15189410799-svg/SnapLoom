using System.Text;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

public static partial class OcrLayoutTextFormatter
{
    private const int MinTableVisualRows = 3;
    private const int MinTwoColumnRows = 3;
    private const double TableMinGutterWidthRatio = 0.55;
    private const double TableMinMedianColumnGapRatio = 0.75;
    private const double TableColumnAlignToleranceRatio = 0.65;
    private const double TableMaxAdjacentRowGapRatio = 2.5;
    private const double TableIntraCellMaxGapRatio = 0.45;
    private const double TableBimodalMaxCrossRowGapRatio = 2.0;
    private const double TableBimodalMinJumpRatio = 0.25;
    private const double TableBimodalMinRelativeRatio = 1.45;

    private enum TableRowKind
    {
        Invalid = 0,
        Both = 1,
        LeftOnly = 2,
        RightOnly = 3
    }

    private readonly record struct TableRowSplit(
        TableRowKind Kind,
        int RowIndex,
        double AverageTop,
        double AverageBottom,
        double AverageHeight,
        string LeftText,
        PixelRect LeftBounds,
        string RightText,
        PixelRect RightBounds,
        int ColumnGap);

    private sealed record TableBandCandidate(
        int StartRow,
        int EndRowInclusive,
        List<TableRowSplit> Splits,
        int BothRowCount,
        int MaxLeftRight,
        int MaxLeftWidth,
        int MaxRightRight,
        int MaxRightWidth,
        double RightEdgeSpread);

    private sealed class LogicalTableRow
    {
        public StringBuilder Left { get; } = new();
        public StringBuilder Right { get; } = new();
        public TableRowSplit? LastLeftSplit { get; set; }
        public TableRowSplit? LastRightSplit { get; set; }
        public bool HasLeft => Left.Length > 0;
        public bool HasRight => Right.Length > 0;
    }

    private static List<string> FormatVisualRows(List<VisualRow> rows, int extraCapacity)
    {
        List<string> outputLines = new(rows.Count + extraCapacity);
        if (rows.Count == 0)
        {
            return outputLines;
        }

        double medianHeight = ComputeMedianBlockHeight(rows);
        FormatVisualRowRange(rows, 0, rows.Count, medianHeight, allowMultiColumn: true, outputLines);
        return outputLines;
    }

    private static void FormatVisualRowRange(
        List<VisualRow> rows,
        int startIndex,
        int endIndexExclusive,
        double medianHeight,
        bool allowMultiColumn,
        List<string> outputLines)
    {
        int cursor = startIndex;
        while (cursor < endIndexExclusive)
        {
            MultiColTableBand? multiBand = allowMultiColumn
                ? TryFindBestMultiColumnTableBand(rows, cursor, endIndexExclusive, medianHeight)
                : null;
            TableBandCandidate? twoColBand = TryFindBestTableBand(rows, cursor, endIndexExclusive, medianHeight);

            if (multiBand is null && twoColBand is null)
            {
                AppendPlainVisualRows(rows, cursor, endIndexExclusive, outputLines);
                break;
            }

            bool preferMultiBand = multiBand is not null &&
                                   (twoColBand is null ||
                                    multiBand.EndRowInclusive < twoColBand.StartRow ||
                                    twoColBand.EndRowInclusive >= multiBand.StartRow);

            if (preferMultiBand)
            {
                if (multiBand!.StartRow > cursor)
                {
                    FormatVisualRowRange(rows, cursor, multiBand.StartRow, medianHeight, allowMultiColumn: false, outputLines);
                }

                AppendFormattedMultiColumnTableBand(multiBand, medianHeight, outputLines);
                cursor = multiBand.EndRowInclusive + 1;
            }
            else
            {
                if (twoColBand!.StartRow > cursor)
                {
                    AppendPlainVisualRows(rows, cursor, twoColBand.StartRow, outputLines);
                }

                AppendFormattedTableBand(twoColBand, medianHeight, outputLines);
                cursor = twoColBand.EndRowInclusive + 1;
            }
        }
    }

    private static void AppendPlainVisualRows(
        List<VisualRow> rows,
        int startIndex,
        int endIndexExclusive,
        List<string> outputLines)
    {
        for (int i = startIndex; i < endIndexExclusive; i++)
        {
            string rowText = JoinVisualRow(rows[i].Members);
            if (!string.IsNullOrEmpty(rowText))
            {
                outputLines.Add(rowText);
            }
        }
    }

    private static TableBandCandidate? TryFindBestTableBand(
        List<VisualRow> rows,
        int startRow,
        int endRowExclusive,
        double medianHeight)
    {
        if (endRowExclusive - startRow < MinTableVisualRows)
        {
            return null;
        }

        List<int> candidateRightEdges = CollectCandidateRightColumnEdges(rows, startRow, endRowExclusive);
        if (candidateRightEdges.Count == 0)
        {
            return null;
        }

        TableBandCandidate? best = null;
        for (int c = 0; c < candidateRightEdges.Count; c++)
        {
            int anchorRightX = candidateRightEdges[c];
            TableBandCandidate? candidate = EvaluateAnchorForTableBand(rows, startRow, endRowExclusive, anchorRightX, medianHeight);
            if (candidate is null)
            {
                continue;
            }

            if (best is null || IsBetterTableBand(candidate, best))
            {
                best = candidate;
            }
        }

        return best;
    }

    private static List<int> CollectCandidateRightColumnEdges(
        List<VisualRow> rows,
        int startRow,
        int endRowExclusive)
    {
        List<int> rawEdges = [];
        for (int r = startRow; r < endRowExclusive; r++)
        {
            List<PositionedBlock> members = rows[r].Members;
            for (int m = 1; m < members.Count; m++)
            {
                int gap = members[m].Bounds.Left - members[m - 1].Bounds.Right;
                double pairHeight = Math.Max(1.0, (members[m - 1].Bounds.Height + members[m].Bounds.Height) * 0.5);
                if (gap >= Math.Max(4.0, pairHeight * TableMinGutterWidthRatio))
                {
                    rawEdges.Add(members[m].Bounds.Left);
                }
            }
        }

        if (rawEdges.Count == 0)
        {
            return rawEdges;
        }

        rawEdges.Sort();
        List<int> distinct = new(rawEdges.Count) { rawEdges[0] };
        for (int i = 1; i < rawEdges.Count; i++)
        {
            if (rawEdges[i] - distinct[^1] > 2)
            {
                distinct.Add(rawEdges[i]);
            }
        }

        return distinct;
    }

    private static TableBandCandidate? EvaluateAnchorForTableBand(
        List<VisualRow> rows,
        int startRow,
        int endRowExclusive,
        int anchorRightX,
        double medianHeight)
    {
        double alignTol = Math.Max(6.0, medianHeight * TableColumnAlignToleranceRatio);
        double minClearance = Math.Max(4.0, medianHeight * TableMinGutterWidthRatio);
        int count = endRowExclusive - startRow;
        TableRowSplit[] classified = new TableRowSplit[count];

        for (int i = 0; i < count; i++)
        {
            classified[i] = ClassifyRowForAnchor(rows[startRow + i], startRow + i, anchorRightX, alignTol, minClearance);
        }

        double maxAdjacentRowGap = medianHeight * TableMaxAdjacentRowGapRatio;
        TableBandCandidate? bestInAnchor = null;
        int idx = 0;
        while (idx < count)
        {
            if (classified[idx].Kind == TableRowKind.Invalid)
            {
                idx++;
                continue;
            }

            int runStart = idx;
            idx++;
            while (idx < count &&
                   classified[idx].Kind != TableRowKind.Invalid &&
                   classified[idx].AverageTop - classified[idx - 1].AverageBottom <= maxAdjacentRowGap &&
                   !IsIsolatedSubheadingBreak(classified, runStart, idx, medianHeight))
            {
                idx++;
            }

            int runEnd = idx - 1;
            TableBandCandidate? validated = ValidateTableRun(classified, runStart, runEnd, alignTol, minClearance, medianHeight);
            if (validated is not null && (bestInAnchor is null || IsBetterTableBand(validated, bestInAnchor)))
            {
                bestInAnchor = validated;
            }
        }

        return bestInAnchor;
    }

    private static TableRowSplit ClassifyRowForAnchor(
        VisualRow row,
        int rowIndex,
        int anchorRightX,
        double alignTol,
        double minClearance)
    {
        List<PositionedBlock> leftBlocks = [];
        List<PositionedBlock> rightBlocks = [];
        double splitBoundary = anchorRightX - alignTol;

        for (int m = 0; m < row.Members.Count; m++)
        {
            PositionedBlock block = row.Members[m];
            if (block.Bounds.Left < splitBoundary)
            {
                leftBlocks.Add(block);
            }
            else
            {
                rightBlocks.Add(block);
            }
        }

        if (leftBlocks.Count == 0 && rightBlocks.Count == 0)
        {
            return InvalidSplit(row, rowIndex);
        }

        if (leftBlocks.Count > 0 && rightBlocks.Count > 0)
        {
            PixelRect lastLeft = leftBlocks[^1].Bounds;
            PixelRect firstRight = rightBlocks[0].Bounds;
            int gap = firstRight.Left - lastLeft.Right;
            double rowMinGap = Math.Max(4.0, row.AverageHeight * TableMinGutterWidthRatio);
            if (Math.Abs(firstRight.Left - anchorRightX) > alignTol || gap < rowMinGap)
            {
                return InvalidSplit(row, rowIndex);
            }

            return new TableRowSplit(
                TableRowKind.Both,
                rowIndex,
                row.AverageTop,
                row.AverageBottom,
                row.AverageHeight,
                JoinVisualRow(leftBlocks),
                UnionBlockBounds(leftBlocks),
                JoinVisualRow(rightBlocks),
                UnionBlockBounds(rightBlocks),
                gap);
        }

        if (leftBlocks.Count > 0)
        {
            PixelRect lastLeft = leftBlocks[^1].Bounds;
            if (lastLeft.Right > anchorRightX - minClearance)
            {
                return InvalidSplit(row, rowIndex);
            }

            return new TableRowSplit(
                TableRowKind.LeftOnly,
                rowIndex,
                row.AverageTop,
                row.AverageBottom,
                row.AverageHeight,
                JoinVisualRow(leftBlocks),
                UnionBlockBounds(leftBlocks),
                string.Empty,
                PixelRect.Empty,
                0);
        }

        PixelRect onlyRight = rightBlocks[0].Bounds;
        if (Math.Abs(onlyRight.Left - anchorRightX) > alignTol)
        {
            return InvalidSplit(row, rowIndex);
        }

        return new TableRowSplit(
            TableRowKind.RightOnly,
            rowIndex,
            row.AverageTop,
            row.AverageBottom,
            row.AverageHeight,
            string.Empty,
            PixelRect.Empty,
            JoinVisualRow(rightBlocks),
            UnionBlockBounds(rightBlocks),
            0);
    }

    private static bool IsIsolatedSubheadingBreak(
        TableRowSplit[] classified,
        int runStart,
        int index,
        double medianHeight)
    {
        if (classified[index].Kind != TableRowKind.LeftOnly || index <= runStart)
        {
            return false;
        }

        TableRowSplit prev = classified[index - 1];
        if (prev.Kind != TableRowKind.Both)
        {
            return false;
        }

        double gapBefore = classified[index].AverageTop - prev.AverageBottom;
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

        if (index + 1 < classified.Length && classified[index + 1].Kind == TableRowKind.Both)
        {
            double gapAfter = classified[index + 1].AverageTop - classified[index].AverageBottom;
            if (gapAfter >= medianHeight * 1.0)
            {
                return true;
            }
        }

        return false;
    }

    private static TableRowSplit InvalidSplit(VisualRow row, int rowIndex)
    {
        return new TableRowSplit(
            TableRowKind.Invalid,
            rowIndex,
            row.AverageTop,
            row.AverageBottom,
            row.AverageHeight,
            string.Empty,
            PixelRect.Empty,
            string.Empty,
            PixelRect.Empty,
            0);
    }
}
