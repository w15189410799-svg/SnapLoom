using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.Core.Stitching;

public static partial class ScrollOffsetMatcher
{
    private static FineEvaluation EvaluateOffsetFine(
        CapturedImage previous,
        CapturedImage current,
        ScrollDynamicRegion region,
        ScrollBandSignatures prevSig,
        ScrollBandSignatures currSig,
        int deltaY,
        bool upward,
        ScrollStitchOptions options)
    {
        int overlap = region.DynamicHeight - deltaY;
        int contentWidth = region.ContentWidth;
        int stepX = Math.Max(1, contentWidth / MaxFineSampleCols);
        int stepY = Math.Max(1, overlap / MaxFineSampleRows);

        ReadOnlySpan<byte> prevPixels = previous.GetPixelBytes();
        ReadOnlySpan<byte> currPixels = current.GetPixelBytes();
        int prevStride = previous.Stride;
        int currStride = current.Stride;

        int prevStartRow = upward ? region.DynamicTop : region.DynamicTop + deltaY;
        int currStartRow = upward ? region.DynamicTop + deltaY : region.DynamicTop;
        int outlierSumThreshold = options.FineOutlierPixelDiffThreshold * 3;

        long sampleCount = 0;
        long totalChannelDiff = 0;
        long outlierCount = 0;

        double sumPB = 0, sumPG = 0, sumPR = 0;
        double sumCB = 0, sumCG = 0, sumCR = 0;
        double sumPB2 = 0, sumPG2 = 0, sumPR2 = 0;
        double sumCB2 = 0, sumCG2 = 0, sumCR2 = 0;
        double sumPBCB = 0, sumPGCG = 0, sumPRCR = 0;

        for (int r = 0; r < overlap; r += stepY)
        {
            int prevRowBase = (prevStartRow + r) * prevStride;
            int currRowBase = (currStartRow + r) * currStride;

            for (int x = region.ContentLeft; x < region.ContentRight; x += stepX)
            {
                int pIdx = prevRowBase + (x * 4);
                int cIdx = currRowBase + (x * 4);

                byte pb = prevPixels[pIdx];
                byte pg = prevPixels[pIdx + 1];
                byte pr = prevPixels[pIdx + 2];

                byte cb = currPixels[cIdx];
                byte cg = currPixels[cIdx + 1];
                byte cr = currPixels[cIdx + 2];

                int diff = Math.Abs(pb - cb) + Math.Abs(pg - cg) + Math.Abs(pr - cr);
                totalChannelDiff += diff;
                if (diff > outlierSumThreshold)
                {
                    outlierCount++;
                }

                sumPB += pb;
                sumPG += pg;
                sumPR += pr;
                sumCB += cb;
                sumCG += cg;
                sumCR += cr;

                sumPB2 += pb * pb;
                sumPG2 += pg * pg;
                sumPR2 += pr * pr;
                sumCB2 += cb * cb;
                sumCG2 += cg * cg;
                sumCR2 += cr * cr;

                sumPBCB += pb * cb;
                sumPGCG += pg * cg;
                sumPRCR += pr * cr;
                sampleCount++;
            }
        }

        if (sampleCount <= 1)
        {
            return FineEvaluation.Invalid(deltaY);
        }

        double mae = totalChannelDiff / (3.0 * sampleCount);
        double outlierRatio = (double)outlierCount / sampleCount;

        double varPB = Math.Max(0.0, (sumPB2 / sampleCount) - ((sumPB / sampleCount) * (sumPB / sampleCount)));
        double varPG = Math.Max(0.0, (sumPG2 / sampleCount) - ((sumPG / sampleCount) * (sumPG / sampleCount)));
        double varPR = Math.Max(0.0, (sumPR2 / sampleCount) - ((sumPR / sampleCount) * (sumPR / sampleCount)));

        double varCB = Math.Max(0.0, (sumCB2 / sampleCount) - ((sumCB / sampleCount) * (sumCB / sampleCount)));
        double varCG = Math.Max(0.0, (sumCG2 / sampleCount) - ((sumCG / sampleCount) * (sumCG / sampleCount)));
        double varCR = Math.Max(0.0, (sumCR2 / sampleCount) - ((sumCR / sampleCount) * (sumCR / sampleCount)));

        double totalVarP = varPB + varPG + varPR;
        double totalVarC = varCB + varCG + varCR;
        double stdP = Math.Sqrt(totalVarP / 3.0);
        double stdC = Math.Sqrt(totalVarC / 3.0);

        double covB = (sumPBCB / sampleCount) - ((sumPB / sampleCount) * (sumCB / sampleCount));
        double covG = (sumPGCG / sampleCount) - ((sumPG / sampleCount) * (sumCG / sampleCount));
        double covR = (sumPRCR / sampleCount) - ((sumPR / sampleCount) * (sumCR / sampleCount));

        double denom = Math.Sqrt(totalVarP * totalVarC);
        double ncc = denom > 1e-6 ? Math.Clamp((covB + covG + covR) / denom, -1.0, 1.0) : 0.0;

        int prevSigStart = upward ? 0 : deltaY;
        int currSigStart = upward ? deltaY : 0;
        (double prevVMean, double prevVMax) = ScrollBandSignatures.ComputeVerticalEnergy(prevSig.BucketRgb, prevSig.RowCount, prevSigStart, overlap);
        (double currVMean, double currVMax) = ScrollBandSignatures.ComputeVerticalEnergy(currSig.BucketRgb, currSig.RowCount, currSigStart, overlap);

        bool hasVerticalTexture = (prevVMean >= options.MinVerticalRowDiff || prevVMax >= 8.0)
            && (currVMean >= options.MinVerticalRowDiff || currVMax >= 8.0);
        bool hasValidTexture = stdP >= options.MinTextureStdDev && stdC >= options.MinTextureStdDev && hasVerticalTexture;
        double compositeScore = mae + ((1.0 - ncc) * 40.0);

        return new FineEvaluation(deltaY, mae, ncc, outlierRatio, hasValidTexture, compositeScore);
    }

