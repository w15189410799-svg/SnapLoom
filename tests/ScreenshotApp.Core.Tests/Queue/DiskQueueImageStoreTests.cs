using ScreenshotApp.Core.Queue;
using Xunit;

namespace ScreenshotApp.Core.Tests.Queue;

public sealed class DiskQueueImageStoreTests : IDisposable
{
    private readonly string _tempDir;

    public DiskQueueImageStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotAppTests", "QueueCache", Guid.NewGuid().ToString("N"));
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
    public void SavePng_WritesAtomicallyWithUniqueNamesAndReadsBackExactBytes()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        DiskQueueImageStore store = new(_tempDir, new QueueCacheOptions(), clock);

        byte[] payload1 = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];
        byte[] payload2 = [0x89, 0x50, 0x4E, 0x47, 5, 6, 7, 8];

        string path1 = store.SavePng(payload1, clock.GetUtcNow(), 1, Guid.NewGuid());
        string path2 = store.SavePng(payload2, clock.GetUtcNow(), 2, Guid.NewGuid());

        Assert.NotEqual(path1, path2);
        Assert.True(store.Exists(path1));
        Assert.True(store.Exists(path2));
        Assert.Equal(payload1, store.TryReadPngBytes(path1));
        Assert.Equal(payload2, store.TryReadPngBytes(path2));
        Assert.Equal(clock.GetUtcNow().UtcDateTime, File.GetLastWriteTimeUtc(path1));
        Assert.Equal(clock.GetUtcNow().UtcDateTime, File.GetLastWriteTimeUtc(path2));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void Prune_DeletesExpiredFiles_WhilePreservingProtectedAndRecentFiles()
    {
        DateTimeOffset start = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        QueueCacheOptions options = new()
        {
            RetentionPeriod = TimeSpan.FromHours(1),
            MaxCachedFiles = 100,
            MaxTotalBytes = 10 * 1024 * 1024
        };
        DiskQueueImageStore store = new(_tempDir, options, clock);

        string expiredUnprotected = store.SavePng(new byte[64], start, 1, Guid.NewGuid());
        string expiredProtected = store.SavePng(new byte[64], start, 2, Guid.NewGuid());

        clock.Advance(TimeSpan.FromMinutes(90));
        string freshFile = store.SavePng(new byte[64], clock.GetUtcNow(), 3, Guid.NewGuid());

        QueueCachePruneResult result = store.Prune([expiredProtected]);

        Assert.Equal(1, result.DeletedCount);
        Assert.Equal(64, result.FreedBytes);
        Assert.Equal(2, result.RemainingCount);
        Assert.Equal(0, result.SkippedLockedCount);
        Assert.False(File.Exists(expiredUnprotected));
        Assert.True(File.Exists(expiredProtected));
        Assert.True(File.Exists(freshFile));
    }

    [Fact]
    public void Prune_EnforcesMaxCachedFilesIndependently_WithoutEvictingProtectedFiles()
    {
        DateTimeOffset start = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        QueueCacheOptions options = new()
        {
            RetentionPeriod = TimeSpan.FromHours(24),
            MaxCachedFiles = 2,
            MaxTotalBytes = 10 * 1024 * 1024
        };
        DiskQueueImageStore store = new(_tempDir, options, clock);

        string oldestProtected = store.SavePng(new byte[100], clock.GetUtcNow(), 1, Guid.NewGuid());
        clock.Advance(TimeSpan.FromSeconds(10));
        string secondOldest = store.SavePng(new byte[100], clock.GetUtcNow(), 2, Guid.NewGuid());
        clock.Advance(TimeSpan.FromSeconds(10));
        string third = store.SavePng(new byte[100], clock.GetUtcNow(), 3, Guid.NewGuid());
        clock.Advance(TimeSpan.FromSeconds(10));
        string newest = store.SavePng(new byte[100], clock.GetUtcNow(), 4, Guid.NewGuid());

        QueueCachePruneResult result = store.Prune([oldestProtected]);

        // 字节上限极宽松，仅由 MaxCachedFiles=2 驱动淘汰：保留 oldestProtected 与 newest
        Assert.Equal(2, result.DeletedCount);
        Assert.Equal(200, result.FreedBytes);
        Assert.Equal(2, result.RemainingCount);
        Assert.True(File.Exists(oldestProtected));
        Assert.False(File.Exists(secondOldest));
        Assert.False(File.Exists(third));
        Assert.True(File.Exists(newest));
    }

    [Fact]
    public void Prune_EnforcesMaxTotalBytesIndependently_WithoutEvictingProtectedFiles()
    {
        DateTimeOffset start = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        QueueCacheOptions options = new()
        {
            RetentionPeriod = TimeSpan.FromHours(24),
            MaxCachedFiles = 100,
            MaxTotalBytes = 250
        };
        DiskQueueImageStore store = new(_tempDir, options, clock);

        string oldestProtected = store.SavePng(new byte[100], clock.GetUtcNow(), 1, Guid.NewGuid());
        clock.Advance(TimeSpan.FromSeconds(10));
        string secondOldest = store.SavePng(new byte[100], clock.GetUtcNow(), 2, Guid.NewGuid());
        clock.Advance(TimeSpan.FromSeconds(10));
        string third = store.SavePng(new byte[100], clock.GetUtcNow(), 3, Guid.NewGuid());
        clock.Advance(TimeSpan.FromSeconds(10));
        string newest = store.SavePng(new byte[100], clock.GetUtcNow(), 4, Guid.NewGuid());

        QueueCachePruneResult result = store.Prune([oldestProtected]);

        // 文件数上限极宽松，仅由 MaxTotalBytes=250 驱动淘汰：400B -> 淘汰 2 个最旧非受保护文件至 200B <= 250B
        Assert.Equal(2, result.DeletedCount);
        Assert.Equal(200, result.FreedBytes);
        Assert.Equal(2, result.RemainingCount);
        Assert.True(File.Exists(oldestProtected));
        Assert.False(File.Exists(secondOldest));
        Assert.False(File.Exists(third));
        Assert.True(File.Exists(newest));
    }

    [Fact]
    public void Prune_SkipsLockedFileGracefullyAndCleansStaleTempFiles()
    {
        DateTimeOffset start = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        QueueCacheOptions options = new()
        {
            RetentionPeriod = TimeSpan.FromMinutes(10),
            MaxCachedFiles = 1
        };
        DiskQueueImageStore store = new(_tempDir, options, clock);

        string lockedFile = store.SavePng(new byte[48], start, 1, Guid.NewGuid());
        string deletableFile = store.SavePng(new byte[48], start, 2, Guid.NewGuid());

        clock.Advance(TimeSpan.FromHours(1));
        string freshFile = store.SavePng(new byte[48], clock.GetUtcNow(), 3, Guid.NewGuid());

        string staleTemp = Path.Combine(_tempDir, "orphan.tmp");
        File.WriteAllBytes(staleTemp, [1, 2, 3]);
        File.SetLastWriteTimeUtc(staleTemp, start.UtcDateTime);

        using (FileStream exclusiveLock = new(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // lockedFile 既过期又与受保护的 freshFile 共同超出 MaxCachedFiles=1，应仅尝试并计数 1 次（不得重复计数）
            QueueCachePruneResult result = store.Prune([freshFile]);
            Assert.Equal(1, result.DeletedCount);
            Assert.Equal(1, result.SkippedLockedCount);
            Assert.Equal(2, result.RemainingCount);
        }

        Assert.True(File.Exists(lockedFile));
        Assert.True(File.Exists(freshFile));
        Assert.False(File.Exists(deletableFile));
        Assert.False(File.Exists(staleTemp));
    }

    [Fact]
    public void GetDefaultCacheDirectory_PointsUnderScreenshotAppQueueCache()
    {
        string dir = DiskQueueImageStore.GetDefaultCacheDirectory();
        Assert.False(string.IsNullOrWhiteSpace(dir));
        Assert.EndsWith(Path.Combine("ScreenshotApp", "cache", "queue"), dir, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }
}
