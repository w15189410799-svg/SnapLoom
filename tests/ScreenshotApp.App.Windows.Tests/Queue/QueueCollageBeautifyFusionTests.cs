using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.App.Windows.Tests.Pinning;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Queue;

public sealed class QueueCollageBeautifyFusionTests
{
    private static readonly MonitorInfo Primary100 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        96,
        96,
        IsPrimary: true);

    [Fact]
    public void QueueDock_BeautifyChipAndSmartCollageDelivery_StayNoActivateAndDistinguishFeedback()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            string tempDir = CreateTempDir();
            try
            {
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController queue = new(store);
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(Primary100);

                List<QueuePreferences> emittedPrefs = [];
                using QueueDockManager manager = new(queue, delivery, monitors, dispatcher, () => { });
                manager.BeautifyPreferencesProvider = () => new BeautifyOptions
                {
                    Background = BeautifyBackgroundPreset.PureWhite,
                    Padding = BeautifyPaddingPreset.Balanced,
                    CornerRadius = BeautifyCornerRadiusPreset.Rounded,
                    Shadow = BeautifyShadowPreset.None,
                    AspectRatio = BeautifyAspectRatio.Auto,
                    WindowChrome = BeautifyWindowChromeStyle.None
                };
                manager.PreferencesChanged += emittedPrefs.Add;

                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 100, 60), 210, 40, 40), out _));
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 100, 60), 40, 110, 210), out _));
                QueueDockWindow dock = Assert.IsType<QueueDockWindow>(manager.DockWindow);

                // 默认关闭美化外壳：纯拼图交付且保持不抢焦点
                Assert.False(manager.ApplyBeautifyToCollage);
                Assert.Equal("美化: 关", dock.CollageBeautifyLabel);
                QueueDeliveryResult raw = manager.DeliverSmartCollage();
                Assert.True(raw.Succeeded);
                Assert.False(raw.IsBeautified);
                Assert.Contains("已复制拼图", dock.FeedbackBannerLabel, StringComparison.Ordinal);
                Assert.False(dock.IsActive);
                Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(dock.WindowHandle));

                // 点击胶囊「美化」芯片开启 -> 同步偏好与文案并输出更大画布的美化拼图
                dock.ToggleCollageBeautifyButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(manager.ApplyBeautifyToCollage);
                Assert.Equal("美化: 开", dock.CollageBeautifyLabel);
                Assert.True(Assert.Single(emittedPrefs).ApplyBeautifyToCollage);

                QueueDeliveryResult beautified = manager.DeliverSmartCollage();
                Assert.True(beautified.Succeeded);
                Assert.True(beautified.IsBeautified);
                Assert.NotNull(beautified.CollageResult);
                Assert.NotNull(raw.CollageResult);
                Assert.True(beautified.CollageResult.Image.Width > raw.CollageResult.Image.Width);
                Assert.True(beautified.CollageResult.Image.Height > raw.CollageResult.Image.Height);
                Assert.Contains("已复制美化拼图", dock.FeedbackBannerLabel, StringComparison.Ordinal);
                Assert.False(dock.IsActive);
                Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(dock.WindowHandle));

                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        });
    }

    [Fact]
    public void QueueDock_OpenCollageBeautifyPreview_UsesRawCollage_ClearsSnapshotIdsOnDelivery_AndReportsErrors()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            string tempDir = CreateTempDir();
            try
            {
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController queue = new(store);
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(Primary100);

                using PinWindowManager pinManager = new(
                    monitors,
                    copyImageAction: _ => true);

                using QueueDockManager manager = new(
                    queue,
                    delivery,
                    monitors,
                    dispatcher,
                    () => { },
                    initialPreferences: new QueuePreferences
                    {
                        CollageLayout = CollageLayout.Vertical,
                        ShowCollageStepBadges = false,
                        ApplyBeautifyToCollage = true,
                        ClearQueueAfterDelivery = true
                    });

                CollageBeautifyPreviewRequest? receivedRequest = null;
                BeautifyPreviewWindow? openedPreview = null;
                manager.OpenSmartCollageBeautifyPreviewRequested += req =>
                {
                    receivedRequest = req;
                    openedPreview = pinManager.OpenBeautifyWindowForImage(
                        req.CollageResult.Image,
                        sourceWindowTitle: $"连拍拼图 ({req.SourceItemIds.Count} 张)",
                        allowPushToQueue: false,
                        onDelivered: () => _ = manager.CompleteExternalCollageDeliveryIfAutoClear(req.SourceItemIds));
                };

                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 80, 40), 220, 60, 60), out StagingQueueItem? item1));
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 80, 40), 60, 60, 220), out StagingQueueItem? item2));
                QueueDockWindow dock = Assert.IsType<QueueDockWindow>(manager.DockWindow);

                // 即使 ApplyBeautifyToCollage=true，点击「拼图美化」送入预览窗的必须是原始拼图（绝不套双层壳）
                dock.OpenCollageBeautifyButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotNull(receivedRequest);
                Assert.NotNull(openedPreview);
                Assert.Equal(0, clipboard.ImageWriteCount);
                Assert.Equal([item1!.Id, item2!.Id], receivedRequest.SourceItemIds);
                Assert.Equal(80 + (CollageOptions.DefaultPadding * 2), receivedRequest.CollageResult.Image.Width);
                Assert.Equal((40 * 2) + CollageOptions.DefaultSpacing + (CollageOptions.DefaultPadding * 2), receivedRequest.CollageResult.Image.Height);
                Assert.False(openedPreview.IsEnqueueButtonVisible);

                // 预览期间用户新入队 item3；交付美化拼图成功后仅移除快照 [item1, item2]，保留 item3
                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 60, 60), 60, 200, 60), out StagingQueueItem? item3));
                Assert.Equal(3, manager.QueueCount);

                Assert.True(openedPreview.CopyBeautifiedImage());
                IReadOnlyList<StagingQueueItem> remaining = queue.GetItemsSnapshot();
                Assert.Single(remaining);
                Assert.Equal(item3!.Id, remaining[0].Id);

                // 缓存损坏时在胶囊内非模态报错而不崩溃
                File.WriteAllBytes(item3.FilePath, [9, 8, 7]);
                SmartCollagePreviewBuildResult failed = manager.RequestOpenSmartCollageBeautifyPreview();
                Assert.False(failed.Succeeded);
                Assert.Contains("拼图预览失败", dock.FeedbackBannerLabel, StringComparison.Ordinal);

                pinManager.CloseAll();
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            }
            finally
            {
                TryDeleteDir(tempDir);
            }
        });
    }

    [Fact]
    public void CaptureSettingsView_ApplyBeautifyToCollageToggle_BidirectionallySyncsWithQueueDock()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            string tempDir = CreateTempDir();
            try
            {
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController queue = new(store);
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(Primary100);

                QueuePreferences storedQueuePrefs = new();
                using QueueDockManager dockManager = new(queue, delivery, monitors, dispatcher, () => { }, storedQueuePrefs);
                Assert.True(dockManager.TryEnqueue(CreateSolidImage(new PixelRect(0, 0, 64, 48), 50, 140, 220), out _));

                SettingsWindowBridge? bridge = null;
                bridge = new SettingsWindowBridge
                {
                    GetSnapshot = () => new AppSettingsSnapshot
                    {
                        QueuePreferences = storedQueuePrefs,
                        CurrentQueueCount = dockManager.QueueCount
                    },
                    TryApplyCaptureHotkey = _ => (true, "ok"),
                    SetIdleDestroyTimeout = _ => { },
                    DestroyWarmWindowsNow = () => { },
                    SetStartupEnabled = _ => (true, null),
                    TogglePrivilegeMode = () => { },
                    OpenConfigDirectory = () => { },
                    UpdateQueuePreferences = prefs =>
                    {
                        storedQueuePrefs = prefs.Normalize();
                        dockManager.ApplyPreferences(storedQueuePrefs);
                        bridge!.NotifyStateChanged();
                    },
                    ShowQueueDock = () => { },
                    ClearQueue = () => { },
                    UpdateScrollingPreferences = _ => { },
                    UpdatePinPreferences = _ => { },
                    SavePinWorkspace = () => { },
                    RestorePinWorkspace = () => { },
                    ClearPinWorkspace = () => { },
                    DockAllPins = () => { },
                    UndockAllPins = () => { },
                    DisableAllPinClickThrough = () => { },
                    UpdatePrivacyPreferences = _ => { }
                };
                dockManager.PreferencesChanged += prefs =>
                {
                    storedQueuePrefs = prefs.Normalize();
                    bridge.NotifyStateChanged();
                };

                SettingsWindow settingsWindow = new(bridge, SettingsNavigationSection.Capture) { ShowActivated = false };
                try
                {
                    settingsWindow.Show();
                    CaptureSettingsView captureView = Assert.IsType<CaptureSettingsView>(settingsWindow.CurrentCaptureView);
                    QueueDockWindow dock = Assert.IsType<QueueDockWindow>(dockManager.DockWindow);

                    Assert.True(bridge.HasStateChangedSubscribers);
                    Assert.False(captureView.ApplyBeautifyToCollageToggle.IsChecked);
                    Assert.Equal("美化: 关", dock.CollageBeautifyLabel);

                    // 设置页开启 -> 立即同步至配置与悬浮胶囊
                    captureView.ApplyBeautifyToCollageToggle.IsChecked = true;
                    Assert.True(storedQueuePrefs.ApplyBeautifyToCollage);
                    Assert.True(dockManager.ApplyBeautifyToCollage);
                    Assert.Equal("美化: 开", dock.CollageBeautifyLabel);

                    // 悬浮胶囊关闭 -> 反向实时同步回设置页开关
                    dock.ToggleCollageBeautifyButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(storedQueuePrefs.ApplyBeautifyToCollage);
                    Assert.False(dockManager.ApplyBeautifyToCollage);
                    Assert.Equal("美化: 关", dock.CollageBeautifyLabel);
                    Assert.False(captureView.ApplyBeautifyToCollageToggle.IsChecked);
                }
                finally
                {
                    settingsWindow.Close();
                }

                Assert.False(bridge.HasStateChangedSubscribers);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            }
            finally
            {
                TryDeleteDir(tempDir);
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

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "SnapLoom_CollageBeautifyFusion_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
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

    private static void RunOnStaThread(Action<Dispatcher> body)
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(body);
    }

    private sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public int ImageWriteCount { get; private set; }

        public bool SetImage(ReadOnlySpan<byte> bgraPixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes = default)
        {
            ImageWriteCount++;
            return true;
        }

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes)
        {
            ImageWriteCount++;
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
