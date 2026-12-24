using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.Chrome;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Ocr;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.App.Windows.Tray;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class SettingsResponsivenessAndSharedDictionaryTests
{
    [Fact]
    public void SettingsWindow_RefreshFromBridge_RefreshesOnlyActiveTabAndDefersDirtyTabsUntilNavigated()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                ActivePinCount = 1,
                CurrentQueueCount = 1,
                CachedWarmOverlayCount = 1
            });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.General);
            try
            {
                window.Show();
                Assert.Equal(1, window.GetSectionApplyCountForTesting(SettingsNavigationSection.General));

                // 依次创建 Capture 与 Pinboard 页签后切回 General
                window.NavigateTo(SettingsNavigationSection.Capture);
                window.NavigateTo(SettingsNavigationSection.Pinboard);
                window.NavigateTo(SettingsNavigationSection.General);

                Assert.Equal(1, window.GetSectionApplyCountForTesting(SettingsNavigationSection.General));
                Assert.Equal(1, window.GetSectionApplyCountForTesting(SettingsNavigationSection.Capture));
                Assert.Equal(1, window.GetSectionApplyCountForTesting(SettingsNavigationSection.Pinboard));

                // 在 General 页签触发多次状态变更：仅当前激活页 General 重刷，非激活页记脏不重刷
                host.Snapshot = host.Snapshot with
                {
                    CachedWarmOverlayCount = 3,
                    CurrentQueueCount = 4,
                    ActivePinCount = 7
                };
                host.Bridge.NotifyStateChanged();
                host.Bridge.NotifyStateChanged();

                Assert.Equal(3, window.GetSectionApplyCountForTesting(SettingsNavigationSection.General));
                Assert.Equal(1, window.GetSectionApplyCountForTesting(SettingsNavigationSection.Capture));
                Assert.Equal(1, window.GetSectionApplyCountForTesting(SettingsNavigationSection.Pinboard));
                Assert.True(window.IsSectionDirtyForTesting(SettingsNavigationSection.Capture));
                Assert.True(window.IsSectionDirtyForTesting(SettingsNavigationSection.Pinboard));

                // 切去 Pinboard：仅补刷 1 次并展示最新状态，未切到的 Capture 仍不重刷
                window.NavigateTo(SettingsNavigationSection.Pinboard);
                Assert.Equal(2, window.GetSectionApplyCountForTesting(SettingsNavigationSection.Pinboard));
                Assert.Equal(1, window.GetSectionApplyCountForTesting(SettingsNavigationSection.Capture));
                Assert.False(window.IsSectionDirtyForTesting(SettingsNavigationSection.Pinboard));
                Assert.Equal("7", Assert.IsType<PinboardSettingsView>(window.CurrentPinboardView).ActivePinCountText.Text);

                // 切回未脏的 General：零冗余重刷
                window.NavigateTo(SettingsNavigationSection.General);
                Assert.Equal(3, window.GetSectionApplyCountForTesting(SettingsNavigationSection.General));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void OcrTrayController_BuildSettingsSnapshot_CachesDiscoveryAndInvalidatesOnRefresh()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_OcrCache_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            OcrPackLocator locator = OcrPackLocator.CreateForRoot(tempDir, OcrPackCatalog.OfficialPacks);
            using OcrEngineRouter router = new(new StubOcrService(), new StubOcrService(), OcrEngineMode.Auto);
            using HttpClient httpClient = new(new NotFoundHttpHandler());
            OcrPackManager manager = new(OcrPackCatalog.Default, locator, httpClient);
            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: static _ => { },
                isSystemChineseOnlyProvider: () => false);

            // 1. 未进入 OCR 页签前 allowDiskScanIfUncached=false：0 次磁盘扫描
            OcrSettingsSnapshot lazySnap = controller.BuildSettingsSnapshot(45, allowDiskScanIfUncached: false);
            Assert.Equal(0, controller.DiscoverAllPacksCallCountForTesting);
            Assert.Empty(lazySnap.Packs);

            // 2. 首次真实构建扫描 1 次并缓存；连续多次构建均命中缓存 0 重扫
            OcrSettingsSnapshot first = controller.BuildSettingsSnapshot(45, allowDiskScanIfUncached: true);
            Assert.Equal(1, controller.DiscoverAllPacksCallCountForTesting);
            Assert.NotEmpty(first.Packs);

            _ = controller.BuildSettingsSnapshot(45);
            _ = controller.BuildSettingsSnapshot(45, allowDiskScanIfUncached: false);
            Assert.Equal(1, controller.DiscoverAllPacksCallCountForTesting);

            // 3. 点击刷新或主动失效缓存后重扫 1 次
            controller.RefreshPacks();
            _ = controller.BuildSettingsSnapshot(45);
            Assert.Equal(2, controller.DiscoverAllPacksCallCountForTesting);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SharedResourceDictionaries_LazyLoadsOnceAndSurvivesConcurrentWindowsOpenAndCrossClose()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            SharedResourceDictionaries.ResetForCurrentDispatcherForTesting();

            // 1. 静默期 0 加载
            Assert.False(SharedResourceDictionaries.IsLoadedForCurrentDispatcher(SharedResourceDictionaries.VectorIconsUriString));
            Assert.False(SharedResourceDictionaries.IsLoadedForCurrentDispatcher(SharedResourceDictionaries.SettingsStylesUriString));
            Assert.Equal(0, SharedResourceDictionaries.GetLoadCountForCurrentDispatcherForTesting());

            MockSettingsHost settingsHost = new(new AppSettingsSnapshot());
            SettingsWindow settingsA = new(settingsHost.Bridge, SettingsNavigationSection.General);
            SettingsWindow settingsB = new(settingsHost.Bridge, SettingsNavigationSection.Capture);
            HistoryGalleryWindow history = new(CreateMinimalHistoryBridge());
            BeautifyPreviewWindow beautify = new(new CapturedImage(new PixelRect(0, 0, 16, 16), 16, 16, 64, new byte[16 * 64]));
            TrayContextMenuWindow tray = new([TrayMenuItem.Command("设置...", static () => { }, iconKey: "IconSettingsSlidersGeometry")]);

            try
            {
                // 2. 并发打开 5 个窗口 + 切换所有 7 个设置页签，两份共享字典全程仅各自加载 1 次（总计 2 次）
                settingsA.Show();
                settingsB.Show();
                history.Show();
                beautify.Show();
                settingsA.NavigateTo(SettingsNavigationSection.Pinboard);
                settingsA.NavigateTo(SettingsNavigationSection.Privacy);
                settingsA.NavigateTo(SettingsNavigationSection.Ocr);
                settingsA.NavigateTo(SettingsNavigationSection.Pipeline);
                settingsA.NavigateTo(SettingsNavigationSection.About);

                Assert.Equal(2, SharedResourceDictionaries.GetLoadCountForCurrentDispatcherForTesting());

                // 3. 交叉关闭部分窗口后，其余窗口及新开窗口的资源查找仍完全正常且返回冻结/共享实例
                settingsA.Close();
                history.Close();
                tray.CloseEntireMenuTree();

                SolidColorBrush cardBgB = Assert.IsType<SolidColorBrush>(settingsB.FindResource("SettingsCardBgBrush"));
                Assert.True(cardBgB.IsFrozen);
                Geometry copyIconB = Assert.IsAssignableFrom<Geometry>(settingsB.FindResource("IconCopyOverlapRectsGeometry"));
                Assert.True(copyIconB.IsFrozen);
                Geometry beautifyIcon = Assert.IsAssignableFrom<Geometry>(beautify.FindResource("IconCopyOverlapRectsGeometry"));
                Assert.Same(copyIconB, beautifyIcon);

                // 重开新窗口仍复用原字典，加载计数维持为 2
                SettingsWindow settingsC = new(settingsHost.Bridge, SettingsNavigationSection.General);
                try
                {
                    settingsC.Show();
                    Assert.Equal(2, SharedResourceDictionaries.GetLoadCountForCurrentDispatcherForTesting());
                    Assert.Same(cardBgB, settingsC.FindResource("SettingsCardBgBrush"));
                }
                finally
                {
                    settingsC.Close();
                }
            }
            finally
            {
                if (settingsA.IsLoaded) { settingsA.Close(); }
                if (settingsB.IsLoaded) { settingsB.Close(); }
                if (history.IsLoaded) { history.Close(); }
                if (beautify.IsLoaded) { beautify.Close(); }
                if (!tray.IsClosed) { tray.CloseEntireMenuTree(); }
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    private static HistoryWindowBridge CreateMinimalHistoryBridge() => new()
    {
        QueryEntries = static _ => [],
        GetStats = static () => new HistoryStats(0, 0, 0L),
        IsHistoryEnabled = static () => true,
        GetRemainingPauseDuration = static () => TimeSpan.Zero,
        ReadThumbnailBytes = static _ => null,
        ReadImageBytes = static _ => null,
        PauseHistoryFor15Minutes = static () => { },
        ResumeHistory = static () => { },
        SetPinned = static (_, _) => null,
        DeleteEntry = static _ => false,
        ClearAllHistory = static () => { },
        CopyImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
        SaveImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
        PinImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
        EnqueueImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
        BeautifyImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
        GetEnabledSingleCustomActions = static () => [],
        CopyText = static _ => true,
        RevealInExplorer = static _ => new HistoryActionOutcome(true, string.Empty)
    };

    private sealed class StubOcrService : IOcrService
    {
        public OcrAvailability GetAvailability() => new(true, "zh-Hans");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default) =>
            Task.FromResult(OcrRecognitionResult.Success("zh-Hans", []));
    }

    private sealed class NotFoundHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
