using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 二阶段滚动位移匹配器：
/// 1) 水平分桶 RGB 行投影粗搜筛选候选位移并检测向上回滚；
/// 2) 核心动态带亚采样像素 RGB-SAD + 3 通道联合 NCC 精准验证与低纹理/歧义防误拼保护。
/// </summary>
public static partial class ScrollOffsetMatcher
{
    private const int MaxFineSampleCols = 160;
    private const int MaxFineSampleRows = 160;

    public static ScrollMatchResult Match(
        CapturedImage previous,
        CapturedImage current,
        ScrollStitchOptions options)
    {
        ScrollRegionDetectionResult detection = ScrollRegionDetector.Detect(previous, current, options);
        return Match(previous, current, detection, options);
    }

    public static ScrollMatchResult Match(
        CapturedImage previous,
        CapturedImage current,
        ScrollRegionDetectionResult detection,
        ScrollStitchOptions options)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(options);

        ScrollDynamicRegion region = detection.Region;
        if (!region.HasValidHorizontalBand)
        {
            return new ScrollMatchResult(ScrollMatchOutcome.Unmatched, 0, double.MaxValue, 0.0, 0.0, double.MaxValue, "Invalid horizontal content band.");
        }

        if (detection.IsExactNoChange)
        {
            return ResolveStaticFrameOutcome(current, region, options, "Frame content unchanged.");
        }

        int minBandHeight = Math.Min(options.MinDynamicBandHeight, Math.Max(8, region.FrameHeight / 2));
        if (region.DynamicHeight < minBandHeight)
        {
            if (detection.IsNearZeroChange)
            {
                return ResolveStaticFrameOutcome(current, region, options, "Only localized tiny change (e.g. blinking cursor) detected.");
            }

            return new ScrollMatchResult(ScrollMatchOutcome.Unmatched, 0, double.MaxValue, 0.0, 0.0, double.MaxValue, "Dynamic band height is too small.");
        }

        ScrollBandSignatures prevSig = ScrollBandSignatures.Extract(previous, region.ContentLeft, region.ContentRight, region.DynamicTop, region.DynamicBottom);
        ScrollBandSignatures currSig = ScrollBandSignatures.Extract(current, region.ContentLeft, region.ContentRight, region.DynamicTop, region.DynamicBottom);

        if (currSig.IsLowTexture(options) || prevSig.IsLowTexture(options))
        {
            if (detection.IsNearZeroChange)
            {
                return ResolveStaticFrameOutcome(current, region, options, "Localized tiny change within low-texture sub-band.");
            }

            return new ScrollMatchResult(ScrollMatchOutcome.LowTexture, 0, double.MaxValue, 0.0, 0.0, double.MaxValue, "Dynamic band has insufficient visual texture.");
        }

        int dynH = region.DynamicHeight;
        int minDy = options.MinScrollStepPixels;
        int minOverlap = Math.Min(options.MinOverlapPixels, Math.Max(8, dynH / 3));
        int maxDyByRatio = (int)Math.Floor(dynH * options.MaxScrollStepRatio);
        int maxDy = Math.Min(maxDyByRatio, dynH - minOverlap);
        if (maxDy < minDy)
        {
            if (detection.IsNearZeroChange)
            {
                return ResolveStaticFrameOutcome(current, region, options, "Frame change below minimum scroll step.");
            }

            return new ScrollMatchResult(ScrollMatchOutcome.Unmatched, 0, double.MaxValue, 0.0, 0.0, double.MaxValue, "Valid search range is empty.");
        }

        List<int> coarseDown = ScrollCoarseSearcher.FindCandidates(prevSig, currSig, minDy, maxDy, options.CoarseCandidateCount, options.MinVerticalRowDiff, upward: false);
        List<int> fineDownOffsets = ExpandCandidatesWithNeighbors(coarseDown, minDy, maxDy);

        List<FineEvaluation> downEvaluations = new(fineDownOffsets.Count);
        for (int i = 0; i < fineDownOffsets.Count; i++)
        {
            downEvaluations.Add(EvaluateOffsetFine(previous, current, region, prevSig, currSig, fineDownOffsets[i], upward: false, options));
        }

        FineEvaluation? bestDown = SelectBestEvaluation(downEvaluations);

