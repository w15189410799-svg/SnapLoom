using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.App.Windows.Tests.Recording;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Queue;

public sealed class QueueBatchSaveTests
{
    private static readonly DateTimeOffset FixedTimestamp = new(2026, 12, 23, 15, 30, 0, TimeSpan.FromHours(8));

    [Fact]
    public void QueueDock_ClickDeliverSaveAllButton_SavesUniqueFilesInOrderWithZeroHistoryWriteAndRespectsAutoClear()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "SnapLoom_QueueBatchSave_" + Guid.NewGuid().ToString("N"));
        string cacheDir = Path.Combine(tempRoot, "cache");
        string outputDir = Path.Combine(tempRoot, "exports");
        string historyDir = Path.Combine(tempRoot, "history");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(outputDir);
        Directory.CreateDirectory(historyDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                DiskQueueImageStore store = new(cacheDir);
                StagingQueueController queue = new(store);
                FakeQueueClipboard clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);

                FakeClock clock = new(FixedTimestamp);
                DiskHistoryStore historyStore = new(historyDir, clock);

                ExportPreferences exportPrefs = new()
                {
                    DefaultFormat = ExportImageFormat.Jpeg,
                    JpegQuality = 86,
                    FileNameTemplate = "Batch_{yyyyMMdd}_{HHmmss}",
                    QuickSaveDirectory = outputDir
                };

                int startingCount = 0;
                int finishedCount = 0;
                QueueBatchSaveResult? lastCompleted = null;

                using QueueDockManager manager = new(
                    queue,
                    delivery,
                    monitors,
                    dispatcher,
                    flushDwmAction: static () => { },
                    initialPreferences: new QueuePreferences { ClearQueueAfterDelivery = false });
                manager.DeliveryStarting += () => startingCount++;
                manager.DeliveryFinished += () => finishedCount++;
                manager.BatchSaveCompleted += res => lastCompleted = res;
                manager.BatchSaveToFixedDirectoryHandler = items =>
                    App.BatchQuickSaveQueueCore(items, store, exportPrefs, lastSaveDirectory: null, FixedTimestamp);

                // 入队 3 张不同尺寸的图片（验证顺序与重名自动递增）
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 80, 60), 200, 40, 40), out _));
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 100, 70), 40, 180, 40), out _));
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 120, 80), 40, 80, 220), out _));
                Assert.NotNull(manager.DockWindow);
                Assert.True(manager.IsDockVisible);

                QueueDockWindow dock = manager.DockWindow!;
                dock.DeliverSaveAllButtonControl.RaiseEvent(
                    new RoutedEventArgs(Button.ClickEvent, dock.DeliverSaveAllButtonControl));

                Assert.Equal(1, startingCount);
                Assert.Equal(1, finishedCount);
                Assert.NotNull(lastCompleted);
                Assert.True(lastCompleted!.Succeeded);
                Assert.Equal(3, lastCompleted.SavedCount);
                Assert.Equal(outputDir, lastCompleted.TargetDirectory);
                Assert.Equal(3, lastCompleted.SavedFilePaths.Count);

                // 验证按显示顺序无覆盖递增落盘且均为合法 JPEG
                string[] expectedNames =
                [
                    "Batch_20261223_153000.jpg",
                    "Batch_20261223_153000_1.jpg",
                    "Batch_20261223_153000_2.jpg"
                ];
                int[] expectedWidths = [80, 100, 120];
                for (int i = 0; i < 3; i++)
                {
                    string filePath = lastCompleted.SavedFilePaths[i];
                    Assert.Equal(expectedNames[i], Path.GetFileName(filePath));
                    Assert.True(File.Exists(filePath));
                    byte[] diskBytes = File.ReadAllBytes(filePath);
                    Assert.Equal((byte)0xFF, diskBytes[0]);
                    Assert.Equal((byte)0xD8, diskBytes[1]);
                    CapturedImage? decoded = ImageCodec.DecodeImage(diskBytes);
                    Assert.NotNull(decoded);
                    Assert.Equal(expectedWidths[i], decoded!.Width);
                }

                // 严格零历史回环：批保存绝不写入历史库
                Assert.Equal(0, historyStore.GetStats().TotalCount);

                // ClearQueueAfterDelivery == false：保留队列并在胶囊内联横幅显示目标目录与数量
                Assert.Equal(3, manager.QueueCount);
                Assert.Contains("已保存 3 张图片至", dock.FeedbackBannerLabel, StringComparison.Ordinal);
                Assert.Contains(outputDir, dock.FeedbackBannerLabel, StringComparison.Ordinal);

                // 开启 ClearQueueAfterDelivery == true 后再次批量保存：文件继续递增 _3/_4/_5，队列自动清空并收起胶囊
                manager.ToggleClearQueueAfterDelivery();
                Assert.True(manager.ClearQueueAfterDelivery);
                dock.DeliverSaveAllButtonControl.RaiseEvent(
                    new RoutedEventArgs(Button.ClickEvent, dock.DeliverSaveAllButtonControl));

                Assert.Equal(2, startingCount);
                Assert.Equal(2, finishedCount);
                Assert.True(lastCompleted!.Succeeded);
                Assert.Equal(3, lastCompleted.SavedCount);
                Assert.Equal("Batch_20261223_153000_3.jpg", Path.GetFileName(lastCompleted.SavedFilePaths[0]));
                Assert.Equal("Batch_20261223_153000_5.jpg", Path.GetFileName(lastCompleted.SavedFilePaths[2]));
                Assert.Equal(0, manager.QueueCount);
                Assert.False(manager.IsDockVisible);
                Assert.Equal(0, historyStore.GetStats().TotalCount);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void BatchQuickSaveQueueCore_PartialReadFailure_ReportsChineseWarningAndDoesNotAutoClearQueue()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "SnapLoom_QueueBatchFail_" + Guid.NewGuid().ToString("N"));
        string cacheDir = Path.Combine(tempRoot, "cache");
        string outputDir = Path.Combine(tempRoot, "exports");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                DiskQueueImageStore store = new(cacheDir);
                StagingQueueController queue = new(store);
                FakeQueueClipboard clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);

                ExportPreferences prefs = new()
                {
                    DefaultFormat = ExportImageFormat.Png,
                    QuickSaveDirectory = outputDir,
                    FileNameTemplate = "Part_{yyyyMMdd}"
                };

                using QueueDockManager manager = new(
                    queue,
                    delivery,
                    monitors,
                    dispatcher,
                    flushDwmAction: static () => { },
                    initialPreferences: new QueuePreferences { ClearQueueAfterDelivery = true });
                manager.BatchSaveToFixedDirectoryHandler = items =>
                    App.BatchQuickSaveQueueCore(items, store, prefs, lastSaveDirectory: null, FixedTimestamp);

                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 64, 48), 50, 120, 200), out StagingQueueItem? first));
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 64, 48), 200, 120, 50), out StagingQueueItem? second));
                Assert.NotNull(first);
                Assert.NotNull(second);

                // 人为删除第二张缓存文件模拟部分读取失败
                File.Delete(second!.FilePath);

                QueueBatchSaveResult result = manager.DeliverBatchSaveToFixedDirectory();
                Assert.False(result.Succeeded);
                Assert.Equal(1, result.SavedCount);
                Assert.Single(result.SavedFilePaths);
                Assert.Contains("部分保存失败", result.Message, StringComparison.Ordinal);
                Assert.Equal(2, manager.QueueCount);
                Assert.True(manager.IsDockVisible);
            });
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private sealed class FakeQueueClipboard : IClipboardService
    {
        public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes = default) => true;

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes) => true;

        public bool SetText(string text) => true;

        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }
}
