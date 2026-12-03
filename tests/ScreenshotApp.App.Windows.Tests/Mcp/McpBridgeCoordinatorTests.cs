using System.Globalization;
using System.IO;
using ScreenshotApp.App.Windows.Mcp;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Mcp;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Mcp;

public sealed class McpBridgeCoordinatorTests
{
    [Fact]
    public void SyncPreferences_DefaultDisabledNeverCreatesServer_HotToggleStartsAndDisposes()
    {
        using TempQueueContext ctx = new();
        McpPreferences prefs = new();
        int factoryCalls = 0;
        FakeMcpIpcServer? createdServer = null;

        using McpBridgeCoordinator coordinator = new(
            preferencesProvider: () => prefs,
            stagingQueue: ctx.Queue,
            imageStore: ctx.Store,
            serverFactory: () =>
            {
                factoryCalls++;
                createdServer = new FakeMcpIpcServer();
                return createdServer;
            },
            isCaptureBusyProvider: () => false,
            promptPresenter: (_, _) => Task.FromResult(McpCapturePromptDecision.Declined),
            interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)));

        coordinator.SyncPreferences(prefs);
        Assert.Equal(0, factoryCalls);
        Assert.False(coordinator.IsListening);

        prefs = prefs with { Enabled = true };
        coordinator.SyncPreferences(prefs);
        Assert.Equal(1, factoryCalls);
        Assert.True(coordinator.IsListening);
        Assert.NotNull(createdServer);
        Assert.True(createdServer!.IsListening);

        prefs = prefs with { Enabled = false };
        coordinator.SyncPreferences(prefs);
        Assert.False(coordinator.IsListening);
        Assert.True(createdServer.WasDisposed);
    }

    [Fact]
    public async Task PrivacyIsolation_NeverExposesUnstagedFiles_AndCleansMetadataOnQueueRemoval()
    {
        using TempQueueContext ctx = new();
        CapturedImage unstagedImage = CreateSolidImage(100, 80, 200, 10, 10);
        string unstagedPath = ctx.Store.SavePng(
            ImageCodec.EncodePng(unstagedImage),
            ctx.Clock.GetUtcNow(),
            999,
            Guid.NewGuid());
        Assert.True(File.Exists(unstagedPath));

        using McpBridgeCoordinator coordinator = CreateCoordinator(ctx, new McpPreferences { Enabled = true });

        // 队列为空时，未入队的磁盘文件绝不暴露。
        McpIpcFrame emptyListFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Cursor")));
        McpListStagedCapturesResponse emptyList = McpIpcProtocol.DeserializeJson<McpListStagedCapturesResponse>(emptyListFrame.Payload);
        Assert.Empty(emptyList.Items);

        // 显式入队并记录元信息后才可见。
        StagingQueueItem staged = ctx.Queue.Enqueue(CreateSolidImage(320, 200, 30, 140, 220));
        coordinator.RecordStagedCaptureMetadata(staged.Id, "VS Code - Main.cs", redactionCount: 3);

        McpIpcFrame listFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Cursor")));
        McpListStagedCapturesResponse list = McpIpcProtocol.DeserializeJson<McpListStagedCapturesResponse>(listFrame.Payload);
        McpStagedCaptureMetadata item = Assert.Single(list.Items);
        Assert.Equal(staged.Id.ToString("D"), item.Id);
        Assert.Equal("VS Code - Main.cs", item.SourceWindow);
        Assert.True(item.Redacted);
        Assert.Equal(3, item.RedactionCount);

        // 移除队列项后，纯内存元信息自动清理。
        Assert.True(ctx.Queue.RemoveById(staged.Id));
        Assert.False(coordinator.TryGetStagedCaptureMetadata(staged.Id, out _));
    }

    [Fact]
    public async Task GetCaptureContext_ResolvesPrefixAndLatest_ProtectsCache_AndSupportsImageAndOcr()
    {
        using TempQueueContext ctx = new();
        StagingQueueItem first = ctx.Queue.Enqueue(CreateSolidImage(240, 160, 10, 80, 160));
        ctx.Clock.Advance(TimeSpan.FromSeconds(5));
        StagingQueueItem second = ctx.Queue.Enqueue(CreateSolidImage(400, 300, 50, 120, 90));

        StubOcrService ocr = new("Secret OCR line");
        using McpBridgeCoordinator coordinator = CreateCoordinator(ctx, new McpPreferences { Enabled = true }, ocrService: ocr);
        coordinator.RecordStagedCaptureMetadata(first.Id, "Terminal", redactionCount: 0);
        coordinator.RecordStagedCaptureMetadata(second.Id, "Browser", redactionCount: 1);

        string shortPrefix = first.Id.ToString("N")[..8];
        McpIpcFrame prefixRespFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.GetCaptureContextRequest,
                new McpGetCaptureContextRequest("Claude", shortPrefix, IncludeImage: true, MaxEdge: 1568, IncludeOcr: true)));
        McpGetCaptureContextResponse prefixResp = McpIpcProtocol.DeserializeJson<McpGetCaptureContextResponse>(prefixRespFrame.Payload);

        Assert.True(prefixResp.Found);
        Assert.Equal(first.Id.ToString("D"), prefixResp.Capture!.Id);
        Assert.Equal("inline_base64", prefixResp.ImageDelivery);
        Assert.NotNull(prefixResp.Image);
        Assert.Equal("image/png", prefixResp.Image!.MimeType);
        Assert.Equal("ok", prefixResp.OcrStatus);
        Assert.Equal("Secret OCR line", prefixResp.OcrText);

        // 审计日志绝不留存敏感 OCR 原文或 Base64 字节。
        McpAuditEntry latestAudit = coordinator.GetAuditSnapshot()[0];
        Assert.DoesNotContain("Secret OCR line", latestAudit.Summary, StringComparison.Ordinal);

        // 清空队列后立即 PruneCache：已通过 MCP 返回路径的 first.FilePath 必须仍在保护窗口中未被删！
        _ = ctx.Queue.Clear();
        ctx.Clock.Advance(TimeSpan.FromMinutes(2));
        _ = ctx.Queue.PruneCache();
        Assert.True(File.Exists(first.FilePath));
    }

    private static McpBridgeCoordinator CreateCoordinator(
        TempQueueContext ctx,
        McpPreferences prefs,
        IOcrService? ocrService = null)
    {
        return new McpBridgeCoordinator(
            preferencesProvider: () => prefs,
            stagingQueue: ctx.Queue,
            imageStore: ctx.Store,
            serverFactory: () => new FakeMcpIpcServer(),
            isCaptureBusyProvider: () => false,
            promptPresenter: (_, _) => Task.FromResult(McpCapturePromptDecision.Declined),
            interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)),
            ocrService: ocrService,
            timeProvider: ctx.Clock);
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

    internal sealed class TempQueueContext : IDisposable
    {
        public string TempDir { get; } = Path.Combine(Path.GetTempPath(), $"SnapLoomMcpAppTest_{Guid.NewGuid():N}");

        public FakeTimeProvider Clock { get; } = new(DateTimeOffset.Parse("2026-04-01T12:00:00Z", CultureInfo.InvariantCulture));

        public DiskQueueImageStore Store { get; }

        public StagingQueueController Queue { get; }

        public TempQueueContext()
        {
            Directory.CreateDirectory(TempDir);
            Store = new DiskQueueImageStore(
                TempDir,
                new QueueCacheOptions { RetentionPeriod = TimeSpan.FromSeconds(10) },
                Clock);
            Queue = new StagingQueueController(
                Store,
                new StagingQueueOptions
                {
                    DeliveryProtectionWindow = TimeSpan.FromMinutes(10)
                },
                Clock);
        }

        public void Dispose()
        {
            if (Directory.Exists(TempDir))
            {
                try
                {
                    Directory.Delete(TempDir, recursive: true);
                }
                catch
                {
                    // Ignore transient cleanup race.
                }
            }
        }
    }

    internal sealed class FakeMcpIpcServer : IMcpIpcServer
    {
        public string PipeName => "SnapLoom.Mcp.Fake";

        public bool IsListening { get; private set; }

        public bool WasDisposed { get; private set; }

        public void StartListening(Func<McpIpcFrame, CancellationToken, Task<McpIpcFrame>> requestHandler)
        {
            IsListening = true;
        }

        public void StopListening()
        {
            IsListening = false;
        }

        public void Dispose()
        {
            IsListening = false;
            WasDisposed = true;
        }
    }

    internal sealed class StubOcrService(string recognizedText) : IOcrService
    {
        public OcrAvailability GetAvailability() => new(true, "en-US", null);

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            OcrLine line = new(recognizedText, [new OcrWord(recognizedText, new PixelRect(0, 0, 50, 16))], new PixelRect(0, 0, 50, 16));
            return Task.FromResult(OcrRecognitionResult.Success("en-US", [line]));
        }
    }

    internal sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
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
