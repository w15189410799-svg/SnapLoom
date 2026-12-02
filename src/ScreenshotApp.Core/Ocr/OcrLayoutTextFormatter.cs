using System.Text;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 纯 Core 视觉同行几何聚合与阅读序排版器：
/// - 基于垂直重叠率（>= 0.45）与中心 Y 差（<= 0.45 * minHeight）将同行碎片文本块聚合成视觉横行；
/// - 同行内按 Bounds.Left 从左到右排序，行间按整行 Top 从上到下排序；
/// - 常规阅读间距（< 2.5 * refHeight）智能续接（CJK/全角标点直连，英文/数字/版本号留 1 空格），
///   宽两列表格间距（>= 2.5 * refHeight）保留制表符 \t；
/// - 对无几何坐标（Bounds.IsEmpty）的输入保持原顺序逐行回退兼容。
/// </summary>
public static partial class OcrLayoutTextFormatter
{
    private const double VerticalOverlapThresholdRatio = 0.45;
    private const double CenterYDeltaThresholdRatio = 0.45;
    private const double WideColumnGapRatio = 2.5;
    private const double DirectCjkJoinMaxGapRatio = 0.75;
    private const double TightPunctuationGapRatio = 0.5;
    private const double HorizontalStackOverlapRatio = 0.35;

    private readonly record struct PositionedBlock(
        string Text,
        PixelRect Bounds,
        double CenterY,
        int OriginalIndex);

    private sealed class VisualRow
    {
        public List<PositionedBlock> Members { get; } = [];
        public double TopSum { get; set; }
        public double BottomSum { get; set; }
        public double CenterYSum { get; set; }
        public double HeightSum { get; set; }

        public int RowTop { get; set; }
        public int RowLeft { get; set; }
        public int FirstOriginalIndex { get; set; }

        public double AverageTop => TopSum / Members.Count;
        public double AverageBottom => BottomSum / Members.Count;
        public double AverageCenterY => CenterYSum / Members.Count;
        public double AverageHeight => HeightSum / Members.Count;

        public void Add(PositionedBlock block)
        {
            Members.Add(block);
            TopSum += block.Bounds.Top;
            BottomSum += block.Bounds.Bottom;
            CenterYSum += block.CenterY;
            HeightSum += block.Bounds.Height;
        }
    }

    public static string Format(OcrRecognitionResult? result, string? lineSeparator = null)
    {
        if (result is null || !result.HasText)
        {
            return string.Empty;
        }

        string separator = lineSeparator ?? Environment.NewLine;
        List<PositionedBlock> positionedBlocks = new(result.Lines.Count);
        List<string> unpositionedLines = [];

        for (int i = 0; i < result.Lines.Count; i++)
        {
            OcrLine line = result.Lines[i];
            string formatted = OcrTextFormatter.FormatLine(OcrTextFormatter.ResolveRawLineText(line));
            if (string.IsNullOrEmpty(formatted))
            {
                continue;
            }

            PixelRect effectiveBounds = ResolveEffectiveBounds(line);
            if (effectiveBounds.IsEmpty)
            {
                unpositionedLines.Add(formatted);
            }
            else
            {
                positionedBlocks.Add(new PositionedBlock(
                    formatted,
                    effectiveBounds,
                    effectiveBounds.Top + (effectiveBounds.Height * 0.5),
                    i));
            }
        }

        if (positionedBlocks.Count == 0)
        {
            return unpositionedLines.Count == 0
                ? string.Empty
                : string.Join(separator, unpositionedLines);
        }

        List<VisualRow> rows = ClusterIntoVisualRows(positionedBlocks);
        List<string> outputLines = FormatVisualRows(rows, unpositionedLines.Count);

        for (int i = 0; i < unpositionedLines.Count; i++)
        {
            outputLines.Add(unpositionedLines[i]);
        }

        return outputLines.Count == 0
            ? string.Empty
            : string.Join(separator, outputLines);
    }

