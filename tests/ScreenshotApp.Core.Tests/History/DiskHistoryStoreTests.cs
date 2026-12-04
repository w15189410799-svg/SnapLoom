using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.History;

public sealed class DiskHistoryStoreTests
{
    [Fact]
    public void ReadOnlyOperations_DoNotPreCreateHistoryDirectory()
    {
        string tempDir = CreateTempHistoryDir();
        try
        {
            DiskHistoryStore store = new(tempDir);

            Assert.Empty(store.GetEntries());
            Assert.Empty(store.Query(new HistoryQuery("test")));
            HistoryStats stats = store.GetStats();
            Assert.Equal(0, stats.TotalCount);
            Assert.Equal(0, stats.PinnedCount);
            Assert.Equal(0L, stats.TotalBytes);
            Assert.False(Directory.Exists(tempDir));
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void RecordCapture_WritesAtomicMediaAndCompactIndexWithBackupAndReloadsCleanly()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            byte[] png1 = CreateEncodedPng(64, 48, r: 20, g: 120, b: 220);

            HistoryStoreWriteResult r1 = store.RecordCapture(new HistoryStoreWriteRequest(
                PngBytes: png1,
                Width: 64,
                Height: 48,
                DeliveryKinds: HistoryDeliveryKind.Clipboard,
                SourceWindowTitle: "Design Doc\u200B - Edge",
                SourceProcessName: @"C:\Browser\msedge.exe",
                IsRedacted: true,
                RedactionCount: 2));

            Assert.True(r1.Succeeded);
            Assert.False(r1.Deduplicated);
            Assert.NotNull(r1.Entry);
            Assert.Equal("Design Doc - Edge", r1.Entry.SourceWindowTitle);
            Assert.Equal("msedge.exe", r1.Entry.SourceProcessName);
            Assert.True(r1.Entry.IsRedacted);
            Assert.Equal(2, r1.Entry.RedactionCount);
            Assert.True(File.Exists(store.IndexFilePath));
            Assert.False(File.Exists(store.IndexBackupPath));

            Assert.True(store.TryGetImagePath(r1.Entry, out string imgPath));
            Assert.True(store.TryGetThumbnailPath(r1.Entry, out string thumbPath));
            Assert.True(File.Exists(imgPath));
            Assert.True(File.Exists(thumbPath));
            byte[] thumbBytes = File.ReadAllBytes(thumbPath);
            Assert.Equal(0xFF, thumbBytes[0]);
            Assert.Equal(0xD8, thumbBytes[1]);

            // 紧凑 UTF-8 index.json（无缩进换行）
            string indexJson = File.ReadAllText(store.IndexFilePath);
            Assert.DoesNotContain("\n", indexJson);

            // 第二次写入触发 File.Replace 自动生成 index.json.bak
            clock.Advance(TimeSpan.FromSeconds(30));
            byte[] png2 = CreateEncodedPng(80, 60, r: 210, g: 60, b: 40);
            HistoryStoreWriteResult r2 = store.RecordCapture(new HistoryStoreWriteRequest(
                PngBytes: png2,
                Width: 80,
                Height: 60,
                DeliveryKinds: HistoryDeliveryKind.FileSave,
                SourceWindowTitle: "Notes.md",
                SourceProcessName: "Code.exe"));
            Assert.True(r2.Succeeded);
            Assert.True(File.Exists(store.IndexBackupPath));

            // 新实例重新加载，确认顺序（最新在前）与字段完整恢复
            DiskHistoryStore reloaded = new(tempDir, clock);
            IReadOnlyList<HistoryEntry> entries = reloaded.GetEntries();
            Assert.Equal(2, entries.Count);
            Assert.Equal(r2.Entry!.Id, entries[0].Id);
            Assert.Equal(r1.Entry.Id, entries[1].Id);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void Load_WhenPrimaryIndexCorrupted_QuarantinesFileAndRecoversFromBackup()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryStoreWriteResult first = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(40, 40, 10, 20, 30),
                40,
                40,
                HistoryDeliveryKind.Clipboard,
                SourceWindowTitle: "First Entry"));
            Assert.True(first.Succeeded);

            clock.Advance(TimeSpan.FromMinutes(1));
            HistoryStoreWriteResult second = store.RecordCapture(new HistoryStoreWriteRequest(
                CreateEncodedPng(40, 40, 90, 180, 60),
                40,
                40,
                HistoryDeliveryKind.Pin,
                SourceWindowTitle: "Second Entry"));
            Assert.True(second.Succeeded);
            Assert.True(File.Exists(store.IndexBackupPath));

