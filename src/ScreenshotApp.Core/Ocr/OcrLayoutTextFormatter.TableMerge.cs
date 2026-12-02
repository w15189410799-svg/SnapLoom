using System.Text;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

public static partial class OcrLayoutTextFormatter
{
    private static TableBandCandidate? ValidateTableRun(
        TableRowSplit[] classified,
        int runStart,
        int runEnd,
        double alignTol,
        double minClearance,
        double medianHeight)
    {
        while (runStart <= runEnd && classified[runStart].Kind != TableRowKind.Both)
        {
            if (runStart < runEnd && IsLeadingCenteredCellStart(classified[runStart], classified[runStart + 1], medianHeight))
            {
                break;
            }

            runStart++;
        }

        while (runEnd > runStart &&
               classified[runEnd].Kind != TableRowKind.Both &&
               classified[runEnd].AverageTop - classified[runEnd - 1].AverageBottom > medianHeight * 0.85)
        {
            runEnd--;
        }

        int totalRows = runEnd - runStart + 1;
        if (totalRows < MinTableVisualRows)
        {
            return null;
        }

        List<TableRowSplit> splits = new(totalRows);
        List<int> leftEdges = new(totalRows);
        List<int> rightEdges = new(totalRows);
        List<int> columnGaps = new(totalRows);
        int bothCount = 0;
        int maxLeftRight = int.MinValue;
        int maxLeftWidth = 0;
        int minRightLeft = int.MaxValue;
        int maxRightRight = int.MinValue;
        int maxRightWidth = 0;
        bool allLeftAreBullets = true;

        for (int i = runStart; i <= runEnd; i++)
        {
            TableRowSplit split = classified[i];
            splits.Add(split);

            if (split.Kind is TableRowKind.Both or TableRowKind.LeftOnly)
            {
                leftEdges.Add(split.LeftBounds.Left);
                if (split.LeftBounds.Right > maxLeftRight)
                {
                    maxLeftRight = split.LeftBounds.Right;
                }

                if (split.LeftBounds.Width > maxLeftWidth)
                {
                    maxLeftWidth = split.LeftBounds.Width;
                }

                if (!IsBulletOrListMarker(split.LeftText))
                {
                    allLeftAreBullets = false;
                }
            }

            if (split.Kind is TableRowKind.Both or TableRowKind.RightOnly)
            {
                rightEdges.Add(split.RightBounds.Left);
                if (split.RightBounds.Left < minRightLeft)
                {
                    minRightLeft = split.RightBounds.Left;
                }

                if (split.RightBounds.Right > maxRightRight)
                {
                    maxRightRight = split.RightBounds.Right;
                }

                if (split.RightBounds.Width > maxRightWidth)
                {
                    maxRightWidth = split.RightBounds.Width;
                }
            }

            if (split.Kind == TableRowKind.Both)
            {
                bothCount++;
                columnGaps.Add(split.ColumnGap);
            }
        }

        if (bothCount < MinTwoColumnRows || leftEdges.Count < MinTwoColumnRows || rightEdges.Count < MinTwoColumnRows)
        {
            return null;
        }

        if (minRightLeft - maxLeftRight < minClearance)
        {
            return null;
        }

        double medianGap = ComputeMedianInt(columnGaps);
        if (medianGap < Math.Max(6.0, medianHeight * TableMinMedianColumnGapRatio))
        {
            return null;
        }

        if (allLeftAreBullets && medianGap < medianHeight * 1.2)
        {
            return null;
        }

        double medianLeftX = ComputeMedianInt(leftEdges);
        int alignedLeftCount = 0;
        for (int i = 0; i < leftEdges.Count; i++)
        {
            if (leftEdges[i] < medianLeftX - alignTol)
            {
                return null;
            }

            if (Math.Abs(leftEdges[i] - medianLeftX) <= alignTol)
            {
                alignedLeftCount++;
            }
        }

        bool leftColumnAligned = leftEdges.Count == 3
            ? alignedLeftCount >= 2
            : alignedLeftCount * 4 >= leftEdges.Count * 3;
        if (!leftColumnAligned)
        {
            return null;
        }

        int minRightEdge = int.MaxValue;
        int maxRightEdge = int.MinValue;
        for (int i = 0; i < rightEdges.Count; i++)
        {
            if (rightEdges[i] < minRightEdge)
            {
                minRightEdge = rightEdges[i];
            }

            if (rightEdges[i] > maxRightEdge)
            {
                maxRightEdge = rightEdges[i];
            }
        }

        return new TableBandCandidate(
            splits[0].RowIndex,
            splits[^1].RowIndex,
            splits,
            bothCount,
            maxLeftRight,
            maxLeftWidth,
            maxRightRight,
            maxRightWidth,
            maxRightEdge - minRightEdge);
    }