    private static List<VisualRow> ClusterIntoVisualRows(List<PositionedBlock> blocks)
    {
        blocks.Sort(static (a, b) =>
        {
            int centerCmp = a.CenterY.CompareTo(b.CenterY);
            if (centerCmp != 0)
            {
                return centerCmp;
            }

            int leftCmp = a.Bounds.Left.CompareTo(b.Bounds.Left);
            return leftCmp != 0 ? leftCmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
        });

        List<VisualRow> rows = new(blocks.Count);
        for (int i = 0; i < blocks.Count; i++)
        {
            PositionedBlock block = blocks[i];
            VisualRow? bestRow = null;
            double bestCenterDelta = double.MaxValue;
            double bestOverlapRatio = -1.0;

            for (int r = 0; r < rows.Count; r++)
            {
                VisualRow candidateRow = rows[r];
                if (!MatchesVisualRow(candidateRow, block, out double centerDelta, out double overlapRatio))
                {
                    continue;
                }

                if (HasSignificantHorizontalOverlap(candidateRow, block.Bounds))
                {
                    continue;
                }

                if (centerDelta < bestCenterDelta - 0.001 ||
                    (Math.Abs(centerDelta - bestCenterDelta) <= 0.001 && overlapRatio > bestOverlapRatio))
                {
                    bestRow = candidateRow;
                    bestCenterDelta = centerDelta;
                    bestOverlapRatio = overlapRatio;
                }
            }

            if (bestRow is null)
            {
                VisualRow created = new();
                created.Add(block);
                rows.Add(created);
            }
            else
            {
                bestRow.Add(block);
            }
        }

        for (int r = 0; r < rows.Count; r++)
        {
            VisualRow row = rows[r];
            row.Members.Sort(static (a, b) =>
            {
                int leftCmp = a.Bounds.Left.CompareTo(b.Bounds.Left);
                if (leftCmp != 0)
                {
                    return leftCmp;
                }

                int topCmp = a.Bounds.Top.CompareTo(b.Bounds.Top);
                return topCmp != 0 ? topCmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            int minTop = int.MaxValue;
            int minLeft = int.MaxValue;
            int minIndex = int.MaxValue;
            for (int m = 0; m < row.Members.Count; m++)
            {
                PositionedBlock member = row.Members[m];
                if (member.Bounds.Top < minTop)
                {
                    minTop = member.Bounds.Top;
                }

                if (member.Bounds.Left < minLeft)
                {
                    minLeft = member.Bounds.Left;
                }

                if (member.OriginalIndex < minIndex)
                {
                    minIndex = member.OriginalIndex;
                }
            }

            row.RowTop = minTop;
            row.RowLeft = minLeft;
            row.FirstOriginalIndex = minIndex;
        }

        rows.Sort(static (a, b) =>
        {
            int topCmp = a.RowTop.CompareTo(b.RowTop);
            if (topCmp != 0)
            {
                return topCmp;
            }

            int leftCmp = a.RowLeft.CompareTo(b.RowLeft);
            return leftCmp != 0 ? leftCmp : a.FirstOriginalIndex.CompareTo(b.FirstOriginalIndex);
        });

        return rows;
    }

    private static bool MatchesVisualRow(
        VisualRow row,
        PositionedBlock block,
        out double centerDelta,
        out double overlapRatio)
    {
        double minHeight = Math.Max(1.0, Math.Min(row.AverageHeight, block.Bounds.Height));
        double overlap = Math.Min(row.AverageBottom, block.Bounds.Bottom) - Math.Max(row.AverageTop, block.Bounds.Top);
        overlapRatio = overlap / minHeight;
        centerDelta = Math.Abs(block.CenterY - row.AverageCenterY);

        return overlapRatio >= VerticalOverlapThresholdRatio ||
               centerDelta <= minHeight * CenterYDeltaThresholdRatio;
    }

    private static bool HasSignificantHorizontalOverlap(VisualRow row, PixelRect candidate)
    {
        for (int i = 0; i < row.Members.Count; i++)
        {
            PixelRect existing = row.Members[i].Bounds;
            int hOverlap = Math.Min(existing.Right, candidate.Right) - Math.Max(existing.Left, candidate.Left);
            if (hOverlap <= 0)
            {
                continue;
            }

            int minWidth = Math.Max(1, Math.Min(existing.Width, candidate.Width));
            if (minWidth <= 8)
            {
                if (hOverlap * 2 >= minWidth)
                {
                    return true;
                }
            }
            else if (hOverlap > 4 && (double)hOverlap / minWidth >= HorizontalStackOverlapRatio)
            {
                return true;
            }
        }

        return false;
    }

    private static string JoinVisualRow(List<PositionedBlock> members)
    {
        if (members.Count == 0)
        {
            return string.Empty;
        }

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

            if (gap >= refHeight * WideColumnGapRatio)
            {
                builder.Append('\t');
            }
            else if (!ShouldJoinDirectly(previous.Text, current.Text, gap, refHeight))
            {
                builder.Append(' ');
            }

            builder.Append(current.Text);
        }

        return builder.ToString();
    }

    private static bool ShouldJoinDirectly(string previousText, string currentText, int gap, double refHeight)
    {
        if (previousText.Length == 0 || currentText.Length == 0)
        {
            return true;
        }

        char prevLast = previousText[^1];
        char nextFirst = currentText[0];

        if (prevLast == '\u2014' || nextFirst == '\u2014')
        {
            return true;
        }

        if (gap <= refHeight * DirectCjkJoinMaxGapRatio &&
            OcrTextFormatter.ShouldRemoveSingleSpace(prevLast, nextFirst))
        {
            return true;
        }

        if (gap < refHeight * TightPunctuationGapRatio)
        {
            if (nextFirst is ',' or '.' or ';' or ':' or '!' or '?' or ')' or ']' or '}' or '%' ||
                prevLast is '(' or '[' or '{')
            {
                return true;
            }
        }

        return false;
    }

    private static PixelRect ResolveEffectiveBounds(OcrLine line)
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
            OcrWord word = line.Words[i];
            if (word.Bounds.IsEmpty || string.IsNullOrWhiteSpace(word.Text))
            {
                continue;
            }

            if (!hasBounds)
            {
                minLeft = word.Bounds.Left;
                minTop = word.Bounds.Top;
                maxRight = word.Bounds.Right;
                maxBottom = word.Bounds.Bottom;
                hasBounds = true;
            }
            else
            {
                minLeft = Math.Min(minLeft, word.Bounds.Left);
                minTop = Math.Min(minTop, word.Bounds.Top);
                maxRight = Math.Max(maxRight, word.Bounds.Right);
                maxBottom = Math.Max(maxBottom, word.Bounds.Bottom);
            }
        }

        return hasBounds && maxRight > minLeft && maxBottom > minTop
            ? new PixelRect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop)
            : PixelRect.Empty;
    }
}
