using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Delivery;

public sealed class QueueCollageBeautifyTests : IDisposable
{
    private readonly string _tempDir;

    public QueueCollageBeautifyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotAppTests", "CollageBeautify", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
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
    public void QueuePreferences_ApplyBeautifyToCollage_DefaultsFalse_NormalizesAndBackwardCompatibleWithLegacyJson()
    {
        QueuePreferences defaultPrefs = new();
        Assert.False(defaultPrefs.ApplyBeautifyToCollage);
        Assert.False(defaultPrefs.Normalize().ApplyBeautifyToCollage);

        QueuePreferences enabled = new()
        {
            CollageLayout = (CollageLayout)99,
            ApplyBeautifyToCollage = true
        };
        QueuePreferences normalized = enabled.Normalize();
        Assert.Equal(CollageLayout.Vertical, normalized.CollageLayout);
        Assert.True(normalized.ApplyBeautifyToCollage);

        // 旧版 config.json 缺少 applyBeautifyToCollage 字段时平滑反序列化为 false，不触发损坏回退
        string configPath = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(
            configPath,
            """
            {
              "schemaVersion": 1,
              "queue": {
                "collageLayout": "Horizontal",
                "showCollageStepBadges": false,
                "pathFormatMode": "AtMention",
                "clearQueueAfterDelivery": true
              }
            }
            """);

        JsonAppConfigStore store = new(configPath);
        AppConfigLoadResult legacyLoaded = store.Load();
        Assert.True(legacyLoaded.LoadedFromDisk);
        Assert.False(legacyLoaded.RecoveredFromCorruption);
        Assert.Equal(CollageLayout.Horizontal, legacyLoaded.Config.Queue.CollageLayout);
        Assert.False(legacyLoaded.Config.Queue.ShowCollageStepBadges);
        Assert.Equal(AiPathFormatMode.AtMention, legacyLoaded.Config.Queue.PathFormatMode);
        Assert.True(legacyLoaded.Config.Queue.ClearQueueAfterDelivery);
        Assert.False(legacyLoaded.Config.Queue.ApplyBeautifyToCollage);

        // 开启后往返持久化正确保留
        AppConfig updated = legacyLoaded.Config with
        {
            Queue = legacyLoaded.Config.Queue with { ApplyBeautifyToCollage = true }
        };
        Assert.True(store.TrySave(updated, out string? error));
        Assert.Null(error);

        AppConfigLoadResult roundTripped = store.Load();
        Assert.True(roundTripped.LoadedFromDisk);
        Assert.True(roundTripped.Config.Queue.ApplyBeautifyToCollage);
    }

    [Fact]
    public void SelectionSessionState_OnBeautifyRequested_ResolvesHoverAndSelectedRects()
    {
        MonitorInfo primary = new(
            @"\\.\DISPLAY1",
            new PixelRect(0, 0, 1920, 1080),
            new PixelRect(0, 0, 1920, 1040),
            96,
            96,
            IsPrimary: true);
        PixelRect snappedWindow = new(120, 80, 640, 420);
        SelectionSessionState state = new(primary.PhysicalBounds, [primary], [snappedWindow]);

        state.OnPointerMove(10, 10);
        Assert.Equal(SelectionActionKind.None, state.OnBeautifyRequested().Kind);

        state.OnPointerMove(200, 200);
        SelectionAction hoverAction = state.OnBeautifyRequested();
        Assert.Equal(SelectionActionKind.BeautifySelection, hoverAction.Kind);
        Assert.Equal(snappedWindow, hoverAction.Selection);

        state.OnLeftButtonDown(300, 300);
        state.OnPointerMove(520, 460);
        state.OnLeftButtonUp(520, 460);
        SelectionAction selectedAction = state.OnBeautifyRequested();
        Assert.Equal(SelectionActionKind.BeautifySelection, selectedAction.Kind);
        Assert.Equal(state.Selection, selectedAction.Selection);
    }

