using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using Xunit;

namespace ScreenshotApp.Core.Tests.Stitching;

public sealed class ScrollStitchProtectionAndBoundaryTests
{
    [Fact]
    public void AppendFrame_SolidLowTextureAndVerticalStripeFrames_SafelySkippedWithoutCorruptingStitch()
    {
        const int width = 360;
        const int viewportHeight = 260;
        CapturedImage sourceDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, 520, seed: 707);
        ScrollStitchSession session = new();

        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 0, viewportHeight);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 100, viewportHeight);
        CapturedImage frame2 = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 200, viewportHeight);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame0).Status);
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame1).Status);
        int heightBeforeSkip = session.TotalHeight;

        // 1) 纯白空白帧
        CapturedImage solidWhite = SyntheticScrollPageBuilder.CreateSolidImage(width, viewportHeight, 255, 255, 255);
        ScrollStitchAppendResult rWhite = session.AppendFrame(solidWhite);
        Assert.Equal(ScrollStitchFrameStatus.LowTextureSkipped, rWhite.Status);
        Assert.Equal(0, rWhite.AppendedRows);
        Assert.Equal(heightBeforeSkip, rWhite.TotalHeight);

        // 2) 带极微噪点的纯灰低纹理帧
        CapturedImage noisyGray = SyntheticScrollPageBuilder.CreateSolidImage(width, viewportHeight, 240, 240, 240, microNoiseAmplitude: 2);
        ScrollStitchAppendResult rNoisy = session.AppendFrame(noisyGray);
        Assert.Equal(ScrollStitchFrameStatus.LowTextureSkipped, rNoisy.Status);
        Assert.Equal(heightBeforeSkip, rNoisy.TotalHeight);

        // 3) 仅水平方向有条纹、垂直方向零变化的竖条纹帧（无法确定垂直位移）
        CapturedImage vStripes = SyntheticScrollPageBuilder.CreateVerticalStripesImage(width, viewportHeight);
        ScrollStitchAppendResult rStripes = session.AppendFrame(vStripes);
        Assert.Equal(ScrollStitchFrameStatus.LowTextureSkipped, rStripes.Status);
        Assert.Equal(heightBeforeSkip, rStripes.TotalHeight);

        // 跳过低纹理帧后，恢复正常滚动帧应依然精准接上
        ScrollStitchAppendResult resumed = session.AppendFrame(frame2);
        Assert.Equal(ScrollStitchFrameStatus.Appended, resumed.Status);
        Assert.Equal(100, resumed.DeltaY);

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.Equal(3, result.AcceptedFramesCount);
        Assert.Equal(3, result.SkippedFramesCount);
        Assert.NotNull(result.Image);

        CapturedImage expected = SyntheticScrollPageBuilder.SliceViewport(sourceDoc, 0, 460);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(expected, result.Image);
    }

    [Fact]
    public void AppendFrame_UpwardScrollAndUnrelatedJumpFrames_SafelySkippedWithoutCorruptingStitch()
    {
        const int width = 380;
        const int viewportHeight = 280;
        CapturedImage docA = SyntheticScrollPageBuilder.CreateRichDocument(width, 640, seed: 808);
        CapturedImage docB = SyntheticScrollPageBuilder.CreateRichDocument(width, 400, seed: 9999);
        ScrollStitchSession session = new();

        CapturedImage frame0 = SyntheticScrollPageBuilder.SliceViewport(docA, 0, viewportHeight);
        CapturedImage frame1 = SyntheticScrollPageBuilder.SliceViewport(docA, 120, viewportHeight);
        CapturedImage frame2 = SyntheticScrollPageBuilder.SliceViewport(docA, 240, viewportHeight);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame0).Status);
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame1).Status);
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(frame2).Status);
        int heightBeforeNoise = session.TotalHeight;

        // 1) 向上回滚（回到 offset=120 / offset=160）
        CapturedImage upwardSmall = SyntheticScrollPageBuilder.SliceViewport(docA, 160, viewportHeight);
        ScrollStitchAppendResult rUpSmall = session.AppendFrame(upwardSmall);
        Assert.Equal(ScrollStitchFrameStatus.UnmatchedSkipped, rUpSmall.Status);
        Assert.Equal(0, rUpSmall.AppendedRows);
        Assert.Equal(heightBeforeNoise, rUpSmall.TotalHeight);

        ScrollStitchAppendResult rUpLarge = session.AppendFrame(frame1);
        Assert.Equal(ScrollStitchFrameStatus.UnmatchedSkipped, rUpLarge.Status);
        Assert.Equal(heightBeforeNoise, rUpLarge.TotalHeight);

        // 2) 突然切换至完全无关的新页面
        CapturedImage unrelated = SyntheticScrollPageBuilder.SliceViewport(docB, 0, viewportHeight);
        ScrollStitchAppendResult rJump = session.AppendFrame(unrelated);
        Assert.Equal(ScrollStitchFrameStatus.UnmatchedSkipped, rJump.Status);
        Assert.Equal(heightBeforeNoise, rJump.TotalHeight);

        // 3) 恢复正常继续向下滚动
        CapturedImage frame3 = SyntheticScrollPageBuilder.SliceViewport(docA, 340, viewportHeight);
        ScrollStitchAppendResult rResume = session.AppendFrame(frame3);
        Assert.Equal(ScrollStitchFrameStatus.Appended, rResume.Status);
        Assert.Equal(100, rResume.DeltaY);

        ScrollStitchResult result = session.Complete();
        Assert.NotNull(result.Image);
        CapturedImage expected = SyntheticScrollPageBuilder.SliceViewport(docA, 0, 620);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(expected, result.Image);
    }

    [Fact]
    public void AppendFrame_ExceedingMaxTotalHeight_TruncatesGracefullyAndProducesValidImageAndThumbnail()
    {
        const int width = 360;
        const int viewportHeight = 240;
        const int headerHeight = 40;
        const int footerHeight = 32;
        const int scrollbarWidth = 14;
        const int maxHeight = 450;

        CapturedImage contentDoc = SyntheticScrollPageBuilder.CreateRichDocument(width, 900, seed: 1101);
        ScrollStitchOptions options = new() { MaxTotalHeight = maxHeight };
        ScrollStitchSession session = new(options);

        // 帧 0: height = 240
        CapturedImage f0 = SyntheticScrollPageBuilder.SliceViewportWithChrome(contentDoc, 0, viewportHeight, headerHeight, footerHeight, scrollbarWidth, 0.0);
        // 帧 1: dy = 120 -> total = 360
        CapturedImage f1 = SyntheticScrollPageBuilder.SliceViewportWithChrome(contentDoc, 120, viewportHeight, headerHeight, footerHeight, scrollbarWidth, 0.33);
        // 帧 2: dy = 120 -> 360 + 120 = 480 > 450，应截断只追加 90 行达到 450 并保留底部 Footer
        CapturedImage f2 = SyntheticScrollPageBuilder.SliceViewportWithChrome(contentDoc, 240, viewportHeight, headerHeight, footerHeight, scrollbarWidth, 0.66);
        // 帧 3: 已触顶，直接拒收
        CapturedImage f3 = SyntheticScrollPageBuilder.SliceViewportWithChrome(contentDoc, 360, viewportHeight, headerHeight, footerHeight, scrollbarWidth, 1.0);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(f0).Status);
        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(f1).Status);

        ScrollStitchAppendResult truncated = session.AppendFrame(f2);
        Assert.Equal(ScrollStitchFrameStatus.LimitReached, truncated.Status);
        Assert.True(truncated.IsLimitReached);
        Assert.Equal(90, truncated.AppendedRows);
        Assert.Equal(maxHeight, truncated.TotalHeight);

        ScrollStitchAppendResult rejected = session.AppendFrame(f3);
        Assert.Equal(ScrollStitchFrameStatus.LimitReached, rejected.Status);
        Assert.Equal(0, rejected.AppendedRows);
        Assert.Equal(maxHeight, rejected.TotalHeight);

        ThumbnailData? preview = session.BuildPreviewThumbnail(maxWidth: 180, maxHeight: 300);
        Assert.NotNull(preview);
        Assert.True(preview.Width is > 0 and <= 180);
        Assert.True(preview.Height is > 0 and <= 300);
        CapturedImage? decodedPreview = ImageCodec.DecodePng(preview.PngBytes.Span);
        Assert.NotNull(decodedPreview);
        Assert.Equal(preview.Width, decodedPreview.Width);
        Assert.Equal(preview.Height, decodedPreview.Height);

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.CompletedAtLimit, result.Status);
        Assert.True(result.ReachedLimit);
        Assert.NotNull(result.Image);
        Assert.Equal(width, result.Image.Width);
        Assert.Equal(maxHeight, result.Image.Height);

        // 验证顶部 Header 与底部 Footer 均被完整保留且像素对齐
        int contentRight = width - scrollbarWidth;
        SyntheticScrollPageBuilder.AssertRegionPixelEqual(f0, result.Image, 0, contentRight, 0, headerHeight);
        ReadOnlySpan<byte> f2Px = f2.GetPixelBytes();
        ReadOnlySpan<byte> outPx = result.Image.GetPixelBytes();
        for (int r = 0; r < footerHeight; r++)
        {
            int srcRow = (viewportHeight - footerHeight + r) * f2.Stride;
            int dstRow = (maxHeight - footerHeight + r) * result.Image.Stride;
            for (int x = 0; x < contentRight; x++)
            {
                Assert.Equal(f2Px[srcRow + (x * 4)], outPx[dstRow + (x * 4)]);
                Assert.Equal(f2Px[srcRow + (x * 4) + 1], outPx[dstRow + (x * 4) + 1]);
                Assert.Equal(f2Px[srcRow + (x * 4) + 2], outPx[dstRow + (x * 4) + 2]);
            }
        }
    }

    [Fact]
    public void AppendFrame_ExceedingMaxTotalPixels_EnforcesPixelBudgetAndProducesValidThumbnail()
    {
        const int width = 400;
        const int viewportHeight = 200;
        // 400 * 320 = 128_000 像素预算 -> 最大高度限制为 320px
        ScrollStitchOptions options = new()
        {
            MaxTotalHeight = 30_000,
            MaxTotalPixels = 128_000L
        };

        CapturedImage doc = SyntheticScrollPageBuilder.CreateRichDocument(width, 600, seed: 1202);
        ScrollStitchSession session = new(options);

        Assert.Equal(ScrollStitchFrameStatus.Appended, session.AppendFrame(SyntheticScrollPageBuilder.SliceViewport(doc, 0, viewportHeight)).Status);
        ScrollStitchAppendResult hit = session.AppendFrame(SyntheticScrollPageBuilder.SliceViewport(doc, 150, viewportHeight));

        Assert.Equal(ScrollStitchFrameStatus.LimitReached, hit.Status);
        Assert.True(hit.IsLimitReached);
        Assert.Equal(120, hit.AppendedRows);
        Assert.Equal(320, hit.TotalHeight);

        ThumbnailData? thumb = session.BuildPreviewThumbnail(maxEdge: 160);
        Assert.NotNull(thumb);
        Assert.True(thumb.Width <= 160 && thumb.Height <= 160);
        Assert.NotNull(ImageCodec.DecodePng(thumb.PngBytes.Span));

        ScrollStitchResult completed = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.CompletedAtLimit, completed.Status);
        Assert.NotNull(completed.Image);
        Assert.Equal(320, completed.Image.Height);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(SyntheticScrollPageBuilder.SliceViewport(doc, 0, 320), completed.Image);
    }

    [Fact]
    public void AppendFrame_TwentyScreensIncrementalStitch_GeneratesValidLivePreviewAndExactOutput()
    {
        const int width = 320;
        const int viewportHeight = 240;
        const int step = 110;
        const int frameCount = 20;
        int totalHeight = ((frameCount - 1) * step) + viewportHeight;

        CapturedImage doc = SyntheticScrollPageBuilder.CreateRichDocument(width, totalHeight, seed: 1303);
        ScrollStitchSession session = new();

        for (int i = 0; i < frameCount; i++)
        {
            CapturedImage frame = SyntheticScrollPageBuilder.SliceViewport(doc, i * step, viewportHeight, extraStridePaddingBytes: 16);
            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);

            if (i % 5 == 0 || i == frameCount - 1)
            {
                ThumbnailData? livePreview = session.BuildPreviewThumbnail(maxWidth: 160, maxHeight: 480);
                Assert.NotNull(livePreview);
                Assert.True(livePreview.Width is > 0 and <= 160);
                Assert.True(livePreview.Height is > 0 and <= 480);
                Assert.NotNull(ImageCodec.DecodePng(livePreview.PngBytes.Span));
            }
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(doc, result.Image);
    }

    [Fact]
    public void EdgeCases_NullDimensionMismatchSingleFrameEmptyAndInvalidOptions_HandledSafely()
    {
        // 1) 空会话直接 Complete() 与预览
        ScrollStitchSession emptySession = new();
        Assert.Null(emptySession.BuildPreviewThumbnail());
        ScrollStitchAppendResult nullResult = emptySession.AppendFrame(null);
        Assert.Equal(ScrollStitchFrameStatus.InvalidFrameSkipped, nullResult.Status);
        ScrollStitchResult emptyComplete = emptySession.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Empty, emptyComplete.Status);
        Assert.Null(emptyComplete.Image);
        Assert.Equal(0, emptyComplete.Width);
        Assert.Equal(0, emptyComplete.Height);

        // 2) 仅单帧直接 Complete()
        CapturedImage single = SyntheticScrollPageBuilder.CreateRichDocument(300, 220, seed: 1404);
        ScrollStitchSession singleSession = new();
        Assert.Equal(ScrollStitchFrameStatus.Appended, singleSession.AppendFrame(single).Status);

        // 宽不一致与高不一致帧应被安全跳过，且不计入触底计数
        CapturedImage differentWidth = SyntheticScrollPageBuilder.CreateRichDocument(280, 220, seed: 1405);
        CapturedImage differentHeight = SyntheticScrollPageBuilder.CreateRichDocument(300, 200, seed: 1406);

        ScrollStitchAppendResult badWidth = singleSession.AppendFrame(differentWidth);
        Assert.Equal(ScrollStitchFrameStatus.DimensionMismatchSkipped, badWidth.Status);
        Assert.Equal(0, badWidth.ConsecutiveNoChangeCount);

        ScrollStitchAppendResult badHeight = singleSession.AppendFrame(differentHeight);
        Assert.Equal(ScrollStitchFrameStatus.DimensionMismatchSkipped, badHeight.Status);
        Assert.Equal(0, badHeight.ConsecutiveNoChangeCount);

        ScrollStitchAppendResult badNull = singleSession.AppendFrame(null);
        Assert.Equal(ScrollStitchFrameStatus.InvalidFrameSkipped, badNull.Status);

        ScrollStitchResult singleDone = singleSession.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.SingleFrame, singleDone.Status);
        Assert.NotNull(singleDone.Image);
        SyntheticScrollPageBuilder.AssertImagesPixelEqual(single, singleDone.Image);

        // 重复 Complete() 幂等，Complete() 后再 AppendFrame() 安全跳过
        Assert.Same(singleDone, singleSession.Complete());
        Assert.Equal(ScrollStitchFrameStatus.InvalidFrameSkipped, singleSession.AppendFrame(single).Status);

        // 3) 非法配置应抛 ArgumentOutOfRangeException
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollStitchSession(new ScrollStitchOptions { MaxTotalHeight = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollStitchSession(new ScrollStitchOptions { MaxTotalPixels = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollStitchSession(new ScrollStitchOptions { MaxScrollStepRatio = 1.0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollStitchSession(new ScrollStitchOptions { RightScrollbarMarginRatio = 0.5 }));
    }
}