    private static bool IsLeadingCenteredCellStart(
        TableRowSplit first,
        TableRowSplit second,
        double medianHeight)
    {
        if ((first.Kind == TableRowKind.LeftOnly && second.Kind == TableRowKind.RightOnly) ||
            (first.Kind == TableRowKind.RightOnly && second.Kind == TableRowKind.LeftOnly))
        {
            return second.AverageTop - first.AverageBottom <= 0;
        }

        if (first.Kind == TableRowKind.RightOnly && second.Kind == TableRowKind.Both)
        {
            return second.RightBounds.Top - first.RightBounds.Bottom <= medianHeight * TableIntraCellMaxGapRatio;
        }

        if (first.Kind == TableRowKind.LeftOnly && second.Kind == TableRowKind.Both)
        {
            return second.LeftBounds.Top - first.LeftBounds.Bottom <= medianHeight * TableIntraCellMaxGapRatio &&
                   first.LeftBounds.Width >= medianHeight * 2.0;
        }

        return false;
    }

    private static bool IsBetterTableBand(TableBandCandidate candidate, TableBandCandidate best)
    {
        if (candidate.EndRowInclusive < best.StartRow)
        {
            return true;
        }

        if (best.EndRowInclusive < candidate.StartRow)
        {
            return false;
        }

        if (candidate.BothRowCount != best.BothRowCount)
        {
            return candidate.BothRowCount > best.BothRowCount;
        }

        if (candidate.Splits.Count != best.Splits.Count)
        {
            return candidate.Splits.Count > best.Splits.Count;
        }

        if (Math.Abs(candidate.RightEdgeSpread - best.RightEdgeSpread) > 0.5)
        {
            return candidate.RightEdgeSpread < best.RightEdgeSpread;
        }

        return candidate.StartRow < best.StartRow;
    }

    private static void AppendFormattedTableBand(
        TableBandCandidate band,
        double medianHeight,
        List<string> outputLines)
    {
        List<TableRowSplit> splits = band.Splits;
        List<(int SplitIndex, double Gap)> sameColumnGaps = CollectSameColumnVerticalGaps(splits);

        bool hasBimodalSpacing = TryDetectIntraCellGapThreshold(
            splits,
            sameColumnGaps,
            band,
            medianHeight,
            out double intraCellThreshold,
            out double highClusterMin);

        LogicalTableRow current = CreateLogicalRow(splits[0]);
        for (int i = 1; i < splits.Count; i++)
        {
            TableRowSplit curr = splits[i];
            bool merge = ShouldMergeTableVisualRow(
                current,
                curr,
                hasBimodalSpacing,
                intraCellThreshold,
                highClusterMin,
                band,
                medianHeight);

            if (merge)
            {
                if (curr.Kind is TableRowKind.Both or TableRowKind.LeftOnly)
                {
                    AppendWrappedCellLine(current.Left, curr.LeftText);
                    current.LastLeftSplit = curr;
                }

                if (curr.Kind is TableRowKind.Both or TableRowKind.RightOnly)
                {
                    AppendWrappedCellLine(current.Right, curr.RightText);
                    current.LastRightSplit = curr;
                }
            }
            else
            {
                FlushLogicalRow(current, outputLines);
                current = CreateLogicalRow(curr);
            }
        }

        FlushLogicalRow(current, outputLines);
    }

