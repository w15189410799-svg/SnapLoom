using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Tests.Pinning;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.History.HistoryGalleryCacheAndFileLockTests;
using static ScreenshotApp.App.Windows.Tests.History.HistoryGallerySearchAndReplayTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryGalleryMemoryLeakTests
{
    [Fact]
    public void OpenSearchSwitchClose_10CyclesWith100RealEntries_ReleasesWindowAndSubscriptionsWithZeroLiveDibs()
    {
        string tempDir = CreateTempDir();
        try
        {
            List<WeakReference<HistoryGalleryWindow>> weakWindows = [];
            List<HistoryWindowBridge> bridges = [];

            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                Assert.Equal(0, liveDibsBefore);

                FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock, new HistoryRetentionLimits(MaxItems: 120, MaxTotalBytes: 150L * 1024 * 1024));

                // 构造 100 条真实 PNG + JPEG 缩略图历史记录（每条颜色微调防止 10 分钟 SHA-256 去重合并）
                for (int i = 0; i < 100; i++)
                {
                    _ = SeedEntry(
                        store,
                        clock,
                        width: 64,
                        height: 48,
                        r: (byte)((i * 7) % 256),
                        g: (byte)((i * 13) % 256),
                        b: (byte)((i * 29) % 256),
                        title: $"Project Window #{i:000}",
                        processName: i % 2 == 0 ? "Code.exe" : "msedge.exe");
                    clock.Advance(TimeSpan.FromSeconds(5));
                }

                Assert.Equal(100, store.GetStats().TotalCount);

                for (int cycle = 0; cycle < 10; cycle++)
                {
                    (WeakReference<HistoryGalleryWindow> weakRef, HistoryWindowBridge bridge) =
                        RunSingleOpenSearchSwitchCloseCycle(dispatcher, store, cycle);
                    weakWindows.Add(weakRef);
                    bridges.Add(bridge);
                    Assert.False(bridge.HasStateChangedSubscribers);
                    Assert.Equal(0, GdiResourceTracker.LiveDIBs);
                }

                // 第一段（活动 STA Dispatcher 内）：排空 ContextIdle/SystemIdle + 多轮强制 GC，
                // 严格断言前 9 个已关闭窗口 weakWindows[0..8] 100% 回收（排除应用层累积泄漏），
                // 全部 10 个 Bridge 零遗留事件订阅且全程 LiveDIBs == 0。
                for (int round = 0; round < 10; round++)
                {
                    PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                    PumpDispatcher(dispatcher, DispatcherPriority.SystemIdle);
                    ForceFullGc();
                    if (CountSurvivingIndices(weakWindows, exclusiveEnd: 9).Count == 0)
                    {
                        break;
                    }

                    Thread.Sleep(25);
                }

                List<int> survivingPrior = CountSurvivingIndices(weakWindows, exclusiveEnd: 9);
                Assert.True(
                    survivingPrior.Count == 0,
                    $"Expected 0 surviving prior HistoryGalleryWindow instances [0..8] on active Dispatcher, actual={survivingPrior.Count}, cycles=[{string.Join(",", survivingPrior)}].");
                Assert.All(bridges, b => Assert.False(b.HasStateChangedSubscribers));
                Assert.Equal(0, GdiResourceTracker.LiveDIBs);
            });

            // 第二段（STA Dispatcher 已彻底 InvokeShutdown 且进程当前无活跃窗口后）：
            // 同一测试进程内若前置用例打开过 WPF ContextMenu/Popup，会激活 OS UIAutomationCore 监听，
            // 使最后关闭窗口（cycles[9]）的 WindowAutomationPeer 滞留在非托管 UIA COM CCW 代理缓存中；
            // 此处仅在测试侧断开跨测试共享的 UIA COM 代理（不触碰生产代码无障碍能力），再强制 GC，
            // 严格断言全部 10/10 个窗口（含 cycles[9]）100% 回收，排除任何进程级静态根泄漏。
            TryDisconnectAllUiaProviders();
            for (int round = 0; round < 10; round++)
            {
                ForceFullGc();
                if (CountSurvivingIndices(weakWindows, exclusiveEnd: weakWindows.Count).Count == 0)
                {
                    break;
                }

                Thread.Sleep(25);
            }

            List<int> survivingAll = CountSurvivingIndices(weakWindows, exclusiveEnd: weakWindows.Count);
            Assert.True(
                survivingAll.Count == 0,
                $"Expected 0 surviving HistoryGalleryWindow instances [0..9] after Dispatcher shutdown, actual={survivingAll.Count}, cycles=[{string.Join(",", survivingAll)}].");
            Assert.All(bridges, b => Assert.False(b.HasStateChangedSubscribers));
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    private static void ForceFullGc()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int UiaDisconnectAllProviders();

    private static void TryDisconnectAllUiaProviders()
    {
        try
        {
            _ = UiaDisconnectAllProviders();
        }
        catch (DllNotFoundException)
        {
            // 非桌面或精简环境缺少 UIAutomationCore.dll 时优雅降级，不弱化后续 10/10 泄漏断言。
        }
        catch (EntryPointNotFoundException)
        {
            // 低版本系统缺少 UiaDisconnectAllProviders 导出时优雅降级。
        }
    }

    private static List<int> CountSurvivingIndices(List<WeakReference<HistoryGalleryWindow>> refs, int exclusiveEnd)
    {
        List<int> surviving = [];
        for (int i = 0; i < exclusiveEnd; i++)
        {
            if (refs[i].TryGetTarget(out _))
            {
                surviving.Add(i);
            }
        }

        return surviving;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<HistoryGalleryWindow> WeakRef, HistoryWindowBridge Bridge) RunSingleOpenSearchSwitchCloseCycle(
        Dispatcher dispatcher,
        DiskHistoryStore store,
        int cycle)
    {
        HistoryWindowBridge bridge = CreateStoreBackedBridge(store);
        HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
        WeakReference<HistoryGalleryWindow> weakRef = new(window);

        window.Show();
        PumpDispatcher(dispatcher, DispatcherPriority.Background);
        Assert.Equal(100, window.Items.Count);
        Assert.True(bridge.HasStateChangedSubscribers);

        // 搜索、切选并真实加载预览
        window.SearchTextBox.Text = $"#{cycle * 9:000}";
        window.ExecuteSearchNowForTesting();
        Assert.Single(window.Items);

        Task previewTask = window.FlushPreviewLoadNowForTestingAsync();
        WaitUntilCompleted(dispatcher, previewTask);
        Assert.NotNull(window.PreviewImage.Source);

        // 切回全量并快速切选 3 条触发缓存与防串图取消
        window.SearchTextBox.Text = string.Empty;
        window.ExecuteSearchNowForTesting();
        window.HistoryListBox.SelectedIndex = Math.Min(cycle + 1, window.Items.Count - 1);
        PumpDispatcher(dispatcher, DispatcherPriority.Background);

        window.Close();
        PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);

        Assert.True(window.IsClosed);
        Assert.Null(window.PreviewImage.Source);
        Assert.Equal(0, window.ThumbnailCache.Count);
        Assert.Null(window.HistoryListBox.ItemsSource);
        return (weakRef, bridge);
    }

    [Fact]
    public void KeyboardNavigation_DispatchesReplayShortcuts_AndEscapeDismissesBurnBannerBeforeClosing()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 11, 30, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                _ = SeedEntry(store, clock, 80, 60, 20, 120, 200, "First", "a.exe");
                clock.Advance(TimeSpan.FromMinutes(1));
                _ = SeedEntry(store, clock, 80, 60, 200, 120, 20, "Second", "b.exe");

                List<string> triggered = [];
                HistoryWindowBridge bridge = new()
                {
                    QueryEntries = q => store.Query(q),
                    GetStats = () => store.GetStats(),
                    IsHistoryEnabled = () => true,
                    GetRemainingPauseDuration = () => TimeSpan.Zero,
                    ReadThumbnailBytes = e => App.ReadHistoryThumbnailBytesCore(store, e),
                    ReadImageBytes = e => App.ReadHistoryImageBytesCore(store, e),
                    PauseHistoryFor15Minutes = static () => { },
                    ResumeHistory = static () => { },
                    SetPinned = (id, p) => store.SetPinned(id, p),
                    DeleteEntry = id => { triggered.Add("del"); return store.DeleteEntry(id); },
                    ClearAllHistory = () => store.ClearAll(),
                    CopyImage = (_, bypass) => { Assert.True(bypass); triggered.Add("copy"); return new(true, "ok"); },
                    PinImage = (_, bypass) => { Assert.True(bypass); triggered.Add("pin"); return new(true, "ok"); },
                    EnqueueImage = (_, bypass) => { Assert.True(bypass); triggered.Add("enqueue"); return new(true, "ok"); },
                    BeautifyImage = (_, bypass) => { Assert.True(bypass); triggered.Add("beautify"); return new(true, "ok"); },
                    CopyText = static _ => true,
                    RevealInExplorer = static _ => new(true, "ok")
                };

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                // 确保焦点不在 SearchTextBox，而在 ListBox
                _ = window.HistoryListBox.Focus();
                PresentationSource source = PresentationSource.FromVisual(window)!;

                RaisePreviewKey(window, source, Key.Enter);
                RaisePreviewKey(window, source, Key.F3);
                RaisePreviewKey(window, source, Key.P);
                RaisePreviewKey(window, source, Key.Space);
                RaisePreviewKey(window, source, Key.B);
                RaisePreviewKey(window, source, Key.Delete);

                Assert.Equal(["copy", "pin", "pin", "enqueue", "beautify", "del"], triggered);
                Assert.Single(window.Items);

                // 展开焚毁确认条后，首次 Esc 只收起确认条而不关窗；第二次 Esc 关闭窗口
                window.ClearAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(window.IsClearConfirmVisible);
                RaisePreviewKey(window, source, Key.Escape);
                Assert.False(window.IsClearConfirmVisible);
                Assert.False(window.IsClosed);

                RaisePreviewKey(window, source, Key.Escape);
                Assert.True(window.IsClosed);
                Assert.False(bridge.HasStateChangedSubscribers);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void BeautifyReplayFromHistory_OpensDirectlyWithoutExtraPin_AndBypassesHistoryReentry()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryPreferences prefs = new() { Enabled = true };
                using HistoryCoordinator coordinator = new(store, () => prefs, clock);

                HistoryEntry origin = SeedEntry(store, clock, 96, 64, 80, 160, 240, "Original Shot", "Code.exe");
                CapturedImage? decoded = ImageCodec.DecodePng(App.ReadHistoryImageBytesCore(store, origin)!);
                Assert.NotNull(decoded);

                bool beautifyCallbackInvoked = false;
                using PinWindowManager pinManager = new(
                    new PinWindowLiveAnnotationsTestSupport.FakeMonitorService(Primary100),
                    copyImageAction: _ => true,
                    beautifyDeliveredHandler: (title, proc, binding, beautified, kind, redactionCount) =>
                    {
                        beautifyCallbackInvoked = true;
                        Assert.NotNull(binding);
                        Assert.True(binding!.IsExcludedFromHistory);
                        // 即使尝试再经协调器入库，excluded binding 也必须阻断回环写入
                        if (!binding.IsExcludedFromHistory)
                        {
                            _ = coordinator.TryEnqueueCapture(new HistoryCaptureInput(beautified, kind, title, proc));
                        }
                    });

                HistoryPinBinding excludedBinding = App.CreateHistoryReplayPinBinding(bypassHistory: true);
                Assert.True(excludedBinding.IsExcludedFromHistory);

                BeautifyPreviewWindow beautifyWindow = pinManager.OpenBeautifyWindowForImage(
                    decoded!,
                    origin.SourceWindowTitle,
                    origin.SourceProcessName,
                    excludedBinding);
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                Assert.Equal(0, pinManager.ActiveCount);
                Assert.Equal(1, pinManager.ActiveBeautifyCount);
                Assert.True(beautifyWindow.CopyBeautifiedImage());
                Assert.True(beautifyCallbackInvoked);

                Assert.True(coordinator.FlushAndStop());
                Assert.Equal(1, store.GetStats().TotalCount);

                pinManager.CloseAll();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                Assert.Equal(0, pinManager.ActiveBeautifyCount);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    private static void RaisePreviewKey(UIElement target, PresentationSource source, Key key)
    {
        KeyEventArgs args = new(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        target.RaiseEvent(args);
    }
}
