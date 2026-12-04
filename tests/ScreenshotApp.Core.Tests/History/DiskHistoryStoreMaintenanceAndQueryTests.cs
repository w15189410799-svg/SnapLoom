using ScreenshotApp.Core.History;
using Xunit;
using static ScreenshotApp.Core.Tests.History.DiskHistoryStoreTests;

namespace ScreenshotApp.Core.Tests.History;

public sealed class DiskHistoryStoreMaintenanceAndQueryTests
{
    [Fact]
    public void DualLimitLruEviction_ProtectsPinnedEntriesByCountAndTotalBytes()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 4, 11, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock, new HistoryRetentionLimits(MaxItems: 2, MaxTotalBytes: 10 * 1024 * 1024));

            HistoryEntry e1 = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(40, 40, 10, 10, 10), 40, 40, HistoryDeliveryKind.Clipboard, "Pinned Oldest")).Entry!;
            _ = store.SetPinned(e1.Id, isPinned: true);

            clock.Advance(TimeSpan.FromSeconds(10));
            HistoryEntry e2 = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(40, 40, 20, 20, 20), 40, 40, HistoryDeliveryKind.Clipboard, "Evictable Middle")).Entry!;

            clock.Advance(TimeSpan.FromSeconds(10));
            HistoryStoreWriteResult r3 = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(40, 40, 30, 30, 30), 40, 40, HistoryDeliveryKind.Clipboard, "Newest"));

            Assert.True(r3.Succeeded);
            Assert.Equal(1, r3.EvictedCount);
            IReadOnlyList<HistoryEntry> afterCountEvict = store.GetEntries();
            Assert.Equal(2, afterCountEvict.Count);
            Assert.Contains(afterCountEvict, e => e.Id == e1.Id);
            Assert.Contains(afterCountEvict, e => e.Id == r3.Entry!.Id);
            Assert.DoesNotContain(afterCountEvict, e => e.Id == e2.Id);

            // 再验证总字节上限淘汰：仍严格保留 Pinned 条目，淘汰较旧的非收藏条目
            clock.Advance(TimeSpan.FromSeconds(10));
            long tightByteCap = e1.TotalBytesLength + r3.Entry!.TotalBytesLength - 1;
            HistoryStoreWriteResult r4 = store.RecordCapture(
                new HistoryStoreWriteRequest(CreateEncodedPng(40, 40, 40, 40, 40), 40, 40, HistoryDeliveryKind.Clipboard, "Byte Cap Trigger"),
                limits: new HistoryRetentionLimits(MaxItems: 10, MaxTotalBytes: Math.Max(1024L, tightByteCap)));

            Assert.True(r4.Succeeded);
            Assert.True(r4.EvictedCount >= 1);
            IReadOnlyList<HistoryEntry> afterByteEvict = store.GetEntries();
            Assert.Contains(afterByteEvict, e => e.Id == e1.Id);
            Assert.Contains(afterByteEvict, e => e.Id == r4.Entry!.Id);
            Assert.DoesNotContain(afterByteEvict, e => e.Id == r3.Entry.Id);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void DeleteAndStartupOrphanCleanup_SkipsLockedFilesGracefullyAndSweepsAfterUnlock()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryEntry entry = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(32, 32, 80, 90, 100), 32, 32, HistoryDeliveryKind.Clipboard, "Locked Test")).Entry!;

            Assert.True(store.TryGetImagePath(entry, out string imagePath));
            string orphanThumbPath = Path.Combine(store.ThumbnailsDirectory, "orphan_leftover.jpg");
            File.WriteAllBytes(orphanThumbPath, [0xFF, 0xD8, 0xFF, 0xD9]);

            // 模拟外部进程独占打开原图文件锁住删除
            using (FileStream lockStream = new(imagePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool deleted = store.DeleteEntry(entry.Id);
                Assert.True(deleted);
                Assert.Empty(store.GetEntries());
                Assert.True(File.Exists(imagePath));
            }

            // 解锁后重启加载自动清扫残留孤儿文件（包含曾被占锁的原图与遗留缩略图）
            DiskHistoryStore restarted = new(tempDir, clock);
            Assert.Empty(restarted.GetEntries());
            Assert.False(File.Exists(imagePath));
            Assert.False(File.Exists(orphanThumbPath));
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void ReplaceEntryImage_OverwritesImageThumbnailHashAndClearsOldOcrText()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 4, 13, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            byte[] originalPng = CreateEncodedPng(50, 40, 20, 200, 40);
            HistoryEntry initial = store.RecordCapture(new HistoryStoreWriteRequest(
                originalPng, 50, 40, HistoryDeliveryKind.Pin, "Live Pin", "Code.exe")).Entry!;

            HistoryEntry? withOcr = store.UpdateOcrText(initial.Id, "Secret\u200B API Key\r\nLine2");
            Assert.NotNull(withOcr);
            Assert.Equal("Secret API Key\nLine2", withOcr.OcrText);
            Assert.NotNull(withOcr.OcrUpdatedAtUtc);

            // 贴图施加二次脱敏后覆写条目：即使旧图被外部占锁也能安全旋转文件名落盘并清空旧 OCR
            Assert.True(store.TryGetImagePath(initial, out string oldImagePath));
            byte[] redactedPng = CreateEncodedPng(50, 40, 15, 15, 15);
            clock.Advance(TimeSpan.FromMinutes(2));

            HistoryReplaceImageResult replaceResult;
            using (FileStream _ = new(oldImagePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                replaceResult = store.ReplaceEntryImage(
                    initial.Id,
                    redactedPng,
                    50,
                    40,
                    additionalDeliveryKinds: HistoryDeliveryKind.Clipboard,
                    isRedacted: true,
                    redactionCount: 3);
            }

            Assert.True(replaceResult.Succeeded);
            Assert.NotNull(replaceResult.Entry);
            Assert.Equal(initial.Id, replaceResult.Entry.Id);
            Assert.NotEqual(initial.Sha256Hex, replaceResult.Entry.Sha256Hex);
            Assert.Equal(DiskHistoryStore.ComputeSha256Hex(redactedPng), replaceResult.Entry.Sha256Hex);
            Assert.Equal(HistoryDeliveryKind.Pin | HistoryDeliveryKind.Clipboard, replaceResult.Entry.DeliveryKinds);
            Assert.True(replaceResult.Entry.IsRedacted);
            Assert.Equal(3, replaceResult.Entry.RedactionCount);
            Assert.Null(replaceResult.Entry.OcrText);
            Assert.Null(replaceResult.Entry.OcrUpdatedAtUtc);

            Assert.True(store.TryGetImagePath(replaceResult.Entry, out string newImagePath));
            Assert.Equal(redactedPng, File.ReadAllBytes(newImagePath));
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void UpdateOcrText_TruncatesAt4000CharsAndStripsZeroWidthChars()
    {
        string tempDir = CreateTempHistoryDir();
        try
        {
            DiskHistoryStore store = new(tempDir);
            HistoryEntry entry = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(24, 24, 50, 60, 70), 24, 24, HistoryDeliveryKind.Clipboard)).Entry!;

            string hugeText = new string('A', 4500) + "\u200B\uFEFF\0";
            HistoryEntry? updated = store.UpdateOcrText(entry.Id, hugeText);

            Assert.NotNull(updated);
            Assert.NotNull(updated.OcrText);
            Assert.Equal(4000, updated.OcrText.Length);
            Assert.DoesNotContain('\u200B', updated.OcrText);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void Query_SupportsMultiTermChineseAndEnglishAndFilterChipsAndClearAll()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 4, 14, 30, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);

            HistoryEntry e1 = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(30, 30, 10, 20, 30),
                30,
                30,
                HistoryDeliveryKind.Clipboard,
                SourceWindowTitle: "发布清单 - SnapLoom",
                SourceProcessName: "Code.exe",
                IsRedacted: true,
                RedactionCount: 1)).Entry!;
            _ = store.SetPinned(e1.Id, true);
            _ = store.UpdateOcrText(e1.Id, "错误码 ERR_TIMEOUT 需要重试");

            clock.Advance(TimeSpan.FromMinutes(1));
            HistoryEntry e2 = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(30, 30, 100, 120, 140),
                30,
                30,
                HistoryDeliveryKind.Scrolling,
                SourceWindowTitle: "架构评审纪要",
                SourceProcessName: "msedge.exe")).Entry!;

            // 多词 AND 中英跨字段（窗口标题 + OCR + 进程 + 日期）
            Assert.Equal([e1.Id], store.Query(new HistoryQuery("发布 err_timeout code.exe 2026-12-04")).Select(e => e.Id));
            Assert.Empty(store.Query(new HistoryQuery("发布 不存在的词")));
            Assert.Equal([e2.Id], store.Query(new HistoryQuery("架构 MSEDGE")).Select(e => e.Id));

            // 筛选芯片
            Assert.Equal([e1.Id], store.Query(new HistoryQuery(Filter: HistoryFilterKind.Pinned)).Select(e => e.Id));
            Assert.Equal([e1.Id], store.Query(new HistoryQuery(Filter: HistoryFilterKind.Redacted)).Select(e => e.Id));
            Assert.Equal([e1.Id], store.Query(new HistoryQuery(Filter: HistoryFilterKind.HasText)).Select(e => e.Id));

            // 统计与一键焚毁
            HistoryStats stats = store.GetStats();
            Assert.Equal(2, stats.TotalCount);
            Assert.Equal(1, stats.PinnedCount);
            Assert.True(stats.TotalBytes > 0);

            store.ClearAll();
            Assert.Empty(store.GetEntries());
            Assert.False(File.Exists(store.IndexFilePath));
            Assert.False(File.Exists(store.IndexBackupPath));
            Assert.Empty(Directory.GetFiles(store.ImagesDirectory));
            Assert.Empty(Directory.GetFiles(store.ThumbnailsDirectory));
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }
}
