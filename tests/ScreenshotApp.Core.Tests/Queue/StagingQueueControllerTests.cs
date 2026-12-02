using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Queue;

public sealed class StagingQueueControllerTests
{
    [Fact]
    public void EnqueueRemoveClear_TransitionsPhasesAndNeverDeletesFilesImmediately()
    {
        FakeQueueImageStore store = new();
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 10, 0, 0, TimeSpan.Zero));
        StagingQueueOptions options = new() { MaxItems = 2, ThumbnailMaxEdge = 64 };
        StagingQueueController queue = new(store, options, clock);

        List<StagingQueueChangedEventArgs> events = [];
        queue.Changed += (_, args) => events.Add(args);

        Assert.Equal(StagingQueuePhase.Empty, queue.Phase);
        Assert.True(queue.IsEmpty);
        Assert.False(queue.IsFull);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(200, 100, 10, 20, 30));
        Assert.Equal(StagingQueuePhase.Staging, queue.Phase);
        Assert.Equal(1, queue.Count);
        Assert.Equal(1, first.SequenceNumber);
        Assert.Equal(clock.GetUtcNow(), first.CapturedAt);
        Assert.True(first.HasThumbnail);
        Assert.Equal(64, first.ThumbnailWidth);
        Assert.Equal(32, first.ThumbnailHeight);
        Assert.True(store.Exists(first.FilePath));

        clock.Advance(TimeSpan.FromSeconds(5));
        StagingQueueItem second = queue.Enqueue(CreateSolidImage(100, 100, 40, 50, 60));
        Assert.Equal(StagingQueuePhase.Full, queue.Phase);
        Assert.True(queue.IsFull);
        Assert.Equal(2, second.SequenceNumber);

        // 移除第一项后，队列回到 Staging，但磁盘缓存文件必须继续保留（安全延迟清理）
        Assert.True(queue.RemoveById(first.Id));
        Assert.Equal(StagingQueuePhase.Staging, queue.Phase);
        Assert.Equal(1, queue.Count);
        Assert.True(store.Exists(first.FilePath));

        // 清空后回到 Empty，磁盘文件同样不能被立即删除
        int cleared = queue.Clear();
        Assert.Equal(1, cleared);
        Assert.Equal(StagingQueuePhase.Empty, queue.Phase);
        Assert.Equal(0, queue.Clear()); // 再次清空为空操作，不触发事件
        Assert.True(store.Exists(second.FilePath));

        Assert.Equal(4, events.Count);
        Assert.Equal(QueueChangeKind.ItemAdded, events[0].Kind);
        Assert.Equal(QueueChangeKind.ItemAdded, events[1].Kind);
        Assert.Equal(QueueChangeKind.ItemRemoved, events[2].Kind);
        Assert.Equal(0, events[2].OldIndex);
        Assert.Equal(QueueChangeKind.Cleared, events[3].Kind);
    }

    [Fact]
    public void OverflowPolicy_Reject_RefusesWhenFull()
    {
        FakeQueueImageStore store = new();
        StagingQueueOptions options = new()
        {
            MaxItems = 1,
            OverflowPolicy = QueueOverflowPolicy.Reject,
            ThumbnailMaxEdge = 0
        };
        StagingQueueController queue = new(store, options);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(16, 16, 1, 2, 3));
        Assert.False(first.HasThumbnail);

        bool enqueued = queue.TryEnqueue(CreateSolidImage(16, 16, 4, 5, 6), out StagingQueueItem? rejected);
        Assert.False(enqueued);
        Assert.Null(rejected);
        Assert.Throws<InvalidOperationException>(() => queue.Enqueue(CreateSolidImage(16, 16, 7, 8, 9)));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void OverflowPolicy_EvictOldest_EvictsHeadAndKeepsCapacity()
    {
        FakeQueueImageStore store = new();
        StagingQueueOptions options = new()
        {
            MaxItems = 2,
            OverflowPolicy = QueueOverflowPolicy.EvictOldest,
            ThumbnailMaxEdge = 0
        };
        StagingQueueController queue = new(store, options);

        List<QueueChangeKind> eventKinds = [];
        queue.Changed += (_, args) => eventKinds.Add(args.Kind);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(10, 10, 10, 0, 0));
        StagingQueueItem second = queue.Enqueue(CreateSolidImage(10, 10, 0, 10, 0));
        StagingQueueItem third = queue.Enqueue(CreateSolidImage(10, 10, 0, 0, 10));

        Assert.Equal(2, queue.Count);
        IReadOnlyList<StagingQueueItem> items = queue.GetItemsSnapshot();
        Assert.Equal([second.Id, third.Id], items.Select(i => i.Id).ToArray());
        Assert.True(store.Exists(first.FilePath)); // 被淘汰文件仍保留给安全延迟清理
        Assert.Equal(
            [QueueChangeKind.ItemAdded, QueueChangeKind.ItemAdded, QueueChangeKind.ItemRemoved, QueueChangeKind.ItemAdded],
            eventKinds);

        // 动态调低 MaxItems 至 1 后再次入队，应一次性淘汰多余旧项以严格保持上限
        options.MaxItems = 1;
        StagingQueueItem fourth = queue.Enqueue(CreateSolidImage(10, 10, 10, 10, 10));
        Assert.Equal(1, queue.Count);
        Assert.Equal([fourth.Id], queue.GetItemsSnapshot().Select(x => x.Id).ToArray());
    }

    [Fact]
    public void ReorderOperations_MoveMoveByIdAndSwap_UpdateOrderAndEventsCorrectly()
    {
        FakeQueueImageStore store = new();
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });

        StagingQueueItem a = queue.Enqueue(CreateSolidImage(10, 10, 1, 0, 0));
        StagingQueueItem b = queue.Enqueue(CreateSolidImage(10, 10, 2, 0, 0));
        StagingQueueItem c = queue.Enqueue(CreateSolidImage(10, 10, 3, 0, 0));

        List<StagingQueueChangedEventArgs> reorderEvents = [];
        queue.Changed += (_, args) => reorderEvents.Add(args);

        // 同位置移动为空操作
        Assert.False(queue.Move(1, 1));
        Assert.Empty(reorderEvents);

        // 将第 0 项移到末尾: [A, B, C] -> [B, C, A]
        Assert.True(queue.Move(0, 2));
        Assert.Equal([b.Id, c.Id, a.Id], queue.GetItemsSnapshot().Select(x => x.Id).ToArray());
        Assert.Equal([b.FilePath, c.FilePath, a.FilePath], queue.GetFilePathsSnapshot());

        // 通过 ID 将 A 移回最前: [B, C, A] -> [A, B, C]
        Assert.True(queue.MoveById(a.Id, 0));
        Assert.Equal([a.Id, b.Id, c.Id], queue.GetItemsSnapshot().Select(x => x.Id).ToArray());
        Assert.False(queue.MoveById(Guid.NewGuid(), 0));

        // 交换 0 和 2: [A, B, C] -> [C, B, A]
        Assert.True(queue.Swap(0, 2));
        Assert.Equal([c.Id, b.Id, a.Id], queue.GetItemsSnapshot().Select(x => x.Id).ToArray());
        Assert.False(queue.Swap(1, 1));

        Assert.Equal(3, reorderEvents.Count);
        Assert.All(reorderEvents, e => Assert.Equal(QueueChangeKind.ItemReordered, e.Kind));
        Assert.Equal(0, reorderEvents[0].OldIndex);
        Assert.Equal(2, reorderEvents[0].NewIndex);
    }

    [Fact]
    public void IndexOperations_ValidateBoundsAndLookupById()
    {
        FakeQueueImageStore store = new();
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(10, 10, 1, 1, 1));
        Assert.Equal(0, queue.IndexOf(first.Id));
        Assert.True(queue.TryGetById(first.Id, out StagingQueueItem? found));
        Assert.Equal(first, found);
        Assert.Equal(-1, queue.IndexOf(Guid.NewGuid()));
        Assert.False(queue.RemoveById(Guid.NewGuid()));

        Assert.Throws<ArgumentOutOfRangeException>(() => queue.RemoveAt(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.RemoveAt(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Move(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Move(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.MoveById(first.Id, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Swap(0, 2));

        StagingQueueItem removed = queue.RemoveAt(0);
        Assert.Equal(first.Id, removed.Id);
        Assert.True(queue.IsEmpty);
    }

    [Fact]
    public void PruneCache_ProtectsActiveItemsAndRecentlyDeliveredFilesUntilGraceWindowExpires()
    {
        FakeQueueImageStore store = new();
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 10, 0, 0, TimeSpan.Zero));
        StagingQueueOptions options = new()
        {
            ThumbnailMaxEdge = 0,
            DeliveryProtectionWindow = TimeSpan.FromMinutes(10)
        };
        StagingQueueController queue = new(store, options, clock);

        StagingQueueItem active = queue.Enqueue(CreateSolidImage(10, 10, 1, 2, 3));
        StagingQueueItem deliveredThenRemoved = queue.Enqueue(CreateSolidImage(10, 10, 4, 5, 6));

        queue.MarkFilesDelivered([deliveredThenRemoved.FilePath]);
        Assert.True(queue.RemoveById(deliveredThenRemoved.Id));

        // 刚交付并移出队列：在保护窗口内，PruneCache 必须同时保护 active 与 deliveredThenRemoved
        clock.Advance(TimeSpan.FromMinutes(9));
        _ = queue.PruneCache();
        Assert.Contains(active.FilePath, store.LastProtectedPaths);
        Assert.Contains(deliveredThenRemoved.FilePath, store.LastProtectedPaths);

        // 超过 10 分钟保护窗口后，deliveredThenRemoved 解除保护，仅保留 active
        clock.Advance(TimeSpan.FromMinutes(2));
        _ = queue.PruneCache();
        Assert.Contains(active.FilePath, store.LastProtectedPaths);
        Assert.DoesNotContain(deliveredThenRemoved.FilePath, store.LastProtectedPaths);
    }

    [Fact]
    public void OptionsValidation_RejectsInvalidValues()
    {
        StagingQueueOptions queueOptions = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => queueOptions.MaxItems = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => queueOptions.ThumbnailMaxEdge = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => queueOptions.DeliveryProtectionWindow = TimeSpan.FromSeconds(-1));

        QueueCacheOptions cacheOptions = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => cacheOptions.RetentionPeriod = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => cacheOptions.MaxCachedFiles = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => cacheOptions.MaxTotalBytes = 0);
    }

    [Fact]
    public void TryEnqueue_WithPreEncodedPng_PersistsExactProvidedBytes()
    {
        FakeQueueImageStore store = new();
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });

        CapturedImage image = CreateSolidImage(16, 12, b: 10, g: 20, r: 30);
        byte[] customPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x42, 0x99];

        bool ok = queue.TryEnqueue(image, out StagingQueueItem? item, preEncodedPng: customPng);

        Assert.True(ok);
        Assert.NotNull(item);
        Assert.Equal(customPng.Length, item.PngByteLength);
        Assert.Equal(customPng, store.TryReadPngBytes(item.FilePath));
    }

    [Fact]
    public void RemoveByIds_RemovesOnlyMatchedItemsAtomicallyAndEmitsExpectedEvents()
    {
        FakeQueueImageStore store = new();
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });

        StagingQueueItem a = queue.Enqueue(CreateSolidImage(10, 10, 1, 0, 0));
        StagingQueueItem b = queue.Enqueue(CreateSolidImage(10, 10, 2, 0, 0));
        StagingQueueItem c = queue.Enqueue(CreateSolidImage(10, 10, 3, 0, 0));
        StagingQueueItem d = queue.Enqueue(CreateSolidImage(10, 10, 4, 0, 0));

        List<StagingQueueChangedEventArgs> events = [];
        queue.Changed += (_, args) => events.Add(args);

        // 空集合或未知 ID 不触发事件
        Assert.Equal(0, queue.RemoveByIds([]));
        Assert.Equal(0, queue.RemoveByIds([Guid.NewGuid()]));
        Assert.Empty(events);

        // 批量移除 2 项并保留其余 2 项 -> ItemsRemoved
        Assert.Equal(2, queue.RemoveByIds([a.Id, c.Id, Guid.NewGuid()]));
        Assert.Equal([b.Id, d.Id], queue.GetItemsSnapshot().Select(x => x.Id).ToArray());
        Assert.Single(events);
        Assert.Equal(QueueChangeKind.ItemsRemoved, events[0].Kind);
        Assert.Equal(2, events[0].Items.Count);

        // 移除单个 ID -> ItemRemoved
        Assert.Equal(1, queue.RemoveByIds([b.Id]));
        Assert.Equal([d.Id], queue.GetItemsSnapshot().Select(x => x.Id).ToArray());
        Assert.Equal(QueueChangeKind.ItemRemoved, events[1].Kind);
        Assert.Equal(b.Id, events[1].AffectedItem?.Id);

        // 补入 1 项后一次性全部移除 -> Cleared
        StagingQueueItem e = queue.Enqueue(CreateSolidImage(10, 10, 5, 0, 0));
        Assert.Equal(2, queue.RemoveByIds([d.Id, e.Id]));
        Assert.True(queue.IsEmpty);
        Assert.Equal(QueueChangeKind.Cleared, events[^1].Kind);
    }

    [Fact]
    public async Task ConcurrentEnqueueAndPrune_NeverDeletesActiveQueuedFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotAppTests", "QueueConcurrency", Guid.NewGuid().ToString("N"));
        try
        {
            // 使用极小 MaxCachedFiles=1 强迫 Prune 持续尝试激进淘汰，检验活跃/在途文件绝对免疫
            DiskQueueImageStore store = new(
                tempDir,
                new QueueCacheOptions { RetentionPeriod = TimeSpan.FromMilliseconds(1), MaxCachedFiles = 1 });
            StagingQueueController queue = new(
                store,
                new StagingQueueOptions { MaxItems = 40, ThumbnailMaxEdge = 0, OverflowPolicy = QueueOverflowPolicy.EvictOldest });

            CapturedImage sample = CreateSolidImage(16, 16, b: 40, g: 120, r: 210);
            using CancellationTokenSource cts = new();

            Task pruner = Task.Run(() =>
            {
                while (!cts.IsCancellationRequested)
                {
                    _ = queue.PruneCache();
                }
            });

            Task[] producers = Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() =>
                {
                    for (int i = 0; i < 10; i++)
                    {
                        queue.Enqueue(sample);
                    }
                }))
                .ToArray();

            await Task.WhenAll(producers);
            cts.Cancel();
            await pruner;

            IReadOnlyList<StagingQueueItem> finalItems = queue.GetItemsSnapshot();
            Assert.Equal(40, finalItems.Count);
            foreach (StagingQueueItem item in finalItems)
            {
                Assert.True(File.Exists(item.FilePath), $"Active queued file was pruned: {item.FilePath}");
                byte[]? bytes = store.TryReadPngBytes(item.FilePath);
                Assert.NotNull(bytes);
                Assert.NotNull(ImageCodec.DecodePng(bytes));
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task ConcurrentEnqueue_RejectMode_LeavesNoOrphanFilesAndDeliversMonotonicEventVersions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotAppTests", "QueueRejectConcurrency", Guid.NewGuid().ToString("N"));
        try
        {
            DiskQueueImageStore store = new(tempDir);
            StagingQueueController queue = new(
                store,
                new StagingQueueOptions { MaxItems = 5, ThumbnailMaxEdge = 0, OverflowPolicy = QueueOverflowPolicy.Reject });

            List<StagingQueueChangedEventArgs> receivedEvents = [];
            object eventLock = new();
            queue.Changed += (_, args) =>
            {
                lock (eventLock)
                {
                    receivedEvents.Add(args);
                }
            };

            CapturedImage sample = CreateSolidImage(12, 12, b: 10, g: 50, r: 90);
            using ManualResetEventSlim startGate = new(false);

            Task<bool>[] tasks = Enumerable.Range(0, 16)
                .Select(_ => Task.Run(() =>
                {
                    startGate.Wait();
                    return queue.TryEnqueue(sample, out StagingQueueItem? _);
                }))
                .ToArray();

            startGate.Set();
            bool[] results = await Task.WhenAll(tasks);

            Assert.Equal(5, results.Count(ok => ok));
            Assert.Equal(5, queue.Count);
            Assert.Equal([1L, 2L, 3L, 4L, 5L], queue.GetItemsSnapshot().Select(x => x.SequenceNumber).ToArray());

            // Reject 并发竞争失败的线程绝不能在磁盘留下孤儿 PNG
            string[] diskFiles = Directory.GetFiles(tempDir, "*.png");
            Assert.Equal(5, diskFiles.Length);

            Assert.Equal(5, receivedEvents.Count);
            Assert.Equal([1L, 2L, 3L, 4L, 5L], receivedEvents.Select(e => e.Version).ToArray());
            Assert.Equal(queue.GetItemsSnapshot().Select(x => x.Id), receivedEvents[^1].Items.Select(x => x.Id));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task ConcurrentEnqueue_EvictOldestMode_PreservesAscendingSequenceAndMonotonicEventOrder()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotAppTests", "QueueEvictConcurrency", Guid.NewGuid().ToString("N"));
        try
        {
            DiskQueueImageStore store = new(tempDir);
            StagingQueueController queue = new(
                store,
                new StagingQueueOptions { MaxItems = 4, ThumbnailMaxEdge = 0, OverflowPolicy = QueueOverflowPolicy.EvictOldest });

            List<StagingQueueChangedEventArgs> receivedEvents = [];
            object eventLock = new();
            queue.Changed += (_, args) =>
            {
                // 故意制造轻微抖动以放大并发回调交错窗口
                Thread.SpinWait(200);
                lock (eventLock)
                {
                    receivedEvents.Add(args);
                }
            };

            CapturedImage sample = CreateSolidImage(12, 12, b: 20, g: 60, r: 100);
            using ManualResetEventSlim startGate = new(false);

            Task[] tasks = Enumerable.Range(0, 12)
                .Select(_ => Task.Run(() =>
                {
                    startGate.Wait();
                    queue.Enqueue(sample);
                }))
                .ToArray();

            startGate.Set();
            await Task.WhenAll(tasks);

            IReadOnlyList<StagingQueueItem> finalItems = queue.GetItemsSnapshot();
            Assert.Equal(4, finalItems.Count);
            // 12 次入队保留最新 4 项，SequenceNumber 必须严格升序 [9, 10, 11, 12]
            Assert.Equal([9L, 10L, 11L, 12L], finalItems.Select(x => x.SequenceNumber).ToArray());

            // 全部事件版本严格单调递增，且末次事件快照与最终状态完全一致
            Assert.NotEmpty(receivedEvents);
            for (int i = 1; i < receivedEvents.Count; i++)
            {
                Assert.Equal(receivedEvents[i - 1].Version + 1, receivedEvents[i].Version);
            }

            Assert.Equal(queue.Version, receivedEvents[^1].Version);
            Assert.Equal(finalItems.Select(x => x.Id), receivedEvents[^1].Items.Select(x => x.Id));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte b, byte g, byte r)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private sealed class FakeQueueImageStore : IQueueImageStore
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyCollection<string> LastProtectedPaths { get; private set; } = [];

        public string SavePng(ReadOnlySpan<byte> pngBytes, DateTimeOffset capturedAt, long sequenceNumber, Guid itemId)
        {
            string path = $@"C:\fake-cache\shot_{sequenceNumber:D3}_{itemId:N}.png";
            _files[path] = pngBytes.ToArray();
            return path;
        }

        public bool Exists(string filePath) => _files.ContainsKey(filePath);

        public byte[]? TryReadPngBytes(string filePath) =>
            _files.TryGetValue(filePath, out byte[]? bytes) ? bytes : null;

        public QueueCachePruneResult Prune(IReadOnlyCollection<string> protectedFilePaths)
        {
            LastProtectedPaths = protectedFilePaths.ToArray();
            return new QueueCachePruneResult(0, 0, _files.Count, 0);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc;
        private long _timestampTicks = startUtc.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override long GetTimestamp() => _timestampTicks;

        public void Advance(TimeSpan delta)
        {
            _utcNow += delta;
            _timestampTicks += delta.Ticks;
        }
    }
}
