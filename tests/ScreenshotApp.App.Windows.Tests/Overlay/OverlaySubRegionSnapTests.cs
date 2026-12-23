using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class OverlaySubRegionSnapTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void StartCaptureSession_PopulatesSubRegionAsync_SupportsWheelAndTabSwitching_AndDisposesCleanly()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            PixelRect windowRect = new(100, 100, 1000, 700);
            PixelRect panelRect = new(140, 140, 560, 420);
            PixelRect cardRect = new(180, 180, 260, 160);

            FakeSubRegionDetector subRegionDetector = new(
                [new WindowProbeTarget(new nint(0x5001), "Chrome_WidgetWin_1", windowRect, IsFullscreenWindow: false)]);

            using OverlayCoordinator coordinator = new(
                new FakeMonitorService(Primary150),
                new SimpleCaptureService(),
                new StaticWindowDetector(windowRect),
                new OverlayLifecycleOptions(),
                dispatcher,
                subRegionDetector: subRegionDetector);
            coordinator.InitialCursorProviderForTesting = static () => (true, 220, 220);

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(1, subRegionDetector.CaptureTargetsCallCount);
            Assert.Equal(1, subRegionDetector.CreateSessionCallCount);
            Assert.True(coordinator.HasActiveSubRegionProbeSession);

            // 同步首帧不阻塞 UIA：先以顶层窗口兜底，气泡纯净无冗余切层提示
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            overlay.PhysicalCursorResolverForTesting = static _ => (220, 220);
            Assert.Equal(windowRect, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(0, coordinator.CurrentSnapHierarchyCountForTesting);
            Assert.Equal("1000 × 700  (单击锁定)", overlay.CanvasElement.CurrentSizeBadgeText);

            // 后台线程异步返回 3 层嵌套子区域并派发至 UI 线程
            FakeSubRegionProbeSession probeSession = Assert.Single(subRegionDetector.CreatedSessions);
            Assert.Single(probeSession.Requests);
            probeSession.DeliverLast(new SubRegionProbeResult(220, 220, windowRect, false, [cardRect, panelRect, windowRect]));
            PumpDispatcher(dispatcher);

            Assert.Equal(cardRect, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(3, coordinator.CurrentSnapHierarchyCountForTesting);
            Assert.Equal(0, coordinator.CurrentSnapHierarchyIndexForTesting);
            Assert.Equal("260 × 160 · 滚轮/Tab 切层 (1/3)", overlay.CanvasElement.CurrentSizeBadgeText);

            // 鼠标滚轮向上（Delta > 0）：向外扩一层至 panelRect
            Assert.True(RaiseMouseWheel(overlay, delta: 120));
            Assert.Equal(panelRect, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(1, coordinator.CurrentSnapHierarchyIndexForTesting);
            Assert.Equal("560 × 420 · 滚轮/Tab 切层 (2/3)", overlay.CanvasElement.CurrentSizeBadgeText);

            // 按 Tab：继续向外扩至整窗 windowRect，且 Handled=true 防焦点逃逸
            overlay.ModifiersResolverForTesting = static () => ModifierKeys.None;
            Assert.True(RaisePreviewKeyDown(overlay, Key.Tab));
            Assert.Equal(windowRect, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(2, coordinator.CurrentSnapHierarchyIndexForTesting);
            Assert.Equal("1000 × 700 · 滚轮/Tab 切层 (3/3)", overlay.CanvasElement.CurrentSizeBadgeText);

            // 按 Shift+Tab：向内缩一层回 panelRect
            overlay.ModifiersResolverForTesting = static () => ModifierKeys.Shift;
            Assert.True(RaisePreviewKeyDown(overlay, Key.Tab));
            Assert.Equal(panelRect, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(1, coordinator.CurrentSnapHierarchyIndexForTesting);
            Assert.Equal("560 × 420 · 滚轮/Tab 切层 (2/3)", overlay.CanvasElement.CurrentSizeBadgeText);

            // 鼠标滚轮向下（Delta < 0）：向内缩回 cardRect
            Assert.True(RaiseMouseWheel(overlay, delta: -120));
            Assert.Equal(cardRect, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(0, coordinator.CurrentSnapHierarchyIndexForTesting);
            Assert.Equal("260 × 160 · 滚轮/Tab 切层 (1/3)", overlay.CanvasElement.CurrentSizeBadgeText);

            // 退出截屏立即销毁后台探测会话，且 LiveDIBs 归零
            coordinator.CancelSession();
            Assert.False(coordinator.HasActiveSubRegionProbeSession);
            Assert.True(probeSession.IsDisposed);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void StaleProbeCallback_AfterCancelOrRestart_IsStrictlyDroppedBySessionGeneration()
    {
        RunOnStaThread(dispatcher =>
        {
            PixelRect windowRect = new(100, 100, 900, 600);
            PixelRect staleCard = new(150, 150, 200, 120);
            PixelRect freshCard = new(300, 220, 320, 180);

            FakeSubRegionDetector subRegionDetector = new(
                [new WindowProbeTarget(new nint(0x6001), "CabinetWClass", windowRect, IsFullscreenWindow: false)]);

            using OverlayCoordinator coordinator = new(
                new FakeMonitorService(Primary150),
                new SimpleCaptureService(),
                new StaticWindowDetector(windowRect),
                new OverlayLifecycleOptions(),
                dispatcher,
                subRegionDetector: subRegionDetector);
            coordinator.InitialCursorProviderForTesting = static () => (true, 200, 200);

            // 会话 1 启动并保留挂起回调，随后立即取消并重启会话 2
            Assert.True(coordinator.StartCaptureSession());
            FakeSubRegionProbeSession session1 = subRegionDetector.CreatedSessions[0];
            Action<SubRegionProbeResult> staleCallback = session1.Requests[^1].Callback;

            coordinator.CancelSession();
            Assert.True(session1.IsDisposed);

            coordinator.InitialCursorProviderForTesting = static () => (true, 360, 280);
            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay2 = Assert.Single(coordinator.OverlayWindows);
            overlay2.PhysicalCursorResolverForTesting = static _ => (360, 280);
            FakeSubRegionProbeSession session2 = subRegionDetector.CreatedSessions[1];
            Assert.False(session2.IsDisposed);

            // 故意触发已取消的会话 1 回调 -> 被会话代数守卫严格丢弃
            staleCallback(new SubRegionProbeResult(360, 280, windowRect, false, [staleCard, windowRect]));
            PumpDispatcher(dispatcher);
            Assert.Equal(windowRect, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(0, coordinator.CurrentSnapHierarchyCountForTesting);

            // 会话 2 正常回调生效
            session2.DeliverLast(new SubRegionProbeResult(360, 280, windowRect, false, [freshCard, windowRect]));
            PumpDispatcher(dispatcher);
            Assert.Equal(freshCard, coordinator.CurrentHoveredWindowForTesting);
            Assert.Equal(2, coordinator.CurrentSnapHierarchyCountForTesting);

            coordinator.CancelSession();
            Assert.True(session2.IsDisposed);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void DisabledSmartSubRegionSnap_NeverCapturesTargetsOrCreatesProbeSession()
    {
        RunOnStaThread(dispatcher =>
        {
            PixelRect windowRect = new(100, 100, 800, 500);
            FakeSubRegionDetector subRegionDetector = new(
                [new WindowProbeTarget(new nint(0x7001), "Notepad", windowRect, IsFullscreenWindow: false)]);

            using OverlayCoordinator coordinator = new(
                new FakeMonitorService(Primary150),
                new SimpleCaptureService(),
                new StaticWindowDetector(windowRect),
                new OverlayLifecycleOptions(),
                dispatcher,
                subRegionDetector: subRegionDetector);
            coordinator.EnableSmartSubRegionSnap = false;
            coordinator.InitialCursorProviderForTesting = static () => (true, 200, 200);

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandlePointerMove(250, 260);

            Assert.Equal(0, subRegionDetector.CaptureTargetsCallCount);
            Assert.Equal(0, subRegionDetector.CreateSessionCallCount);
            Assert.False(coordinator.HasActiveSubRegionProbeSession);
            Assert.Equal(windowRect, coordinator.CurrentHoveredWindowForTesting);

            coordinator.CancelSession();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void CancelSession_HidesOverlayWindowsAndReleasesFramesBeforeDisposingProbeSession()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            PixelRect windowRect = new(100, 100, 800, 500);
            bool overlayWasHiddenAtDispose = false;
            int liveDibsAtDispose = -1;

            FakeSubRegionDetector subRegionDetector = new(
                [new WindowProbeTarget(new nint(0x8001), "Notepad", windowRect, IsFullscreenWindow: false)]);

            using OverlayCoordinator coordinator = new(
                new FakeMonitorService(Primary150),
                new SimpleCaptureService(),
                new StaticWindowDetector(windowRect),
                new OverlayLifecycleOptions(),
                dispatcher,
                subRegionDetector: subRegionDetector);
            coordinator.InitialCursorProviderForTesting = static () => (true, 200, 200);

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.Equal(Visibility.Visible, overlay.Visibility);

            FakeSubRegionProbeSession probeSession = Assert.Single(subRegionDetector.CreatedSessions);
            probeSession.OnDisposing = () =>
            {
                overlayWasHiddenAtDispose = overlay.Visibility != Visibility.Visible;
                liveDibsAtDispose = GdiResourceTracker.LiveDIBs;
            };

            coordinator.CancelSession();

            Assert.True(probeSession.IsDisposed);
            Assert.True(overlayWasHiddenAtDispose);
            Assert.Equal(liveDibsBefore, liveDibsAtDispose);
        });
    }

    [Fact]
    public void CaptureSettingsView_SmartSubRegionSnapToggle_SyncsBidirectionallyAndPersists()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_SubRegionSettings_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);
            AppConfig config = store.Load().Config;

            RunOnStaThread(_ =>
            {
                SettingsWindowBridge? bridge = null;
                bridge = new SettingsWindowBridge
                {
                    GetSnapshot = () => new AppSettingsSnapshot
                    {
                        EnableSmartSubRegionSnap = config.EnableSmartSubRegionSnap
                    },
                    TryApplyCaptureHotkey = static _ => (true, string.Empty),
                    SetIdleDestroyTimeout = static _ => { },
                    DestroyWarmWindowsNow = static () => { },
                    SetStartupEnabled = static _ => (true, null),
                    TogglePrivilegeMode = static () => { },
                    OpenConfigDirectory = static () => { },
                    UpdateSmartSubRegionSnap = enabled =>
                    {
                        config = (config with { EnableSmartSubRegionSnap = enabled }).Normalize();
                        store.Save(config);
                        bridge?.NotifyStateChanged();
                    },
                    UpdateQueuePreferences = static _ => { },
                    ShowQueueDock = static () => { },
                    ClearQueue = static () => { },
                    UpdateScrollingPreferences = static _ => { },
                    UpdatePinPreferences = static _ => { },
                    SavePinWorkspace = static () => { },
                    RestorePinWorkspace = static () => { },
                    ClearPinWorkspace = static () => { },
                    DockAllPins = static () => { },
                    UndockAllPins = static () => { },
                    DisableAllPinClickThrough = static () => { },
                    UpdatePrivacyPreferences = static _ => { }
                };

                SettingsWindow window = new(bridge, SettingsNavigationSection.Capture);
                try
                {
                    window.Show();
                    CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                    Assert.True(capture.SmartSubRegionSnapToggle.IsChecked);

                    // 关闭开关 -> 同步持久化到磁盘
                    capture.SmartSubRegionSnapToggle.IsChecked = false;
                    Assert.False(config.EnableSmartSubRegionSnap);
                    Assert.False(store.Load().Config.EnableSmartSubRegionSnap);

                    // 外部配置变化 -> 通过 StateChanged 双向回显到开关
                    config = (config with { EnableSmartSubRegionSnap = true }).Normalize();
                    store.Save(config);
                    bridge.NotifyStateChanged();
                    Assert.True(capture.SmartSubRegionSnapToggle.IsChecked);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static bool RaiseMouseWheel(OverlayWindow overlay, int delta)
    {
        MouseWheelEventArgs args = new(Mouse.PrimaryDevice, 0, delta)
        {
            RoutedEvent = UIElement.PreviewMouseWheelEvent,
            Source = overlay
        };
        overlay.RaiseEvent(args);
        return args.Handled;
    }

    private static bool RaisePreviewKeyDown(OverlayWindow overlay, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(overlay)
            ?? throw new InvalidOperationException("Overlay window must have an active PresentationSource.");
        KeyEventArgs args = new(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
            Source = overlay
        };
        overlay.RaiseEvent(args);
        return args.Handled;
    }

    private static void PumpDispatcher(Dispatcher dispatcher)
    {
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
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

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }

    private sealed class StaticWindowDetector(params PixelRect[] bounds) : IWindowDetector
    {
        private readonly IReadOnlyList<PixelRect> _bounds = bounds;

        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => _bounds;
    }

    private sealed class FakeSubRegionDetector(IReadOnlyList<WindowProbeTarget> targets) : ISubRegionDetector
    {
        public int CaptureTargetsCallCount { get; private set; }

        public int CreateSessionCallCount { get; private set; }

        public List<FakeSubRegionProbeSession> CreatedSessions { get; } = [];

        public IReadOnlyList<WindowProbeTarget> CaptureProbeTargets()
        {
            CaptureTargetsCallCount++;
            return targets;
        }

        public ISubRegionProbeSession CreateSession(IReadOnlyList<WindowProbeTarget> sessionTargets)
        {
            CreateSessionCallCount++;
            FakeSubRegionProbeSession session = new();
            CreatedSessions.Add(session);
            return session;
        }
    }

    private sealed class FakeSubRegionProbeSession : ISubRegionProbeSession
    {
        public List<(int X, int Y, Action<SubRegionProbeResult> Callback)> Requests { get; } = [];

        public bool IsDisposed { get; private set; }

        public Action? OnDisposing { get; set; }

        public void RequestProbe(int physicalX, int physicalY, Action<SubRegionProbeResult> onResult)
        {
            Requests.Add((physicalX, physicalY, onResult));
        }

        public void DeliverLast(SubRegionProbeResult result)
        {
            Requests[^1].Callback(result);
        }

        public void Dispose()
        {
            OnDisposing?.Invoke();
            IsDisposed = true;
        }
    }

    private sealed class SimpleCaptureService : IScreenCaptureService
    {
        public ICapturedFrame CaptureRegion(PixelRect physicalRegion) => new SolidFrame(physicalRegion);

        private sealed class SolidFrame(PixelRect bounds) : ICapturedFrame
        {
            private readonly byte[] _pixels = new byte[bounds.Width * bounds.Height * 4];

            public PixelRect Bounds { get; } = bounds;

            public int Width => Bounds.Width;

            public int Height => Bounds.Height;

            public int Stride => Bounds.Width * 4;

            public ReadOnlySpan<byte> GetPixelBytes() => _pixels;

            public void Dispose()
            {
            }
        }
    }
}
