using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.History.HistoryGallerySearchAndReplayTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryGalleryCacheAndFileLockTests
{
    [Fact]
    public void ThumbnailCache_EnforcesBounded40ItemLru_AndPreventsStaleGenerationSwap()
    {
        RunOnStaThread(dispatcher =>
        {
            _ = dispatcher;
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            using HistoryThumbnailCache cache = new(maxCapacity: HistoryThumbnailCache.DefaultMaxCapacity);
            Assert.Equal(40, cache.MaxCapacity);

            byte[] png = ImageCodec.EncodePng(CreateSolidImage(48, 36, 40, 140, 220));
            BitmapSource? decoded = HistoryThumbnailCache.DecodeImageBytes(png, HistoryThumbnailCache.ThumbnailDecodePixelWidth, 48);
            Assert.NotNull(decoded);
            Assert.True(decoded!.IsFrozen);

            for (int i = 0; i < 60; i++)
            {
                cache.Set($"id-{i}", $"thumb-{i}.jpg", decoded);
            }

            Assert.Equal(40, cache.Count);
            Assert.False(cache.TryGet("id-0", "thumb-0.jpg", out _));
            Assert.True(cache.TryGet("id-59", "thumb-59.jpg", out _));

            Assert.Equal(1, cache.RemoveByEntryId("id-59"));
            Assert.Equal(39, cache.Count);
            Assert.False(cache.TryGet("id-59", "thumb-59.jpg", out _));

            // 模拟 VirtualizingStackPanel(Recycling) 复用：旧代数异步解码回填必须被严格丢弃
            HistoryEntry entry = new() { Id = "recycled-1", ThumbnailFileName = "recycled.jpg", Width = 48, Height = 36 };
            HistoryListItemViewModel vm = new(entry);
            long staleGen = vm.AdvanceLoadGeneration();
            long currentGen = vm.AdvanceLoadGeneration();

            Assert.False(vm.TryApplyThumbnail(staleGen, decoded));
            Assert.Null(vm.Thumbnail);

            Assert.True(vm.TryApplyThumbnail(currentGen, decoded));
            Assert.Same(decoded, vm.Thumbnail);

            vm.ClearThumbnailAndInvalidate();
            Assert.Null(vm.Thumbnail);
            Assert.False(vm.TryApplyThumbnail(currentGen, decoded));

            cache.Clear();
            Assert.Equal(0, cache.Count);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PreviewSelectionRapidSwitch_CancelsStaleLoad_AndNeverOverwritesWithPreviousImage()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);

                HistoryEntry entryA = SeedEntry(store, clock, 180, 90, 220, 40, 40, "First Slow Image", "appA.exe");
                clock.Advance(TimeSpan.FromMinutes(1));
                HistoryEntry entryB = SeedEntry(store, clock, 96, 64, 40, 200, 80, "Second Fast Image", "appB.exe");

                using ManualResetEventSlim slowEntryStarted = new(false);
                using ManualResetEventSlim releaseSlowEntry = new(false);

                HistoryWindowBridge bridge = CreateStoreBackedBridge(
                    store,
                    readImageBytesOverride: entry =>
                    {
                        if (string.Equals(entry.Id, entryA.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            slowEntryStarted.Set();
                            _ = releaseSlowEntry.Wait(TimeSpan.FromSeconds(3));
                        }

                        return App.ReadHistoryImageBytesCore(store, entry);
                    });

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                // 先选中较慢的 entryA（列表最新在前，entryA 是第 2 项）
                window.HistoryListBox.SelectedIndex = 1;
                Assert.Equal(entryA.Id, window.SelectedItem?.EntryId);

                Task slowTask = window.FlushPreviewLoadNowForTestingAsync();
                Assert.True(slowEntryStarted.Wait(TimeSpan.FromSeconds(3)));

                // entryA 正在后台解码期间立即切到 entryB：应立即释放前一张引用并取消旧加载
                window.HistoryListBox.SelectedIndex = 0;
                Assert.Equal(entryB.Id, window.SelectedItem?.EntryId);
                Assert.Null(window.PreviewImage.Source);

                Task fastTask = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, fastTask);

                // 放行迟到的 entryA 解码结果，验证绝不串图覆盖 entryB 的 96x64 预览
                releaseSlowEntry.Set();
                WaitUntilCompleted(dispatcher, slowTask);
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                BitmapSource? shown = window.PreviewImage.Source as BitmapSource;
                Assert.NotNull(shown);
                Assert.Equal(96, shown!.PixelWidth);
                Assert.Equal(64, shown.PixelHeight);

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
    public void DeleteSingleAndBurnAll_WhilePreviewingOpenWindow_Deletes100PercentDiskFilesWithZeroIoLock()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 11, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);

                HistoryEntry e1 = SeedEntry(store, clock, 160, 100, 10, 80, 190, "Doc One", "app1.exe");
                clock.Advance(TimeSpan.FromMinutes(1));
                HistoryEntry e2 = SeedEntry(store, clock, 180, 110, 50, 170, 90, "Doc Two", "app2.exe");
                clock.Advance(TimeSpan.FromMinutes(1));
                HistoryEntry e3 = SeedEntry(store, clock, 200, 120, 210, 90, 40, "Doc Three", "app3.exe");

                Assert.True(store.TryGetImagePath(e3, out string e3ImagePath));
                Assert.True(store.TryGetThumbnailPath(e3, out string e3ThumbPath));
                Assert.True(File.Exists(e3ImagePath));
                Assert.True(File.Exists(e3ThumbPath));

                HistoryWindowBridge bridge = CreateStoreBackedBridge(store);
                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                // 确保开窗状态下当前选中项 e3 的缩略图与右侧预览图均已真实解码显示
                Assert.Equal(e3.Id, window.SelectedItem?.EntryId);
                Task previewTask = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, previewTask);
                Assert.NotNull(window.PreviewImage.Source);

                // 开窗预览态删除单条 e3：磁盘原图与缩略图必须 100% 物理删除、零 IOException 占锁
                window.TriggerDeleteSelectedEntry();
                Assert.False(File.Exists(e3ImagePath));
                Assert.False(File.Exists(e3ThumbPath));
                Assert.Equal(2, window.Items.Count);
                Assert.Equal(e2.Id, window.SelectedItem?.EntryId);

                // 再加载相邻项 e2 预览图，随后在开窗预览态执行一键焚毁
                Task previewTask2 = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, previewTask2);
                Assert.NotNull(window.PreviewImage.Source);

                window.TriggerConfirmClearAllHistory();

                Assert.Empty(window.Items);
                Assert.Null(window.PreviewImage.Source);
                Assert.Equal(0, window.ThumbnailCache.Count);
                Assert.Equal(0, store.GetStats().TotalCount);

                string[] remainingImages = Directory.Exists(store.ImagesDirectory)
                    ? Directory.GetFiles(store.ImagesDirectory)
                    : [];
                string[] remainingThumbs = Directory.Exists(store.ThumbnailsDirectory)
                    ? Directory.GetFiles(store.ThumbnailsDirectory)
                    : [];
                Assert.Empty(remainingImages);
                Assert.Empty(remainingThumbs);

                // 也确认旧路径 e1/e2/e3 均彻底消失
                Assert.True(store.TryGetImagePath(e1, out string e1Img) && !File.Exists(e1Img));
                Assert.True(store.TryGetImagePath(e2, out string e2Img) && !File.Exists(e2Img));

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

    internal static HistoryWindowBridge CreateStoreBackedBridge(
        DiskHistoryStore store,
        Func<HistoryEntry, byte[]?>? readImageBytesOverride = null) => new()
        {
            QueryEntries = q => store.Query(q),
            GetStats = () => store.GetStats(),
            IsHistoryEnabled = () => true,
            GetRemainingPauseDuration = () => TimeSpan.Zero,
            ReadThumbnailBytes = entry => App.ReadHistoryThumbnailBytesCore(store, entry),
            ReadImageBytes = readImageBytesOverride ?? (entry => App.ReadHistoryImageBytesCore(store, entry)),
            PauseHistoryFor15Minutes = static () => { },
            ResumeHistory = static () => { },
            SetPinned = (id, pinned) => store.SetPinned(id, pinned),
            DeleteEntry = id => store.DeleteEntry(id),
            ClearAllHistory = () => store.ClearAll(),
            CopyImage = static (_, _) => new HistoryActionOutcome(true, "已复制"),
            PinImage = static (_, _) => new HistoryActionOutcome(true, "已贴图"),
            EnqueueImage = static (_, _) => new HistoryActionOutcome(true, "已入队"),
            BeautifyImage = static (_, _) => new HistoryActionOutcome(true, "已美化"),
            CopyText = static _ => true,
            RevealInExplorer = static _ => new HistoryActionOutcome(true, "已定位")
        };
}
