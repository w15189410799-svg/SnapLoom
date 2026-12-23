using System.Windows.Interop;
using System.Windows.Threading;
using ScreenshotApp.App.Windows;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Tray;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowManagerBatchAndTrayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PinWindowManager_BatchHideRestoreAndNewPinWhileHidden_PreservesAllLiveStateWithoutSplitting()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            Assert.False(manager.AreAllHidden);
            Assert.False(manager.ToggleAllVisibility());

            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(100, 100, 220, 140), 10));
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(360, 100, 180, 120), 20));

            p1.SetOpacity(0.60, showBadge: false);
            p1.ApplyWheelZoom(+2, 211, 171);
            p2.SetClickThrough(true, showBadge: false);

            PixelRect p1BoundsBeforeHide = p1.CurrentPhysicalBounds;
            PixelRect p2BoundsBeforeHide = p2.CurrentPhysicalBounds;

            // 1. 一键隐藏全部贴图：不销毁、不丢失倍率/透明度/穿透态
            Assert.True(manager.ToggleAllVisibility());
            Assert.True(manager.AreAllHidden);
            Assert.Equal(2, manager.ActiveCount);
            Assert.Equal(1, manager.ClickThroughCount);
            Assert.False(p1.IsVisible);
            Assert.False(p2.IsVisible);

            // 2. 再次切换恢复显示：完整还原位置、倍率、透明度与 Win32 穿透样式
            Assert.False(manager.ToggleAllVisibility());
            Assert.False(manager.AreAllHidden);
            Assert.True(p1.IsVisible);
            Assert.True(p2.IsVisible);
            Assert.Equal(0.60, p1.CurrentOpacity, precision: 4);
            Assert.Equal(1.2, p1.CurrentScale, precision: 4);
            Assert.Equal(p1BoundsBeforeHide, p1.CurrentPhysicalBounds);
            Assert.Equal(p2BoundsBeforeHide, p2.CurrentPhysicalBounds);
            Assert.True(p2.IsClickThrough);

            nint hwnd2 = new WindowInteropHelper(p2).Handle;
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd2, out PinWindowLayeredState p2State));
            Assert.True(p2State.IsLayered);
            Assert.True(p2State.IsClickThrough);

            // 3. 隐藏态下新建贴图 -> 自动先恢复旧贴图可见，避免可见性状态分裂
            manager.SetAllHidden(true);
            Assert.True(manager.AreAllHidden);
            PinWindow p3 = manager.PinAtSelection(CreateSolidImage(new PixelRect(600, 100, 160, 100), 30));

            Assert.False(manager.AreAllHidden);
            Assert.Equal(3, manager.ActiveCount);
            Assert.True(p1.IsVisible);
            Assert.True(p2.IsVisible);
            Assert.True(p3.IsVisible);

            manager.CloseAll();
            Assert.Equal(0, manager.ActiveCount);
            Assert.False(manager.AreAllHidden);
            Assert.Equal(0, manager.ClickThroughCount);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindowManager_DisableAllClickThroughAndGetSnapshotImagesForQueue_OperateInOrder()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(100, 100, 200, 100), 11));
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(340, 100, 160, 120), 22));
            PinWindow p3 = manager.PinAtSelection(CreateSolidImage(new PixelRect(540, 100, 140, 140), 33));

            p1.SetClickThrough(true, showBadge: false);
            p3.SetClickThrough(true, showBadge: false);
            Assert.Equal(2, manager.ClickThroughCount);

            // 一键解除全部穿透：返回解除数量，且仅被解除的贴图展示“已解除穿透”徽标
            int disabled = manager.DisableAllClickThrough();
            Assert.Equal(2, disabled);
            Assert.Equal(0, manager.ClickThroughCount);
            Assert.False(p1.IsClickThrough);
            Assert.False(p2.IsClickThrough);
            Assert.False(p3.IsClickThrough);
            Assert.Equal("已解除穿透", p1.StatusBadgeText);
            Assert.Equal("已解除穿透", p3.StatusBadgeText);
            Assert.False(p2.IsStatusBadgeVisible);

            // 旋转 p1 后批量导出入队快照，必须按存活顺序返回变换后的最新图像
            p1.Rotate90Clockwise();
            IReadOnlyList<CapturedImage> snapshots = manager.GetSnapshotImagesForQueue();
            Assert.Equal(3, snapshots.Count);
            Assert.Same(p1.CurrentImage, snapshots[0]);
            Assert.Same(p2.CurrentImage, snapshots[1]);
            Assert.Same(p3.CurrentImage, snapshots[2]);
            Assert.Equal(100, snapshots[0].Width);
            Assert.Equal(200, snapshots[0].Height);

            manager.CloseAll();
            Assert.Empty(manager.GetSnapshotImagesForQueue());
        });
    }

    [Fact]
    public void App_CreateLivePinTrayMenuItems_BuildsDynamicLabelsAndExecutesExpectedCallbacks()
    {
        int toggleCalls = 0;
        int disableClickThroughCalls = 0;
        int dockAllCalls = 0;
        int undockAllCalls = 0;
        int enqueueAllCalls = 0;
        int closeAllCalls = 0;

        List<TrayMenuItem> empty = App.CreateLivePinTrayMenuItems(
            activePinCount: 0,
            clickThroughCount: 0,
            dockedPinCount: 0,
            areAllHidden: false,
            () => toggleCalls++,
            () => disableClickThroughCalls++,
            () => dockAllCalls++,
            () => undockAllCalls++,
            () => enqueueAllCalls++,
            () => closeAllCalls++);
        Assert.Empty(empty);

        // 有存活贴图、无穿透、无贴边、当前可见
        List<TrayMenuItem> visibleNoClickThrough = App.CreateLivePinTrayMenuItems(
            activePinCount: 3,
            clickThroughCount: 0,
            dockedPinCount: 0,
            areAllHidden: false,
            () => toggleCalls++,
            () => disableClickThroughCalls++,
            () => dockAllCalls++,
            () => undockAllCalls++,
            () => enqueueAllCalls++,
            () => closeAllCalls++);
        Assert.Equal(4, visibleNoClickThrough.Count);
        Assert.Equal("隐藏全部贴图 (3)", visibleNoClickThrough[0].Text);
        Assert.Equal("Shift+F3", visibleNoClickThrough[0].ShortcutText);
        Assert.Equal("全部贴边收纳 (3)", visibleNoClickThrough[1].Text);
        Assert.Equal("全部贴图打包入队 (3 张)", visibleNoClickThrough[2].Text);
        Assert.Equal("关闭全部贴图 (3)", visibleNoClickThrough[3].Text);
        Assert.True(visibleNoClickThrough[3].IsDanger);

        // 有存活贴图、有 2 张穿透、有 1 张已贴边（剩余 2 张未贴边）、当前隐藏
        List<TrayMenuItem> hiddenMixed = App.CreateLivePinTrayMenuItems(
            activePinCount: 3,
            clickThroughCount: 2,
            dockedPinCount: 1,
            areAllHidden: true,
            () => toggleCalls++,
            () => disableClickThroughCalls++,
            () => dockAllCalls++,
            () => undockAllCalls++,
            () => enqueueAllCalls++,
            () => closeAllCalls++);
        Assert.Equal(6, hiddenMixed.Count);
        Assert.Equal("显示全部贴图 (3)", hiddenMixed[0].Text);
        Assert.Equal("Shift+F3", hiddenMixed[0].ShortcutText);
        Assert.Equal("解除全部贴图穿透 (2)", hiddenMixed[1].Text);
        Assert.Equal("Alt+F3", hiddenMixed[1].ShortcutText);
        Assert.Equal("全部贴边收纳 (2)", hiddenMixed[2].Text);
        Assert.Equal("全部展开贴边 (1)", hiddenMixed[3].Text);
        Assert.Equal("全部贴图打包入队 (3 张)", hiddenMixed[4].Text);
        Assert.Equal("关闭全部贴图 (3)", hiddenMixed[5].Text);

        hiddenMixed[0].OnClick!();
        hiddenMixed[1].OnClick!();
        hiddenMixed[2].OnClick!();
        hiddenMixed[3].OnClick!();
        hiddenMixed[4].OnClick!();
        hiddenMixed[5].OnClick!();

        Assert.Equal(1, toggleCalls);
        Assert.Equal(1, disableClickThroughCalls);
        Assert.Equal(1, dockAllCalls);
        Assert.Equal(1, undockAllCalls);
        Assert.Equal(1, enqueueAllCalls);
        Assert.Equal(1, closeAllCalls);
    }

    [Fact]
    public void App_IsLivePinGlobalActionBlockedByActiveSession_BlocksOverlayAndScrollingSessions()
    {
        Assert.False(App.IsLivePinGlobalActionBlockedByActiveSession(isOverlaySessionActive: false, isScrollingSessionActive: false));
        Assert.True(App.IsLivePinGlobalActionBlockedByActiveSession(isOverlaySessionActive: true, isScrollingSessionActive: false));
        Assert.True(App.IsLivePinGlobalActionBlockedByActiveSession(isOverlaySessionActive: false, isScrollingSessionActive: true));
        Assert.True(App.IsLivePinGlobalActionBlockedByActiveSession(isOverlaySessionActive: true, isScrollingSessionActive: true));
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte seed)
    {
        byte[] pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = seed;
            pixels[i + 1] = (byte)(seed + 40);
            pixels[i + 2] = (byte)(seed + 80);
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

    private sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }
}
