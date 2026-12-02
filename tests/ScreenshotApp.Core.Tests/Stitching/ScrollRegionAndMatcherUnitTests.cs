using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Stitching;

public sealed class ScrollRegionAndMatcherUnitTests
{
    [Fact]
    public void Match_SparseWhiteDocument_ScrollsAccuratelyButRejectsUnrelatedSparseJump()
    {
        const int width = 420;
        const int viewportHeight = 320;
        CapturedImage sparseDocA = CreateSparseWhiteDocument(width, 520, seed: 2101);
        CapturedImage sparseDocB = CreateSparseWhiteDocument(width, 400, seed: 8888);

        ScrollStitchSession session = new();
        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(sparseDocA, 0, viewportHeight);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewport(sparseDocA, 85, viewportHeight);
        CapturedImage unrelatedSparse = SyntheticScrollPageBuilder.SliceViewport(sparseDocB, 0, viewportHeight);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame0).Status);

        // 稀疏白底正常滚动应精准对齐
        ScrollStitchAppendResult scrolled = session.AppendFrame(frame1);
        Assert.Equal(ScrollStitchFrameStatus.Appended, scrolled.Status);
        Assert.Equal(85, scrolled.DeltaY);

        // 跳变至同样 95%+ 白底的无关文档，绝不能因为白底面积大、MAE 偏低而误拼
        ScrollStitchAppendResult jumped = session.AppendFrame(unrelatedSparse);
        Assert.Equal(ScrollStitchFrameStatus.UnmatchedSkipped, jumped.Status);

        ScrollStitchResult completed = session.Complete();
        Assert.NotNull(completed.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(
            SyntheticScrollPageBuilder.SliceViewport(sparseDocA, 0, 405),
            completed.Image);
    }

    [Fact]
    public void Match_BlinkingCursorInsideBlankGapBetweenTextBlocks_DetectedAsNoChange()
    {
        const int width = 380;
        const int viewportHeight = 300;
        CapturedImage frame = CreateDocumentWithMiddleBlankGap(width, viewportHeight, gapTop: 120, gapHeight: 60);
        CapturedImage frameWithCursor = SyntheticScrollPageBuilder.CloneWithBlinkingCursor(
            frame,
            cursorX: 90,
            cursorY: 140,
            cursorWidth: 3,
            cursorHeight: 20,
            b: 20,
            g: 20,
            r: 20);

        ScrollMatchResult match = ScrollOffsetMatcher.Match(frame, frameWithCursor, ScrollStitchOptions.Default);
        Assert.Equal(ScrollMatchOutcome.NoChange, match.Outcome);
    }

    [Fact]
    public void Match_ConsecutiveSolidWhiteFrames_ClassifiedAsLowTextureRatherThanBottomNoChange()
    {
        CapturedImage whiteA = SyntheticScrollPageBuilder.CreateSolidImage(320, 240, 255, 255, 255);
        CapturedImage whiteB = SyntheticScrollPageBuilder.CreateSolidImage(320, 240, 255, 255, 255);

        ScrollStitchSession session = new();
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(whiteA).Status);

        ScrollStitchAppendResult second = session.AppendFrame(whiteB);
        Assert.Equal(ScrollStitchFrameStatus.LowTextureSkipped, second.Status);
        Assert.Equal(0, second.ConsecutiveNoChangeCount);
    }

    [Fact]
    public void Match_StrictlyPeriodicHorizontalStripes_RejectedByAmbiguityGuard()
    {
        const int width = 320;
        const int viewportHeight = 240;
        const int period = 40;

        CapturedImage periodicDoc = CreatePeriodicHorizontalStripes(width, 500, period);
        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(periodicDoc, 0, viewportHeight);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewport(periodicDoc, period, viewportHeight);

        ScrollMatchResult match = ScrollOffsetMatcher.Match(frame0, frame1, ScrollStitchOptions.Default);
        Assert.NotEqual(ScrollMatchOutcome.Matched, match.Outcome);
    }

    [Fact]
    public void Match_SubtleRenderingJitter_StillRecoversExactScrollOffset()
    {
        const int width = 400;
        const int viewportHeight = 300;
        CapturedImage doc = SyntheticScrollPageBuilder.CreateRichDocument(width, 600, seed: 3103);
        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(doc, 0, viewportHeight);
        CapturedImage frame1Clean = SyntheticScrollPageBuilder.SliceViewport(doc, 118, viewportHeight);
        CapturedImage frame1Jittered = AddMicroPixelJitter(frame1Clean, amplitude: 3, seed: 77);

        ScrollMatchResult match = ScrollOffsetMatcher.Match(frame0, frame1Jittered, ScrollStitchOptions.Default);
        Assert.Equal(ScrollMatchOutcome.Matched, match.Outcome);
        Assert.Equal(118, match.DeltaY);
        Assert.True(match.Confidence >= 0.85);
    }

    [Fact]
    public void AppendFrame_InitialFrameExceedingMaxTotalHeight_TruncatesSafelyAndCompletes()
    {
        CapturedImage tallInitial = SyntheticScrollPageBuilder.CreateRichDocument(300, 260, seed: 4104);
        ScrollStitchSession session = new(new ScrollStitchOptions { MaxTotalHeight = 140 });

        ScrollStitchAppendResult first = session.AppendFrame(tallInitial);
        Assert.Equal(ScrollStitchFrameStatus.LimitReached, first.Status);
        Assert.True(first.IsLimitReached);
        Assert.Equal(140, first.AppendedRows);
        Assert.Equal(140, first.TotalHeight);

        ScrollStitchResult completed = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.CompletedAtLimit, completed.Status);
        Assert.NotNull(completed.Image);
        Assert.Equal(140, completed.Image.Height);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(
            SyntheticScrollPageBuilder.SliceViewport(tallInitial, 0, 140),
            completed.Image);
    }

    [Fact]
    public void RegionDetector_NarrowAndDesktopWidths_ComputesSafeHorizontalBounds()
    {
        ScrollStitchOptions options = ScrollStitchOptions.Default;

        (int leftTiny, int rightTiny) = ScrollRegionDetector.ComputeHorizontalContentBounds(12, options);
        Assert.Equal(0, leftTiny);
        Assert.Equal(12, rightTiny);

        (int leftNarrow, int rightNarrow) = ScrollRegionDetector.ComputeHorizontalContentBounds(36, options);
        Assert.True(leftNarrow >= 0);
        Assert.True(rightNarrow <= 36);
        Assert.True(rightNarrow - leftNarrow >= 18);

        (int leftWide, int rightWide) = ScrollRegionDetector.ComputeHorizontalContentBounds(1280, options);
        Assert.Equal(24, leftWide);
        Assert.Equal(1280 - 48, rightWide);
    }

    [Fact]
    public void Match_LargeDesktopViewport1280x800_AlignsAccuratelyWithHeaderFooterAndScrollbar()
    {
        const int width = 1280;
        const int viewportHeight = 800;
        const int headerHeight = 64;
        const int footerHeight = 48;
        const int scrollbarWidth = 20;
        const int step = 275;

        CapturedImage contentDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, 1400, seed: 5105);
        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewportWithChrome(
            contentDoc, 0, viewportHeight, headerHeight, footerHeight, scrollbarWidth, 0.0);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewportWithChrome(
            contentDoc, step, viewportHeight, headerHeight, footerHeight, scrollbarWidth, 0.5);

        ScrollRegionDetectionResult detection = ScrollRegionDetector.Detect(frame0, frame1, ScrollStitchOptions.Default);
        Assert.True(detection.Region.HeaderHeight >= headerHeight);
        Assert.True(detection.Region.FooterHeight >= footerHeight);

        ScrollMatchResult match = ScrollOffsetMatcher.Match(frame0, frame1, detection, ScrollStitchOptions.Default);
        Assert.Equal(ScrollMatchOutcome.Matched, match.Outcome);
        Assert.Equal(step, match.DeltaY);
        Assert.True(match.MeanAbsoluteError <= 0.01);
        Assert.True(match.Ncc >= 0.999);
    }

    private static CapturedImage CreateSparseWhiteDocument(int width, int height, int seed)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        Array.Fill(pixels, (byte)255);
        Random rng = new(seed);

        // 仅约 4%~5% 面积有零星深色短词块，其余全为纯白背景
        for (int y = 20; y < height - 16; y += 52)
        {
            int x = 24 + rng.Next(0, Math.Max(1, width - 160));
            int blockW = rng.Next(26, 70);
            for (int r = y; r < y + 10; r++)
            {
                int rowBase = r * stride;
                for (int c = x; c < x + blockW; c++)
                {
                    int idx = rowBase + (c * 4);
                    pixels[idx] = 25;
                    pixels[idx + 1] = 25;
                    pixels[idx + 2] = 25;
                    pixels[idx + 3] = 255;
                }
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static CapturedImage CreateDocumentWithMiddleBlankGap(int width, int height, int gapTop, int gapHeight)
    {
        CapturedImage rich = SyntheticScrollPageBuilder.CreateRichDocument(width, height, seed: 6106);
        byte[] pixels = rich.GetPixelBytes().ToArray();
        int stride = rich.Stride;

        for (int y = gapTop; y < gapTop + gapHeight; y++)
        {
            int rowBase = y * stride;
            for (int x = 0; x < width; x++)
            {
                int idx = rowBase + (x * 4);
                pixels[idx] = 255;
                pixels[idx + 1] = 255;
                pixels[idx + 2] = 255;
                pixels[idx + 3] = 255;
            }
        }

        return new CapturedImage(rich.SourceBounds, width, height, stride, pixels);
    }

    private static CapturedImage CreatePeriodicHorizontalStripes(int width, int height, int period)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];

        for (int y = 0; y < height; y++)
        {
            int phase = y % period;
            byte b = phase < 12 ? (byte)50 : phase < 24 ? (byte)180 : (byte)245;
            byte g = phase < 12 ? (byte)90 : phase < 24 ? (byte)120 : (byte)245;
            byte r = phase < 12 ? (byte)200 : phase < 24 ? (byte)80 : (byte)245;

            int rowBase = y * stride;
            for (int x = 0; x < width; x++)
            {
                int idx = rowBase + (x * 4);
                pixels[idx] = b;
                pixels[idx + 1] = g;
                pixels[idx + 2] = r;
                pixels[idx + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static CapturedImage AddMicroPixelJitter(CapturedImage source, int amplitude, int seed)
    {
        byte[] copy = source.GetPixelBytes().ToArray();
        Random rng = new(seed);

        for (int i = 0; i < copy.Length; i += 4)
        {
            int d = rng.Next(-amplitude, amplitude + 1);
            copy[i] = (byte)Math.Clamp(copy[i] + d, 0, 255);
            copy[i + 1] = (byte)Math.Clamp(copy[i + 1] + d, 0, 255);
            copy[i + 2] = (byte)Math.Clamp(copy[i + 2] + d, 0, 255);
        }

        return new CapturedImage(source.SourceBounds, source.Width, source.Height, source.Stride, copy);
    }
}
