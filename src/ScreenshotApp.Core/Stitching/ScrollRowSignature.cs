using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 动态内容带的快速水平分桶 RGB 行签名与纹理统计，供阶段一行投影粗搜使用。
/// </summary>
internal readonly struct ScrollBandSignatures
{
    public const int BucketCount = 16;
    public const int RowFeatureStride = BucketCount * 3;
    private const int MaxHorizontalSamples = 128;

    public ScrollBandSignatures(
        int rowCount,
        byte[] bucketRgb,
        double colorStdDev,
        double meanVerticalDiff,
        double maxVerticalDiff)
    {
        RowCount = rowCount;
        BucketRgb = bucketRgb;
        ColorStdDev = colorStdDev;
        MeanVerticalDiff = meanVerticalDiff;
        MaxVerticalDiff = maxVerticalDiff;
    }

    public int RowCount { get; }

    public byte[] BucketRgb { get; }

    public double ColorStdDev { get; }

    public double MeanVerticalDiff { get; }

    public double MaxVerticalDiff { get; }

    public bool IsLowTexture(ScrollStitchOptions options)
    {
        if (RowCount <= 0)
        {
            return true;
        }

        if (ColorStdDev < options.MinTextureStdDev)
        {
            return true;
        }

        return MeanVerticalDiff < options.MinVerticalRowDiff && MaxVerticalDiff < 8.0;
    }

    public static ScrollBandSignatures Extract(
        CapturedImage image,
        int contentLeft,
        int contentRight,
        int bandTop,
        int bandBottom)
    {
        int rowCount = Math.Max(0, bandBottom - bandTop);
        int contentWidth = Math.Max(0, contentRight - contentLeft);
        if (rowCount == 0 || contentWidth == 0)
        {
            return new ScrollBandSignatures(0, Array.Empty<byte>(), 0.0, 0.0, 0.0);
        }

        byte[] bucketRgb = new byte[rowCount * RowFeatureStride];
        int stepX = Math.Max(1, contentWidth / MaxHorizontalSamples);

        ReadOnlySpan<byte> pixels = image.GetPixelBytes();
        int stride = image.Stride;

        Span<int> sumB = stackalloc int[BucketCount];
        Span<int> sumG = stackalloc int[BucketCount];
        Span<int> sumR = stackalloc int[BucketCount];
        Span<int> counts = stackalloc int[BucketCount];

        double totalB = 0;
        double totalG = 0;
        double totalR = 0;
        double totalB2 = 0;
        double totalG2 = 0;
        double totalR2 = 0;
        long totalSamples = 0;

        for (int r = 0; r < rowCount; r++)
        {
            sumB.Clear();
            sumG.Clear();
            sumR.Clear();
            counts.Clear();

            int rowOffset = (bandTop + r) * stride;
            for (int x = contentLeft; x < contentRight; x += stepX)
            {
                int bucket = ((x - contentLeft) * BucketCount) / contentWidth;
                if (bucket >= BucketCount)
                {
                    bucket = BucketCount - 1;
                }

                int pxIdx = rowOffset + (x * 4);
                byte b = pixels[pxIdx];
                byte g = pixels[pxIdx + 1];
                byte red = pixels[pxIdx + 2];

                sumB[bucket] += b;
                sumG[bucket] += g;
                sumR[bucket] += red;
                counts[bucket]++;

                totalB += b;
                totalG += g;
                totalR += red;
                totalB2 += b * b;
                totalG2 += g * g;
                totalR2 += red * red;
                totalSamples++;
            }

            int dstBase = r * RowFeatureStride;
            byte lastB = 0;
            byte lastG = 0;
            byte lastR = 0;
            for (int bIdx = 0; bIdx < BucketCount; bIdx++)
            {
                int c = counts[bIdx];
                if (c > 0)
                {
                    lastB = (byte)(sumB[bIdx] / c);
                    lastG = (byte)(sumG[bIdx] / c);
                    lastR = (byte)(sumR[bIdx] / c);
                }

                int slot = dstBase + (bIdx * 3);
                bucketRgb[slot] = lastB;
                bucketRgb[slot + 1] = lastG;
                bucketRgb[slot + 2] = lastR;
            }
        }

        double colorStdDev = ComputeCombinedStdDev(totalB, totalG, totalR, totalB2, totalG2, totalR2, totalSamples);
        (double meanVDiff, double maxVDiff) = ComputeVerticalEnergy(bucketRgb, rowCount, 0, rowCount);

        return new ScrollBandSignatures(rowCount, bucketRgb, colorStdDev, meanVDiff, maxVDiff);
    }

    public static (double MeanDiff, double MaxDiff) ComputeVerticalEnergy(
        byte[] bucketRgb,
        int totalRows,
        int startRow,
        int rowCount)
    {
        if (rowCount < 2 || startRow < 0 || startRow + rowCount > totalRows)
        {
            return (0.0, 0.0);
        }

        double sumDiff = 0.0;
        double maxDiff = 0.0;
        int pairs = 0;
        int endRow = startRow + rowCount;

        for (int r = startRow + 1; r < endRow; r++)
        {
            double diff1 = ComputeRowDistance(bucketRgb, r - 1, r);
            double bestLocal = diff1;
            if (r - 4 >= startRow)
            {
                double diff4 = ComputeRowDistance(bucketRgb, r - 4, r);
                if (diff4 > bestLocal)
                {
                    bestLocal = diff4;
                }
            }

            sumDiff += bestLocal;
            if (bestLocal > maxDiff)
            {
                maxDiff = bestLocal;
            }

            pairs++;
        }

        return (pairs > 0 ? sumDiff / pairs : 0.0, maxDiff);
    }

    public static double ComputeRowDistance(byte[] bucketRgb, int rowA, int rowB)
    {
        int offsetA = rowA * RowFeatureStride;
        int offsetB = rowB * RowFeatureStride;
        int diffSum = 0;

        for (int i = 0; i < RowFeatureStride; i++)
        {
            diffSum += Math.Abs(bucketRgb[offsetA + i] - bucketRgb[offsetB + i]);
        }

        return (double)diffSum / RowFeatureStride;
    }

    private static double ComputeCombinedStdDev(
        double sumB,
        double sumG,
        double sumR,
        double sumB2,
        double sumG2,
        double sumR2,
        long count)
    {
        if (count <= 1)
        {
            return 0.0;
        }

        double meanB = sumB / count;
        double meanG = sumG / count;
        double meanR = sumR / count;
        double varB = Math.Max(0.0, (sumB2 / count) - (meanB * meanB));
        double varG = Math.Max(0.0, (sumG2 / count) - (meanG * meanG));
        double varR = Math.Max(0.0, (sumR2 / count) - (meanR * meanR));
        return Math.Sqrt((varB + varG + varR) / 3.0);
    }
}
