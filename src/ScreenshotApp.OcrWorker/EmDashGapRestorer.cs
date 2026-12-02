using ScreenshotApp.Platform.Windows.Ocr;

namespace ScreenshotApp.OcrWorker;

/// <summary>
/// 针对 DBNet 将中文破折号 `——` 切碎丢失并拆成左右两块的专项视觉还原器：
/// - 在同一视觉横行内检查相邻两块的水平间隙（典型宽 0.85x ~ 3.2x 行高）；
/// - 直接对原始 BGRA 像素计算亮度，比对垂直中线核心带（38% ~ 62%）与上下留白带（0% ~ 25%、75% ~ 100%）；
/// - 仅当上下留白带接近背景色且中线带存在连续高对比度细横线（暗底亮线 / 亮底暗线均支持，水平覆盖 >= 60%）时，
///   才将左右两块合并为同一 OcrWorkerLineDto 并在中间精确插入 `——` 词项与间隙矩形。
/// </summary>
internal static class EmDashGapRestorer
{
    private const double VerticalOverlapThresholdRatio = 0.45;
    private const double CenterYDeltaThresholdRatio = 0.45;
    private const double HorizontalStackOverlapRatio = 0.35;

    private const double MinGapWidthHeightRatio = 0.85;
    private const double MaxGapWidthHeightRatio = 3.2;
    private const int MinGapWidthPixels = 6;
    private const int MinGapHeightPixels = 8;

    private const double TopQuietBandEndRatio = 0.25;
    private const double BottomQuietBandStartRatio = 0.75;
    private const double MidBandStartRatio = 0.38;
    private const double MidBandEndRatio = 0.62;

    private const int QuietBandContrastThreshold = 24;
    private const int StrokeContrastThreshold = 26;
    private const double MaxQuietBandForegroundRatio = 0.12;
    private const double MaxQuietBandSingleRowRatio = 0.35;
    private const double MinMidBandHorizontalCoverage = 0.60;
    private const double MinStrokeSpanDensity = 0.80;
    private const double MaxStrokeHeightRatio = 0.35;

    private readonly record struct IndexedLine(
        OcrWorkerLineDto Line,
        double CenterY,
        int OriginalIndex);

    private sealed class VisualRow
    {
        public List<IndexedLine> Members { get; } = [];
        public double TopSum { get; set; }
        public double BottomSum { get; set; }
        public double CenterYSum { get; set; }
        public double HeightSum { get; set; }
        public int RowTop { get; set; }
        public int RowLeft { get; set; }
        public int FirstIndex { get; set; }

        public double AverageTop => TopSum / Members.Count;
        public double AverageBottom => BottomSum / Members.Count;
        public double AverageCenterY => CenterYSum / Members.Count;
        public double AverageHeight => HeightSum / Members.Count;

        public void Add(IndexedLine item)
        {
            Members.Add(item);
            TopSum += item.Line.Bounds.Y;
            BottomSum += item.Line.Bounds.Y + item.Line.Bounds.Height;
            CenterYSum += item.CenterY;
            HeightSum += item.Line.Bounds.Height;
        }
    }

    public static OcrWorkerResponseDto Restore(OcrWorkerResponseDto response, OcrWorkerImageFrame image)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(image);

        if (!string.Equals(response.Status, "Success", StringComparison.Ordinal) ||
            response.Lines.Count < 2 ||
            image.Width <= 0 ||
            image.Height <= 0 ||
            image.Stride < image.Width * 4)
        {
            return response;
        }

        List<VisualRow> rows = ClusterVisualRows(response.Lines);
        List<OcrWorkerLineDto> restoredLines = new(response.Lines.Count);
        bool mergedAny = false;

        for (int r = 0; r < rows.Count; r++)
        {
            List<IndexedLine> members = rows[r].Members;
            if (members.Count == 0)
            {
                continue;
            }

            OcrWorkerLineDto current = members[0].Line;
            for (int i = 1; i < members.Count; i++)
            {
                OcrWorkerLineDto next = members[i].Line;
                if (TryDetectEmDashGap(current, next, image, out OcrWorkerRectDto dashRect))
                {
                    current = MergeLinesWithEmDash(current, next, dashRect);
                    mergedAny = true;
                }
                else
                {
                    restoredLines.Add(current);
                    current = next;
                }
            }

            restoredLines.Add(current);
        }

