using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Stitching;

public sealed class ScrollStitchSessionTests
{
    [Fact]
    public void AppendFrame_RegularMultiScreenVariableSteps_MatchesSourcePixelForPixel()
    {
        const int width = 360;
        const int viewportHeight = 280;
        int[] scrollOffsets = [0, 35, 95, 180, 310, 440, 560, 710, 820];
        int expectedTotalHeight = scrollOffsets[^1] + viewportHeight;

        CapturedImage sourceDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, expectedTotalHeight, seed: 101);
        ScrollStitchSession session = new();

        for (int i = 0; i < scrollOffsets.Length; i++)
        {
            CapturedImage frame = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, scrollOffsets[i], viewportHeight);
            ScrollStitchAppendResult append = session.AppendFrame(frame);

            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
            int expectedDy = i == 0 ? 0 : scrollOffsets[i] - scrollOffsets[i - 1];
            Assert.Equal(expectedDy, append.DeltaY);
            Assert.Equal(scrollOffsets[i] + viewportHeight, append.TotalHeight);
            Assert.Equal(width, append.TotalWidth);
            Assert.Equal(0, append.ConsecutiveNoChangeCount);
            Assert.True(append.MatchConfidence >= 0.95);
        }

        Assert.True(session.CommittedStripCount >= scrollOffsets.Length - 1);

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        Assert.Equal(scrollOffsets.Length, result.AcceptedFramesCount);
        Assert.Equal(0, result.SkippedFramesCount);
        Assert.Equal(new PixelRect(100, 200, width, expectedTotalHeight), result.Image.SourceBounds);

        SyntheticScrollPageBuilder.AssertImagesPixelEqual(sourceDoc, result.Image);
    }

    [Fact]
    public void AppendFrame_LargePageDownStepsUpTo85Percent_MatchesSourcePixelForPixel()
    {
        const int width = 420;
        const int viewportHeight = 400;
        // 每步 340px = 400px * 85%，仅保留 60px (15%) 重叠带
        int[] scrollOffsets = [0, 340, 680, 1020, 1360];
        int expectedTotalHeight = scrollOffsets[^1] + viewportHeight;

        CapturedImage sourceDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, expectedTotalHeight, seed: 202);
        ScrollStitchSession session = new();

        for (int i = 0; i < scrollOffsets.Length; i++)
        {
            CapturedImage frame = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, scrollOffsets[i], viewportHeight);
            ScrollStitchAppendResult append = session.AppendFrame(frame);

            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
            if (i > 0)
            {
                Assert.Equal(340, append.DeltaY);
            }
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(sourceDoc, result.Image);
    }

    [Fact]
    public void AppendFrame_WithStickyHeaderFooterAndMovingScrollbar_NeverDuplicatesChromeAndAlignsContent()
    {
        const int width = 440;
        const int viewportHeight = 360;
        const int headerHeight = 52;
        const int footerHeight = 38;
        const int scrollbarWidth = 16;
        const int dynamicHeight = viewportHeight - headerHeight - footerHeight;

        int[] scrollOffsets = [0, 75, 165, 290, 410, 530];
        int totalDynamicContentHeight = scrollOffsets[^1] + dynamicHeight;
        int expectedFinalHeight = headerHeight + totalDynamicContentHeight + footerHeight;

        CapturedImage contentDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, totalDynamicContentHeight, seed: 303);
        ScrollStitchSession session = new();

        CapturedImage? firstFrame = null;
        CapturedImage? lastFrame = null;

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

            firstFrame ??= frame;
            lastFrame = frame;

            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);

            if (i > 0)
            {
                int expectedDy = scrollOffsets[i] - scrollOffsets[i - 1];
                Assert.Equal(expectedDy, append.DeltaY);
                Assert.True(append.DetectedHeaderHeight >= headerHeight);
                Assert.True(append.DetectedFooterHeight >= footerHeight);
                Assert.True(append.DetectedRightMargin >= scrollbarWidth);
            }
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        Assert.Equal(width, result.Image.Width);
        Assert.Equal(expectedFinalHeight, result.Image.Height);

        // 构造理想参考长图（仅检验内容与 Header/Footer 区域，排除右侧动态滚动条列）：
        // [0, headerHeight) = 首帧 Header
        // [headerHeight, headerHeight + totalDynamicContentHeight) = 连续动态长内容（零 Header/Footer 重复）
        // [expectedFinalHeight - footerHeight, expectedFinalHeight) = 末帧 Footer
        int contentRight = width - scrollbarWidth;

        // 1) 验证顶部吸顶 Header 与首帧逐像素一致
        SyntheticScrollPageBuilder.AssertRegionPixelEqual(firstFrame!, result.Image, 0, contentRight, 0, headerHeight);

        // 2) 验证底部固定 Footer 与末帧逐像素一致
        ReadOnlySpan<byte> lastPx = lastFrame!.GetPixelBytes();
        ReadOnlySpan<byte> actualPx = result.Image.GetPixelBytes();
        for (int r = 0; r < footerHeight; r++)
        {
            int srcRow = (viewportHeight - footerHeight + r) * lastFrame.Stride;
            int dstRow = (expectedFinalHeight - footerHeight + r) * result.Image.Stride;
            for (int x = 0; x < contentRight; x++)
            {
                int si = srcRow + (x * 4);
                int di = dstRow + (x * 4);
                Assert.Equal(lastPx[si], actualPx[di]);
                Assert.Equal(lastPx[si + 1], actualPx[di + 1]);
                Assert.Equal(lastPx[si + 2], actualPx[di + 2]);
            }
        }

        // 3) 验证中间全部动态内容与源文档逐像素 100% 一致（彻底证明吸顶 Header/Footer 绝未重复拼入）
        ReadOnlySpan<byte> contentPx = contentDoc.GetPixelBytes();
        for (int r = 0; r < totalDynamicContentHeight; r++)
        {
            int srcRow = r * contentDoc.Stride;
            int dstRow = (headerHeight + r) * result.Image.Stride;
            for (int x = 0; x < contentRight; x++)
            {
                int si = srcRow + (x * 4);
                int di = dstRow + (x * 4);
                if (contentPx[si] != actualPx[di]
                    || contentPx[si + 1] != actualPx[di + 1]
                    || contentPx[si + 2] != actualPx[di + 2])
                {
                    Assert.Fail($"Dynamic content mismatch at ({x}, contentRow={r}, finalY={headerHeight + r}).");
                }
            }
        }
    }

    [Fact]
    public void AppendFrame_TopBlankPaddingConvergingHeader_PreservesPixelAccuracy()
    {
        // 首帧顶部存在 36px 空白留白导致首步侦测的静态顶部带偏大，后续滚入正文后自动收敛，仍应逐像素精确拼接
        const int width = 360;
        const int viewportHeight = 280;
        int[] scrollOffsets = [0, 14, 70, 160, 260];
        int expectedTotalHeight = scrollOffsets[^1] + viewportHeight;

        CapturedImage sourceDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, expectedTotalHeight, seed: 404, topBlankRows: 36);
        ScrollStitchSession session = new();

        foreach (int offset in scrollOffsets)
        {
            CapturedImage frame = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, offset, viewportHeight);
            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(sourceDoc, result.Image);
    }

    [Fact]
    public void AppendFrame_BottomReachedWithBlinkingCursor_DetectsNoChangeAndIncrementsBottomCount()
    {
        const int width = 380;
        const int viewportHeight = 300;
        CapturedImage sourceDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, 520, seed: 505);

        ScrollStitchOptions options = new() { MaxConsecutiveNoChangeFrames = 3 };
        ScrollStitchSession session = new(options);

        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 0, viewportHeight);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 120, viewportHeight);
        CapturedImage frame2 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 220, viewportHeight);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame0).Status);
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame1).Status);
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame2).Status);
        int heightAtBottom = session.TotalHeight;
        Assert.Equal(520, heightAtBottom);

        // 1) 完全相同帧
        ScrollStitchAppendResult repeatExact = session.AppendFrame(frame2);
        Assert.Equal(ScrollStitchFrameStatus.NoChange, repeatExact.Status);
        Assert.Equal(1, repeatExact.ConsecutiveNoChangeCount);
        Assert.False(repeatExact.IsBottomReached);
        Assert.Equal(heightAtBottom, repeatExact.TotalHeight);

        // 2) 模拟文字行内 2x18 闪烁光标
        CapturedImage cursorFrameA = SyntheticScrollPageBuilder.CloneWithBlinkingCursor(frame2, cursorX: 110, cursorY: 140, cursorWidth: 2, cursorHeight: 18);
        ScrollStitchAppendResult repeatCursorA = session.AppendFrame(cursorFrameA);
        Assert.Equal(ScrollStitchFrameStatus.NoChange, repeatCursorA.Status);
        Assert.Equal(2, repeatCursorA.ConsecutiveNoChangeCount);
        Assert.False(repeatCursorA.IsBottomReached);
        Assert.Equal(heightAtBottom, repeatCursorA.TotalHeight);

        // 3) 模拟稍粗 4x22 闪烁光标，触达连续触底阈值 3
        CapturedImage cursorFrameB = SyntheticScrollPageBuilder.CloneWithBlinkingCursor(frame2, cursorX: 150, cursorY: 200, cursorWidth: 4, cursorHeight: 22);
        ScrollStitchAppendResult repeatCursorB = session.AppendFrame(cursorFrameB);
        Assert.Equal(ScrollStitchFrameStatus.NoChange, repeatCursorB.Status);
        Assert.Equal(3, repeatCursorB.ConsecutiveNoChangeCount);
        Assert.True(repeatCursorB.IsBottomReached);
        Assert.Equal(heightAtBottom, repeatCursorB.TotalHeight);

        ScrollStitchResult result = session.Complete();
        Assert.True(result.ReachedBottom);
        Assert.Equal(3, result.ConsecutiveNoChangeCount);
        Assert.NotNull(result.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(sourceDoc, result.Image);
    }

    [Fact]
    public void AppendFrame_ResumingScrollAfterNoChange_ResetsConsecutiveNoChangeCount()
    {
        const int width = 360;
        const int viewportHeight = 260;
        CapturedImage sourceDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, 460, seed: 606);
        ScrollStitchSession session = new();

        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 0, viewportHeight);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 100, viewportHeight);
        CapturedImage frame2 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 200, viewportHeight);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame0).Status);
        Assert.Equal(ScrollStitchFrameStatus.NoChange, session.AppendFrame(frame0).Status);
        Assert.Equal(1, session.ConsecutiveNoChangeCount);

        ScrollStitchAppendResult resumed = session.AppendFrame(frame1);
        Assert.Equal(ScrollStitchFrameStatus.Appended, resumed.Status);
        Assert.Equal(0, resumed.ConsecutiveNoChangeCount);
        Assert.False(resumed.IsBottomReached);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame2).Status);

        ScrollStitchResult result = session.Complete();
        Assert.NotNull(result.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(sourceDoc, result.Image);
    }
}
