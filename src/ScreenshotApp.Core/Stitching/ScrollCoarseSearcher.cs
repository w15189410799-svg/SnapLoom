namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 阶段一行投影粗搜器：预计算纵向纹理前缀和以 O(1) 过滤纯白/低纹理重叠偏移，
/// 对等值平底平台去重并按确定性次级键排序，避免空白段落留白挤占候选名额。
/// </summary>
internal static class ScrollCoarseSearcher
{
    private const double StrongDiff1Threshold = 4.0;
    private const double StrongDiff4Threshold = 6.0;
    private const double PlateauEpsilon = 1e-6;

    public static List<int> FindCandidates(
        ScrollBandSignatures previous,
        ScrollBandSignatures current,
        int minDy,
        int maxDy,
        int maxCandidates,
        double minVerticalDiff,
        bool upward)
    {
        int range = maxDy - minDy + 1;
        if (range <= 0 || maxCandidates <= 0)
        {
            return new List<int>();
        }

        int dynH = previous.RowCount;
        if (dynH <= 1 || current.RowCount != dynH)
        {
            return new List<int>();
        }

        VerticalTexturePrefix prevPrefix = VerticalTexturePrefix.Build(previous);
        VerticalTexturePrefix currPrefix = VerticalTexturePrefix.Build(current);

        double[] scores = new double[range];
        for (int dy = minDy; dy <= maxDy; dy++)
        {
            int overlap = dynH - dy;
            int prevStart = upward ? 0 : dy;
            int currStart = upward ? dy : 0;

            if (!prevPrefix.HasVerticalTexture(prevStart, overlap, minVerticalDiff)
                || !currPrefix.HasVerticalTexture(currStart, overlap, minVerticalDiff))
            {
                scores[dy - minDy] = double.PositiveInfinity;
                continue;
            }

            int rowStep = Math.Max(1, overlap / 72);
            double totalDiff = 0.0;
            int sampledRows = 0;

            for (int r = 0; r < overlap; r += rowStep)
            {
                int prevOffset = (prevStart + r) * ScrollBandSignatures.RowFeatureStride;
                int currOffset = (currStart + r) * ScrollBandSignatures.RowFeatureStride;

                int rowDiff = 0;
                for (int i = 0; i < ScrollBandSignatures.RowFeatureStride; i++)
                {
                    rowDiff += Math.Abs(previous.BucketRgb[prevOffset + i] - current.BucketRgb[currOffset + i]);
                }

                totalDiff += (double)rowDiff / ScrollBandSignatures.RowFeatureStride;
                sampledRows++;
            }

            scores[dy - minDy] = sampledRows > 0 ? totalDiff / sampledRows : double.PositiveInfinity;
        }

        List<(int Dy, double Score)> minima = ExtractPlateauDeduplicatedMinima(scores, minDy);
        if (minima.Count == 0)
        {
            return new List<int>();
        }

        // 确定性次级排序：同分优先更小 dy（即更大重叠面积），消除 List.Sort 不稳定抖动。
        minima.Sort(static (a, b) =>
        {
            int scoreCmp = a.Score.CompareTo(b.Score);
            return scoreCmp != 0 ? scoreCmp : a.Dy.CompareTo(b.Dy);
        });

        List<int> selected = new(maxCandidates);
        for (int i = 0; i < minima.Count && selected.Count < maxCandidates; i++)
        {
            int candidate = minima[i].Dy;
            bool tooClose = false;
            for (int j = 0; j < selected.Count; j++)
            {
                if (Math.Abs(selected[j] - candidate) < 3)
                {
                    tooClose = true;
                    break;
                }
            }

            if (!tooClose)
            {
                selected.Add(candidate);
            }
        }

        return selected;
    }

