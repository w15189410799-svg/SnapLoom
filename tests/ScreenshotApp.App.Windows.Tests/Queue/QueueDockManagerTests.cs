using System.IO;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Queue;

public sealed class QueueDockManagerTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo LeftSecondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 200, 1920, 1080),
        new PixelRect(-1920, 200, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void QueueDock_NoActivateStyle_SecondaryMonitorDocking_SuspendResumeAndReorderWorkEndToEnd()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            string tempDir = CreateTempCacheDirectory();
            try
            {
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController queue = new(store);
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(Primary150, LeftSecondary100);

                int dwmFlushes = 0;
                using QueueDockManager manager = new(queue, delivery, monitors, dispatcher, () => dwmFlushes++);

                Assert.False(manager.IsDockVisible);
                Assert.False(manager.ClearQueueAfterDelivery);

                // 入队第 1 张（落在负坐标副屏）-> 胶囊必须不抢焦点地浮现在副屏工作区右下角（任务栏上方）
                CapturedImage img1 = CreateSolidImage(new PixelRect(-800, 300, 120, 80), 220, 50, 50);
                Assert.True(manager.TryEnqueue(img1, out StagingQueueItem? item1));
                Assert.NotNull(item1);

                Assert.True(manager.IsDockVisible);
                Assert.Equal(1, manager.QueueCount);
                Assert.NotNull(manager.DockWindow);
                Assert.False(manager.DockWindow.ShowActivated);
                Assert.False(manager.DockWindow.IsActive);
                Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(manager.DockWindow.WindowHandle));

                // 校验真实 Win32 HWND 物理位置与工作区边界（非仅校验管理器缓存字段）
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(manager.DockWindow.WindowHandle, out PixelRect actualDockRect));
                PixelRect dockBounds = manager.LastDockPhysicalBounds;
                Assert.Equal(dockBounds.X, actualDockRect.X);
                Assert.Equal(dockBounds.Y, actualDockRect.Y);
                Assert.True(actualDockRect.Left >= LeftSecondary100.WorkAreaBounds.Left);
                Assert.True(actualDockRect.Right <= LeftSecondary100.WorkAreaBounds.Right);
                Assert.True(actualDockRect.Bottom <= LeftSecondary100.WorkAreaBounds.Bottom);

                // 抓屏前避让隐藏 + DWM 刷新；抓屏期间入队第 2 张不闪现；抓屏结束后一次性恢复展示 2 张
                manager.SuspendForCapture();
                Assert.False(manager.IsDockVisible);
                Assert.Equal(1, dwmFlushes);

                CapturedImage img2 = CreateSolidImage(new PixelRect(-700, 320, 100, 90), 50, 180, 70);
                Assert.True(manager.TryEnqueue(img2, out StagingQueueItem? item2));
                Assert.NotNull(item2);
                Assert.False(manager.IsDockVisible);

                manager.ResumeAfterCapture();
                Assert.True(manager.IsDockVisible);
                Assert.False(manager.DockWindow.IsActive);
                Assert.Equal(2, manager.DockWindow.RenderedItemCount);

                // 拖拽重排 + 单张删除
                manager.MoveItem(item2.Id, 0);
                IReadOnlyList<StagingQueueItem> reordered = queue.GetItemsSnapshot();
                Assert.Equal(item2.Id, reordered[0].Id);
                Assert.Equal(item1.Id, reordered[1].Id);

                // 模拟用户拖动到负坐标副屏左外侧 -> 自动钳位回可见工作区并同步更新真实 HWND 坐标
                manager.CommitUserDragPosition(new PixelRect(-2600, 1400, actualDockRect.Width, actualDockRect.Height));
                Assert.True(manager.HasUserCustomPosition);
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(manager.DockWindow.WindowHandle, out PixelRect clampedHwndRect));
                Assert.Equal(LeftSecondary100.WorkAreaBounds.Left + 8, clampedHwndRect.X);
                Assert.Equal(manager.LastDockPhysicalBounds.X, clampedHwndRect.X);
                Assert.Equal(manager.LastDockPhysicalBounds.Y, clampedHwndRect.Y);
                Assert.True(clampedHwndRect.Bottom <= LeftSecondary100.WorkAreaBounds.Bottom);

                // 重置回默认停靠位
                manager.ShowAndRecenterDock();
                Assert.False(manager.HasUserCustomPosition);
                Assert.True(manager.LastDockPhysicalBounds.Right <= LeftSecondary100.WorkAreaBounds.Right);

                // 默认保留队列：连续执行 CF_HDROP、智能拼图、@path 三种交付，队列仍保持 2 张
                QueueDeliveryResult dropResult = manager.DeliverFileDropList();
                Assert.True(dropResult.Succeeded);
                Assert.Equal(2, clipboard.LastFileDropList.Count);
                Assert.Equal(2, manager.QueueCount);

                manager.SetCollageLayout(CollageLayout.GridTwoColumn);
                manager.ToggleCollageStepBadges();
                QueueDeliveryResult collageResult = manager.DeliverSmartCollage();
                Assert.True(collageResult.Succeeded);
                Assert.NotNull(clipboard.LastImagePngBytes);
                Assert.Equal(2, manager.QueueCount);

                manager.TogglePathFormatMode(); // NewLineList -> AtMention
                QueueDeliveryResult pathResult = manager.DeliverFormattedPaths();
                Assert.True(pathResult.Succeeded);
                Assert.Contains("@", clipboard.LastText, StringComparison.Ordinal);
                Assert.Equal(2, manager.QueueCount);

                // 删除单张剩 1 张，文件仍在磁盘（延迟清理保护）
                string removedFilePath = item1.FilePath;
                manager.RemoveItem(item1.Id);
                Assert.Equal(1, manager.QueueCount);
                Assert.True(File.Exists(removedFilePath));

                // 开启「交付后清空」再交付 -> 队列清空并自动收起胶囊
                manager.ToggleClearQueueAfterDelivery();
                Assert.True(manager.ClearQueueAfterDelivery);
                QueueDeliveryResult finalDrop = manager.DeliverFileDropList();
                Assert.True(finalDrop.Succeeded);
                Assert.Equal(0, manager.QueueCount);
                Assert.False(manager.IsDockVisible);

                manager.Dispose();
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        });
    }

    [Fact]
    public void QueueDock_RejectOverflow_ClipboardFailure_AndDeliveryExceptions_AreHandledWithoutCrashing()
    {
        RunOnStaThread(dispatcher =>
        {
            string tempDir = CreateTempCacheDirectory();
            try
            {
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController queue = new(
                    store,
                    new StagingQueueOptions { MaxItems = 2, OverflowPolicy = QueueOverflowPolicy.Reject });
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(Primary150);

                List<QueueDeliveryResult> outcomes = [];
                using QueueDockManager manager = new(queue, delivery, monitors, dispatcher, () => { });
                manager.DeliveryCompleted += outcomes.Add;

                // 队列满拒绝分支
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 60, 40), 200, 50, 50), out _));
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 60, 40), 50, 200, 50), out _));
                Assert.False(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 60, 40), 50, 50, 200), out StagingQueueItem? rejected));
                Assert.Null(rejected);
                Assert.Equal(2, manager.QueueCount);

                // 剪贴板占用返回 false 时：三种交付均失败并保持队列完整
                clipboard.ShouldFail = true;
                Assert.False(manager.DeliverFileDropList().Succeeded);
                Assert.False(manager.DeliverSmartCollage().Succeeded);
                Assert.False(manager.DeliverFormattedPaths().Succeeded);
                Assert.Equal(2, manager.QueueCount);

                // 底层抛出异常时：交付方法必须捕获并转为失败结果，绝不逃逸到 WPF Dispatcher 崩掉进程
                clipboard.ShouldFail = false;
                clipboard.ThrowOnWrite = true;

                QueueDeliveryResult dropEx = manager.DeliverFileDropList();
                Assert.False(dropEx.Succeeded);
                Assert.Contains("Simulated clipboard write error", dropEx.FailureReason, StringComparison.Ordinal);

                QueueDeliveryResult collageEx = manager.DeliverSmartCollage();
                Assert.False(collageEx.Succeeded);
                Assert.Contains("Simulated clipboard write error", collageEx.FailureReason, StringComparison.Ordinal);

                QueueDeliveryResult pathEx = manager.DeliverFormattedPaths();
                Assert.False(pathEx.Succeeded);
                Assert.Contains("Simulated clipboard write error", pathEx.FailureReason, StringComparison.Ordinal);

                Assert.Equal(6, outcomes.Count);
                Assert.All(outcomes, static r => Assert.False(r.Succeeded));
                Assert.Equal(2, manager.QueueCount);
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        });
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte r, byte g, byte b)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }

    private static string CreateTempCacheDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ScreenshotApp_QueueDockTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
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
            // Ignore temp cleanup race.
        }
    }

    private static void RunOnStaThread(Action<Dispatcher> testBody)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                testBody(dispatcher);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() =>
            ScreenshotApp.Platform.Windows.Monitors.MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public bool ShouldFail { get; set; }

        public bool ThrowOnWrite { get; set; }

        public IReadOnlyList<string> LastFileDropList { get; private set; } = [];

        public string? LastText { get; private set; }

        public byte[]? LastImagePngBytes { get; private set; }

        public bool SetImage(ReadOnlySpan<byte> bgraPixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes = default)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("Simulated clipboard write error.");
            }

            if (ShouldFail)
            {
                return false;
            }

            LastImagePngBytes = pngBytes.ToArray();
            return true;
        }

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("Simulated clipboard write error.");
            }

            if (ShouldFail)
            {
                return false;
            }

            LastImagePngBytes = pngBytes.ToArray();
            return true;
        }

        public bool SetFileDropList(IReadOnlyList<string> filePaths)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("Simulated clipboard write error.");
            }

            if (ShouldFail)
            {
                return false;
            }

            LastFileDropList = filePaths.ToArray();
            return true;
        }

        public bool SetText(string text)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("Simulated clipboard write error.");
            }

            if (ShouldFail)
            {
                return false;
            }

            LastText = text;
            return true;
        }

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }
}
