using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenshotApp.App.Windows;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Tray;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowWorkspaceSnapshotTests : IDisposable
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
        new PixelRect(-1920, 0, 1920, 1080),
        new PixelRect(-1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    private readonly string _tempDir;

    public PinWindowWorkspaceSnapshotTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_AppSnap_{Guid.NewGuid():N}");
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
        catch
        {
        }
    }

    [Fact]
    public void PinWindowManager_ExportSaveAndRestoreAcrossDisconnectedSecondaryMonitor_ClampsAndRestoresAllStates()
    {
        RunOnStaThread(() =>
        {
            MutableMonitorService monitorService = new(LeftSecondary100, Primary150);
            PinWorkspaceSnapshotStore store = new(_tempDir);

            using PinWindowManager manager = new(monitorService);
            // 1) 位于左副屏负坐标的普通贴图（带缩放、半透明、穿透）
            PinWindow secondaryPin = manager.PinAtSelection(CreateSolidImage(new PixelRect(-1200, 240, 220, 140), 25));
            secondaryPin.SetOpacity(0.60, showBadge: false);
            secondaryPin.SetClickThrough(true, showBadge: false);
            secondaryPin.ApplyWheelZoom(+2, -1090, 310);

            // 2) 位于主屏并贴边收纳到右缘的贴图（带穿透暂停）
            PinWindow dockedPin = manager.PinAtSelection(CreateSolidImage(new PixelRect(400, 300, 200, 140), 80));
            dockedPin.SetClickThrough(true, showBadge: false);
            Assert.True(manager.DockWindowToEdge(dockedPin, PinDockEdge.Right));

            // 3) 位于主屏的缩略图折叠态贴图
            PinWindow collapsedPin = manager.PinAtSelection(CreateSolidImage(new PixelRect(700, 220, 260, 160), 140));
            collapsedPin.CollapseToThumbnail();

            PinWorkspaceSnapshot exported = manager.ExportWorkspaceSnapshot();
            PinWorkspaceSnapshotSaveResult saved = store.Save(exported);
            Assert.True(saved.Succeeded);
            Assert.Equal(3, saved.SavedCount);

            // 模拟拔掉左副屏（仅剩主屏），且当前管理器处于全部隐藏态
            monitorService.SetMonitors(Primary150);
            manager.SetAllHidden(true);
            Assert.True(manager.AreAllHidden);

            PinWorkspaceSnapshotLoadResult loaded = store.Load();
            Assert.True(loaded.HasItems);

            int restoredCount = manager.RestoreFromWorkspaceSnapshot(loaded.Snapshot!);
            Assert.Equal(3, restoredCount);
            Assert.False(manager.AreAllHidden);
            Assert.Equal(3, manager.ActiveCount);
            Assert.Equal(1, manager.DockedCount);
            Assert.Equal(2, manager.ClickThroughCount);

            // 校验第 1 张（原负坐标副屏贴图）已安全夹紧回主屏工作区，并完整还原透明度/倍率/Win32 穿透态
            PinWindow r0 = manager.ActiveWindows[0];
            Assert.True(r0.CurrentPhysicalBounds.Left >= Primary150.WorkAreaBounds.Left);
            Assert.True(r0.CurrentPhysicalBounds.Right <= Primary150.WorkAreaBounds.Right);
            Assert.Equal(0.60, r0.CurrentOpacity, precision: 4);
            Assert.Equal(1.2, r0.CurrentScale, precision: 4);
            Assert.True(r0.IsClickThrough);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(new WindowInteropHelper(r0).Handle, out PinWindowLayeredState r0State));
            Assert.True(r0State.IsClickThrough);

            // 校验第 2 张（贴边收纳 + 穿透暂停）保持 Edge Tab 态且 Win32 穿透暂停，展开后恢复穿透
            PinWindow r1 = manager.ActiveWindows[1];
            Assert.True(r1.IsDocked);
            Assert.Equal(PinDockEdge.Right, r1.DockEdge);
            Assert.True(r1.IsEdgeTabVisible);
            Assert.True(r1.IsClickThrough);
            nint r1Hwnd = new WindowInteropHelper(r1).Handle;
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(r1Hwnd, out PinWindowLayeredState r1DockedState));
            Assert.False(r1DockedState.IsClickThrough);
            Assert.True(manager.UndockWindow(r1));
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(r1Hwnd, out PinWindowLayeredState r1UndockedState));
            Assert.True(r1UndockedState.IsClickThrough);

            // 校验第 3 张（缩略图折叠态）恢复折叠态且双击展开能还原原图尺寸
            PinWindow r2 = manager.ActiveWindows[2];
            Assert.True(r2.IsThumbnailCollapsed);
            r2.ExpandFromThumbnail();
            Assert.False(r2.IsThumbnailCollapsed);
            Assert.Equal(262, r2.CurrentPhysicalBounds.Width);
            Assert.Equal(162, r2.CurrentPhysicalBounds.Height);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_DragReleaseNearOuterEdgeAutoDocksAndDragInwardUndocks()
    {
        RunOnStaThread(() =>
        {
            MutableMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(300, 300, 220, 140), 50));
            nint hwnd = new WindowInteropHelper(pin).Handle;

            Point localPos = new(10, 10);
            pin.CaptureMouseOverrideForTesting = () => true;
            pin.ReleaseMouseCaptureOverrideForTesting = () => { };
            pin.LocalMousePositionResolverForTesting = _ => localPos;
            pin.LeftButtonStateResolverForTesting = _ => MouseButtonState.Pressed;

            // 1. 拖拽释放靠近屏幕左外缘 -> 自动磁吸收纳为 Left Edge Tab
            pin.DragMoveOverrideForTesting = () =>
            {
                _ = Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(hwnd, new PixelRect(10, 320, 222, 142));
            };

            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            localPos = new Point(30, 10);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });

            Assert.True(pin.IsDocked);
            Assert.Equal(PinDockEdge.Left, pin.DockEdge);
            Assert.Equal(0, pin.CurrentPhysicalBounds.Left);

            // 2. 拖拽 Edge Tab 向屏内超过阈值释放 -> 解除磁吸并在新位置恢复贴图
            PixelRect tabBounds = pin.CurrentPhysicalBounds;
            localPos = new Point(6, 20);
            pin.DragMoveOverrideForTesting = () =>
            {
                _ = Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(
                    hwnd,
                    new PixelRect(tabBounds.Left + 120, tabBounds.Top + 40, tabBounds.Width, tabBounds.Height));
            };

            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            localPos = new Point(26, 20);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });

            Assert.False(pin.IsDocked);
            Assert.False(pin.IsEdgeTabVisible);
            Assert.True(pin.CurrentPhysicalBounds.Left >= 120);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void App_PersistWorkspaceOnExitAndTraySubMenu_EnforcesPrivacyDefaultAndLifecycle()
    {
        RunOnStaThread(() =>
        {
            MutableMonitorService monitorService = new(Primary150);
            PinWorkspaceSnapshotStore store = new(_tempDir);
            using PinWindowManager manager = new(monitorService);
            _ = manager.PinAtSelection(CreateSolidImage(new PixelRect(180, 180, 160, 100), 60));

            // 隐私默认关闭（AutoSaveWorkspaceOnExit == false）时，退出绝不创建目录或写任何快照文件
            int disabledFlag = 0;
            Assert.True(App.PersistWorkspaceBeforeShutdownOnce(ref disabledFlag, autoSaveEnabled: false, manager, store));
            Assert.False(Directory.Exists(_tempDir));
            Assert.False(store.HasValidSnapshot());

            // 模拟真实 WPF Shutdown 时序：关闭窗口前先幂等落盘，随后窗口全部关闭触发 OnExit 再次调用必须跳过且不得清空刚保存的快照
            int shutdownFlag = 0;
            Assert.True(App.PersistWorkspaceBeforeShutdownOnce(ref shutdownFlag, autoSaveEnabled: true, manager, store));
            Assert.True(store.HasValidSnapshot());
            Assert.Equal(1, store.GetSnapshotItemCount());

            manager.CloseAll();
            Assert.Equal(0, manager.ActiveCount);

            // OnExit 在窗口清空后再次进入：必须因幂等标志跳过，保留快照不被误删
            Assert.False(App.PersistWorkspaceBeforeShutdownOnce(ref shutdownFlag, autoSaveEnabled: true, manager, store));
            Assert.True(store.HasValidSnapshot());
            Assert.Equal(1, store.GetSnapshotItemCount());

            // 关闭自动保存时启动不自动恢复
            Assert.Equal(0, App.TryAutoRestoreWorkspace(autoSaveEnabled: false, manager, store));
            Assert.Equal(0, manager.ActiveCount);

            // 开启自动保存时启动自动恢复
            Assert.Equal(1, App.TryAutoRestoreWorkspace(autoSaveEnabled: true, manager, store));
            Assert.Equal(1, manager.ActiveCount);

            // 恢复含 null 条目的快照清单不崩溃且安全跳过
            PinWorkspaceSnapshot snapshotWithNull = new()
            {
                Items =
                [
                    null!,
                    new PinWorkspaceSnapshotItem
                    {
                        Id = "valid-item",
                        PhysicalBounds = new PixelRect(120, 120, 100, 80),
                        Image = CreateSolidImage(new PixelRect(0, 0, 98, 78), 33)
                    }
                ]
            };
            Assert.Equal(1, manager.RestoreFromWorkspaceSnapshot(snapshotWithNull));

            // 开启自动保存但退出前已清空全部贴图 -> 关闭前首次落盘自动清除陈旧快照
            manager.CloseAll();
            int emptyExitFlag = 0;
            Assert.True(App.PersistWorkspaceBeforeShutdownOnce(ref emptyExitFlag, autoSaveEnabled: true, manager, store));
            Assert.False(store.HasValidSnapshot());

            // 校验托盘“贴图工作台”子菜单项状态与回调
            int saveCalls = 0;
            int restoreCalls = 0;
            int clearCalls = 0;
            int toggleCalls = 0;

            TrayMenuItem subMenu = App.CreatePinWorkspaceTrayMenuItem(
                activePinCount: 2,
                savedSnapshotItemCount: 3,
                autoSaveWorkspaceOnExit: true,
                () => saveCalls++,
                () => restoreCalls++,
                () => clearCalls++,
                () => toggleCalls++);

            Assert.Equal("贴图工作台 (2)", subMenu.Text);
            Assert.Equal(5, subMenu.Children.Count);

            TrayMenuItem emptyActiveSubMenu = App.CreatePinWorkspaceTrayMenuItem(
                activePinCount: 0,
                savedSnapshotItemCount: 0,
                autoSaveWorkspaceOnExit: false,
                static () => { },
                static () => { },
                static () => { },
                static () => { });
            Assert.Equal("贴图工作台", emptyActiveSubMenu.Text);
            Assert.Equal("保存当前贴图工作台 (2)", subMenu.Children[0].Text);
            Assert.True(subMenu.Children[0].IsEnabled);
            Assert.Equal("恢复上次贴图工作台 (3 张)", subMenu.Children[1].Text);
            Assert.True(subMenu.Children[1].IsEnabled);
            Assert.Equal("清除贴图工作台快照", subMenu.Children[2].Text);
            Assert.True(subMenu.Children[2].IsEnabled);
            Assert.True(subMenu.Children[3].IsSeparator);
            Assert.Equal("退出时自动保存贴图工作台", subMenu.Children[4].Text);
            Assert.True(subMenu.Children[4].IsChecked);

            subMenu.Children[0].OnClick!();
            subMenu.Children[1].OnClick!();
            subMenu.Children[2].OnClick!();
            subMenu.Children[4].OnClick!();
            Assert.Equal(1, saveCalls);
            Assert.Equal(1, restoreCalls);
            Assert.Equal(1, clearCalls);
            Assert.Equal(1, toggleCalls);

            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte seed)
    {
        byte[] pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = seed;
            pixels[i + 1] = (byte)(seed + 25);
            pixels[i + 2] = (byte)(seed + 50);
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, bounds.Width * 4, pixels);
    }

    private static void RunOnStaThread(Action testBody)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                testBody();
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

    private sealed class MutableMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private IReadOnlyList<MonitorInfo> _monitors = monitors;

        public void SetMonitors(params MonitorInfo[] monitors) => _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }
}