    private static List<(int Dy, double Score)> ExtractPlateauDeduplicatedMinima(double[] scores, int minDy)
    {
        List<(int Dy, double Score)> minima = new();
        int range = scores.Length;
        int idx = 0;

        while (idx < range)
        {
            double val = scores[idx];
            if (!double.IsFinite(val))
            {
                idx++;
                continue;
            }

            int runEnd = idx;
            while (runEnd + 1 < range
                && double.IsFinite(scores[runEnd + 1])
                && Math.Abs(scores[runEnd + 1] - val) <= PlateauEpsilon)
            {
                runEnd++;
            }

            bool leLeft = idx == 0 || !double.IsFinite(scores[idx - 1]) || val < scores[idx - 1] - PlateauEpsilon;
            bool leRight = runEnd == range - 1 || !double.IsFinite(scores[runEnd + 1]) || val < scores[runEnd + 1] - PlateauEpsilon;
            if (leLeft && leRight)
            {
                // 连续等值平底平台仅发射 1 个代表点（取最小 dy / 最大重叠），防止空白平台挤爆候选池。
                minima.Add((minDy + idx, val));
            }

            idx = runEnd + 1;
        }

        return minima;
    }

    private readonly struct VerticalTexturePrefix
    {
        private readonly int _rowCount;
        private readonly double[] _prefixDiff1;
        private readonly int[] _prefixStrong1;
        private readonly double[] _prefixDiff4;
        private readonly int[] _prefixStrong4;

        private VerticalTexturePrefix(
            int rowCount,
            double[] prefixDiff1,
            int[] prefixStrong1,
            double[] prefixDiff4,
            int[] prefixStrong4)
        {
            _rowCount = rowCount;
            _prefixDiff1 = prefixDiff1;
            _prefixStrong1 = prefixStrong1;
            _prefixDiff4 = prefixDiff4;
            _prefixStrong4 = prefixStrong4;
        }

        public static VerticalTexturePrefix Build(ScrollBandSignatures sig)
        {
            int n = sig.RowCount;
            double[] pDiff1 = new double[n];
            int[] pStrong1 = new int[n];
            double[] pDiff4 = new double[n];
            int[] pStrong4 = new int[n];

            for (int r = 1; r < n; r++)
            {
                double d1 = ScrollBandSignatures.ComputeRowDistance(sig.BucketRgb, r - 1, r);
                pDiff1[r] = pDiff1[r - 1] + d1;
                pStrong1[r] = pStrong1[r - 1] + (d1 >= StrongDiff1Threshold ? 1 : 0);

                if (r >= 4)
                {
                    double d4 = ScrollBandSignatures.ComputeRowDistance(sig.BucketRgb, r - 4, r);
                    pDiff4[r] = pDiff4[r - 1] + d4;
                    pStrong4[r] = pStrong4[r - 1] + (d4 >= StrongDiff4Threshold ? 1 : 0);
                }
                else
                {
                    pDiff4[r] = pDiff4[r - 1];
                    pStrong4[r] = pStrong4[r - 1];
                }
            }

            return new VerticalTexturePrefix(n, pDiff1, pStrong1, pDiff4, pStrong4);
        }

        public bool HasVerticalTexture(int startRow, int overlap, double minVerticalDiff)
        {
            if (overlap < 2 || startRow < 0 || startRow + overlap > _rowCount)
            {
                return false;
            }

            int endLast = startRow + overlap - 1;
            double mean1 = (_prefixDiff1[endLast] - _prefixDiff1[startRow]) / (overlap - 1);
            int strong1 = _prefixStrong1[endLast] - _prefixStrong1[startRow];
            if (mean1 >= minVerticalDiff || strong1 > 0)
            {
                return true;
            }

            if (overlap >= 5)
            {
                double mean4 = (_prefixDiff4[endLast] - _prefixDiff4[startRow + 3]) / (overlap - 4);
                int strong4 = _prefixStrong4[endLast] - _prefixStrong4[startRow + 3];
                if (mean4 >= minVerticalDiff || strong4 > 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