    [Fact]
    public void DeliverSmartCollage_WithBeautifyOptions_ExpandsCanvasWithBeautifyBackgroundAndWritesClipboard()
    {
        DiskQueueImageStore store = new(_tempDir);
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(100, 60, b: 30, g: 40, r: 220));
        StagingQueueItem second = queue.Enqueue(CreateSolidImage(100, 60, b: 220, g: 50, r: 30));

        CollageOptions collageOptions = new()
        {
            Layout = CollageLayout.Vertical,
            ShowStepBadges = false,
            Padding = 8,
            Spacing = 6
        };

        QueueDeliveryResult rawResult = service.DeliverSmartCollage(collageOptions, clearQueueOnSuccess: false, beautifyOptions: null);
        Assert.True(rawResult.Succeeded);
        Assert.False(rawResult.IsBeautified);
        Assert.NotNull(rawResult.CollageResult);
        Assert.Equal([first.Id, second.Id], rawResult.EffectiveItemIds);

        BeautifyOptions beautifyOptions = new()
        {
            Background = BeautifyBackgroundPreset.PureWhite,
            Padding = BeautifyPaddingPreset.Balanced,
            CornerRadius = BeautifyCornerRadiusPreset.Rounded,
            Shadow = BeautifyShadowPreset.None,
            AspectRatio = BeautifyAspectRatio.Auto,
            WindowChrome = BeautifyWindowChromeStyle.None
        };

        QueueDeliveryResult beautifiedResult = service.DeliverSmartCollage(
            collageOptions,
            clearQueueOnSuccess: true,
            beautifyOptions: beautifyOptions);

        Assert.True(beautifiedResult.Succeeded);
        Assert.True(beautifiedResult.IsBeautified);
        Assert.Equal([first.Id, second.Id], beautifiedResult.EffectiveItemIds);
        Assert.Empty(queue.GetItemsSnapshot());
        Assert.NotNull(beautifiedResult.CollageResult);
        Assert.True(beautifiedResult.CollageResult.Image.Width > rawResult.CollageResult.Image.Width);
        Assert.True(beautifiedResult.CollageResult.Image.Height > rawResult.CollageResult.Image.Height);
        Assert.Equal(beautifiedResult.CollageResult.Image.Width, clipboard.LastImageWidth);
        Assert.Equal(beautifiedResult.CollageResult.Image.Height, clipboard.LastImageHeight);
        Assert.Equal(beautifiedResult.CollageResult.PngBytes, clipboard.LastImagePng);

