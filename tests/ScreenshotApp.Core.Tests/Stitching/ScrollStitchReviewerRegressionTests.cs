using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using Xunit;

namespace ScreenshotApp.Core.Tests.Stitching;

public sealed class ScrollStitchReviewerRegressionTests
{
    [Fact]
    public void Match_BlankParagraphGapsCausingZeroScorePlateau_MatchesRealScrollAndDetectsUpwardScroll()
    {
        const int width = 400;
        const int viewportHeight = 400;
        const int step = 100;

        // 构造 400x600 富文本，在 [100, 190) 与 [310, 400) 放入两段 90px 纯白段落间距：
        // frame0=[0,400) 底部 90px 与 frame1=[100,500) 顶部 90px 均为白底，
        // 大位移段 dy=310..352 形成大片白对白零分平台，不得把真实 dy=100 挤出粗搜候选池。
        CapturedImage doc = CreateDocumentWithBlankBands(width, 600, seed: 7101, (100, 90), (310, 90));
        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(doc, 0, viewportHeight);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewport(doc, step, viewportHeight);

        // 1) 零噪点精确匹配并 1:1 逐像素拼接
        ScrollStitchSession session = new();
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame0).Status);
        ScrollStitchAppendResult appended = session.AppendFrame(frame1);
        Assert.Equal(ScrollStitchFrameStatus.Appended, appended.Status);
        Assert.Equal(step, appended.DeltaY);

        ScrollStitchResult completed = session.Complete();
        Assert.NotNull(completed.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(
            SyntheticScrollPageBuilder.SliceViewport(doc, 0, viewportHeight + step),
            completed.Image);

        // 2) 叠加轻微像素抖动 + 2x16 闪烁光标，依然精准匹配 dy=100
        CapturedImage frame1CursorAndJitter = AddMicroJitter(
            SyntheticScrollPageBuilder.CloneWithBlinkingCursor(frame1, cursorX: 80, cursorY: 36, cursorWidth: 2, cursorHeight: 16),
            amplitude: 2,
            seed: 42);
        ScrollMatchResult jitterMatch = ScrollOffsetMatcher.Match(frame0, frame1CursorAndJitter, ScrollStitchOptions.Default);
        Assert.Equal(ScrollMatchOutcome.Matched, jitterMatch.Outcome);
        Assert.Equal(step, jitterMatch.DeltaY);

        // 3) 反向输入（向上回滚 100px），白对白平台不得挤爆反向 2 个候选名额，必须识别为 Unmatched
        ScrollMatchResult upwardMatch = ScrollOffsetMatcher.Match(frame1, frame0, ScrollStitchOptions.Default);
        Assert.Equal(ScrollMatchOutcome.Unmatched, upwardMatch.Outcome);
    }

    [Fact]
    public void AppendFrame_InitialFrameExceedsMaxTotalPixels_LocksSessionAndRejectsSmallerFollowUpFrames()
    {
        ScrollStitchOptions options = new() { MaxTotalPixels = 200 };
        ScrollStitchSession session = new(options);

        CapturedImage oversizedFirst = SyntheticScrollPageBuilder.CreateRichDocument(400, 100, seed: 7201);
        CapturedImage smallerFollowUp = SyntheticScrollPageBuilder.CreateRichDocument(10, 10, seed: 7202);

        ScrollStitchAppendResult first = session.AppendFrame(oversizedFirst);
        Assert.Equal(ScrollStitchFrameStatus.LimitReached, first.Status);
        Assert.True(first.IsLimitReached);
        Assert.Equal(0, first.AppendedRows);
        Assert.Equal(0, first.AcceptedFramesCount);

        ScrollStitchAppendResult second = session.AppendFrame(smallerFollowUp);
        Assert.Equal(ScrollStitchFrameStatus.LimitReached, second.Status);
        Assert.True(second.IsLimitReached);
        Assert.Equal(0, second.AppendedRows);
        Assert.Equal(0, second.AcceptedFramesCount);

        ScrollStitchResult completed = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Empty, completed.Status);
        Assert.Null(completed.Image);
        Assert.True(completed.ReachedLimit);
        Assert.Equal(2, completed.TotalFramesReceived);
        Assert.Equal(0, completed.AcceptedFramesCount);
        Assert.Equal(2, completed.SkippedFramesCount);
    }

    [Fact]
    public void AppendFrame_FrameCountInvariant_AlwaysHoldsAcrossNullMismatchSkipAndLimitPaths()
    {
        CapturedImage doc = SyntheticScrollPageBuilder.CreateRichDocument(320, 480, seed: 7301);
        ScrollStitchSession session = new(new ScrollStitchOptions { MaxTotalHeight = 310 });

        void AssertInvariant() =>
            Assert.Equal(session.TotalFramesReceived, session.AcceptedFramesCount + session.SkippedFramesCount);

        Assert.Equal(ScrollStitchFrameStatus.InvalidFrameSkipped, session.AppendFrame(null).Status);
        Assert.Equal(1, session.TotalFramesReceived);
        Assert.Equal(1, session.SkippedFramesCount);
        AssertInvariant();

        CapturedImage f0 = SyntheticScrollPageBuilder.SliceViewport(doc, 0, 220);
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(f0).Status);
        AssertInvariant();

        Assert.Equal(ScrollStitchFrameStatus.InvalidFrameSkipped, session.AppendFrame(null).Status);
        AssertInvariant();

        CapturedImage badWidth = SyntheticScrollPageBuilder.CreateRichDocument(280, 220, seed: 7302);
        Assert.Equal(ScrollStitchFrameStatus.DimensionMismatchSkipped, session.AppendFrame(badWidth).Status);
        AssertInvariant();

        Assert.Equal(ScrollStitchFrameStatus.NoChange, session.AppendFrame(f0).Status);
        AssertInvariant();

        CapturedImage white = SyntheticScrollPageBuilder.CreateSolidImage(320, 220, 255, 255, 255);
        Assert.Equal(ScrollStitchFrameStatus.LowTextureSkipped, session.AppendFrame(white).Status);
        AssertInvariant();

        CapturedImage f1 = SyntheticScrollPageBuilder.SliceViewport(doc, 120, 220);
        Assert.Equal(ScrollStitchFrameStatus.LimitReached, session.AppendFrame(f1).Status);
        AssertInvariant();

        CapturedImage f2 = SyntheticScrollPageBuilder.SliceViewport(doc, 220, 220);
        Assert.Equal(ScrollStitchFrameStatus.LimitReached, session.AppendFrame(f2).Status);
        AssertInvariant();

        ScrollStitchResult result = session.Complete();
        Assert.Equal(result.TotalFramesReceived, result.AcceptedFramesCount + result.SkippedFramesCount);

        int receivedAtComplete = session.TotalFramesReceived;
        Assert.Equal(ScrollStitchFrameStatus.InvalidFrameSkipped, session.AppendFrame(f0).Status);
        Assert.Equal(receivedAtComplete, session.TotalFramesReceived);
        AssertInvariant();
    }

    [Fact]
    public void AppendFrame_FixedFooterWith2x18BlinkingCursor_PreservesFooterAndAppendsNormally()
    {
        const int width = 400;
        const int viewportHeight = 360;
        const int headerHeight = 40;
        const int footerHeight = 60;
        const int scrollbarWidth = 16;
        const int dynamicHeight = viewportHeight - headerHeight - footerHeight;
        int[] scrollOffsets = [0, 80, 170, 260];
        int totalDynamicHeight = scrollOffsets[^1] + dynamicHeight;

        CapturedImage contentDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, totalDynamicHeight, seed: 7401);
        ScrollStitchSession session = new();

        for (int i = 0; i < scrollOffsets.Length; i++)
        {
            double progress = (double)i / (scrollOffsets.Length - 1);
            CapturedImage frame = SyntheticScrollPageBuilder.SliceViewportWithChrome(
                contentDoc,
                scrollOffsets[i],
                viewportHeight,
                headerHeight,
                footerHeight,
                scrollbarWidth,
                progress);

            // 奇数帧在 60px 固定底栏输入框内叠加 2x18 闪烁光标，模拟微信/飞书聊天输入框
            if (i % 2 == 1)
            {
                frame = SyntheticScrollPageBuilder.CloneWithBlinkingCursor(
                    frame,
                    cursorX: 64,
                    cursorY: viewportHeight - footerHeight + 20,
                    cursorWidth: 2,
                    cursorHeight: 18,
                    b: 250,
                    g: 250,
                    r: 250);
            }

            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
            if (i > 0)
            {
                Assert.Equal(scrollOffsets[i] - scrollOffsets[i - 1], append.DeltaY);
                Assert.True(append.DetectedFooterHeight >= footerHeight);
            }
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        Assert.Equal(headerHeight + totalDynamicHeight + footerHeight, result.Image.Height);

        int contentRight = width - scrollbarWidth;
        ReadOnlySpan<byte> contentPx = contentDoc.GetPixelBytes();
        ReadOnlySpan<byte> actualPx = result.Image.GetPixelBytes();
        for (int r = 0; r < totalDynamicHeight; r++)
        {
            int srcRow = r * contentDoc.Stride;
            int dstRow = (headerHeight + r) * result.Image.Stride;
            for (int x = 0; x < contentRight; x++)
            {
                Assert.Equal(contentPx[srcRow + (x * 4)], actualPx[dstRow + (x * 4)]);
                Assert.Equal(contentPx[srcRow + (x * 4) + 1], actualPx[dstRow + (x * 4) + 1]);
                Assert.Equal(contentPx[srcRow + (x * 4) + 2], actualPx[dstRow + (x * 4) + 2]);
            }
        }
    }

    [Fact]
    public void AppendFrame_StickyHeaderWithLocalizedBadgeAndWideClockToggle_NeverDuplicatesHeaderOrDropsContent()
    {
        const int width = 800;
        const int viewportHeight = 800;
        const int headerHeight = 50;
        const int footerHeight = 0;
        const int scrollbarWidth = 18;
        const int dynamicHeight = viewportHeight - headerHeight;
        int[] scrollOffsets = [0, 180, 360, 540];
        int totalDynamicHeight = scrollOffsets[^1] + dynamicHeight;

        CapturedImage contentDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, totalDynamicHeight, seed: 7501);
        ScrollStitchSession session = new();

        for (int i = 0; i < scrollOffsets.Length; i++)
        {
            double progress = (double)i / (scrollOffsets.Length - 1);
            CapturedImage frame = SyntheticScrollPageBuilder.SliceViewportWithChrome(
                contentDoc,
                scrollOffsets[i],
                viewportHeight,
                headerHeight,
                footerHeight,
                scrollbarWidth,
                progress);

            if (i == 1)
            {
                // 50px 吸顶栏内出现 12x16 局部徽标跳变
                frame = SyntheticScrollPageBuilder.CloneWithBlinkingCursor(frame, cursorX: 620, cursorY: 16, cursorWidth: 12, cursorHeight: 16, b: 40, g: 60, r: 245);
            }
            else if (i == 2)
            {
                // 50px 吸顶栏内出现更宽的 56x18 时钟/状态指示器跳变（约 7.6% 宽），验证非纯色静态栏桥接
                frame = SyntheticScrollPageBuilder.CloneWithBlinkingCursor(frame, cursorX: 540, cursorY: 16, cursorWidth: 56, cursorHeight: 18, b: 250, g: 240, r: 220);
            }
            else if (i == 3)
            {
                // 50px 吸顶栏内出现 140x18 超宽低反差条幅变化（超桥接宽 19%，使 DynamicTop 塌缩至 16 但整体仍匹配），
                // 专门验证 CommitMatchedFrame 的第二层 dy 位移回退核验能拦截吸顶栏重复拼接与正文丢失
                frame = SyntheticScrollPageBuilder.CloneWithBlinkingCursor(frame, cursorX: 360, cursorY: 16, cursorWidth: 140, cursorHeight: 18, b: 120, g: 82, r: 58);
            }

            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
            if (i > 0)
            {
                Assert.Equal(180, append.DeltaY);
                Assert.True(append.DetectedHeaderHeight >= headerHeight);
            }
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        Assert.Equal(headerHeight + totalDynamicHeight, result.Image.Height);

        int contentRight = width - scrollbarWidth;
        ReadOnlySpan<byte> contentPx = contentDoc.GetPixelBytes();
        ReadOnlySpan<byte> actualPx = result.Image.GetPixelBytes();
        for (int r = 0; r < totalDynamicHeight; r++)
        {
            int srcRow = r * contentDoc.Stride;
            int dstRow = (headerHeight + r) * result.Image.Stride;
            for (int x = 0; x < contentRight; x++)
            {
                if (contentPx[srcRow + (x * 4)] != actualPx[dstRow + (x * 4)]
                    || contentPx[srcRow + (x * 4) + 1] != actualPx[dstRow + (x * 4) + 1]
                    || contentPx[srcRow + (x * 4) + 2] != actualPx[dstRow + (x * 4) + 2])
                {
                    Assert.Fail($"Header chrome leaked or content dropped at ({x}, contentRow={r}, finalY={headerHeight + r}).");
                }
            }
        }
    }

    private static CapturedImage CreateDocumentWithBlankBands(
        int width,
        int height,
        int seed,
        params (int StartY, int BandHeight)[] blankBands)
    {
        CapturedImage rich = SyntheticScrollPageBuilder.CreateRichDocument(width, height, seed);
        byte[] pixels = rich.GetPixelBytes().ToArray();
        int stride = rich.Stride;

        foreach ((int startY, int bandHeight) in blankBands)
        {
            int endY = Math.Min(height, startY + bandHeight);
            for (int y = startY; y < endY; y++)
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
        }

        return new CapturedImage(rich.SourceBounds, width, height, stride, pixels);
    }

    private static CapturedImage AddMicroJitter(CapturedImage source, int amplitude, int seed)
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