        return mergedAny ? response with { Lines = restoredLines } : response;
    }

    internal static bool HasEmDashInGap(OcrWorkerImageFrame image, OcrWorkerRectDto gapRect)
    {
        int x0 = Math.Clamp(gapRect.X, 0, image.Width);
        int y0 = Math.Clamp(gapRect.Y, 0, image.Height);
        int x1 = Math.Clamp(gapRect.X + gapRect.Width, x0, image.Width);
        int y1 = Math.Clamp(gapRect.Y + gapRect.Height, y0, image.Height);

        int w = x1 - x0;
        int h = y1 - y0;
        if (w < MinGapWidthPixels || h < MinGapHeightPixels)
        {
            return false;
        }

        long requiredBytes = ((long)(y1 - 1) * image.Stride) + ((long)x1 * 4);
        if (image.BgraPixels.LongLength < requiredBytes)
        {
            return false;
        }

        int topEnd = Math.Max(1, (int)Math.Floor(h * TopQuietBandEndRatio));
        int bottomStart = Math.Min(h - 1, (int)Math.Ceiling(h * BottomQuietBandStartRatio));
        int midStart = Math.Clamp((int)Math.Floor(h * MidBandStartRatio), topEnd, h - 1);
        int midEnd = Math.Clamp((int)Math.Ceiling(h * MidBandEndRatio), midStart + 1, bottomStart);
        if (midEnd <= midStart || bottomStart <= midEnd)
        {
            return false;
        }

        int bgLuma = ComputeQuietBandMedianLuma(image, x0, y0, w, h, topEnd, bottomStart);
        if (!IsQuietBandClean(image, x0, y0, w, 0, topEnd, bgLuma) ||
            !IsQuietBandClean(image, x0, y0, w, bottomStart, h, bgLuma))
        {
            return false;
        }

        return MatchesHorizontalCenterStroke(image, x0, y0, w, h, midStart, midEnd, bgLuma, polarity: 1) ||
               MatchesHorizontalCenterStroke(image, x0, y0, w, h, midStart, midEnd, bgLuma, polarity: -1);
    }

    private static bool TryDetectEmDashGap(
        OcrWorkerLineDto left,
        OcrWorkerLineDto right,
        OcrWorkerImageFrame image,
        out OcrWorkerRectDto dashRect)
    {
        dashRect = new OcrWorkerRectDto(0, 0, 0, 0);

        string leftTrimmed = left.Text.TrimEnd();
        string rightTrimmed = right.Text.TrimStart();
        if (leftTrimmed.EndsWith('\u2014') || rightTrimmed.StartsWith('\u2014'))
        {
            return false;
        }

        int gapLeft = ResolveRightEdge(left);
        int gapRight = ResolveLeftEdge(right);
        int gapWidth = gapRight - gapLeft;
        double refHeight = Math.Max(1.0, (left.Bounds.Height + right.Bounds.Height) * 0.5);

        int minWidth = Math.Max(MinGapWidthPixels, (int)Math.Floor(refHeight * MinGapWidthHeightRatio));
        int maxWidth = (int)Math.Ceiling(refHeight * MaxGapWidthHeightRatio);
        if (gapWidth < minWidth || gapWidth > maxWidth)
        {
            return false;
        }

        int clampedLeft = Math.Clamp(gapLeft, 0, image.Width - 1);
        int clampedRight = Math.Clamp(gapRight, clampedLeft, image.Width);
        int gapTop = Math.Clamp((left.Bounds.Y + right.Bounds.Y) / 2, 0, image.Height - 1);
        int gapBottom = Math.Clamp(
            ((left.Bounds.Y + left.Bounds.Height) + (right.Bounds.Y + right.Bounds.Height)) / 2,
            gapTop + 1,
            image.Height);

        int clampedWidth = clampedRight - clampedLeft;
        int clampedHeight = gapBottom - gapTop;
        if (clampedWidth < MinGapWidthPixels || clampedHeight < MinGapHeightPixels)
        {
            return false;
        }

        OcrWorkerRectDto candidate = new(clampedLeft, gapTop, clampedWidth, clampedHeight);
        if (!HasEmDashInGap(image, candidate))
        {
            return false;
        }

        dashRect = candidate;
        return true;
    }

    private static int ResolveRightEdge(OcrWorkerLineDto line)
    {
        if (line.Words.Count == 0)
        {
            return line.Bounds.X + line.Bounds.Width;
        }

        int maxRight = int.MinValue;
        for (int i = 0; i < line.Words.Count; i++)
        {
            OcrWorkerRectDto b = line.Words[i].Bounds;
            if (b.Width > 0 && b.Height > 0)
            {
                int r = b.X + b.Width;
                if (r > maxRight)
                {
                    maxRight = r;
                }
            }
        }

        return maxRight == int.MinValue ? line.Bounds.X + line.Bounds.Width : maxRight;
    }

    private static int ResolveLeftEdge(OcrWorkerLineDto line)
    {
        if (line.Words.Count == 0)
        {
            return line.Bounds.X;
        }

        int minLeft = int.MaxValue;
        for (int i = 0; i < line.Words.Count; i++)
        {
            OcrWorkerRectDto b = line.Words[i].Bounds;
            if (b.Width > 0 && b.Height > 0 && b.X < minLeft)
            {
                minLeft = b.X;
            }
        }

        return minLeft == int.MaxValue ? line.Bounds.X : minLeft;
    }

    private static OcrWorkerLineDto MergeLinesWithEmDash(
        OcrWorkerLineDto left,
        OcrWorkerLineDto right,
        OcrWorkerRectDto dashRect)
    {
        List<OcrWorkerWordDto> mergedWords = new(left.Words.Count + right.Words.Count + 1);
        if (left.Words.Count > 0)
        {
            mergedWords.AddRange(left.Words);
        }
        else if (!string.IsNullOrWhiteSpace(left.Text))
        {
            mergedWords.Add(new OcrWorkerWordDto(left.Text, left.Bounds));
        }

        mergedWords.Add(new OcrWorkerWordDto("——", dashRect));

        if (right.Words.Count > 0)
        {
            mergedWords.AddRange(right.Words);
        }
        else if (!string.IsNullOrWhiteSpace(right.Text))
        {
            mergedWords.Add(new OcrWorkerWordDto(right.Text, right.Bounds));
        }

        int minX = Math.Min(Math.Min(left.Bounds.X, right.Bounds.X), dashRect.X);
        int minY = Math.Min(Math.Min(left.Bounds.Y, right.Bounds.Y), dashRect.Y);
        int maxRight = Math.Max(
            Math.Max(left.Bounds.X + left.Bounds.Width, right.Bounds.X + right.Bounds.Width),
            dashRect.X + dashRect.Width);
        int maxBottom = Math.Max(
            Math.Max(left.Bounds.Y + left.Bounds.Height, right.Bounds.Y + right.Bounds.Height),
            dashRect.Y + dashRect.Height);

        string mergedText = string.Concat(left.Text.TrimEnd(), "——", right.Text.TrimStart());
        OcrWorkerRectDto unionBounds = new(minX, minY, maxRight - minX, maxBottom - minY);
        return new OcrWorkerLineDto(mergedText, mergedWords, unionBounds);
    }

    private static int ComputeQuietBandMedianLuma(
        OcrWorkerImageFrame image,
        int x0,
        int y0,
        int w,
        int h,
        int topEnd,
        int bottomStart)
    {
        Span<int> histogram = stackalloc int[256];
        int totalSamples = 0;

        for (int dy = 0; dy < topEnd; dy++)
        {
            AccumulateRowHistogram(image, x0, y0 + dy, w, histogram);
            totalSamples += w;
        }

        for (int dy = bottomStart; dy < h; dy++)
        {
            AccumulateRowHistogram(image, x0, y0 + dy, w, histogram);
            totalSamples += w;
        }

        int target = (totalSamples + 1) / 2;
        int cumulative = 0;
        for (int luma = 0; luma < 256; luma++)
        {
            cumulative += histogram[luma];
            if (cumulative >= target)
            {
                return luma;
            }
        }

        return 0;
    }

    private static void AccumulateRowHistogram(
        OcrWorkerImageFrame image,
        int x0,
        int y,
        int w,
        Span<int> histogram)
    {
        byte[] pixels = image.BgraPixels;
        int rowOffset = (y * image.Stride) + (x0 * 4);
        for (int dx = 0; dx < w; dx++)
        {
            int idx = rowOffset + (dx * 4);
            int luma = ComputeLuma(pixels[idx], pixels[idx + 1], pixels[idx + 2]);
            histogram[luma]++;
        }
    }

    private static bool IsQuietBandClean(
        OcrWorkerImageFrame image,
        int x0,
        int y0,
        int w,
        int dyStart,
        int dyEnd,
        int bgLuma)
    {
        byte[] pixels = image.BgraPixels;
        int bandRows = dyEnd - dyStart;
        if (bandRows <= 0)
        {
            return false;
        }

        int totalFg = 0;
        for (int dy = dyStart; dy < dyEnd; dy++)
        {
            int rowFg = 0;
            int rowOffset = ((y0 + dy) * image.Stride) + (x0 * 4);
            for (int dx = 0; dx < w; dx++)
            {
                int idx = rowOffset + (dx * 4);
                int luma = ComputeLuma(pixels[idx], pixels[idx + 1], pixels[idx + 2]);
                if (Math.Abs(luma - bgLuma) >= QuietBandContrastThreshold)
                {
                    rowFg++;
                }
            }

            if ((double)rowFg / w >= MaxQuietBandSingleRowRatio)
            {
                return false;
            }

            totalFg += rowFg;
        }

        return (double)totalFg / (w * bandRows) <= MaxQuietBandForegroundRatio;
    }

    private static bool MatchesHorizontalCenterStroke(
        OcrWorkerImageFrame image,
        int x0,
        int y0,
        int w,
        int h,
        int midStart,
        int midEnd,
        int bgLuma,
        int polarity)
    {
        byte[] pixels = image.BgraPixels;
        int hitCols = 0;
        int firstHitX = -1;
        int lastHitX = -1;

        for (int dx = 0; dx < w; dx++)
        {
            bool colHit = false;
            for (int dy = midStart; dy < midEnd; dy++)
            {
                int idx = ((y0 + dy) * image.Stride) + ((x0 + dx) * 4);
                int luma = ComputeLuma(pixels[idx], pixels[idx + 1], pixels[idx + 2]);
                if ((luma - bgLuma) * polarity >= StrokeContrastThreshold)
                {
                    colHit = true;
                    break;
                }
            }

            if (colHit)
            {
                hitCols++;
                if (firstHitX < 0)
                {
                    firstHitX = dx;
                }

                lastHitX = dx;
            }
        }

        if ((double)hitCols / w < MinMidBandHorizontalCoverage || firstHitX < 0)
        {
            return false;
        }

        int spanWidth = lastHitX - firstHitX + 1;
        if ((double)hitCols / spanWidth < MinStrokeSpanDensity)
        {
            return false;
        }

        // 确认横向细线集中在相邻 1~2 条水平扫描线上（拒绝斜线与散点）
        int bestPairHits = 0;
        int midRowCount = midEnd - midStart;
        int pairLimit = midRowCount > 1 ? midEnd - 1 : midEnd;
        for (int dy = midStart; dy < pairLimit; dy++)
        {
            int dy2 = midRowCount > 1 ? dy + 1 : dy;
            int pairHits = 0;
            int rowOffset1 = ((y0 + dy) * image.Stride) + (x0 * 4);
            int rowOffset2 = ((y0 + dy2) * image.Stride) + (x0 * 4);

            for (int dx = 0; dx < w; dx++)
            {
                int idx1 = rowOffset1 + (dx * 4);
                int idx2 = rowOffset2 + (dx * 4);
                int luma1 = ComputeLuma(pixels[idx1], pixels[idx1 + 1], pixels[idx1 + 2]);
                int luma2 = ComputeLuma(pixels[idx2], pixels[idx2 + 1], pixels[idx2 + 2]);
                if ((luma1 - bgLuma) * polarity >= StrokeContrastThreshold ||
                    (luma2 - bgLuma) * polarity >= StrokeContrastThreshold)
                {
                    pairHits++;
                }
            }

            if (pairHits > bestPairHits)
            {
                bestPairHits = pairHits;
            }
        }

        if ((double)bestPairHits / w < MinMidBandHorizontalCoverage)
        {
            return false;
        }

        // 限制细横线的纵向厚度（排除实心粗条/色块）
        int activeStrokeRows = 0;
        for (int dy = 0; dy < h; dy++)
        {
            int rowHits = 0;
            int rowOffset = ((y0 + dy) * image.Stride) + (x0 * 4);
            for (int dx = 0; dx < w; dx++)
            {
                int idx = rowOffset + (dx * 4);
                int luma = ComputeLuma(pixels[idx], pixels[idx + 1], pixels[idx + 2]);
                if ((luma - bgLuma) * polarity >= StrokeContrastThreshold)
                {
                    rowHits++;
                }
            }

            if ((double)rowHits / w >= 0.40)
            {
                activeStrokeRows++;
            }
        }

        int maxAllowedRows = Math.Max(4, (int)Math.Ceiling(h * MaxStrokeHeightRatio));
        return activeStrokeRows >= 1 && activeStrokeRows <= maxAllowedRows;
    }

    private static int ComputeLuma(byte b, byte g, byte r)
    {
        return ((77 * r) + (150 * g) + (29 * b)) >> 8;
    }

    private static List<VisualRow> ClusterVisualRows(IReadOnlyList<OcrWorkerLineDto> lines)
    {
        List<IndexedLine> items = new(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            OcrWorkerLineDto line = lines[i];
            items.Add(new IndexedLine(line, line.Bounds.Y + (line.Bounds.Height * 0.5), i));
        }

        items.Sort(static (a, b) =>
        {
            int centerCmp = a.CenterY.CompareTo(b.CenterY);
            if (centerCmp != 0)
            {
                return centerCmp;
            }

            int xCmp = a.Line.Bounds.X.CompareTo(b.Line.Bounds.X);
            return xCmp != 0 ? xCmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
        });

        List<VisualRow> rows = new(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            IndexedLine item = items[i];
            VisualRow? bestRow = null;
            double bestCenterDelta = double.MaxValue;

            for (int r = 0; r < rows.Count; r++)
            {
                VisualRow candidate = rows[r];
                double minHeight = Math.Max(1.0, Math.Min(candidate.AverageHeight, item.Line.Bounds.Height));
                double overlap = Math.Min(candidate.AverageBottom, item.Line.Bounds.Y + item.Line.Bounds.Height)
                    - Math.Max(candidate.AverageTop, item.Line.Bounds.Y);
                double centerDelta = Math.Abs(item.CenterY - candidate.AverageCenterY);

                if ((overlap / minHeight < VerticalOverlapThresholdRatio &&
                     centerDelta > minHeight * CenterYDeltaThresholdRatio) ||
                    centerDelta >= bestCenterDelta)
                {
                    continue;
                }

                if (HasSignificantHorizontalOverlap(candidate, item.Line.Bounds))
                {
                    continue;
                }

                bestRow = candidate;
                bestCenterDelta = centerDelta;
            }

            if (bestRow is null)
            {
                VisualRow created = new();
                created.Add(item);
                rows.Add(created);
            }
            else
            {
                bestRow.Add(item);
            }
        }

        for (int r = 0; r < rows.Count; r++)
        {
            VisualRow row = rows[r];
            row.Members.Sort(static (a, b) =>
            {
                int xCmp = a.Line.Bounds.X.CompareTo(b.Line.Bounds.X);
                return xCmp != 0 ? xCmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            int minTop = int.MaxValue;
            int minLeft = int.MaxValue;
            int minIdx = int.MaxValue;
            for (int m = 0; m < row.Members.Count; m++)
            {
                IndexedLine member = row.Members[m];
                minTop = Math.Min(minTop, member.Line.Bounds.Y);
                minLeft = Math.Min(minLeft, member.Line.Bounds.X);
                minIdx = Math.Min(minIdx, member.OriginalIndex);
            }

            row.RowTop = minTop;
            row.RowLeft = minLeft;
            row.FirstIndex = minIdx;
        }

        rows.Sort(static (a, b) =>
        {
            int topCmp = a.RowTop.CompareTo(b.RowTop);
            if (topCmp != 0)
            {
                return topCmp;
            }

            int leftCmp = a.RowLeft.CompareTo(b.RowLeft);
            return leftCmp != 0 ? leftCmp : a.FirstIndex.CompareTo(b.FirstIndex);
        });

        return rows;
    }

    private static bool HasSignificantHorizontalOverlap(VisualRow row, OcrWorkerRectDto candidate)
    {
        int candLeft = candidate.X;
        int candRight = candidate.X + candidate.Width;

        for (int i = 0; i < row.Members.Count; i++)
        {
            OcrWorkerRectDto existing = row.Members[i].Line.Bounds;
            int hOverlap = Math.Min(existing.X + existing.Width, candRight) - Math.Max(existing.X, candLeft);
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
}