        // 左上角 (2,2) 应为美化外壳 PureWhite 背景像素 (255,255,255)，区别于原始拼图 SoftCanvas (244,246,248)
        ReadOnlySpan<byte> px = beautifiedResult.CollageResult.Image.GetPixelBytes();
        int cornerIdx = (2 * beautifiedResult.CollageResult.Image.Stride) + (2 * 4);
        Assert.Equal(255, px[cornerIdx]);
        Assert.Equal(255, px[cornerIdx + 1]);
        Assert.Equal(255, px[cornerIdx + 2]);
        Assert.Equal(255, px[cornerIdx + 3]);
    }

    [Fact]
    public void DeliverSmartCollage_OversizedCollageWithBeautify_ClampsSafelyWithoutOom()
    {
        DiskQueueImageStore store = new(_tempDir);
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        // 构造超过 BeautifyLayoutMath.MaxOutputDimensionPixels (8192) 的超长拼图输入，验证自动安全钳位绝不抛 OOM
        _ = queue.Enqueue(CreateSolidImage(400, 4400, b: 40, g: 80, r: 120));
        _ = queue.Enqueue(CreateSolidImage(400, 4400, b: 120, g: 80, r: 40));

        CollageOptions collageOptions = new()
        {
            Layout = CollageLayout.Vertical,
            ShowStepBadges = false,
            Padding = 16,
            Spacing = 12
        };
        BeautifyOptions beautifyOptions = BeautifyOptions.Default with
        {
            Padding = BeautifyPaddingPreset.Spacious,
            Shadow = BeautifyShadowPreset.None
        };

        QueueDeliveryResult result = service.DeliverSmartCollage(collageOptions, clearQueueOnSuccess: false, beautifyOptions: beautifyOptions);

        Assert.True(result.Succeeded);
        Assert.True(result.IsBeautified);
        Assert.NotNull(result.CollageResult);
        Assert.True(result.CollageResult.Image.Width <= BeautifyLayoutMath.MaxOutputDimensionPixels);
        Assert.True(result.CollageResult.Image.Height <= BeautifyLayoutMath.MaxOutputDimensionPixels);
        Assert.True((long)result.CollageResult.Image.Width * result.CollageResult.Image.Height <= BeautifyLayoutMath.MaxOutputTotalPixels);
        Assert.Equal(result.CollageResult.Image.Width, clipboard.LastImageWidth);
        Assert.Equal(result.CollageResult.Image.Height, clipboard.LastImageHeight);
    }

    [Fact]
    public void BuildSmartCollageForPreview_DoesNotTouchClipboardOrClearQueue_AndRemoveDeliveredItemsPreservesNewItems()
    {
        DiskQueueImageStore store = new(_tempDir);
        StagingQueueController queue = new(store, new StagingQueueOptions { ThumbnailMaxEdge = 0 });
        FakeClipboardService clipboard = new();
        QueueDeliveryService service = new(queue, store, clipboard);

        // 空队列返回明确失败
        SmartCollagePreviewBuildResult emptyResult = service.BuildSmartCollageForPreview();
        Assert.False(emptyResult.Succeeded);
        Assert.Null(emptyResult.CollageResult);
        Assert.Empty(emptyResult.EffectiveItemIds);

        StagingQueueItem first = queue.Enqueue(CreateSolidImage(80, 40, b: 10, g: 20, r: 200));
        StagingQueueItem second = queue.Enqueue(CreateSolidImage(80, 40, b: 200, g: 20, r: 10));

        SmartCollagePreviewBuildResult preview = service.BuildSmartCollageForPreview(new CollageOptions
        {
            Layout = CollageLayout.Vertical,
            ShowStepBadges = false,
            Padding = 8,
            Spacing = 4
        });

        Assert.True(preview.Succeeded);
        Assert.NotNull(preview.CollageResult);
        Assert.Equal(96, preview.CollageResult.Image.Width);
        Assert.Equal(100, preview.CollageResult.Image.Height);
        Assert.Equal([first.Id, second.Id], preview.EffectiveItemIds);

        // 绝不触碰剪贴板也不清空队列
        Assert.Equal(0, clipboard.ImageWriteCount);
        Assert.Equal(2, queue.Count);

        // 预览期间用户新入队第 3 张，交付完成后按快照清理仅移除 first 与 second
        StagingQueueItem newlyCaptured = queue.Enqueue(CreateSolidImage(60, 60, b: 50, g: 180, r: 50));
        int removed = service.RemoveDeliveredItems(preview.EffectiveItemIds);

        Assert.Equal(2, removed);
        IReadOnlyList<StagingQueueItem> remaining = queue.GetItemsSnapshot();
        Assert.Single(remaining);
        Assert.Equal(newlyCaptured.Id, remaining[0].Id);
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
        public int ImageWriteCount { get; private set; }

        public byte[]? LastImagePng { get; private set; }

        public int LastImageWidth { get; private set; }

        public int LastImageHeight { get; private set; }

        public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes = default)
        {
            ImageWriteCount++;
            LastImageWidth = width;
            LastImageHeight = height;
            LastImagePng = pngBytes.ToArray();
            return true;
        }

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes)
        {
            ImageWriteCount++;
            LastImagePng = pngBytes.ToArray();
            return true;
        }

        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;

        public bool SetText(string text) => true;

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }
}
