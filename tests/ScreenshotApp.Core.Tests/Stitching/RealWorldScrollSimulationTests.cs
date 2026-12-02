using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Stitching;

public sealed class RealWorldScrollSimulationTests
{
    [Fact]
    public void LongWebArticle_StickyHeaderVariableStepAndBottomPause_StitchesPixelPerfectly()
    {
        const int width = 840;
        const int viewportHeight = 620;
        const int headerHeight = 56;
        const int scrollbarWidth = 16;
        const int dynamicHeight = viewportHeight - headerHeight;
        int[] scrollOffsets = [0, 68, 185, 290, 460, 512, 740, 980, 1105, 1380, 1620, 1790];
        int totalDynamicHeight = scrollOffsets[^1] + dynamicHeight;

        CapturedImage contentDoc = RealWorldScrollPageFactory.CreateLongWebArticleDocument(width, totalDynamicHeight, seed: 2801);
        ScrollStitchSession session = new();

        for (int i = 0; i < scrollOffsets.Length; i++)
        {
            double progress = (double)i / (scrollOffsets.Length - 1);
            CapturedImage frame = RealWorldScrollPageFactory.SliceWebArticleViewport(
                contentDoc,
                scrollOffsets[i],
                viewportHeight,
                headerHeight,
                scrollbarWidth,
                progress);

            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
            if (i > 0)
            {
                Assert.Equal(scrollOffsets[i] - scrollOffsets[i - 1], append.DeltaY);
                Assert.True(append.DetectedHeaderHeight >= headerHeight);
                // 段落间纯白留白在视口最底端偶发重合几像素属正常现象，绝不应误检出大块固定底栏
                Assert.True(append.DetectedFooterHeight < 40);
            }
        }

        // 触底后停顿 3 帧（画面不再变化），精准触发触底保护且不重复追加内容
        CapturedImage bottomFrame = RealWorldScrollPageFactory.SliceWebArticleViewport(
            contentDoc,
            scrollOffsets[^1],
            viewportHeight,
            headerHeight,
            scrollbarWidth,
            scrollProgress: 1.0);
        for (int p = 1; p <= ScrollStitchOptions.Default.MaxConsecutiveNoChangeFrames; p++)
        {
            ScrollStitchAppendResult pause = session.AppendFrame(bottomFrame);
            Assert.Equal(ScrollStitchFrameStatus.NoChange, pause.Status);
            Assert.Equal(p, pause.ConsecutiveNoChangeCount);
            Assert.Equal(p == ScrollStitchOptions.Default.MaxConsecutiveNoChangeFrames, pause.IsBottomReached);
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.True(result.ReachedBottom);
        Assert.NotNull(result.Image);
        Assert.Equal(headerHeight + totalDynamicHeight, result.Image.Height);

        int contentRight = width - scrollbarWidth;
        AssertContentBandMatches(contentDoc, result.Image, destTopY: headerHeight, contentLeft: 0, contentRight: contentRight);

        // 验证顶部浅色吸顶导航栏仅保留 1 次在最顶部，且与首帧导航栏逐像素一致
        CapturedImage firstFrame = RealWorldScrollPageFactory.SliceWebArticleViewport(
            contentDoc,
            0,
            viewportHeight,
            headerHeight,
            scrollbarWidth,
            scrollProgress: 0.0);
        SyntheticScrollPageBuilder.AssertRegionPixelEqual(firstFrame, result.Image, 0, contentRight, 0, headerHeight);
    }

    [Fact]
    public void ChatWindow_WeChatFeishuLayoutWithLargeWhiteCanvasAndFooterCursor_StitchesPixelPerfectly()
    {
        const int width = 620;
        const int viewportHeight = 640;
        const int headerHeight = 52;
        const int footerHeight = 126;
        const int scrollbarWidth = 12;
        const int dynamicHeight = viewportHeight - headerHeight - footerHeight;
        int[] scrollOffsets = [0, 95, 210, 340, 490, 620, 760];
        int totalDynamicHeight = scrollOffsets[^1] + dynamicHeight;

        CapturedImage chatDoc = RealWorldScrollPageFactory.CreateChatStreamDocument(width, totalDynamicHeight, seed: 2802);
        ScrollStitchSession session = new();

        for (int i = 0; i < scrollOffsets.Length; i++)
        {
            double progress = (double)i / (scrollOffsets.Length - 1);
            CapturedImage frame = RealWorldScrollPageFactory.SliceChatViewport(
                chatDoc,
                scrollOffsets[i],
                viewportHeight,
                headerHeight,
                footerHeight,
                scrollbarWidth,
                progress,
                showInputCursor: (i % 2) == 1);

            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
            if (i > 0)
            {
                Assert.Equal(scrollOffsets[i] - scrollOffsets[i - 1], append.DeltaY);
                Assert.True(append.DetectedHeaderHeight >= headerHeight);
                Assert.True(append.DetectedFooterHeight >= footerHeight);
            }
        }

        // 触底后连续停顿 3 帧（底部输入区光标持续闪烁），验证依然判定为 NoChange 并稳定触底
        for (int p = 1; p <= ScrollStitchOptions.Default.MaxConsecutiveNoChangeFrames; p++)
        {
            CapturedImage pauseFrame = RealWorldScrollPageFactory.SliceChatViewport(
                chatDoc,
                scrollOffsets[^1],
                viewportHeight,
                headerHeight,
                footerHeight,
                scrollbarWidth,
                scrollProgress: 1.0,
                showInputCursor: (p % 2) == 0);

            ScrollStitchAppendResult pause = session.AppendFrame(pauseFrame);
            Assert.Equal(ScrollStitchFrameStatus.NoChange, pause.Status);
            Assert.Equal(p == ScrollStitchOptions.Default.MaxConsecutiveNoChangeFrames, pause.IsBottomReached);
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.True(result.ReachedBottom);
        Assert.NotNull(result.Image);
        Assert.Equal(headerHeight + totalDynamicHeight + footerHeight, result.Image.Height);

        int contentRight = width - scrollbarWidth;
        AssertContentBandMatches(chatDoc, result.Image, destTopY: headerHeight, contentLeft: 0, contentRight: contentRight);

        // 验证顶部标题栏与底部输入区各只保留 1 次
        CapturedImage firstFrame = RealWorldScrollPageFactory.SliceChatViewport(
            chatDoc, 0, viewportHeight, headerHeight, footerHeight, scrollbarWidth, 0.0, showInputCursor: false);
        SyntheticScrollPageBuilder.AssertRegionPixelEqual(firstFrame, result.Image, 0, contentRight, 0, headerHeight);
    }

    [Fact]
    public void CodeEditor_VsCodeDarkWithLineNumbersScrollbarBlinkingCursorAndLargePageStep_StitchesPixelPerfectly()
    {
        const int width = 760;
        const int viewportHeight = 560;
        const int headerHeight = 36;
        const int footerHeight = 24;
        const int scrollbarWidth = 14;
        const int dynamicHeight = viewportHeight - headerHeight - footerHeight; // 500px
        // 模拟较大步进翻页（单步 340~370px，占动态带 68%~74%）
        int[] scrollOffsets = [0, 340, 710, 1080, 1440];
        int totalDynamicHeight = scrollOffsets[^1] + dynamicHeight;
        const int cursorX = 112;
        const int cursorY = headerHeight + 84;

        CapturedImage codeDoc = RealWorldScrollPageFactory.CreateCodeEditorDocument(width, totalDynamicHeight, seed: 2803);
        ScrollStitchSession session = new();

        for (int i = 0; i < scrollOffsets.Length; i++)
        {
            double progress = (double)i / (scrollOffsets.Length - 1);
            CapturedImage frame = RealWorldScrollPageFactory.SliceCodeEditorViewport(
                codeDoc,
                scrollOffsets[i],
                viewportHeight,
                headerHeight,
                footerHeight,
                scrollbarWidth,
                progress,
                showBlinkingCursor: (i % 2) == 1,
                cursorX: cursorX,
                cursorY: cursorY);

            ScrollStitchAppendResult append = session.AppendFrame(frame);
            Assert.Equal(ScrollStitchFrameStatus.Appended, append.Status);
            if (i > 0)
            {
                Assert.Equal(scrollOffsets[i] - scrollOffsets[i - 1], append.DeltaY);
                Assert.True(append.DetectedHeaderHeight >= headerHeight);
                Assert.True(append.DetectedFooterHeight >= footerHeight);
            }
        }

        ScrollStitchResult result = session.Complete();
        Assert.Equal(ScrollStitchCompletionStatus.Completed, result.Status);
        Assert.NotNull(result.Image);
        Assert.Equal(headerHeight + totalDynamicHeight + footerHeight, result.Image.Height);

        int contentRight = width - scrollbarWidth;
        // 校验左侧行号区 + 除光标列 [cursorX, cursorX + 2) 外的全部代码主体 1:1 逐像素一致
        AssertContentBandMatches(
            codeDoc,
            result.Image,
            destTopY: headerHeight,
            contentLeft: 0,
            contentRight: contentRight,
            ignoreXStart: cursorX,
            ignoreXEnd: cursorX + 2);
    }

    [Fact]
    public void AutoScrollSpeedProfiles_AllPresetsAreMonotonicAndCycleSafely()
    {
        AutoScrollSpeedProfile slow = AutoScrollSpeedProfiles.Resolve(AutoScrollSpeedPreset.Slow);
        AutoScrollSpeedProfile normal = AutoScrollSpeedProfiles.Resolve(AutoScrollSpeedPreset.Normal);
        AutoScrollSpeedProfile fast = AutoScrollSpeedProfiles.Resolve(AutoScrollSpeedPreset.Fast);

        // 慢速等待更充裕、节拍更缓、步进更小；快速节拍更紧、等待更短、步进更大
        Assert.True(slow.StepInterval > normal.StepInterval);
        Assert.True(normal.StepInterval > fast.StepInterval);
        Assert.True(slow.PostWheelWait > normal.PostWheelWait);
        Assert.True(normal.PostWheelWait > fast.PostWheelWait);
        Assert.True(Math.Abs(slow.WheelDelta) < Math.Abs(normal.WheelDelta));
        Assert.True(Math.Abs(normal.WheelDelta) < Math.Abs(fast.WheelDelta));
        Assert.Equal(-IScrollInputService.WheelDeltaUnit, slow.WheelDelta);
        Assert.Equal(-IScrollInputService.WheelDeltaUnit * 2, normal.WheelDelta);
        Assert.Equal(-IScrollInputService.WheelDeltaUnit * 3, fast.WheelDelta);

        Assert.Equal("慢", slow.ShortLabel);
        Assert.Equal("标", normal.ShortLabel);
        Assert.Equal("快", fast.ShortLabel);
        Assert.False(string.IsNullOrWhiteSpace(slow.Tooltip));
        Assert.False(string.IsNullOrWhiteSpace(normal.Tooltip));
        Assert.False(string.IsNullOrWhiteSpace(fast.Tooltip));

        // 循环顺序：慢 -> 标 -> 快 -> 慢，非法值安全回退标准档
        Assert.Equal(AutoScrollSpeedPreset.Normal, AutoScrollSpeedProfiles.CycleNext(AutoScrollSpeedPreset.Slow));
        Assert.Equal(AutoScrollSpeedPreset.Fast, AutoScrollSpeedProfiles.CycleNext(AutoScrollSpeedPreset.Normal));
        Assert.Equal(AutoScrollSpeedPreset.Slow, AutoScrollSpeedProfiles.CycleNext(AutoScrollSpeedPreset.Fast));
        Assert.Equal(AutoScrollSpeedPreset.Normal, AutoScrollSpeedProfiles.Resolve((AutoScrollSpeedPreset)99).Preset);
    }

    private static void AssertContentBandMatches(
        CapturedImage expectedDoc,
        CapturedImage actualStitched,
        int destTopY,
        int contentLeft,
        int contentRight,
        int ignoreXStart = -1,
        int ignoreXEnd = -1)
    {
        ReadOnlySpan<byte> exp = expectedDoc.GetPixelBytes();
        ReadOnlySpan<byte> act = actualStitched.GetPixelBytes();

        for (int r = 0; r < expectedDoc.Height; r++)
        {
            int srcRow = r * expectedDoc.Stride;
            int dstRow = (destTopY + r) * actualStitched.Stride;
            for (int x = contentLeft; x < contentRight; x++)
            {
                if (x >= ignoreXStart && x < ignoreXEnd)
                {
                    continue;
                }

                int ei = srcRow + (x * 4);
                int ai = dstRow + (x * 4);
                if (exp[ei] != act[ai]
                    || exp[ei + 1] != act[ai + 1]
                    || exp[ei + 2] != act[ai + 2])
                {
                    Assert.Fail(
                        $"Content mismatch at x={x}, contentRow={r}, finalY={destTopY + r}: " +
                        $"expected BGR=({exp[ei]},{exp[ei + 1]},{exp[ei + 2]}), " +
                        $"actual BGR=({act[ai]},{act[ai + 1]},{act[ai + 2]}).");
                }
            }
        }
    }
}
