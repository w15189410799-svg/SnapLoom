using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowEdgeDockingTests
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

    [Fact]
    public void PinWindow_EdgeDockingClickExpandHoverWheelAndThumbnailSynergy_WorksEndToEnd()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(200, 220, 240, 160), 40));
            pin.ApplyWheelZoom(+2, 320, 300);
            PixelRect fullBounds = pin.CurrentPhysicalBounds;
            double fullScale = pin.CurrentScale;

            // 先折叠为缩略图，再贴边收纳到左侧 -> 原贴图隐藏并入聚合 Edge Shelf，磁吸态与缩略态互不冲突
            pin.CollapseToThumbnail();
            Assert.True(pin.IsThumbnailCollapsed);
            Assert.True(manager.DockWindowToEdge(pin, PinDockEdge.Left));
            Assert.True(pin.IsDocked);
            Assert.Equal(PinDockEdge.Left, pin.DockEdge);
            Assert.False(pin.IsVisible);
            Assert.Equal(1, manager.DockedCount);
            Assert.Single(manager.ActiveEdgeShelves);
            PinEdgeShelfWindow shelf = Assert.Single(manager.ActiveEdgeShelves);
            Assert.False(shelf.AllowsTransparency);
            Assert.False(pin.AllowsTransparency);
            Assert.Equal("1", shelf.BadgeText);
            Assert.True(shelf.IsVisible);

            // 单张收纳时左键短单击聚合把手直接瞬间放出（零多余点击）并自动销毁空聚合窗
            shelf.CaptureMouseOverrideForTesting = () => true;
            shelf.ReleaseMouseCaptureOverrideForTesting = () => { };
            shelf.PhysicalCursorYProviderForTesting = () => shelf.PreferredCenterY;
            shelf.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            shelf.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });

            // 兼容模拟：直接触发把手上的短单击（确保 HandleRoot 收到路由事件）
            if (pin.IsDocked)
            {
                UIElement handleRoot = (UIElement)shelf.FindName("HandleRoot");
                handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            }

            Assert.False(pin.IsDocked);
            Assert.True(pin.IsVisible);
            Assert.Equal(0, manager.DockedCount);
            Assert.Empty(manager.ActiveEdgeShelves);
            Assert.True(shelf.IsClosed);
            Assert.True(pin.IsThumbnailCollapsed);

            pin.ExpandFromThumbnail();
            Assert.False(pin.IsThumbnailCollapsed);
            Assert.Equal(fullScale, pin.CurrentScale, precision: 4);
            Assert.Equal(fullBounds.Width, pin.CurrentPhysicalBounds.Width);
            Assert.Equal(fullBounds.Height, pin.CurrentPhysicalBounds.Height);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_ClickThroughAndGlobalHideSynergyWithEdgeDocking_PreservesAndRestoresWin32Styles()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(260, 260, 220, 140), 75));
            nint hwnd = new WindowInteropHelper(pin).Handle;

            // 开启鼠标穿透 -> Win32 WS_EX_TRANSPARENT 生效
            pin.SetClickThrough(true, showBadge: false);
            Assert.True(pin.IsClickThrough);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState ctBeforeDock));
            Assert.True(ctBeforeDock.IsClickThrough);

            // 贴边收纳 -> 逻辑仍为穿透态，但 Win32 WS_EX_TRANSPARENT 自动暂停以确保小标签永远可点击
            Assert.True(manager.DockWindowToEdge(pin, PinDockEdge.Right));
            Assert.True(pin.IsClickThrough);
            Assert.Equal(1, manager.ClickThroughCount);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState ctWhileDocked));
            Assert.False(ctWhileDocked.IsClickThrough);
            Assert.True(ctWhileDocked.IsLayered);

            // 磁吸态下执行全局隐藏再恢复 -> 聚合把手同步隐藏与恢复，原贴图维持隐藏收纳态且 Win32 穿透暂停
            PinEdgeShelfWindow shelf = Assert.Single(manager.ActiveEdgeShelves);
            Assert.True(shelf.IsVisible);
            Assert.True(manager.ToggleAllVisibility());
            Assert.False(pin.IsVisible);
            Assert.False(shelf.IsVisible);
            Assert.False(manager.ToggleAllVisibility());
            Assert.False(pin.IsVisible);
            Assert.True(shelf.IsVisible);
            Assert.True(pin.IsDocked);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState ctAfterUnhide));
            Assert.False(ctAfterUnhide.IsClickThrough);

            // 展开贴边 -> Win32 WS_EX_TRANSPARENT 自动恢复
            Assert.True(manager.UndockWindow(pin));
            Assert.True(pin.IsClickThrough);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState ctAfterUndock));
            Assert.True(ctAfterUndock.IsClickThrough);

            // 再次贴边并在磁吸期间触发“解除全部穿透” -> 展开后保持非穿透
            Assert.True(manager.DockWindowToEdge(pin, PinDockEdge.Right));
            Assert.Equal(1, manager.DisableAllClickThrough());
            Assert.False(pin.IsClickThrough);
            Assert.True(manager.UndockWindow(pin));
            Assert.False(pin.IsClickThrough);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState ctCleared));
            Assert.False(ctCleared.IsClickThrough);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindowManager_DockAllAndUndockAll_RespectsDualMonitorOuterEdgesAndAvoidsTabOverlap()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(LeftSecondary100, Primary150);
            using PinWindowManager manager = new(monitorService);

            // 两张位于主屏（右侧屏），主屏左侧为双屏接缝不可吸，右侧为外侧边可吸
            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(200, 300, 200, 140), 15));
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(240, 310, 200, 140), 35));
            // 一张位于左副屏（负坐标），仅左缘为外侧边可吸
            PinWindow p3 = manager.PinAtSelection(CreateSolidImage(new PixelRect(-800, 300, 200, 140), 55));

            // 显式尝试向共享接缝贴边必须被拒绝
            Assert.False(manager.CanDockWindowToEdge(p1, PinDockEdge.Left));
            Assert.False(manager.DockWindowToEdge(p1, PinDockEdge.Left));
            Assert.False(manager.CanDockWindowToEdge(p3, PinDockEdge.Right));
            Assert.False(manager.DockWindowToEdge(p3, PinDockEdge.Right));

            int docked = manager.DockAllToNearestOuterEdge();
            Assert.Equal(3, docked);
            Assert.Equal(3, manager.DockedCount);
            Assert.Equal(PinDockEdge.Right, p1.DockEdge);
            Assert.Equal(PinDockEdge.Right, p2.DockEdge);
            Assert.Equal(PinDockEdge.Left, p3.DockEdge);

            // 同侧两张贴图合并进主屏右侧唯一聚合把手，左副屏单独 1 个聚合把手（总计 2 个，绝不堆叠独立窄条）
            Assert.Equal(2, manager.ActiveEdgeShelves.Count);
            PinEdgeShelfWindow? rightShelf = manager.FindEdgeShelfForPin(p1);
            PinEdgeShelfWindow? leftShelf = manager.FindEdgeShelfForPin(p3);
            Assert.NotNull(rightShelf);
            Assert.NotNull(leftShelf);
            Assert.Same(rightShelf, manager.FindEdgeShelfForPin(p2));
            Assert.NotSame(rightShelf, leftShelf);
            Assert.Equal(2, rightShelf!.ItemCount);
            Assert.Equal("2", rightShelf.BadgeText);
            Assert.Equal(1, leftShelf!.ItemCount);
            Assert.Equal("1", leftShelf.BadgeText);

            int undocked = manager.UndockAll();
            Assert.Equal(3, undocked);
            Assert.Equal(0, manager.DockedCount);
            Assert.Empty(manager.ActiveEdgeShelves);
            Assert.False(p1.IsDocked);
            Assert.False(p2.IsDocked);
            Assert.False(p3.IsDocked);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindowManager_TripleMonitorMiddlePinUndockAndRealignFallback_RestoresMiddleAndAvoidsSeam()
    {
        RunOnStaThread(() =>
        {
            MonitorInfo middle = new(@"\\.\DISPLAY_MID", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 96, 96, IsPrimary: true);
            MonitorInfo right = new(@"\\.\DISPLAY_RIGHT", new PixelRect(1920, 0, 1920, 1080), new PixelRect(1920, 0, 1920, 1040), 96, 96, IsPrimary: false);

            // 1. 三屏中间屏贴图全收后分别测试单张展开与全部展开：必须准确回到中间屏而非被夹紧至左右副屏
            FakeMonitorService tripleMonitors = new(LeftSecondary100, middle, right);
            using (PinWindowManager tripleManager = new(tripleMonitors))
            {
                PinWindow pLeftHalf = tripleManager.PinAtSelection(CreateSolidImage(new PixelRect(260, 240, 200, 140), 10));
                PinWindow pRightHalf = tripleManager.PinAtSelection(CreateSolidImage(new PixelRect(1420, 240, 200, 140), 20));

                Assert.Equal(2, tripleManager.DockAllToNearestOuterEdge());
                Assert.Equal(PinDockEdge.Left, pLeftHalf.DockEdge);
                Assert.True(pLeftHalf.CurrentPhysicalBounds.Left < 0);
                Assert.Equal(PinDockEdge.Right, pRightHalf.DockEdge);
                Assert.True(pRightHalf.CurrentPhysicalBounds.Right > 1920);

                Assert.True(tripleManager.UndockWindow(pLeftHalf));
                Assert.True(pLeftHalf.CurrentPhysicalBounds.Left >= middle.WorkAreaBounds.Left);
                Assert.True(pLeftHalf.CurrentPhysicalBounds.Right <= middle.WorkAreaBounds.Right);

                Assert.Equal(1, tripleManager.UndockAll());
                Assert.True(pRightHalf.CurrentPhysicalBounds.Left >= middle.WorkAreaBounds.Left);
                Assert.True(pRightHalf.CurrentPhysicalBounds.Right <= middle.WorkAreaBounds.Right);

                tripleManager.CloseAll();
            }

            // 2. 已磁吸右缘贴图在新接入右侧屏导致原边变成共享接缝后触发重对齐：必须同步切换为外侧 Left 边，严禁吸在中间接缝
            FakeMonitorService dynamicMonitors = new(LeftSecondary100);
            using (PinWindowManager seamManager = new(dynamicMonitors))
            {
                PinWindow pin = seamManager.PinAtSelection(CreateSolidImage(new PixelRect(-900, 260, 200, 140), 30));
                Assert.True(seamManager.DockWindowToEdge(pin, PinDockEdge.Right));
                Assert.Equal(PinDockEdge.Right, pin.DockEdge);

                // 接入右侧主屏，原 LeftSecondary100 右缘（X=0）变为双屏共享接缝
                dynamicMonitors.SetMonitors(LeftSecondary100, Primary150);

                nint hwnd = new WindowInteropHelper(pin).Handle;
                PixelRect tabBeforeDrag = pin.CurrentPhysicalBounds;
                Point localPos = new(6, 20);
                pin.CaptureMouseOverrideForTesting = () => true;
                pin.ReleaseMouseCaptureOverrideForTesting = () => { };
                pin.LocalMousePositionResolverForTesting = _ => localPos;
                pin.LeftButtonStateResolverForTesting = _ => MouseButtonState.Pressed;
                pin.DragMoveOverrideForTesting = () =>
                {
                    // 仅沿边纵向微拖（向内位移 0 < 拖离阈值），触发 RealignDockedWindow
                    _ = Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(
                        hwnd,
                        new PixelRect(tabBeforeDrag.Left, tabBeforeDrag.Top + 20, tabBeforeDrag.Width, tabBeforeDrag.Height));
                };

                pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                localPos = new Point(6, 40);
                pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });

                Assert.True(pin.IsDocked);
                Assert.Equal(PinDockEdge.Left, pin.DockEdge);
                Assert.Equal(LeftSecondary100.WorkAreaBounds.Left, pin.CurrentPhysicalBounds.Left);

                seamManager.CloseAll();
            }

            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte seed)
    {
        byte[] pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = seed;
            pixels[i + 1] = (byte)(seed + 30);
            pixels[i + 2] = (byte)(seed + 60);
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
        private IReadOnlyList<MonitorInfo> _monitors = monitors;

        public void SetMonitors(params MonitorInfo[] monitors) => _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }
}
