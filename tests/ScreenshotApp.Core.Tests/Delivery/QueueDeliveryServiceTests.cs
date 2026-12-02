using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Delivery;

public sealed class QueueDeliveryServiceTests : IDisposable
{
    private readonly string _tempDir;

    public QueueDeliveryServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotAppTests", "Delivery", Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void DeliverFileDropList_RespectsReorderAndProtectsFilesAfterClearUntilWindowExpires()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 14, 0, 0, TimeSpan.Zero));
        DiskQueueImageStore store = new(
            _tempDir,
            new QueueCacheOptions { RetentionPeriod = TimeSpan.FromMinutes(1), MaxCachedFiles = 1 },
            clock);
        StagingQueueController queue = new(
            store,
            new StagingQueueOptions
            {
                ThumbnailMaxEdge = 64,
                DeliveryProtectionWindow = TimeSpan.FromMinutes(10)
            },
            clock);
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(40, 30, b: 10, g: 20, r: 220));
        StagingQueueItem second = queue.Enqueue(CreateSolidImage(40, 30, b: 220, g: 20, r: 10));
        Assert.True(queue.Move(0, 1)); // 重排为 [second, first]

        QueueDeliveryResult result = service.DeliverFileDropList(clearQueueOnSuccess: true);

        Assert.True(result.Succeeded);
        Assert.Equal(QueueDeliveryKind.FileDropList, result.Kind);
        Assert.Equal(2, result.DeliveredItemCount);
        Assert.Equal([second.FilePath, first.FilePath], result.EffectiveFilePaths);
        Assert.Equal([second.FilePath, first.FilePath], clipboard.LastFileDropList);
        Assert.True(queue.IsEmpty);

        // 即使队列已清空且时间超过缓存保留期 (1min)，仍在 10min 交付保护窗口内，文件绝不能被清理
        clock.Advance(TimeSpan.FromMinutes(5));
        QueueCachePruneResult midPrune = queue.PruneCache();
        Assert.Equal(0, midPrune.DeletedCount);
        Assert.True(File.Exists(first.FilePath));
        Assert.True(File.Exists(second.FilePath));

        // 超过 10min 保护窗口后，延迟清理安全释放两张过期缓存图
        clock.Advance(TimeSpan.FromMinutes(6));
        QueueCachePruneResult expiredPrune = queue.PruneCache();
        Assert.Equal(2, expiredPrune.DeletedCount);
        Assert.False(File.Exists(first.FilePath));
        Assert.False(File.Exists(second.FilePath));
    }

    [Fact]
    public void DeliverSmartCollage_RendersOrderedQueueAndWritesLosslessImageToClipboard()
    {
        DiskQueueImageStore store = new(_tempDir);
        StagingQueueController queue = new(store);
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        _ = queue.Enqueue(CreateSolidImage(80, 40, b: 15, g: 30, r: 230));  // Red
        _ = queue.Enqueue(CreateSolidImage(80, 40, b: 230, g: 40, r: 15));  // Blue
        Assert.True(queue.Swap(0, 1)); // 重排后 Blue 在上，Red 在下

        CollageOptions options = new()
        {
            Layout = CollageLayout.Vertical,
            ShowStepBadges = false,
            DrawTileBorder = false,
            Padding = 8,
            Spacing = 4
        };

        QueueDeliveryResult result = service.DeliverSmartCollage(options, clearQueueOnSuccess: false);

        Assert.True(result.Succeeded);
        Assert.Equal(QueueDeliveryKind.SmartCollage, result.Kind);
        Assert.Equal(2, result.DeliveredItemCount);
        Assert.NotNull(result.CollageResult);
        Assert.Equal(2, queue.Count);

        Assert.NotNull(clipboard.LastImagePng);
        Assert.NotNull(clipboard.LastImagePixels);
        Assert.Equal(96, clipboard.LastImageWidth);  // 16 + 80
        Assert.Equal(100, clipboard.LastImageHeight); // 16 + 80 + 4
        Assert.Equal(96 * 4, clipboard.LastImageStride);
        Assert.Equal(clipboard.LastImageStride * clipboard.LastImageHeight, clipboard.LastImagePixels.Length);
        Assert.Equal(result.CollageResult.Image.GetPixelBytes().ToArray(), clipboard.LastImagePixels);

        CapturedImage? decoded = ImageCodec.DecodePng(clipboard.LastImagePng);
        Assert.NotNull(decoded);
        Assert.Equal(clipboard.LastImagePixels, decoded.GetPixelBytes().ToArray());
        ReadOnlySpan<byte> px = clipboard.LastImagePixels;

        // 上图应为 Blue (230, 40, 15, 255)，下图应为 Red (15, 30, 230, 255)
        int topIdx = (24 * clipboard.LastImageStride) + (48 * 4);
        Assert.Equal(230, px[topIdx]);
        Assert.Equal(40, px[topIdx + 1]);
        Assert.Equal(15, px[topIdx + 2]);
        Assert.Equal(255, px[topIdx + 3]);

        int bottomIdx = (70 * clipboard.LastImageStride) + (48 * 4);
        Assert.Equal(15, px[bottomIdx]);
        Assert.Equal(30, px[bottomIdx + 1]);
        Assert.Equal(230, px[bottomIdx + 2]);
        Assert.Equal(255, px[bottomIdx + 3]);
    }

    [Fact]
    public void DeliverSmartCollage_ClearsOnSuccess_AndFailsCleanlyOnCorruptCachedPng()
    {
        DiskQueueImageStore store = new(_tempDir);
        StagingQueueController queue = new(store);
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        _ = queue.Enqueue(CreateSolidImage(32, 32, b: 10, g: 20, r: 30));
        _ = queue.Enqueue(CreateSolidImage(32, 32, b: 40, g: 50, r: 60));

        QueueDeliveryResult clearedResult = service.DeliverSmartCollage(clearQueueOnSuccess: true);
        Assert.True(clearedResult.Succeeded);
        Assert.True(queue.IsEmpty);

        // 缓存文件损坏（非合法 PNG）时解码失败，不得写入剪贴板也不得清空队列
        StagingQueueItem corruptItem = queue.Enqueue(CreateSolidImage(32, 32, b: 1, g: 2, r: 3));
        File.WriteAllBytes(corruptItem.FilePath, [1, 2, 3, 4, 5]);
        clipboard.ResetRecorded();

        QueueDeliveryResult corruptResult = service.DeliverSmartCollage(clearQueueOnSuccess: true);
        Assert.False(corruptResult.Succeeded);
        Assert.Contains("decode", corruptResult.FailureReason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(clipboard.LastImagePng);
        Assert.Null(clipboard.LastImagePixels);
        Assert.Equal(1, queue.Count);
    }

    [Theory]
    [InlineData(QueueDeliveryKind.FileDropList)]
    [InlineData(QueueDeliveryKind.SmartCollage)]
    [InlineData(QueueDeliveryKind.FormattedPaths)]
    public void DeliverWithClearQueueOnSuccess_RemovesOnlyDeliveredSnapshotAndPreservesNewItemEnqueuedDuringDelivery(
        QueueDeliveryKind kind)
    {
        DiskQueueImageStore store = new(_tempDir);
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(24, 24, b: 10, g: 20, r: 30));
        StagingQueueItem second = queue.Enqueue(CreateSolidImage(24, 24, b: 40, g: 50, r: 60));
        StagingQueueItem? arrivedDuringDelivery = null;

        clipboard.OnBeforeWrite = () =>
        {
            // 模拟交付执行期间（尚未写入剪贴板返回前）用户连拍新入队了一张截图
            arrivedDuringDelivery = queue.Enqueue(CreateSolidImage(24, 24, b: 70, g: 80, r: 90));
        };

        QueueDeliveryResult result = kind switch
        {
            QueueDeliveryKind.FileDropList => service.DeliverFileDropList(clearQueueOnSuccess: true),
            QueueDeliveryKind.SmartCollage => service.DeliverSmartCollage(clearQueueOnSuccess: true),
            QueueDeliveryKind.FormattedPaths => service.DeliverFormattedPaths(clearQueueOnSuccess: true),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.DeliveredItemCount);
        Assert.NotNull(arrivedDuringDelivery);

        // 仅移除本次实际交付的 first 与 second，交付期间新入队的截图必须完整保留
        IReadOnlyList<StagingQueueItem> remaining = queue.GetItemsSnapshot();
        Assert.Single(remaining);
        Assert.Equal(arrivedDuringDelivery.Id, remaining[0].Id);
        Assert.False(queue.TryGetById(first.Id, out _));
        Assert.False(queue.TryGetById(second.Id, out _));
    }

    [Fact]
    public void DeliverFormattedPaths_WritesAtMentionsToClipboardAndProtectsFiles()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 14, 0, 0, TimeSpan.Zero));
        DiskQueueImageStore store = new(
            _tempDir,
            new QueueCacheOptions { RetentionPeriod = TimeSpan.FromSeconds(30) },
            clock);
        StagingQueueController queue = new(
            store,
            new StagingQueueOptions { DeliveryProtectionWindow = TimeSpan.FromMinutes(10) },
            clock);
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(20, 20, 1, 2, 3));
        StagingQueueItem second = queue.Enqueue(CreateSolidImage(20, 20, 4, 5, 6));

        QueueDeliveryResult result = service.DeliverFormattedPaths(
            new AiPathFormatOptions { Mode = AiPathFormatMode.AtMention },
            clearQueueOnSuccess: true);

        Assert.True(result.Succeeded);
        Assert.Equal(QueueDeliveryKind.FormattedPaths, result.Kind);
        Assert.Equal(2, result.DeliveredItemCount);
        Assert.Equal(clipboard.LastText, result.FormattedText);
        Assert.Contains(first.FilePath, clipboard.LastText);
        Assert.Contains(second.FilePath, clipboard.LastText);
        Assert.StartsWith("@", clipboard.LastText, StringComparison.Ordinal);

        // 交付路径后即使立刻清空队列并触发缓存清理，目标 CLI Agent 仍能读到文件
        clock.Advance(TimeSpan.FromMinutes(2));
        QueueCachePruneResult pruneResult = queue.PruneCache();
        Assert.Equal(0, pruneResult.DeletedCount);
        Assert.True(File.Exists(first.FilePath));
        Assert.True(File.Exists(second.FilePath));
    }

    [Fact]
    public void DeliveryFailurePaths_EmptyQueueMissingFileAndClipboardFailure_LeaveQueueIntact()
    {
        DiskQueueImageStore store = new(_tempDir);
        StagingQueueController queue = new(store);
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        // 空队列全部失败
        Assert.False(service.DeliverFileDropList().Succeeded);
        Assert.False(service.DeliverSmartCollage().Succeeded);
        Assert.False(service.DeliverFormattedPaths().Succeeded);

        StagingQueueItem item = queue.Enqueue(CreateSolidImage(30, 30, 10, 20, 30));

        // 剪贴板写入失败时，即使 clearQueueOnSuccess = true 也不得清空队列
        clipboard.ShouldFailWrites = true;
        Assert.False(service.DeliverFileDropList(clearQueueOnSuccess: true).Succeeded);
        Assert.False(service.DeliverSmartCollage(clearQueueOnSuccess: true).Succeeded);
        Assert.False(service.DeliverFormattedPaths(clearQueueOnSuccess: true).Succeeded);
        Assert.Equal(1, queue.Count);

        // 磁盘缓存被外部意外删除时返回明确失败，不触碰剪贴板
        clipboard.ShouldFailWrites = false;
        File.Delete(item.FilePath);
        Assert.False(service.DeliverFileDropList().Succeeded);
        Assert.False(service.DeliverSmartCollage().Succeeded);
        Assert.False(service.DeliverFormattedPaths().Succeeded);
        Assert.Null(clipboard.LastFileDropList);
        Assert.Null(clipboard.LastImagePng);
        Assert.Null(clipboard.LastText);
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

    private sealed class FakeClipboardService : IClipboardService
    {
        public bool ShouldFailWrites { get; set; }

        public Action? OnBeforeWrite { get; set; }

        public byte[]? LastImagePng { get; private set; }

        public byte[]? LastImagePixels { get; private set; }

        public int LastImageWidth { get; private set; }

        public int LastImageHeight { get; private set; }

        public int LastImageStride { get; private set; }

        public IReadOnlyList<string>? LastFileDropList { get; private set; }

        public string? LastText { get; private set; }

        public void ResetRecorded()
        {
            LastImagePng = null;
            LastImagePixels = null;
            LastImageWidth = 0;
            LastImageHeight = 0;
            LastImageStride = 0;
            LastFileDropList = null;
            LastText = null;
        }

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes)
        {
            OnBeforeWrite?.Invoke();
            if (ShouldFailWrites)
            {
                return false;
            }

            LastImagePng = pngBytes.ToArray();
            return true;
        }

        public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes)
        {
            OnBeforeWrite?.Invoke();
            if (ShouldFailWrites)
            {
                return false;
            }

            LastImageWidth = width;
            LastImageHeight = height;
            LastImageStride = stride;
            LastImagePixels = bgra32Pixels.ToArray();
            LastImagePng = pngBytes.ToArray();
            return true;
        }

        public bool SetFileDropList(IReadOnlyList<string> filePaths)
        {
            OnBeforeWrite?.Invoke();
            if (ShouldFailWrites)
            {
                return false;
            }

            LastFileDropList = filePaths.ToArray();
            return true;
        }

        public bool SetText(string text)
        {
            OnBeforeWrite?.Invoke();
            if (ShouldFailWrites)
            {
                return false;
            }

            LastText = text;
            return true;
        }

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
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