    private static List<(int SplitIndex, double Gap)> CollectSameColumnVerticalGaps(List<TableRowSplit> splits)
    {
        List<(int SplitIndex, double Gap)> samples = new(splits.Count);
        if (splits.Count < 2)
        {
            return samples;
        }

        TableRowSplit? lastLeft = splits[0].Kind is TableRowKind.Both or TableRowKind.LeftOnly ? splits[0] : null;
        TableRowSplit? lastRight = splits[0].Kind is TableRowKind.Both or TableRowKind.RightOnly ? splits[0] : null;

        for (int i = 1; i < splits.Count; i++)
        {
            TableRowSplit curr = splits[i];
            if (curr.Kind == TableRowKind.Both)
            {
                if (lastLeft is { } prevLeft && lastRight is { } prevRight)
                {
                    double leftGap = curr.LeftBounds.Top - prevLeft.LeftBounds.Bottom;
                    double rightGap = curr.RightBounds.Top - prevRight.RightBounds.Bottom;
                    samples.Add((i, Math.Min(leftGap, rightGap)));
                }
                else if (lastRight is { } prevRightOnly)
                {
                    samples.Add((i, curr.RightBounds.Top - prevRightOnly.RightBounds.Bottom));
                }
                else if (lastLeft is { } prevLeftOnly)
                {
                    samples.Add((i, curr.LeftBounds.Top - prevLeftOnly.LeftBounds.Bottom));
                }

                lastLeft = curr;
                lastRight = curr;
            }
            else if (curr.Kind == TableRowKind.LeftOnly)
            {
                if (lastLeft is { } prevLeft)
                {
                    samples.Add((i, curr.LeftBounds.Top - prevLeft.LeftBounds.Bottom));
                }

                lastLeft = curr;
            }
            else if (curr.Kind == TableRowKind.RightOnly)
            {
                if (lastRight is { } prevRight)
                {
                    samples.Add((i, curr.RightBounds.Top - prevRight.RightBounds.Bottom));
                }

                lastRight = curr;
            }
        }

        return samples;
    }