            // 模拟断电损坏主索引 index.json
            File.WriteAllText(store.IndexFilePath, "{ broken-json !!!");

            DiskHistoryStore recovered = new(tempDir, clock);
            IReadOnlyList<HistoryEntry> entries = recovered.GetEntries();

            Assert.True(recovered.RecoveredFromBackup);
            HistoryEntry restored = Assert.Single(entries);
            Assert.Equal(first.Entry!.Id, restored.Id);
            Assert.NotEmpty(Directory.GetFiles(tempDir, "index.json.corrupt.*.bak"));
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void PathTraversalValidation_RejectsMaliciousFileNamesAndDropsTamperedIndexEntries()
    {
        string tempDir = CreateTempHistoryDir();
        try
        {
            DiskHistoryStore store = new(tempDir);

            Assert.True(store.IsSafeImageFileName("20261204_090000000_abcd1234.png"));
            Assert.True(store.IsSafeThumbnailFileName("20261204_090000000_abcd1234.jpg"));
            Assert.False(store.IsSafeImageFileName("../secret.png"));
            Assert.False(store.IsSafeImageFileName(@"..\secret.png"));
            Assert.False(store.IsSafeImageFileName("sub/file.png"));
            Assert.False(store.IsSafeImageFileName("C:evil.png"));
            Assert.False(store.IsSafeImageFileName("valid.jpg"));
            Assert.False(store.IsSafeThumbnailFileName("valid.png"));

            Directory.CreateDirectory(tempDir);
            File.WriteAllText(store.IndexFilePath, """
                {"schemaVersion":1,"entries":[{"id":"evil","capturedAtUtc":"2026-12-04T09:00:00Z","width":10,"height":10,"imageFileName":"../escape.png","thumbnailFileName":"../escape.jpg","imageBytesLength":10,"thumbnailBytesLength":10,"sha256Hex":"abc","sourceWindowTitle":"bad","sourceProcessName":"bad.exe","deliveryKinds":"Clipboard","isRedacted":false,"redactionCount":0,"isPinned":false}]}
                """);

            DiskHistoryStore loaded = new(tempDir);
            Assert.Empty(loaded.GetEntries());
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void RecordCapture_DeduplicatesWithin10MinuteSha256WindowAndCreatesNewAfterExpiry()
    {
        string tempDir = CreateTempHistoryDir();
        FakeHistoryClock clock = new(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            byte[] samePng = CreateEncodedPng(48, 32, 100, 150, 200);

            HistoryStoreWriteResult r1 = store.RecordCapture(new HistoryStoreWriteRequest(
                samePng, 48, 32, HistoryDeliveryKind.Clipboard, SourceWindowTitle: "Doc A"));
            Assert.True(r1.Succeeded);
            Assert.False(r1.Deduplicated);

            // 9 分钟后再次保存相同像素 -> 命中去重，叠加 DeliveryKinds 且不重复落盘
            clock.Advance(TimeSpan.FromMinutes(9));
            HistoryStoreWriteResult r2 = store.RecordCapture(new HistoryStoreWriteRequest(
                samePng, 48, 32, HistoryDeliveryKind.Pin, SourceWindowTitle: "Doc A"));

            Assert.True(r2.Succeeded);
            Assert.True(r2.Deduplicated);
            Assert.Equal(r1.Entry!.Id, r2.Entry!.Id);
            Assert.Equal(HistoryDeliveryKind.Clipboard | HistoryDeliveryKind.Pin, r2.Entry.DeliveryKinds);
            Assert.Single(store.GetEntries());
            Assert.Single(Directory.GetFiles(store.ImagesDirectory, "*.png"));

            // 超过 10 分钟窗口 -> 视为新条目独立落盘
            clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
            HistoryStoreWriteResult r3 = store.RecordCapture(new HistoryStoreWriteRequest(
                samePng, 48, 32, HistoryDeliveryKind.FileSave, SourceWindowTitle: "Doc A"));

            Assert.True(r3.Succeeded);
            Assert.False(r3.Deduplicated);
            Assert.NotEqual(r1.Entry.Id, r3.Entry!.Id);
            Assert.Equal(2, store.GetEntries().Count);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    internal static byte[] CreateEncodedPng(int width, int height, byte r, byte g, byte b)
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

        return ImageCodec.EncodePng(new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels));
    }

    internal static string CreateTempHistoryDir()
    {
        return Path.Combine(Path.GetTempPath(), $"snaploom_hist_test_{Guid.NewGuid():N}");
    }

    internal static void CleanupDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    internal sealed class FakeHistoryClock(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc.ToUniversalTime();

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
