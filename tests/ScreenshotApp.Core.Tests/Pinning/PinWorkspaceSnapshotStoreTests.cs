using System.Text.Json;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinWorkspaceSnapshotStoreTests : IDisposable
{
    private readonly string _tempDir;

    public PinWorkspaceSnapshotStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_PinSnap_{Guid.NewGuid():N}");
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
        catch
        {
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllFieldsIncludingAnnotationsPayloadAndCleansObsoletePngs()
    {
        PinWorkspaceSnapshotStore store = new(_tempDir);
        Assert.False(store.HasValidSnapshot());
        Assert.Equal(0, store.GetSnapshotItemCount());
        Assert.False(store.Load().HasItems);

        using JsonDocument annotationsDoc = JsonDocument.Parse("""{"version":1,"items":[{"type":"rect","x":10}]}""");
        PinWorkspaceSnapshot first = new()
        {
            SavedAtUtc = new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
            Items =
            [
                new PinWorkspaceSnapshotItem
                {
                    Id = "pin-alpha",
                    ImageFileName = "ignored-by-save.png",
                    PhysicalBounds = new PixelRect(0, 220, 24, 96),
                    Scale = 1.25,
                    Opacity = 0.70,
                    IsClickThrough = true,
                    IsThumbnailCollapsed = true,
                    PreCollapseBounds = new PixelRect(120, 140, 320, 200),
                    PreCollapseScale = 1.25,
                    DockEdge = PinDockEdge.Left,
                    PreDockBounds = new PixelRect(20, 220, 96, 72),
                    PreDockScale = 1.25,
                    PreDockThumbnailCollapsed = true,
                    AnnotationsPayload = annotationsDoc.RootElement.Clone(),
                    Marker = new PinMarker { Color = PinMarkerColor.Amber, Number = 2, Bookmark = " 关键对照 " },
                    Image = CreateTestImage(40, 24, 90)
                },
                new PinWorkspaceSnapshotItem
                {
                    Id = "pin-beta",
                    PhysicalBounds = new PixelRect(400, 300, 180, 120),
                    Scale = 0.80,
                    Opacity = 1.00,
                    IsClickThrough = false,
                    DockEdge = PinDockEdge.None,
                    Image = CreateTestImage(64, 32, 170)
                }
            ]
        };

        PinWorkspaceSnapshotSaveResult save1 = store.Save(first);
        Assert.True(save1.Succeeded);
        Assert.Equal(2, save1.SavedCount);
        Assert.Equal(0, save1.SkippedCount);
        Assert.True(store.HasValidSnapshot());
        Assert.Equal(2, store.GetSnapshotItemCount());

        string[] firstPngs = Directory.GetFiles(_tempDir, "*.png");
        Assert.Equal(2, firstPngs.Length);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        using (JsonDocument manifestDoc = JsonDocument.Parse(File.ReadAllText(store.ManifestFilePath)))
        {
            JsonElement itemsEl = manifestDoc.RootElement.GetProperty("items");
            Assert.True(itemsEl[0].TryGetProperty("marker", out _));
            Assert.False(itemsEl[1].TryGetProperty("marker", out _));
        }

        PinWorkspaceSnapshotLoadResult loaded = store.Load();
        Assert.True(loaded.HasItems);
        Assert.NotNull(loaded.Snapshot);
        Assert.Equal(2, loaded.Snapshot!.Items.Count);
        Assert.Equal(0, loaded.SkippedItemCount);

        PinWorkspaceSnapshotItem item0 = loaded.Snapshot.Items[0];
        Assert.Equal("pin-alpha", item0.Id);
        Assert.Equal(new PixelRect(0, 220, 24, 96), item0.PhysicalBounds);
        Assert.Equal(1.25, item0.Scale, precision: 4);
        Assert.Equal(0.70, item0.Opacity, precision: 4);
        Assert.True(item0.IsClickThrough);
        Assert.True(item0.IsThumbnailCollapsed);
        Assert.Equal(new PixelRect(120, 140, 320, 200), item0.PreCollapseBounds);
        Assert.Equal(1.25, item0.PreCollapseScale!.Value, precision: 4);
        Assert.Equal(PinDockEdge.Left, item0.DockEdge);
        Assert.Equal(new PixelRect(20, 220, 96, 72), item0.PreDockBounds);
        Assert.Equal(1.25, item0.PreDockScale!.Value, precision: 4);
        Assert.True(item0.PreDockThumbnailCollapsed);
        Assert.True(item0.AnnotationsPayload.HasValue);
        Assert.Equal(1, item0.AnnotationsPayload.Value.GetProperty("version").GetInt32());
        Assert.NotNull(item0.Marker);
        Assert.Equal(PinMarkerColor.Amber, item0.Marker!.Color);
        Assert.Equal(2, item0.Marker.Number);
        Assert.Equal("关键对照", item0.Marker.Bookmark);
        Assert.Equal(PinMarker.Empty, loaded.Snapshot.Items[1].Marker);
        Assert.NotNull(item0.Image);
        Assert.Equal(40, item0.Image!.Width);
        Assert.Equal(24, item0.Image.Height);

        // 覆盖保存为 1 张贴图 -> 旧批次的 2 张 PNG 必须全部清理，零僵尸文件残留
        PinWorkspaceSnapshot second = new()
        {
            Items =
            [
                new PinWorkspaceSnapshotItem
                {
                    Id = "pin-gamma",
                    PhysicalBounds = new PixelRect(100, 100, 120, 90),
                    Image = CreateTestImage(32, 32, 220)
                }
            ]
        };

        PinWorkspaceSnapshotSaveResult save2 = store.Save(second);
        Assert.True(save2.Succeeded);
        Assert.Equal(1, save2.SavedCount);

        string[] secondPngs = Directory.GetFiles(_tempDir, "*.png");
        Assert.Single(secondPngs);
        Assert.DoesNotContain(secondPngs[0], firstPngs);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        store.ClearSnapshot();
        Assert.False(store.HasValidSnapshot());
        Assert.Empty(Directory.GetFiles(_tempDir, "*.png"));
        Assert.False(File.Exists(store.ManifestFilePath));
    }

    [Fact]
    public void Load_ToleratesCorruptJsonMissingOrCorruptPngAndRejectsPathTraversal()
    {
        PinWorkspaceSnapshotStore store = new(_tempDir);

        Assert.False(store.IsSafeImageFileName(null));
        Assert.False(store.IsSafeImageFileName(""));
        Assert.False(store.IsSafeImageFileName("../secret.png"));
        Assert.False(store.IsSafeImageFileName(@"..\secret.png"));
        Assert.False(store.IsSafeImageFileName(@"sub\pin.png"));
        Assert.False(store.IsSafeImageFileName("sub/pin.png"));
        Assert.False(store.IsSafeImageFileName(@"C:\temp\pin.png"));
        Assert.False(store.IsSafeImageFileName("pin.txt"));
        Assert.True(store.IsSafeImageFileName("pin_00_abc.png"));

        Directory.CreateDirectory(_tempDir);

        // 1. 损坏 JSON 安全返回空结果，不抛异常
        File.WriteAllText(store.ManifestFilePath, "{ broken json");
        Assert.False(store.HasValidSnapshot());
        Assert.False(store.Load().HasItems);

        // 2. 混合有效项 + 缺图 + 损坏 PNG + 路径穿越攻击文件名 -> 仅加载有效项，其余安全跳过
        string validPng = Path.Combine(_tempDir, "valid.png");
        File.WriteAllBytes(validPng, ImageCodec.EncodePng(CreateTestImage(24, 24, 55)));
        File.WriteAllBytes(Path.Combine(_tempDir, "corrupt.png"), [1, 2, 3, 4, 5]);
        string parentSecret = Path.Combine(Path.GetDirectoryName(_tempDir)!, $"secret_{Guid.NewGuid():N}.png");
        File.WriteAllBytes(parentSecret, ImageCodec.EncodePng(CreateTestImage(24, 24, 99)));

        try
        {
            string manifestJson = $$"""
            {
              "schemaVersion": 1,
              "savedAtUtc": "2026-12-01T08:00:00Z",
              "items": [
                null,
                { "id": "ok", "imageFileName": "valid.png", "physicalBounds": { "x": 10, "y": 10, "width": 26, "height": 26 } },
                { "id": "missing", "imageFileName": "missing.png", "physicalBounds": { "x": 10, "y": 10, "width": 26, "height": 26 } },
                { "id": "corrupt", "imageFileName": "corrupt.png", "physicalBounds": { "x": 10, "y": 10, "width": 26, "height": 26 } },
                { "id": "traversal", "imageFileName": "../{{Path.GetFileName(parentSecret)}}", "physicalBounds": { "x": 10, "y": 10, "width": 26, "height": 26 } },
                null
              ]
            }
            """;
            File.WriteAllText(store.ManifestFilePath, manifestJson);

            // GetSnapshotItemCount 轻量校验安全跳过 null/缺图/路径穿越，不解码 PNG（故 valid.png 与非空 corrupt.png 计为 2）；
            // Load 完整解码后进一步跳过损坏 PNG，最终仅加载 1 张有效贴图。
            Assert.True(store.HasValidSnapshot());
            Assert.Equal(2, store.GetSnapshotItemCount());

            PinWorkspaceSnapshotLoadResult loaded = store.Load();
            Assert.True(loaded.HasItems);
            Assert.Single(loaded.Snapshot!.Items);
            Assert.Equal("ok", loaded.Snapshot.Items[0].Id);
            Assert.Equal(PinMarker.Empty, loaded.Snapshot.Items[0].Marker);
            Assert.Equal(5, loaded.SkippedItemCount);

            // Save 遇到含 null 元素的 Items 列表也必须安全跳过不抛异常
            PinWorkspaceSnapshotSaveResult saveWithNull = store.Save(new PinWorkspaceSnapshot
            {
                Items =
                [
                    null!,
                    new PinWorkspaceSnapshotItem
                    {
                        Id = "non-null",
                        PhysicalBounds = new PixelRect(10, 10, 26, 26),
                        Image = CreateTestImage(24, 24, 77)
                    }
                ]
            });
            Assert.True(saveWithNull.Succeeded);
            Assert.Equal(1, saveWithNull.SavedCount);
            Assert.Equal(1, saveWithNull.SkippedCount);
        }
        finally
        {
            if (File.Exists(parentSecret))
            {
                File.Delete(parentSecret);
            }
        }
    }

    [Fact]
    public void Save_EnforcesMaxPinCount24AndByteBudget()
    {
        PinWorkspaceSnapshotStore defaultCapStore = new(_tempDir);
        List<PinWorkspaceSnapshotItem> thirtyItems = [];
        for (int i = 0; i < 30; i++)
        {
            thirtyItems.Add(new PinWorkspaceSnapshotItem
            {
                Id = $"pin-{i:D2}",
                PhysicalBounds = new PixelRect(10 * i, 10, 20, 20),
                Image = CreateTestImage(16, 16, (byte)(i * 7))
            });
        }

        PinWorkspaceSnapshotSaveResult capResult = defaultCapStore.Save(new PinWorkspaceSnapshot { Items = thirtyItems });
        Assert.True(capResult.Succeeded);
        Assert.Equal(PinWorkspaceSnapshotStore.MaxPinCount, capResult.SavedCount);
        Assert.Equal(6, capResult.SkippedCount);
        Assert.Equal(24, defaultCapStore.GetSnapshotItemCount());
        Assert.Equal(24, Directory.GetFiles(_tempDir, "*.png").Length);

        // 严格字节上限测试（小预算下截断超出部分且总写入字节 <= 预算）
        string budgetDir = Path.Combine(_tempDir, "budget");
        PinWorkspaceSnapshotStore smallBudgetStore = new(budgetDir, maxPinCount: 24, maxTotalBytes: 2500);
        PinWorkspaceSnapshotSaveResult budgetResult = smallBudgetStore.Save(new PinWorkspaceSnapshot { Items = thirtyItems.Take(10).ToArray() });
        Assert.True(budgetResult.Succeeded);
        Assert.True(budgetResult.SavedCount > 0);
        Assert.True(budgetResult.SkippedCount > 0);
        Assert.True(budgetResult.TotalBytesWritten <= 2500);
    }

    [Fact]
    public void PinPreferences_DefaultsToSafeFalseAndRoundTripsThroughJsonAppConfigStore()
    {
        AppConfig defaultConfig = AppConfig.CreateDefault();
        Assert.False(defaultConfig.Pin.AutoSaveWorkspaceOnExit);

        string configPath = Path.Combine(_tempDir, "config.json");
        JsonAppConfigStore configStore = new(configPath);

        // 兼容旧版配置（无 pin 节点）默认归一化为 AutoSaveWorkspaceOnExit = false
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(configPath, """{ "schemaVersion": 1 }""");
        AppConfigLoadResult legacy = configStore.Load();
        Assert.True(legacy.LoadedFromDisk);
        Assert.False(legacy.Config.Pin.AutoSaveWorkspaceOnExit);

        // 显式开启后可稳定持久化与读回
        configStore.Save(legacy.Config with { Pin = new PinPreferences { AutoSaveWorkspaceOnExit = true } });
        AppConfigLoadResult reloaded = configStore.Load();
        Assert.True(reloaded.Config.Pin.AutoSaveWorkspaceOnExit);
    }

    [Fact]
    public void GetSnapshotItemCount_CachesManifestSignatureAndInvalidatesOnFileChangeSaveOrClear()
    {
        PinWorkspaceSnapshotStore store = new(_tempDir);

        // 1. 不存在 workspace.json 时：连续查询直接命中「不存在」轻缓存，0 次读盘
        Assert.Equal(0, store.GetSnapshotItemCount());
        Assert.Equal(0, store.GetSnapshotItemCount());
        Assert.Equal(0, store.ManifestReadCountForTesting);

        // 2. Save 写入 2 张贴图 -> 首次查询读盘 1 次，连续查询命中轻缓存不再重读反序列化 JSON
        PinWorkspaceSnapshotSaveResult saved = store.Save(new PinWorkspaceSnapshot
        {
            Items =
            [
                new PinWorkspaceSnapshotItem
                {
                    Id = "p1",
                    PhysicalBounds = new PixelRect(0, 0, 20, 20),
                    Image = CreateTestImage(16, 16, 1)
                },
                new PinWorkspaceSnapshotItem
                {
                    Id = "p2",
                    PhysicalBounds = new PixelRect(30, 0, 20, 20),
                    Image = CreateTestImage(16, 16, 2)
                }
            ]
        });
        Assert.True(saved.Succeeded);
        Assert.Equal(2, store.GetSnapshotItemCount());
        Assert.Equal(1, store.ManifestReadCountForTesting);

        Assert.Equal(2, store.GetSnapshotItemCount());
        Assert.Equal(2, store.GetSnapshotItemCount());
        Assert.Equal(1, store.ManifestReadCountForTesting);

        // 3. 外部修改 workspace.json 内容或时间戳 -> 轻缓存签名自动失效并重新解析
        string updatedJson = File.ReadAllText(store.ManifestFilePath) + "  ";
        DateTime futureUtc = File.GetLastWriteTimeUtc(store.ManifestFilePath).AddSeconds(5);
        File.WriteAllText(store.ManifestFilePath, updatedJson);
        File.SetLastWriteTimeUtc(store.ManifestFilePath, futureUtc);

        Assert.Equal(2, store.GetSnapshotItemCount());
        Assert.Equal(2, store.ManifestReadCountForTesting);
        Assert.Equal(2, store.GetSnapshotItemCount());
        Assert.Equal(2, store.ManifestReadCountForTesting);

        // 4. ClearSnapshot 后立即失效并返回 0，且不再重读盘
        store.ClearSnapshot();
        Assert.Equal(0, store.GetSnapshotItemCount());
        Assert.Equal(2, store.ManifestReadCountForTesting);
    }

    [Fact]
    public void GetSnapshotItemCount_WhenManifestTemporarilyLocked_DoesNotPoisonCacheAndRecoversAfterUnlock()
    {
        PinWorkspaceSnapshotStore store = new(_tempDir);
        PinWorkspaceSnapshotSaveResult saved = store.Save(new PinWorkspaceSnapshot
        {
            Items =
            [
                new PinWorkspaceSnapshotItem
                {
                    Id = "p1",
                    PhysicalBounds = new PixelRect(0, 0, 20, 20),
                    Image = CreateTestImage(16, 16, 1)
                },
                new PinWorkspaceSnapshotItem
                {
                    Id = "p2",
                    PhysicalBounds = new PixelRect(30, 0, 20, 20),
                    Image = CreateTestImage(16, 16, 2)
                }
            ]
        });
        Assert.True(saved.Succeeded);

        // 模拟杀毒软件或外部句柄瞬时独占锁定 workspace.json：触发 IOException 时返回 0 但不得污染缓存
        using (FileStream exclusiveLock = new(
            store.ManifestFilePath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            Assert.Equal(0, store.GetSnapshotItemCount());
            Assert.Equal(1, store.ManifestReadCountForTesting);
        }

        // 解锁后文件时间戳与大小均未变：必须重新读盘恢复真实项数 2，且后续命中缓存不再重读盘
        Assert.Equal(2, store.GetSnapshotItemCount());
        Assert.Equal(2, store.ManifestReadCountForTesting);

        Assert.Equal(2, store.GetSnapshotItemCount());
        Assert.Equal(2, store.ManifestReadCountForTesting);
    }

    private static CapturedImage CreateTestImage(int width, int height, byte seed)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = ((y * width) + x) * 4;
                pixels[i] = (byte)((seed + x * 3) & 0xFF);
                pixels[i + 1] = (byte)((seed + y * 5) & 0xFF);
                pixels[i + 2] = (byte)((seed + x + y) & 0xFF);
                pixels[i + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, width * 4, pixels);
    }
}
