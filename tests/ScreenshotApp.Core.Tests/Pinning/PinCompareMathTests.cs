using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinCompareMathTests
{
    [Fact]
    public void ComputeOverlapRatio_HandlesDisjointPartialExactAndContainedRects()
    {
        PixelRect baseRect = new(100, 100, 100, 100);

        Assert.Equal(0.0, PinCompareMath.ComputeOverlapRatio(baseRect, new PixelRect(250, 100, 100, 100)), precision: 6);
        Assert.Equal(0.49, PinCompareMath.ComputeOverlapRatio(baseRect, new PixelRect(151, 100, 100, 100)), precision: 6);
        Assert.Equal(0.50, PinCompareMath.ComputeOverlapRatio(baseRect, new PixelRect(150, 100, 100, 100)), precision: 6);
        Assert.Equal(1.0, PinCompareMath.ComputeOverlapRatio(baseRect, new PixelRect(100, 100, 100, 100)), precision: 6);

        // 小图完全被大图覆盖时分母取 Min(AreaA, AreaB)，重叠率应为 100%
        PixelRect smallInside = new(120, 120, 20, 20);
        Assert.Equal(1.0, PinCompareMath.ComputeOverlapRatio(baseRect, smallInside), precision: 6);
    }

    [Fact]
    public void ComputeOverlapRatio_HandlesNegativeMultiMonitorCoordsAndEmptyRects()
    {
        PixelRect a = new(-1200, -400, 200, 100);
        PixelRect b = new(-1100, -400, 200, 100);

        Assert.Equal(0.50, PinCompareMath.ComputeOverlapRatio(a, b), precision: 6);
        Assert.Equal(0.0, PinCompareMath.ComputeOverlapRatio(PixelRect.Empty, b));
        Assert.Equal(0.0, PinCompareMath.ComputeOverlapRatio(a, PixelRect.Empty));
    }

    [Fact]
    public void FindBestOverlapCandidate_SelectsHighestRatioAndBreaksTiesByHigherZOrder()
    {
        PixelRect dragged = new(100, 100, 100, 100);
        PinOverlapCandidate[] candidates =
        [
            new("below-threshold", new PixelRect(151, 100, 100, 100)), // 49%
            new("tie-lower-z", new PixelRect(120, 100, 100, 100)),     // 80%
            new("empty", PixelRect.Empty),
            new("tie-higher-z", new PixelRect(80, 100, 100, 100)),     // 80% (list later = higher Z-order)
        ];

        PinOverlapCandidate? winner = PinCompareMath.FindBestOverlapCandidate(dragged, candidates, 0.50);
        Assert.NotNull(winner);
        Assert.Equal("tie-higher-z", winner.Value.PinId);

        PinOverlapCandidate[] withHigher =
        [
            .. candidates,
            new("best-95", new PixelRect(105, 100, 100, 100))          // 95%
        ];
        PinOverlapCandidate? highest = PinCompareMath.FindBestOverlapCandidate(dragged, withHigher, 0.50);
        Assert.NotNull(highest);
        Assert.Equal("best-95", highest.Value.PinId);
    }

    [Fact]
    public void FindBestOverlapCandidate_ReturnsNullWhenBelowThresholdOrEmpty()
    {
        PixelRect dragged = new(0, 0, 100, 100);
        PinOverlapCandidate[] below = [new("pin-1", new PixelRect(51, 0, 100, 100))];

        Assert.Null(PinCompareMath.FindBestOverlapCandidate(dragged, below, 0.50));
        Assert.Null(PinCompareMath.FindBestOverlapCandidate(PixelRect.Empty, below, 0.50));
        Assert.Null(PinCompareMath.FindBestOverlapCandidate(dragged, [], 0.50));
    }

    [Fact]
    public void ClampHelpers_EnforceBoundsAndHandleNonFiniteValues()
    {
        Assert.Equal(0.0, PinCompareMath.ClampSplitRatio(-0.2));
        Assert.Equal(1.0, PinCompareMath.ClampSplitRatio(1.4));
        Assert.Equal(0.5, PinCompareMath.ClampSplitRatio(double.NaN));
        Assert.Equal(0.0, PinCompareMath.ClampSplitRatio(double.NegativeInfinity));
        Assert.Equal(1.0, PinCompareMath.ClampSplitRatio(double.PositiveInfinity));

        Assert.Equal(0.0, PinCompareMath.ClampBlendAlpha(-1.0));
        Assert.Equal(1.0, PinCompareMath.ClampBlendAlpha(2.0));
        Assert.Equal(0.5, PinCompareMath.ClampBlendAlpha(double.NaN));

        Assert.Equal(0, PinCompareMath.ClampDiffTolerance(-10));
        Assert.Equal(16, PinCompareMath.ClampDiffTolerance(16));
        Assert.Equal(64, PinCompareMath.ClampDiffTolerance(999));
    }
}
