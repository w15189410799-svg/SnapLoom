using System.IO;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class QueueCollageBeautifyPrivacyTests
{
    [Fact]
    public void SmartCollageBeautifyDelivery_EnforcesPrivacyGuardrails_AggregatesRedactions_AndCleansMetadata()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                HistoryPreferences prefs = new() { Enabled = true };
                DiskHistoryStore historyStore = new(Path.Combine(tempDir, "history"));
                using HistoryCoordinator history = new(historyStore, () => prefs);

                DiskQueueImageStore queueStore = new(Path.Combine(tempDir, "queue"));
                StagingQueueController queue = new(queueStore);
                using QueueHistoryMetadataTracker tracker = new(queue);
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, queueStore, clipboard);
                using QueueDockManager dock = new(
                    queue,
                    delivery,
                    new FakeMonitorService(Primary100),
                    dispatcher,
                    () => { },
                    new QueuePreferences { ApplyBeautifyToCollage = true, ClearQueueAfterDelivery = true });

                dock.BeautifyPreferencesProvider = () => BeautifyOptions.Default;
                dock.DeliveryStarting += tracker.BeginDeliveryScope;
                dock.DeliveryFinished += tracker.EndDeliveryScope;
                dock.DeliveryCompleted += result =>
                {
                    if (!result.Succeeded || result.Kind != QueueDeliveryKind.SmartCollage || !result.IsBeautified || result.CollageResult is null)
                    {
                        return;
                    }

                    CollageHistoryEvaluation eval = App.EvaluateCollageHistoryCore(
                        tracker,
                        result.EffectiveItemIds,
                        history,
                        prefs,
                        freezePreviewBinding: false);
                    if (!eval.ShouldSkipHistory)
                    {
                        _ = history.TryEnqueueCapture(new HistoryCaptureInput(
                            Image: result.CollageResult.Image,
                            DeliveryKinds: HistoryDeliveryKind.Beautify | HistoryDeliveryKind.Clipboard,
                            SourceWindowTitle: $"连拍美化拼图 ({result.DeliveredItemCount} 张)",
                            SourceProcessName: string.Empty,
                            PreEncodedPngBytes: result.CollageResult.PngBytes,
                            RedactionCount: eval.TotalRedactionCount));
                    }
                };

                // 1. 合法已脱敏源 (1 + 2 = 3) + 交付后清空 -> 仍精确聚合脱敏数并入库，交付结束后零残留
                EnqueueTracked(dock, tracker, history, prefs, "DocA - VS Code", "Code.exe", redactionCount: 1, r: 40);
                EnqueueTracked(dock, tracker, history, prefs, "DocB - VS Code", "Code.exe", redactionCount: 2, r: 80);
                Assert.Equal(2, tracker.TrackedCount);

                QueueDeliveryResult ok = dock.DeliverSmartCollage();
                Assert.True(ok.Succeeded);
                Assert.True(ok.IsBeautified);
                Assert.Equal(2, ok.EffectiveItemIds.Count);
                Assert.Equal(0, queue.Count);
                Assert.Equal(0, tracker.TrackedCount);
                Assert.Equal(0, tracker.PendingDeliveryRemovedCount);

                // 2. 混入密码管理器 / 无痕窗 / 暂停期间入队 / 画廊 bypassHistory 复现 / 事后新增排除进程 -> 全部拦截跳过
                EnqueueTracked(dock, tracker, history, prefs, "Normal", "Code.exe", redactionCount: 1, r: 50);
                EnqueueTracked(dock, tracker, history, prefs, "Vault - KeePass", "KeePass.exe", redactionCount: 1, r: 100);
                Assert.True(dock.DeliverSmartCollage().Succeeded);
                Assert.Equal(0, tracker.TrackedCount);

                EnqueueTracked(dock, tracker, history, prefs, "Bank - InPrivate - Microsoft Edge", "msedge.exe", redactionCount: 0, r: 110);
                Assert.True(dock.DeliverSmartCollage().Succeeded);

                history.PauseFor(TimeSpan.FromMinutes(15));
                EnqueueTracked(dock, tracker, history, prefs, "Secret Tab", "chrome.exe", redactionCount: 0, r: 120);
                history.Resume();
                Assert.True(dock.DeliverSmartCollage().Succeeded);

                EnqueueTracked(dock, tracker, history, prefs, "Replayed", "Code.exe", redactionCount: 1, r: 130, bypassHistory: true);
                Assert.True(dock.DeliverSmartCollage().Succeeded);

                // 事后在设置新增自定义排除进程，交付时按最新配置重估仍必须拦截
                EnqueueTracked(dock, tracker, history, prefs, "Internal Tool", "InternalVault.exe", redactionCount: 0, r: 140);
                prefs = new HistoryPreferences { Enabled = true, ExcludedProcessNames = ["InternalVault.exe"] };
                Assert.True(dock.DeliverSmartCollage().Succeeded);

                // 手动清空同样立即清理不残留
                EnqueueTracked(dock, tracker, history, prefs, "Temp", "Code.exe", redactionCount: 0, r: 150);
                Assert.Equal(1, tracker.TrackedCount);
                dock.ClearQueue();
                Assert.Equal(0, tracker.TrackedCount);
                Assert.Equal(0, tracker.PendingDeliveryRemovedCount);

                Assert.True(history.FlushAndStop());
                HistoryEntry stored = Assert.Single(historyStore.Query(new HistoryQuery()));
                Assert.Equal(3, stored.RedactionCount);
                Assert.True(stored.IsRedacted);
                Assert.Single(historyStore.Query(new HistoryQuery(Filter: HistoryFilterKind.Redacted)));
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void SmartCollagePreview_AndPinBeautifyCompareEnqueue_PreservePrivacyAndRedactions()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                HistoryPreferences prefs = new() { Enabled = true };
                DiskHistoryStore historyStore = new(Path.Combine(tempDir, "history"));
                using HistoryCoordinator history = new(historyStore, () => prefs);

                DiskQueueImageStore queueStore = new(Path.Combine(tempDir, "queue"));
                StagingQueueController queue = new(queueStore);
                using QueueHistoryMetadataTracker tracker = new(queue);
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, queueStore, clipboard);
                using QueueDockManager dock = new(queue, delivery, new FakeMonitorService(Primary100), dispatcher, () => { });

                using PinWindowManager pinManager = new(
                    new FakeMonitorService(Primary100),
                    copyImageAction: _ => true,
                    beautifyDeliveredHandler: (title, proc, binding, img, kind, redactions) =>
                        _ = App.TryRecordBeautifyDeliveryCore(history, title, proc, binding, img, kind, redactionCount: redactions),
                    pushToQueueWithContextAction: (img, ctx) =>
                    {
                        if (!dock.TryEnqueue(img, out StagingQueueItem? item) || item is null)
                        {
                            return false;
                        }

                        tracker.RecordItem(item.Id, QueueHistoryMetadataTracker.CreateItemMetadata(
                            history,
                            prefs,
                            ctx?.SourceWindowTitle,
                            ctx?.SourceProcessName,
                            ctx?.RedactionCount ?? 0,
                            ctx?.HistoryBinding,
                            additionalSources: ctx?.AdditionalSources));
                        return true;
                    });

                // 1. 正常带脱敏标注的贴图通过 PushToQueue + 批量快照入队 -> 拼图美化预览复制后保留聚合脱敏计数 (1 + 1 = 2)
                AnnotationItem mosaic = new MosaicRectAnnotation(
                    new PixelRect(10, 10, 40, 20),
                    BlockSize: 8,
                    IsAutoRedacted: true,
                    AutoRedactionLabel: "API Key");
                PinWindow redactedPin = pinManager.PinAtSelection(
                    CreateSolidImage(new PixelRect(0, 0, 100, 70), r: 50, g: 130, b: 200),
                    initialAnnotations: [mosaic],
                    sourceWindowTitle: "Config - VS Code",
                    sourceProcessName: "Code.exe",
                    historyBinding: new HistoryPinBinding());

                Assert.True(redactedPin.PushToQueue());
                PinQueueSnapshotItem batchSnapshot = Assert.Single(pinManager.GetSnapshotItemsForQueue());
                Assert.Equal(1, batchSnapshot.Context.RedactionCount);
                Assert.True(dock.TryEnqueue(batchSnapshot.Image, out StagingQueueItem? batchItem) && batchItem is not null);
                tracker.RecordItem(batchItem.Id, QueueHistoryMetadataTracker.CreateItemMetadata(
                    history,
                    prefs,
                    batchSnapshot.Context.SourceWindowTitle,
                    batchSnapshot.Context.SourceProcessName,
                    batchSnapshot.Context.RedactionCount,
                    batchSnapshot.Context.HistoryBinding));

                SmartCollagePreviewBuildResult allowedPreview = delivery.BuildSmartCollageForPreview();
                Assert.True(allowedPreview.Succeeded);
                CollageHistoryEvaluation allowedEval = App.EvaluateCollageHistoryCore(
                    tracker,
                    allowedPreview.EffectiveItemIds,
                    history,
                    prefs,
                    freezePreviewBinding: true);
                Assert.False(allowedEval.ShouldSkipHistory);
                Assert.Null(allowedEval.PreviewHistoryBinding);
                Assert.Equal(2, allowedEval.TotalRedactionCount);

                BeautifyPreviewWindow allowedWin = pinManager.OpenBeautifyWindowForImage(
                    allowedPreview.CollageResult!.Image,
                    sourceWindowTitle: "连拍拼图 (2 张)",
                    sourceHistoryBinding: allowedEval.PreviewHistoryBinding,
                    sourceRedactionCount: allowedEval.TotalRedactionCount,
                    allowPushToQueue: false);
                Assert.True(allowedWin.CopyBeautifiedImage());
                dock.ClearQueue();

                // 2. 被排除贴图 / 双图对比窗（含敏感源）入队 -> 拼图预览冻结排除绑定，复制绝不写入历史库
                HistoryPinBinding excludedBinding = new();
                excludedBinding.MarkExcludedFromHistory();
                PinWindow secretPin = pinManager.PinAtSelection(
                    CreateSolidImage(new PixelRect(120, 0, 100, 70), r: 200, g: 40, b: 40),
                    sourceWindowTitle: "Vault - KeePass",
                    sourceProcessName: "KeePass.exe",
                    historyBinding: excludedBinding);

                PinCompareWindow compareWin = pinManager.OpenCompareWindow(redactedPin, secretPin);
                Assert.True(compareWin.PushCurrentViewToQueue());

                SmartCollagePreviewBuildResult blockedPreview = delivery.BuildSmartCollageForPreview();
                Assert.True(blockedPreview.Succeeded);
                CollageHistoryEvaluation blockedEval = App.EvaluateCollageHistoryCore(
                    tracker,
                    blockedPreview.EffectiveItemIds,
                    history,
                    prefs,
                    freezePreviewBinding: true);
                Assert.True(blockedEval.ShouldSkipHistory);
                Assert.True(blockedEval.PreviewHistoryBinding?.IsExcludedFromHistory);

                BeautifyPreviewWindow blockedWin = pinManager.OpenBeautifyWindowForImage(
                    blockedPreview.CollageResult!.Image,
                    sourceWindowTitle: "连拍拼图 (1 张)",
                    sourceHistoryBinding: blockedEval.PreviewHistoryBinding,
                    sourceRedactionCount: blockedEval.TotalRedactionCount,
                    allowPushToQueue: false);
                Assert.True(blockedWin.CopyBeautifiedImage());

                Assert.True(history.FlushAndStop());
                HistoryEntry single = Assert.Single(historyStore.Query(new HistoryQuery()));
                Assert.Equal(2, single.RedactionCount);
                Assert.True(single.IsRedacted);

                pinManager.CloseAll();
                dock.ClearQueue();
                Assert.Equal(0, tracker.TrackedCount);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static void EnqueueTracked(
        QueueDockManager dock,
        QueueHistoryMetadataTracker tracker,
        HistoryCoordinator history,
        HistoryPreferences prefs,
        string title,
        string processName,
        int redactionCount,
        byte r,
        bool bypassHistory = false)
    {
        Assert.True(dock.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 80, 50), r: r, g: 100, b: 160), out StagingQueueItem? item));
        Assert.NotNull(item);
        tracker.RecordItem(item.Id, QueueHistoryMetadataTracker.CreateItemMetadata(
            history,
            prefs,
            title,
            processName,
            redactionCount,
            bypassHistory: bypassHistory));
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "SnapLoom_CollagePrivacy_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public bool SetImage(ReadOnlySpan<byte> bgraPixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes = default) => true;

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes) => true;

        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;

        public bool SetText(string text) => true;

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }
}
