using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.History.HistoryGalleryHotkeyAndStateRegressionTests;
using static ScreenshotApp.App.Windows.Tests.History.HistoryGallerySearchAndReplayTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryGalleryMediaLayoutRegressionTests
{
    [Fact]
    public void ReplaceEntryImage_RedactionOverwrite_RefreshesPreviewAndCancelsStaleOcr()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 11, 11, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryEntry original = SeedEntry(store, clock, 120, 80, 30, 120, 210, "Secret Invoice", "app.exe");

                TaskCompletionSource<bool> ocrEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<bool> ocrRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
                bool ocrTokenCancelled = false;

                HistoryWindowBridge bridge = CreateTrackedBridge(
                    store,
                    calls: [],
                    runOcrAsync: async (_, ct) =>
                    {
                        ocrEntered.TrySetResult(true);
                        await ocrRelease.Task.ConfigureAwait(false);
                        ocrTokenCancelled = ct.IsCancellationRequested;
                        ct.ThrowIfCancellationRequested();
                        return new HistoryOcrOutcome(true, "stale", "stale");
                    });

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                Task firstPreview = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, firstPreview);
                BitmapSource? initialSource = window.PreviewImage.Source as BitmapSource;
                Assert.NotNull(initialSource);
                Assert.Equal(120, initialSource!.PixelWidth);

                // 启动旧图在途 OCR 后，模拟活贴图二次脱敏覆写原图并触发 StateChanged
                Task ocrTask = window.TriggerExtractOcrAsync();
                WaitUntilCompleted(dispatcher, ocrEntered.Task);

                byte[] redactedPng = ImageCodec.EncodePng(CreateSolidImage(200, 100, 10, 180, 90));
                HistoryReplaceImageResult replaced = store.ReplaceEntryImage(
                    original.Id,
                    redactedPng,
                    200,
                    100,
                    isRedacted: true,
                    redactionCount: 1);
                Assert.True(replaced.Succeeded);

                bridge.NotifyStateChanged();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                // 旧预览图必须立即清空且旧图 OCR 已被中止，刷新后展示 200x100 脱敏新图
                ocrRelease.TrySetResult(true);
                WaitUntilCompleted(dispatcher, ocrTask);
                Assert.True(ocrTokenCancelled);
                Assert.False(window.IsRunningOcr);

                Task refreshedPreview = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, refreshedPreview);
                BitmapSource? updatedSource = window.PreviewImage.Source as BitmapSource;
                Assert.NotNull(updatedSource);
                Assert.Equal(200, updatedSource!.PixelWidth);
                Assert.Equal(100, updatedSource.PixelHeight);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void ThumbnailDecode_NeverUpscalesPortraitOrExplodesLongScroll_AndDeduplicatesInFlightLoad()
    {
        RunOnStaThread(dispatcher =>
        {
            // Blocker #7：竖屏 213x320 缩略图严禁反向放大；超长滚动图 600x4000 预览必须限高 <= 2000
            (int? tw, int? th) = HistoryThumbnailCache.ComputeSafeDecodeTarget(
                213, 320, HistoryThumbnailCache.ThumbnailDecodePixelWidth, HistoryThumbnailCache.ThumbnailDecodePixelHeight);
            Assert.Null(tw);
            Assert.Null(th);

            (int? pw, int? ph) = HistoryThumbnailCache.ComputeSafeDecodeTarget(
                600, 15000, HistoryThumbnailCache.PreviewDecodePixelWidth, HistoryThumbnailCache.PreviewDecodePixelHeight);
            Assert.Null(pw);
            Assert.Equal(HistoryThumbnailCache.PreviewDecodePixelHeight, ph);

            byte[] portraitPng = ImageCodec.EncodePng(CreateSolidImage(142, 320, 60, 130, 210));
            BitmapSource? decodedPortrait = HistoryThumbnailCache.DecodeImageBytes(
                portraitPng,
                HistoryThumbnailCache.ThumbnailDecodePixelWidth,
                HistoryThumbnailCache.ThumbnailDecodePixelHeight);
            Assert.NotNull(decodedPortrait);
            Assert.Equal(142, decodedPortrait!.PixelWidth);
            Assert.Equal(320, decodedPortrait.PixelHeight);

            byte[] longScrollPng = ImageCodec.EncodePng(CreateSolidImage(400, 3200, 30, 180, 120));
            BitmapSource? decodedLongPreview = HistoryThumbnailCache.DecodeImageBytes(
                longScrollPng,
                HistoryThumbnailCache.PreviewDecodePixelWidth,
                HistoryThumbnailCache.PreviewDecodePixelHeight);
            Assert.NotNull(decodedLongPreview);
            Assert.True(decodedLongPreview!.PixelHeight <= HistoryThumbnailCache.PreviewDecodePixelHeight);
            Assert.True(decodedLongPreview.PixelWidth <= 400);

            // 验证 DataContextChanged + Loaded 连续触发只产生 1 次在途读盘/解码，且回收后清空缩略图
            string tempDir = CreateTempDir();
            try
            {
                FakeClock clock = new(new DateTimeOffset(2026, 12, 11, 11, 30, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryEntry entry = SeedEntry(store, clock, 120, 90, 90, 90, 210, "Dedup Test", "app.exe");

                int thumbReadCount = 0;
                using ManualResetEventSlim readStarted = new(false);
                using ManualResetEventSlim releaseRead = new(false);
                HistoryWindowBridge bridge = new()
                {
                    QueryEntries = q => store.Query(q),
                    GetStats = () => store.GetStats(),
                    IsHistoryEnabled = () => true,
                    GetRemainingPauseDuration = () => TimeSpan.Zero,
                    ReadThumbnailBytes = e =>
                    {
                        _ = Interlocked.Increment(ref thumbReadCount);
                        readStarted.Set();
                        _ = releaseRead.Wait(TimeSpan.FromSeconds(3));
                        return App.ReadHistoryThumbnailBytesCore(store, e);
                    },
                    ReadImageBytes = e => App.ReadHistoryImageBytesCore(store, e),
                    PauseHistoryFor15Minutes = static () => { },
                    ResumeHistory = static () => { },
                    SetPinned = (id, p) => store.SetPinned(id, p),
                    DeleteEntry = id => store.DeleteEntry(id),
                    ClearAllHistory = () => store.ClearAll(),
                    CopyImage = static (_, _) => new(true, "ok"),
                    PinImage = static (_, _) => new(true, "ok"),
                    EnqueueImage = static (_, _) => new(true, "ok"),
                    BeautifyImage = static (_, _) => new(true, "ok"),
                    CopyText = static _ => true,
                    RevealInExplorer = static _ => new(true, "ok")
                };

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                HistoryListItemViewModel vm = window.Items[0];
                window.RequestThumbnailLoad(vm);
                window.RequestThumbnailLoad(vm);
                Assert.True(readStarted.Wait(TimeSpan.FromSeconds(3)));

                releaseRead.Set();
                FlushUntil(dispatcher, () => vm.Thumbnail is not null);
                Assert.Equal(1, Volatile.Read(ref thumbReadCount));

                vm.ClearThumbnailAndInvalidate();
                Assert.Null(vm.Thumbnail);
                Assert.False(vm.IsLoadingThumbnail);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
            }
            finally
            {
                CleanupDir(tempDir);
            }
        });
    }

    [Fact]
    public void MinWidth860WithCliAndPause_DoesNotClipActionButtons_AndFeedbackBadgeRemainsVisibleWhenEmpty()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                FakeClock clock = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                _ = SeedEntry(store, clock, 120, 80, 50, 120, 200, "Layout Shot", "Code.exe");

                CustomActionConfig cli = new()
                {
                    Id = "cli-layout",
                    Name = "OCR 管道",
                    Executable = "cmd.exe",
                    Arguments = ["/c", "echo", "{file}"],
                    Enabled = true,
                    TargetScope = CustomActionTargetScope.Single
                };

                bool paused = true;
                HistoryWindowBridge bridge = new()
                {
                    QueryEntries = q => store.Query(q),
                    GetStats = () => store.GetStats(),
                    IsHistoryEnabled = () => true,
                    GetRemainingPauseDuration = () => paused ? TimeSpan.FromMinutes(14) : TimeSpan.Zero,
                    ReadThumbnailBytes = e => App.ReadHistoryThumbnailBytesCore(store, e),
                    ReadImageBytes = e => App.ReadHistoryImageBytesCore(store, e),
                    PauseHistoryFor15Minutes = () => paused = true,
                    ResumeHistory = () => paused = false,
                    SetPinned = (id, p) => store.SetPinned(id, p),
                    DeleteEntry = id => store.DeleteEntry(id),
                    ClearAllHistory = () => store.ClearAll(),
                    CopyImage = static (_, _) => new(true, "ok"),
                    PinImage = static (_, _) => new(true, "ok"),
                    EnqueueImage = static (_, _) => new(true, "ok"),
                    BeautifyImage = static (_, _) => new(true, "ok"),
                    GetEnabledSingleCustomActions = () => [cli],
                    RunCustomActionAsync = static (_, _, _, _) => Task.FromResult(new HistoryActionOutcome(true, "ok")),
                    CopyText = static _ => true,
                    RevealInExplorer = static _ => new(true, "ok")
                };

                HistoryGalleryWindow window = new(bridge)
                {
                    ShowActivated = false,
                    Width = 860,
                    Height = 560
                };
                window.Show();
                window.UpdateLayout();
                PumpDispatcher(dispatcher, DispatcherPriority.Render);

                double rootRight = window.ActualWidth;
                FrameworkElement[] mustFitControls =
                [
                    window.SearchTextBox,
                    window.FilterHasTextChip,
                    window.CopyButton,
                    window.PinButton,
                    window.EnqueueButton,
                    window.BeautifyButton,
                    window.CustomActionsButton,
                    window.TogglePinEntryButton,
                    window.RevealFileButton,
                    window.DeleteEntryButton
                ];

                foreach (FrameworkElement control in mustFitControls)
                {
                    Assert.True(control.IsVisible, $"{control.Name} should be visible at MinWidth=860.");
                    Assert.True(control.ActualWidth > 0, $"{control.Name} ActualWidth should be > 0.");
                    Point topLeft = control.TransformToAncestor(window).Transform(new Point(0, 0));
                    Assert.True(
                        topLeft.X + control.ActualWidth <= rootRight + 1.0,
                        $"{control.Name} clipped past window right edge ({topLeft.X + control.ActualWidth:F1} > {rootRight:F1}).");
                }

                // 清空全部进入空列表态（DetailContentGrid 隐藏），FeedbackBadgeBorder 仍必须可见
                window.TriggerConfirmClearAllHistory();
                window.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, window.DetailContentGrid.Visibility);
                Assert.Equal(Visibility.Visible, window.FeedbackBadgeBorder.Visibility);
                Assert.True(window.FeedbackBadgeBorder.IsVisible);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }
}
