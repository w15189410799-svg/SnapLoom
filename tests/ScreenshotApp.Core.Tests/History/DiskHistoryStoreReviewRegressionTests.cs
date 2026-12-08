using ScreenshotApp.Core.History;
using Xunit;
using static ScreenshotApp.Core.Tests.History.DiskHistoryStoreTests;

namespace ScreenshotApp.Core.Tests.History;

public sealed class DiskHistoryStoreReviewRegressionTests
{
    [Fact]
    public void Load_WhenIndexTransientlyLocked_DoesNotQuarantineOrDeleteMedia_AndRecoversAfterUnlock()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore writer = new(tempDir, clock);
            HistoryEntry e1 = writer.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(32, 32, 10, 120, 220), 32, 32, HistoryDeliveryKind.Clipboard, "First")).Entry!;
            clock.Advance(TimeSpan.FromSeconds(10));
            HistoryEntry e2 = writer.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(32, 32, 220, 120, 10), 32, 32, HistoryDeliveryKind.Pin, "Second")).Entry!;

            Assert.True(writer.TryGetImagePath(e1, out string img1));
            Assert.True(writer.TryGetImagePath(e2, out string img2));
            Assert.True(writer.TryGetThumbnailPath(e1, out string thumb1));
            Assert.True(writer.TryGetThumbnailPath(e2, out string thumb2));

            DiskHistoryStore reader = new(tempDir, clock);
            using (FileStream _ = new(writer.IndexFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Empty(reader.GetEntries());
                Assert.Equal(0, reader.GetStats().TotalCount);
                reader.CleanupOrphans();

                // 索引瞬态不可读期间禁止写入覆盖原有历史
                HistoryStoreWriteResult writeDuringLock = reader.RecordCapture(new HistoryStoreWriteRequest(
                    CreateEncodedPng(32, 32, 50, 50, 50), 32, 32, HistoryDeliveryKind.Clipboard, "Blocked"));
                Assert.False(writeDuringLock.Succeeded);

                Assert.Empty(Directory.GetFiles(tempDir, "index.json.corrupt.*.bak"));
                Assert.True(File.Exists(img1));
                Assert.True(File.Exists(img2));
                Assert.True(File.Exists(thumb1));
                Assert.True(File.Exists(thumb2));
            }

            // 锁释放后同一实例自动重试加载并完整恢复两条历史与媒体
            IReadOnlyList<HistoryEntry> recovered = reader.GetEntries();
            Assert.Equal(2, recovered.Count);
            Assert.Equal(e2.Id, recovered[0].Id);
            Assert.Equal(e1.Id, recovered[1].Id);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void DedupeAndMutations_WhenIndexPersistFails_RollBackInMemoryStateWithoutThrowing()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 8, 9, 30, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            byte[] png = CreateEncodedPng(40, 30, 30, 180, 90);
            HistoryEntry initial = store.RecordCapture(new HistoryStoreWriteRequest(
                png, 40, 30, HistoryDeliveryKind.Clipboard, "Stable Doc")).Entry!;

            clock.Advance(TimeSpan.FromMinutes(1));
            using (FileStream _ = new(store.IndexFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // 去重命中分支写盘失败不得抛异常，且必须回滚内存态
                HistoryStoreWriteResult dedupeResult = store.RecordCapture(new HistoryStoreWriteRequest(
                    png, 40, 30, HistoryDeliveryKind.Pin, "Stable Doc"));
                Assert.False(dedupeResult.Succeeded);

                Assert.False(store.TouchEntryDelivery(initial.Id, HistoryDeliveryKind.FileSave));
                Assert.Null(store.UpdateOcrText(initial.Id, "Should Roll Back"));
                Assert.Null(store.SetPinned(initial.Id, isPinned: true));
                Assert.False(store.DeleteEntry(initial.Id));

                HistoryEntry current = Assert.Single(store.GetEntries());
                Assert.Equal(HistoryDeliveryKind.Clipboard, current.DeliveryKinds);
                Assert.Null(current.OcrText);
                Assert.False(current.IsPinned);
            }

            DiskHistoryStore reloaded = new(tempDir, clock);
            HistoryEntry persisted = Assert.Single(reloaded.GetEntries());
            Assert.Equal(HistoryDeliveryKind.Clipboard, persisted.DeliveryKinds);
            Assert.Null(persisted.OcrText);
            Assert.False(persisted.IsPinned);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void ReplaceEntryImage_WhenIndexPersistFails_RollsBackAtomicallyPreservingOriginalMediaAndOcr()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            byte[] originalPng = CreateEncodedPng(44, 36, 15, 200, 45);
            HistoryEntry initial = store.RecordCapture(new HistoryStoreWriteRequest(
                originalPng, 44, 36, HistoryDeliveryKind.Pin, "Original")).Entry!;
            _ = store.UpdateOcrText(initial.Id, "Original OCR");
            Assert.True(store.TryGetImagePath(initial, out string originalImagePath));

            byte[] replacementPng = CreateEncodedPng(44, 36, 200, 20, 20);
            clock.Advance(TimeSpan.FromSeconds(15));

            using (FileStream _ = new(store.IndexFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                HistoryReplaceImageResult failed = store.ReplaceEntryImage(
                    initial.Id,
                    replacementPng,
                    44,
                    36,
                    additionalDeliveryKinds: HistoryDeliveryKind.Clipboard,
                    isRedacted: true,
                    redactionCount: 2);
                Assert.False(failed.Succeeded);
            }

            // 失败后旧原图字节、旧哈希、旧 OCR 完好无损，且新建的轮换文件已被回滚删除
            HistoryEntry intact = Assert.Single(store.GetEntries());
            Assert.Equal(initial.ImageFileName, intact.ImageFileName);
            Assert.Equal(initial.Sha256Hex, intact.Sha256Hex);
            Assert.Equal("Original OCR", intact.OcrText);
            Assert.Equal(originalPng, File.ReadAllBytes(originalImagePath));
            Assert.Single(Directory.GetFiles(store.ImagesDirectory, "*.png"));
            Assert.Single(Directory.GetFiles(store.ThumbnailsDirectory, "*.jpg"));
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void ClearAll_WhenIndexBackupIsLocked_WritesEmptyPrimaryIndexPreventingResurrectionOnRestart()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 8, 10, 30, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryEntry e1 = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(30, 30, 10, 20, 30), 30, 30, HistoryDeliveryKind.Clipboard, "Secret Title 1")).Entry!;
            _ = store.UpdateOcrText(e1.Id, "Sensitive OCR Text");

            clock.Advance(TimeSpan.FromSeconds(5));
            _ = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(30, 30, 90, 80, 70), 30, 30, HistoryDeliveryKind.Pin, "Secret Title 2"));

            Assert.True(File.Exists(store.IndexBackupPath));

            // 模拟 index.json.bak 被外部进程占锁导致删除失败
            using (FileStream _ = new(store.IndexBackupPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                store.ClearAll();
            }

            // 重启新实例后绝不可从残留的 index.json.bak 复活已焚毁条目
            DiskHistoryStore restarted = new(tempDir, clock);
            Assert.Empty(restarted.GetEntries());
            Assert.False(restarted.RecoveredFromBackup);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }
}