    private static bool TryDetectIntraCellGapThreshold(
        List<TableRowSplit> splits,
        List<(int SplitIndex, double Gap)> gapSamples,
        TableBandCandidate band,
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

        // 从低到高优先选取首个合法双峰切点（折行行距 vs 正常跨行行距），防止正文少数离群大间距（如分组分隔）覆盖真实折行切点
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
                bool tailIsTightWrap = gapSamples[1].Gap <= medianHeight * TableIntraCellMaxGapRatio &&
                                       (splits[2].Kind != TableRowKind.Both ||
                                        MatchesUniformWrapSignals(splits[1], splits[1], gapSamples[1].Gap, band, medianHeight));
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

    private static bool ShouldMergeTableVisualRow(
        LogicalTableRow currentLogicalRow,
        TableRowSplit curr,
        bool hasBimodalSpacing,
        double intraCellThreshold,
        double highClusterMin,
        TableBandCandidate band,
        double medianHeight)
    {
        if (curr.Kind == TableRowKind.LeftOnly)
        {
            if (!currentLogicalRow.HasLeft)
            {
                if (!currentLogicalRow.HasRight)
                {
                    return false;
                }

                double crossGap = curr.LeftBounds.Top - currentLogicalRow.LastRightSplit!.Value.RightBounds.Bottom;
                return crossGap <= medianHeight * 0.45;
            }

            TableRowSplit lastLeft = currentLogicalRow.LastLeftSplit!.Value;
            double leftGap = curr.LeftBounds.Top - lastLeft.LeftBounds.Bottom;
            if (hasBimodalSpacing && leftGap <= intraCellThreshold)
            {
                return true;
            }

            if (currentLogicalRow.HasRight &&
                OverlapsVertically(curr.LeftBounds, currentLogicalRow.LastRightSplit!.Value.RightBounds) &&
                leftGap <= medianHeight * 0.65)
            {
                return true;
            }

            bool hitBoundary = ReachedLeftWrapBoundary(lastLeft, band, medianHeight);
            if (hitBoundary && leftGap <= medianHeight * 0.65)
            {
                return true;
            }

            return hitBoundary && hasBimodalSpacing && leftGap < highClusterMin * 0.85;
        }

        if (curr.Kind == TableRowKind.RightOnly)
        {
            if (!currentLogicalRow.HasRight)
            {
                if (!currentLogicalRow.HasLeft)
                {
                    return false;
                }

                double crossGap = curr.RightBounds.Top - currentLogicalRow.LastLeftSplit!.Value.LeftBounds.Bottom;
                return crossGap <= medianHeight * 0.45;
            }

            TableRowSplit lastRight = currentLogicalRow.LastRightSplit!.Value;
            double rightGap = curr.RightBounds.Top - lastRight.RightBounds.Bottom;
            if (currentLogicalRow.HasLeft &&
                OverlapsVertically(curr.RightBounds, currentLogicalRow.LastLeftSplit!.Value.LeftBounds) &&
                rightGap <= medianHeight * 0.85)
            {
                return true;
            }

            if (hasBimodalSpacing)
            {
                return rightGap <= intraCellThreshold || rightGap < highClusterMin * 0.85;
            }

            return rightGap <= medianHeight * 0.85;
        }

        if (curr.Kind != TableRowKind.Both)
        {
            return false;
        }

        // 垂直居中 1x3（RightOnly -> Both -> RightOnly）：当前逻辑行仅有右列首行，Both 补齐左列并续接右列
        if (!currentLogicalRow.HasLeft && currentLogicalRow.HasRight)
        {
            double rightGap = curr.RightBounds.Top - currentLogicalRow.LastRightSplit!.Value.RightBounds.Bottom;
            return (hasBimodalSpacing && rightGap <= intraCellThreshold) ||
                   (!hasBimodalSpacing && rightGap <= medianHeight * 0.65);
        }

        // 垂直居中 3x1（LeftOnly -> Both -> LeftOnly）：当前逻辑行仅有左列首行，Both 补齐右列并续接左列
        if (currentLogicalRow.HasLeft && !currentLogicalRow.HasRight)
        {
            TableRowSplit lastLeftOnly = currentLogicalRow.LastLeftSplit!.Value;
            double leftGap = curr.LeftBounds.Top - lastLeftOnly.LeftBounds.Bottom;
            if (hasBimodalSpacing && leftGap <= intraCellThreshold)
            {
                return true;
            }

            return !hasBimodalSpacing &&
                   leftGap <= medianHeight * 0.65 &&
                   ReachedLeftWrapBoundary(lastLeftOnly, band, medianHeight);
        }

        if (!currentLogicalRow.HasLeft || !currentLogicalRow.HasRight)
        {
            return false;
        }

        TableRowSplit prevLeft = currentLogicalRow.LastLeftSplit!.Value;
        TableRowSplit prevRight = currentLogicalRow.LastRightSplit!.Value;
        double bothLeftGap = curr.LeftBounds.Top - prevLeft.LeftBounds.Bottom;
        double bothRightGap = curr.RightBounds.Top - prevRight.RightBounds.Bottom;
        double maxColumnGap = Math.Max(bothLeftGap, bothRightGap);

        if (hasBimodalSpacing)
        {
            return maxColumnGap <= intraCellThreshold &&
                   CanBothRowWrapIntoNext(prevLeft, prevRight, band, medianHeight);
        }

        return MatchesUniformWrapSignals(prevLeft, prevRight, maxColumnGap, band, medianHeight);
    }

    private static bool CanBothRowWrapIntoNext(
        TableRowSplit prevLeft,
        TableRowSplit prevRight,
        TableBandCandidate band,
        double medianHeight)
    {
        double minLeftWrapWidth = Math.Min(band.MaxLeftWidth * 0.50, medianHeight * 1.6);
        if (prevLeft.LeftBounds.Width < minLeftWrapWidth)
        {
            return false;
        }

        if (band.MaxLeftWidth >= medianHeight * 2.5 && prevLeft.LeftBounds.Width < band.MaxLeftWidth * 0.55)
        {
            return false;
        }

        bool rightSubstantial = prevRight.RightBounds.Width >= band.MaxRightWidth * 0.50 ||
                                prevRight.RightBounds.Right >= band.MaxRightRight - (medianHeight * 3.5);
        return rightSubstantial;
    }

    private static bool MatchesUniformWrapSignals(
        TableRowSplit prevLeft,
        TableRowSplit prevRight,
        double verticalGap,
        TableBandCandidate band,
        double medianHeight)
    {
        if (verticalGap > medianHeight * 0.50)
        {
            return false;
        }

        if (!ReachedLeftWrapBoundary(prevLeft, band, medianHeight) || prevLeft.LeftBounds.Width < medianHeight * 2.2)
        {
            return false;
        }

        if (prevRight.RightBounds.Right < band.MaxRightRight - (medianHeight * 1.5))
        {
            return false;
        }

        return !EndsWithSentenceTerminator(prevRight.RightText);
    }

    private static bool OverlapsVertically(PixelRect a, PixelRect b)
    {
        return !a.IsEmpty && !b.IsEmpty && Math.Min(a.Bottom, b.Bottom) > Math.Max(a.Top, b.Top);
    }

    private static bool ReachedLeftWrapBoundary(
        TableRowSplit row,
        TableBandCandidate band,
        double medianHeight)
    {
        return row.Kind is TableRowKind.Both or TableRowKind.LeftOnly &&
               row.LeftBounds.Right >= band.MaxLeftRight - (medianHeight * 0.65) &&
               row.LeftBounds.Width >= band.MaxLeftWidth * 0.65;
    }

    private static LogicalTableRow CreateLogicalRow(TableRowSplit split)
    {
        LogicalTableRow row = new();
        if (split.Kind is TableRowKind.Both or TableRowKind.LeftOnly)
        {
            row.Left.Append(split.LeftText);
            row.LastLeftSplit = split;
        }

        if (split.Kind is TableRowKind.Both or TableRowKind.RightOnly)
        {
            row.Right.Append(split.RightText);
            row.LastRightSplit = split;
        }

        return row;
    }

    private static void FlushLogicalRow(LogicalTableRow row, List<string> outputLines)
    {
        if (row.HasLeft && row.HasRight)
        {
            outputLines.Add($"{row.Left}\t{row.Right}");
        }
        else if (row.HasLeft)
        {
            outputLines.Add(row.Left.ToString());
        }
        else if (row.HasRight)
        {
            outputLines.Add(row.Right.ToString());
        }
    }

    private static void AppendWrappedCellLine(StringBuilder target, string addition)
    {
        if (string.IsNullOrEmpty(addition))
        {
            return;
        }

        if (target.Length == 0)
        {
            target.Append(addition);
            return;
        }

        char prevLast = target[^1];
        char nextFirst = addition[0];
        bool joinDirectly =
            OcrTextFormatter.ShouldRemoveSingleSpace(prevLast, nextFirst) ||
            prevLast is '/' or '\u2014' or '(' or '[' or '{' ||
            nextFirst is '\u2014' or ',' or '.' or ';' or ':' or '!' or '?' or ')' or ']' or '}' or '%';

        if (!joinDirectly)
        {
            target.Append(' ');
        }

        target.Append(addition);
    }

    private static bool EndsWithSentenceTerminator(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        return text[^1] is '\u3002' or '.' or '!' or '?' or '\uFF01' or '\uFF1F';
    }

    private static bool IsBulletOrListMarker(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 3)
        {
            return false;
        }

        if (trimmed.Length == 1)
        {
            return trimmed[0] is '-' or '*' or '\u2022' or '\u00B7' or '>' or '\u25AA' or '\u25CF';
        }

        if (trimmed[^1] is '.' or ')' && char.IsAsciiDigit(trimmed[0]))
        {
            for (int i = 0; i < trimmed.Length - 1; i++)
            {
                if (!char.IsAsciiDigit(trimmed[i]))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static PixelRect UnionBlockBounds(List<PositionedBlock> blocks)
    {
        int minLeft = blocks[0].Bounds.Left;
        int minTop = blocks[0].Bounds.Top;
        int maxRight = blocks[0].Bounds.Right;
        int maxBottom = blocks[0].Bounds.Bottom;

        for (int i = 1; i < blocks.Count; i++)
        {
            PixelRect b = blocks[i].Bounds;
            if (b.Left < minLeft)
            {
                minLeft = b.Left;
            }

            if (b.Top < minTop)
            {
                minTop = b.Top;
            }

            if (b.Right > maxRight)
            {
                maxRight = b.Right;
            }

            if (b.Bottom > maxBottom)
            {
                maxBottom = b.Bottom;
            }
        }

        return maxRight > minLeft && maxBottom > minTop
            ? new PixelRect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop)
            : PixelRect.Empty;
    }

    private static double ComputeMedianBlockHeight(List<VisualRow> rows)
    {
        List<int> heights = new(rows.Count * 2);
        for (int r = 0; r < rows.Count; r++)
        {
            List<PositionedBlock> members = rows[r].Members;
            for (int m = 0; m < members.Count; m++)
            {
                if (members[m].Bounds.Height > 0)
                {
                    heights.Add(members[m].Bounds.Height);
                }
            }
        }

        return heights.Count == 0 ? 20.0 : ComputeMedianInt(heights);
    }

    private static double ComputeMedianInt(List<int> values)
    {
        int[] copy = [.. values];
        Array.Sort(copy);
        int mid = copy.Length / 2;
        return copy.Length % 2 == 1
            ? copy[mid]
            : (copy[mid - 1] + copy[mid]) * 0.5;
    }

    private static double ComputeMedianDouble(double[] sorted, int start, int count)
    {
        int mid = start + (count / 2);
        return count % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) * 0.5;
    }
}