    private static bool IsAcceptedFineMatch(FineEvaluation eval, ScrollStitchOptions options)
    {
        return eval.HasValidTexture
            && eval.Mae <= options.MaxMatchMeanAbsoluteError
            && eval.Ncc >= options.MinMatchNcc
            && eval.OutlierRatio <= options.MaxFineOutlierRatio;
    }

    private static FineEvaluation? SelectBestEvaluation(List<FineEvaluation> evaluations)
    {
        FineEvaluation? best = null;
        for (int i = 0; i < evaluations.Count; i++)
        {
            FineEvaluation current = evaluations[i];
            if (!current.HasValidTexture)
            {
                continue;
            }

            if (best is null || current.CompositeScore < best.Value.CompositeScore)
            {
                best = current;
            }
        }

        return best;
    }

    private static FineEvaluation? SelectRunnerUp(List<FineEvaluation> evaluations, int bestDeltaY, int minPeakSeparation)
    {
        FineEvaluation? runnerUp = null;
        for (int i = 0; i < evaluations.Count; i++)
        {
            FineEvaluation current = evaluations[i];
            if (!current.HasValidTexture || Math.Abs(current.DeltaY - bestDeltaY) < minPeakSeparation)
            {
                continue;
            }

            if (runnerUp is null || current.Mae < runnerUp.Value.Mae)
            {
                runnerUp = current;
            }
        }

        return runnerUp;
    }

    private readonly record struct FineEvaluation(
        int DeltaY,
        double Mae,
        double Ncc,
        double OutlierRatio,
        bool HasValidTexture,
        double CompositeScore)
    {
        public static FineEvaluation Invalid(int deltaY) => new(deltaY, double.MaxValue, 0.0, 1.0, false, double.MaxValue);
    }
}
