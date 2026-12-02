using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowManagerTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PinAtSelection_RealHwndRectMatchesExactPhysicalBoundsAcrossInitialAndZoomStates()
    {
        RunOnStaThread(() =>
        {
            Win32MonitorService realMonitors = new();
            MonitorInfo primary = realMonitors.GetMonitors()[0];

            PixelRect selection = new(
                primary.PhysicalBounds.Left + 80,
                primary.PhysicalBounds.Top + 80,
                240,
                160);

            CapturedImage image = CreateSolidImage(selection);

            using PinWindowManager manager = new(realMonitors);
            PinWindow pin = manager.PinAtSelection(image);

            PixelRect expectedInitialBounds = new(
                selection.X - PinWindow.BorderPhysicalPixels,
                selection.Y - PinWindow.BorderPhysicalPixels,
                selection.Width + (PinWindow.BorderPhysicalPixels * 2),
                selection.Height + (PinWindow.BorderPhysicalPixels * 2));

            Assert.Equal(1, manager.ActiveCount);
            Assert.True(pin.Topmost);
            Assert.False(pin.ShowInTaskbar);
            Assert.Equal(1.0, pin.CurrentScale);
            Assert.Equal(expectedInitialBounds, pin.CurrentPhysicalBounds);

            // 校验真实 Win32 HWND 物理矩形（GetWindowRect），防高 DPI 少 1px 回归
            nint hwnd = new WindowInteropHelper(pin).Handle;
            Assert.NotEqual(nint.Zero, hwnd);
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect actualInitialRect));
            Assert.Equal(expectedInitialBounds, actualInitialRect);

            // 滚轮向上放大 2 步 (+20% -> 1.2x) 并校验真实 HWND 物理边界
            int centerX = actualInitialRect.Left + (actualInitialRect.Width / 2);
            int centerY = actualInitialRect.Top + (actualInitialRect.Height / 2);
            pin.ApplyWheelZoom(+2, centerX, centerY);

            Assert.Equal(1.2, pin.CurrentScale, precision: 4);
            Assert.Equal((int)Math.Round(240 * 1.2) + 2, pin.CurrentPhysicalBounds.Width);
            Assert.Equal((int)Math.Round(160 * 1.2) + 2, pin.CurrentPhysicalBounds.Height);
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect actualZoomedInRect));
            Assert.Equal(pin.CurrentPhysicalBounds, actualZoomedInRect);

            // 滚轮向下缩回 2 步 -> 精准吸附 1.0x 并校验真实 HWND 还原
            pin.ApplyWheelZoom(-2, centerX, centerY);
            Assert.Equal(1.0, pin.CurrentScale);
            Assert.Equal(242, pin.CurrentPhysicalBounds.Width);
            Assert.Equal(162, pin.CurrentPhysicalBounds.Height);
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect actualRestoredRect));
            Assert.Equal(pin.CurrentPhysicalBounds, actualRestoredRect);

            // 关闭窗口自动从管理器移除
            pin.Close();
            Assert.Equal(0, manager.ActiveCount);
        });
    }

    [Fact]
    public void PinWindow_ImageWithTrailingPaddingBytes_RendersWithoutThrowing()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            // 构造包含尾随冗余字节的 CapturedImage（Length > stride * height），验证 CreateBitmap 拷贝不越界
            PixelRect selection = new(100, 100, 32, 24);
            int stride = selection.Width * 4;
            byte[] paddedPixels = new byte[(stride * selection.Height) + 512];
            for (int i = 3; i < stride * selection.Height; i += 4)
            {
                paddedPixels[i] = 255;
            }

            CapturedImage paddedImage = new(selection, selection.Width, selection.Height, stride, paddedPixels);
            PinWindow pin = manager.PinAtSelection(paddedImage);

            Assert.Equal(1, manager.ActiveCount);
            pin.Close();
            Assert.Equal(0, manager.ActiveCount);
        });
    }

    [Fact]
    public void PinFromClipboard_SupportsMultiplePinsScalesOversizedImageAndCloseAllReleasesAll()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            CapturedImage small = CreateSolidImage(new PixelRect(0, 0, 200, 120));
            CapturedImage oversized = CreateSolidImage(new PixelRect(0, 0, 3840, 2160));

            PinWindow p1 = manager.PinFromClipboard(small);
            PinWindow p2 = manager.PinFromClipboard(oversized);

            Assert.Equal(2, manager.ActiveCount);
            Assert.Equal(1.0, p1.CurrentScale);
            Assert.True(p2.CurrentScale < 1.0);
            Assert.True(p2.CurrentPhysicalBounds.Width <= Primary150.WorkAreaBounds.Width);
            Assert.True(p2.CurrentPhysicalBounds.Height <= Primary150.WorkAreaBounds.Height);

            manager.CloseAll();
            Assert.Equal(0, manager.ActiveCount);
        });
    }

    [Fact]
    public void PinWindow_HoverCloseButton_ShowsOnHoverAdaptsForTinyPinAndClosesOnlyTargetPin()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(100, 100, 240, 160)));
            PinWindow tiny = manager.PinAtSelection(CreateSolidImage(new PixelRect(400, 100, 24, 24)));

            Assert.Equal(2, manager.ActiveCount);
            Assert.False(p1.IsHoverCloseButtonVisible);
            Assert.Equal(22.0, p1.HoverCloseButtonControl.Width);
            Assert.Equal(16.0, tiny.HoverCloseButtonControl.Width);

            // 悬停进入显示 ×，离开隐藏 ×
            p1.UpdateHoverControlsVisibility(isPointerInside: true);
            Assert.True(p1.IsHoverCloseButtonVisible);
            p1.UpdateHoverControlsVisibility(isPointerInside: false);
            Assert.False(p1.IsHoverCloseButtonVisible);

            // 点击指定贴图上的悬停 × 仅关闭当前贴图，保留其余贴图
            p1.UpdateHoverControlsVisibility(isPointerInside: true);
            p1.HoverCloseButtonControl.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            Assert.Equal(1, manager.ActiveCount);
            Assert.Same(tiny, Assert.Single(manager.ActiveWindows));

            manager.CloseAll();
            Assert.Equal(0, manager.ActiveCount);
        });
    }

    [Fact]
    public void PinWindow_MiddleClick_ClosesTargetWithoutPassThroughAndGuardsOutOfBoundsOrCaptureLoss()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 220, 140)));
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(380, 120, 220, 140)));
            Assert.Equal(2, manager.ActiveCount);

            bool captured = false;
            Point localPos = new(40, 40);
            p1.CaptureMouseOverrideForTesting = () =>
            {
                captured = true;
                return true;
            };
            p1.ReleaseMouseCaptureOverrideForTesting = () => captured = false;
            p1.LocalMousePositionResolverForTesting = _ => localPos;

            // 1. 仅收到中键抬起（窗外按下拖入）-> 安全忽略，不误关
            MouseButtonEventArgs strayUp = CreateMiddleMouseEvent(UIElement.PreviewMouseUpEvent);
            p1.RaiseEvent(strayUp);
            Assert.False(strayUp.Handled);
            Assert.Equal(2, manager.ActiveCount);

            // 2. 窗内按下中键但拖出窗外松开 -> 吞掉事件防穿透，但不关闭贴图
            MouseButtonEventArgs downOut = CreateMiddleMouseEvent(UIElement.PreviewMouseDownEvent);
            p1.RaiseEvent(downOut);
            Assert.True(downOut.Handled);
            Assert.True(captured);

            localPos = new Point(-20, -10);
            MouseButtonEventArgs upOut = CreateMiddleMouseEvent(UIElement.PreviewMouseUpEvent);
            p1.RaiseEvent(upOut);
            Assert.True(upOut.Handled);
            Assert.False(captured);
            Assert.Equal(2, manager.ActiveCount);

            // 3. 按下中键途中发生外部 LostMouseCapture -> 清理挂起状态，后续松手不误关
            p1.RaiseEvent(CreateMiddleMouseEvent(UIElement.PreviewMouseDownEvent));
            Assert.True(captured);
            captured = false;
            p1.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = Mouse.LostMouseCaptureEvent
            });
            localPos = new Point(40, 40);
            p1.RaiseEvent(CreateMiddleMouseEvent(UIElement.PreviewMouseUpEvent));
            Assert.Equal(2, manager.ActiveCount);

            // 4. 正常窗内中键按下 + 窗内松开 -> 吞掉双事件并秒关 p1，保留 p2
            MouseButtonEventArgs downIn = CreateMiddleMouseEvent(UIElement.PreviewMouseDownEvent);
            p1.RaiseEvent(downIn);
            Assert.True(downIn.Handled);

            MouseButtonEventArgs upIn = CreateMiddleMouseEvent(UIElement.PreviewMouseUpEvent);
            p1.RaiseEvent(upIn);
            Assert.True(upIn.Handled);
            Assert.False(captured);
            Assert.Equal(1, manager.ActiveCount);
            Assert.Same(p2, Assert.Single(manager.ActiveWindows));

            manager.CloseAll();
            Assert.Equal(0, manager.ActiveCount);
        });
    }

    [Fact]
    public void PinWindow_ContextMenuActions_CopySaveReset100CloseCurrentCloseAllAndHandleErrors()
    {
        RunOnStaThread(() =>
        {
            Win32MonitorService realMonitors = new();
            MonitorInfo primary = realMonitors.GetMonitors()[0];

            List<CapturedImage> copiedImages = [];
            List<(CapturedImage Image, Window? Owner)> savedRequests = [];
            List<Exception> reportedErrors = [];
            bool throwOnCopy = false;

            using PinWindowManager manager = new(
                realMonitors,
                copyImageAction: image =>
                {
                    if (throwOnCopy)
                    {
                        throw new InvalidOperationException("Simulated clipboard failure");
                    }

                    copiedImages.Add(image);
                    return true;
                },
                saveImageAction: (image, owner) => savedRequests.Add((image, owner)),
                operationFailedHandler: reportedErrors.Add);

            PixelRect rect1 = new(primary.PhysicalBounds.Left + 80, primary.PhysicalBounds.Top + 80, 200, 120);
            PixelRect rect2 = new(primary.PhysicalBounds.Left + 340, primary.PhysicalBounds.Top + 80, 160, 100);
            PixelRect rect3 = new(primary.PhysicalBounds.Left + 540, primary.PhysicalBounds.Top + 80, 160, 100);

            CapturedImage image1 = CreateSolidImage(rect1);
            PinWindow p1 = manager.PinAtSelection(image1);
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(rect2));
            PinWindow p3 = manager.PinAtSelection(CreateSolidImage(rect3));
            Assert.Equal(3, manager.ActiveCount);

            // 初始 100% 时：打开右键菜单并验证全部 6 个矢量图标 Stroke 绑定激活且颜色与前景色一致
            Assert.NotNull(p1.ContextMenu);
            p1.ContextMenu.IsOpen = true;
            FlushDispatcher();
            try
            {
                MenuItem[] allMenuItems =
                [
                    p1.CopyMenuItemControl,
                    p1.SaveMenuItemControl,
                    p1.ExtractTextMenuItemControl,
                    p1.ResetZoomMenuItemControl,
                    p1.CloseCurrentMenuItemControl,
                    p1.CloseAllMenuItemControl
                ];

                Assert.Equal("提取文字", p1.ExtractTextMenuItemControl.Header);
                Assert.Equal("O", p1.ExtractTextMenuItemControl.InputGestureText);

                foreach (MenuItem item in allMenuItems)
                {
                    Path iconPath = Assert.IsType<Path>(item.Icon);
                    BindingExpression? strokeBinding = BindingOperations.GetBindingExpression(iconPath, Shape.StrokeProperty);
                    Assert.NotNull(strokeBinding);
                    Assert.Equal(BindingStatus.Active, strokeBinding.Status);

                    SolidColorBrush strokeBrush = Assert.IsType<SolidColorBrush>(iconPath.Stroke);
                    SolidColorBrush foregroundBrush = Assert.IsType<SolidColorBrush>(item.Foreground);
                    Assert.Equal(foregroundBrush.Color, strokeBrush.Color);
                }

                Assert.True(p1.CopyMenuItemControl.IsEnabled);
                Assert.True(p1.SaveMenuItemControl.IsEnabled);
                Assert.False(p1.ResetZoomMenuItemControl.IsEnabled);
                Assert.Equal("原始大小 (100%)", p1.ResetZoomMenuItemControl.Header);
                Assert.Equal("关闭全部贴图 (3)", p1.CloseAllMenuItemControl.Header);
                Assert.True(p1.CloseAllMenuItemControl.IsEnabled);
            }
            finally
            {
                p1.ContextMenu.IsOpen = false;
                FlushDispatcher();
            }

            // 1. 右键菜单「复制图像」-> 触发回调并显示“已复制”徽标
            p1.CopyMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Same(image1, Assert.Single(copiedImages));
            Assert.True(p1.IsStatusBadgeVisible);
            Assert.Equal("已复制", p1.StatusBadgeText);

            // 回调抛异常时必须安全捕获转发，不得崩溃
            throwOnCopy = true;
            p1.CopyMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.IsType<InvalidOperationException>(Assert.Single(reportedErrors));
            throwOnCopy = false;

            // 2. 右键菜单「保存为 PNG...」-> 传入原图与当前贴图窗口作为 Owner 防 Topmost 遮挡
            p1.SaveMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            (CapturedImage savedImg, Window? savedOwner) = Assert.Single(savedRequests);
            Assert.Same(image1, savedImg);
            Assert.Same(p1, savedOwner);

            // 3. 放大到 140% 后，右键菜单「恢复 100%」启用并能精确还原 1:1 HWND 物理尺寸与 NearestNeighbor
            int centerX = p1.CurrentPhysicalBounds.Left + (p1.CurrentPhysicalBounds.Width / 2);
            int centerY = p1.CurrentPhysicalBounds.Top + (p1.CurrentPhysicalBounds.Height / 2);
            p1.ApplyWheelZoom(+4, centerX, centerY);
            Assert.Equal(1.4, p1.CurrentScale, precision: 4);
            Assert.Equal(BitmapScalingMode.HighQuality, p1.ImageScalingMode);

            p1.SyncContextMenuState();
            Assert.True(p1.ResetZoomMenuItemControl.IsEnabled);
            Assert.Equal("恢复 100% (当前 140%)", p1.ResetZoomMenuItemControl.Header);

            p1.ResetZoomMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1.0, p1.CurrentScale);
            Assert.Equal(202, p1.CurrentPhysicalBounds.Width);
            Assert.Equal(122, p1.CurrentPhysicalBounds.Height);
            Assert.Equal(BitmapScalingMode.NearestNeighbor, p1.ImageScalingMode);
            Assert.Equal("100%", p1.StatusBadgeText);

            nint hwnd1 = new WindowInteropHelper(p1).Handle;
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(hwnd1, out PixelRect restoredRect));
            Assert.Equal(p1.CurrentPhysicalBounds, restoredRect);

            // 4. 右键菜单「关闭当前贴图」-> 仅关闭 p1，剩 p2/p3
            p1.CloseCurrentMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(2, manager.ActiveCount);

            p2.SyncContextMenuState();
            Assert.Equal("关闭全部贴图 (2)", p2.CloseAllMenuItemControl.Header);

            // 5. 右键菜单「关闭全部贴图」-> 一键关闭剩余全部贴图
            p2.CloseAllMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(0, manager.ActiveCount);
            Assert.False(p3.IsVisible);
        });
    }

    private static MouseButtonEventArgs CreateMiddleMouseEvent(RoutedEvent routedEvent)
    {
        return new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Middle)
        {
            RoutedEvent = routedEvent
        };
    }

    private static void FlushDispatcher()
    {
        DispatcherFrame frame = new();
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new DispatcherOperationCallback(static state =>
            {
                ((DispatcherFrame)state).Continue = false;
                return null;
            }),
            frame);
        Dispatcher.PushFrame(frame);
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds)
    {
        byte[] pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 200;
            pixels[i + 1] = 120;
            pixels[i + 2] = 40;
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
