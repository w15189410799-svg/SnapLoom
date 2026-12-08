using System.IO;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryCoordinatorTests
{
    [Fact]
    public void DisabledHistory_NeverStartsBackgroundChannelOrCreatesDirectory()
    {
        string tempDir = CreateTempDir();
        try
        {
            DiskHistoryStore store = new(tempDir);
            HistoryPreferences disabledPrefs = new() { Enabled = false };
            using HistoryCoordinator coordinator = new(store, () => disabledPrefs);

            bool accepted = coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                CreatePatternImage(40, 40),
                HistoryDeliveryKind.Clipboard,
                SourceWindowTitle: "Notes",
                SourceProcessName: "notepad.exe"));

            Assert.False(accepted);
            Assert.False(coordinator.HasBackgroundPipelineStarted);
            Assert.True(coordinator.FlushAndStop(TimeSpan.FromMilliseconds(1500)));
            Assert.False(Directory.Exists(tempDir));
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void AsyncEnqueueAndIdempotentShutdownFlush_PersistsEntryAndFiresFirstNoticeOnce()
    {
        string tempDir = CreateTempDir();
        FakeClock clock = new(new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryPreferences prefs = new() { Enabled = true, HasShownFirstCaptureNotice = false };
            int noticeCount = 0;

            using HistoryCoordinator coordinator = new(
                store,
                () => prefs,
                clock,
                onFirstCaptureStored: _ =>
                {
                    Interlocked.Increment(ref noticeCount);
                    prefs = prefs with { HasShownFirstCaptureNotice = true };
                });

            CapturedImage img1 = CreateSolidImage(48, 36, 30, 120, 210);
            CapturedImage img2 = CreateSolidImage(48, 36, 200, 80, 40);

            Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img1,
                HistoryDeliveryKind.Clipboard,
                SourceWindowTitle: "Spec.md",
                SourceProcessName: "Code.exe")));
            Assert.True(coordinator.HasBackgroundPipelineStarted);

            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img2,
                HistoryDeliveryKind.FileSave,
                SourceWindowTitle: "Design.png",
                SourceProcessName: "Code.exe")));

            int shutdownFlag = 0;
            Assert.True(App.FlushHistoryBeforeShutdownOnce(ref shutdownFlag, coordinator));
            Assert.False(App.FlushHistoryBeforeShutdownOnce(ref shutdownFlag, coordinator));
            Assert.True(coordinator.FlushAndStop());

            Assert.Equal(1, noticeCount);
            Assert.Equal(2, store.GetEntries().Count);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void PinToScreen_BakesInitialAnnotationsOffThread_NeverPersistsUnredactedRawImage()
    {
        string tempDir = CreateTempDir();
        FakeClock clock = new(new DateTimeOffset(2026, 12, 4, 15, 10, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryPreferences prefs = new() { Enabled = true };
            using HistoryCoordinator coordinator = new(store, () => prefs, clock);

            CapturedImage rawImage = CreatePatternImage(64, 64);
            byte[] rawPngBytes = ImageCodec.EncodePng(rawImage);
            IReadOnlyList<AnnotationItem> localAnnotations =
            [
                new MosaicRectAnnotation(
                    new PixelRect(8, 8, 48, 48),
                    BlockSize: 16,
                    IsAutoRedacted: true,
                    AutoRedactionLabel: "密钥")
            ];
            CapturedImage expectedBaked = AnnotationRenderer.RenderLocal(rawImage, localAnnotations);
            byte[] expectedBakedPng = ImageCodec.EncodePng(expectedBaked);
            Assert.NotEqual(rawPngBytes, expectedBakedPng);

            HistoryPinBinding pinBinding = new();
            Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                Image: rawImage,
                DeliveryKinds: HistoryDeliveryKind.Pin,
                SourceWindowTitle: "Secrets.env - Code",
                SourceProcessName: "Code.exe",
                PreEncodedPngBytes: rawPngBytes, // 即使误传未打码缓存，后台仍必须忽略并强制烘焙
                LocalAnnotations: localAnnotations,
                RedactionCount: 1,
                PinBinding: pinBinding)));

            Assert.True(coordinator.FlushAndStop());

            HistoryEntry stored = Assert.Single(store.GetEntries());
            Assert.Equal(stored.Id, pinBinding.EntryId);
            Assert.True(stored.IsRedacted);
            Assert.Equal(1, stored.RedactionCount);
            Assert.Equal(DiskHistoryStore.ComputeSha256Hex(expectedBakedPng), stored.Sha256Hex);
            Assert.NotEqual(DiskHistoryStore.ComputeSha256Hex(rawPngBytes), stored.Sha256Hex);

            Assert.True(store.TryGetImagePath(stored, out string imagePath));
            Assert.Equal(expectedBakedPng, File.ReadAllBytes(imagePath));
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void PinSecondaryDelivery_OverwritesEntryAndClearsOcrWhenModified_AndDedupesWhenUnchanged()
    {
        string tempDir = CreateTempDir();
        FakeClock clock = new(new DateTimeOffset(2026, 12, 4, 15, 20, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryPreferences prefs = new() { Enabled = true };
            using HistoryCoordinator coordinator = new(store, () => prefs, clock);

            CapturedImage initialImage = CreatePatternImage(64, 64);
            HistoryPinBinding pinBinding = new();

            Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                initialImage,
                HistoryDeliveryKind.Pin,
                SourceWindowTitle: "Terminal",
                SourceProcessName: "WindowsTerminal.exe",
                PinBinding: pinBinding)));

            // 1. 像素未变二次复制 -> 合并 DeliveryKinds，不产生重复条目
            clock.Advance(TimeSpan.FromMinutes(15));
            Assert.True(coordinator.TryEnqueuePinSecondaryDelivery(new HistoryPinDeliveryInput(
                initialImage,
                HistoryDeliveryKind.Clipboard,
                pinBinding,
                "Terminal",
                "WindowsTerminal.exe")));

            // 2. 用户主动对已烘焙成图取字 -> 回写 OCR
            Assert.True(coordinator.TryEnqueueActiveOcrTextUpdate(pinBinding, "token=abc123 visible"));

            // 3. 用户在贴图内施加二次脱敏并保存 -> 原地覆写条目、更新哈希并清空旧 OCR
            CapturedImage redactedComposite = AnnotationRenderer.RenderLocal(
                initialImage,
                [new MosaicRectAnnotation(new PixelRect(0, 0, 64, 32), BlockSize: 16, IsAutoRedacted: true)]);
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.True(coordinator.TryEnqueuePinSecondaryDelivery(new HistoryPinDeliveryInput(
                redactedComposite,
                HistoryDeliveryKind.FileSave,
                pinBinding,
                "Terminal",
                "WindowsTerminal.exe",
                RedactionCount: 1)));

            Assert.True(coordinator.FlushAndStop());

            HistoryEntry entry = Assert.Single(store.GetEntries());
            Assert.Equal(pinBinding.EntryId, entry.Id);
            Assert.Equal(HistoryDeliveryKind.Pin | HistoryDeliveryKind.Clipboard | HistoryDeliveryKind.FileSave, entry.DeliveryKinds);
            Assert.True(entry.IsRedacted);
            Assert.Equal(1, entry.RedactionCount);
            Assert.Null(entry.OcrText);
            Assert.Null(entry.OcrUpdatedAtUtc);
            Assert.Equal(DiskHistoryStore.ComputeSha256Hex(ImageCodec.EncodePng(redactedComposite)), entry.Sha256Hex);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void SensitiveWindowPin_AndPause15Minutes_AndBypassHistory_AreStrictlyEnforced()
    {
        string tempDir = CreateTempDir();
        FakeClock clock = new(new DateTimeOffset(2026, 12, 4, 16, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryPreferences prefs = new() { Enabled = true, SkipSensitiveWindows = true };
            using HistoryCoordinator coordinator = new(store, () => prefs, clock);

            CapturedImage img = CreateSolidImage(32, 32, 40, 140, 220);

            // 1. 敏感窗口（1Password）贴图及后续二次导出均被严格拦截
            HistoryPinBinding sensitivePin = new();
            Assert.False(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img, HistoryDeliveryKind.Pin, "Vault", "1Password.exe", PinBinding: sensitivePin)));
            Assert.True(sensitivePin.IsExcludedFromHistory);
            Assert.False(coordinator.TryEnqueuePinSecondaryDelivery(new HistoryPinDeliveryInput(
                img, HistoryDeliveryKind.Clipboard, sensitivePin, "Vault", "1Password.exe")));

            // 2. 临时暂停 15 分钟生效，到期后自动恢复
            coordinator.PauseFor(HistoryCoordinator.DefaultPauseDuration);
            Assert.True(coordinator.IsPaused);
            Assert.False(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img, HistoryDeliveryKind.Clipboard, "Doc", "Code.exe")));

            clock.Advance(TimeSpan.FromMinutes(14));
            Assert.True(coordinator.IsPaused);
            Assert.False(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img, HistoryDeliveryKind.Clipboard, "Doc", "Code.exe")));

            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.False(coordinator.IsPaused);

            // 3. 显式 bypassHistory: true（供 Task 46 历史画廊复现防回环）跳过写入
            Assert.False(coordinator.TryEnqueueCapture(
                new HistoryCaptureInput(img, HistoryDeliveryKind.Clipboard, "Doc", "Code.exe"),
                bypassHistory: true));

            // 4. 恢复后普通截屏正常入库
            Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img, HistoryDeliveryKind.Clipboard, "Doc", "Code.exe")));

            Assert.True(coordinator.FlushAndStop());
            Assert.Single(store.GetEntries());

            coordinator.ClearHistory();
            Assert.Empty(store.GetEntries());
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    internal static CapturedImage CreateSolidImage(int width, int height, byte r, byte g, byte b)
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

    internal static CapturedImage CreatePatternImage(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * stride) + (x * 4);
                bool stripe = ((x / 2) + (y / 2)) % 2 == 0;
                pixels[i] = stripe ? (byte)20 : (byte)240;
                pixels[i + 1] = stripe ? (byte)30 : (byte)240;
                pixels[i + 2] = stripe ? (byte)220 : (byte)240;
                pixels[i + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    internal static string CreateTempDir() => Path.Combine(Path.GetTempPath(), $"snaploom_app_hist_{Guid.NewGuid():N}");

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

    internal sealed class FakeClock(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc.ToUniversalTime();

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