        // 检测是否存在明显更优的向上回滚，防止方向相反时产生虚假正向匹配。
        List<int> coarseUp = ScrollCoarseSearcher.FindCandidates(prevSig, currSig, minDy, maxDy, maxCandidates: 2, options.MinVerticalRowDiff, upward: true);
        List<int> fineUpOffsets = ExpandCandidatesWithNeighbors(coarseUp, minDy, maxDy);
        FineEvaluation? bestUp = null;
        for (int i = 0; i < fineUpOffsets.Count; i++)
        {
            FineEvaluation eval = EvaluateOffsetFine(previous, current, region, prevSig, currSig, fineUpOffsets[i], upward: true, options);
            if (eval.HasValidTexture && (bestUp is null || eval.CompositeScore < bestUp.Value.CompositeScore))
            {
                bestUp = eval;
            }
        }

        if (bestUp is { } up && IsAcceptedFineMatch(up, options) && (bestDown is null || up.Mae + 1.5 < bestDown.Value.Mae))
        {
            return new ScrollMatchResult(ScrollMatchOutcome.Unmatched, 0, up.Mae, up.Ncc, 0.0, bestDown?.Mae ?? double.MaxValue, "Upward scroll detected.");
        }

        if (bestDown is null)
        {
            if (detection.IsNearZeroChange)
            {
                return ResolveStaticFrameOutcome(current, region, options, "No textured scroll offset found on near-static frame.");
            }

            return new ScrollMatchResult(ScrollMatchOutcome.LowTexture, 0, double.MaxValue, 0.0, 0.0, double.MaxValue, "Overlap regions lack sufficient texture.");
        }

        FineEvaluation best = bestDown.Value;
        if (detection.IsNearZeroChange)
        {
            FineEvaluation zeroEval = EvaluateOffsetFine(previous, current, region, prevSig, currSig, deltaY: 0, upward: false, options);
            if (zeroEval.Mae <= (best.Mae * 1.2) + 0.5 && zeroEval.Ncc >= options.MinMatchNcc)
            {
                return ResolveStaticFrameOutcome(current, region, options, "Zero-offset alignment outperforms candidate scroll offsets.");
            }
        }

        int minPeakSeparation = Math.Max(6, dynH / 40);
        FineEvaluation? runnerUp = SelectRunnerUp(downEvaluations, best.DeltaY, minPeakSeparation);
        double runnerUpMae = runnerUp?.Mae ?? double.MaxValue;

        if (!IsAcceptedFineMatch(best, options))
        {
            return new ScrollMatchResult(ScrollMatchOutcome.Unmatched, 0, best.Mae, best.Ncc, 0.0, runnerUpMae, "Best candidate failed accuracy or correlation thresholds.");
        }

        if (runnerUp is { } second
            && second.Ncc >= options.MinMatchNcc
            && second.Mae <= 2.5
            && second.Mae <= best.Mae + 1.0)
        {
            return new ScrollMatchResult(ScrollMatchOutcome.LowTexture, 0, best.Mae, best.Ncc, 0.0, second.Mae, "Ambiguous periodic pattern in overlap region.");
        }

        double maeFactor = Math.Clamp(1.0 - (best.Mae / Math.Max(1.0, options.MaxMatchMeanAbsoluteError * 2.0)), 0.0, 1.0);
        double nccFactor = Math.Clamp(best.Ncc, 0.0, 1.0);
        double confidence = Math.Clamp(maeFactor * nccFactor, 0.0, 1.0);

        return new ScrollMatchResult(ScrollMatchOutcome.Matched, best.DeltaY, best.Mae, best.Ncc, confidence, runnerUpMae);
    }

    private static ScrollMatchResult ResolveStaticFrameOutcome(
        CapturedImage current,
        ScrollDynamicRegion region,
        ScrollStitchOptions options,
        string noChangeReason)
    {
        ScrollBandSignatures fullSig = ScrollBandSignatures.Extract(current, region.ContentLeft, region.ContentRight, 0, region.FrameHeight);
        if (fullSig.IsLowTexture(options))
        {
            return new ScrollMatchResult(ScrollMatchOutcome.LowTexture, 0, 0.0, 0.0, 0.0, double.MaxValue, "Static frame is low-texture/solid color.");
        }

        return new ScrollMatchResult(ScrollMatchOutcome.NoChange, 0, 0.0, 1.0, 1.0, double.MaxValue, noChangeReason);
    }

    private static List<int> ExpandCandidatesWithNeighbors(List<int> seeds, int minDy, int maxDy)
    {
        HashSet<int> set = new();
        List<int> result = new(seeds.Count * 3);

        for (int i = 0; i < seeds.Count; i++)
        {
            int seed = seeds[i];
            for (int delta = -1; delta <= 1; delta++)
            {
                int candidate = seed + delta;
                if (candidate >= minDy && candidate <= maxDy && set.Add(candidate))
                {
                    result.Add(candidate);
                }
            }
        }

        return result;
    }
}
