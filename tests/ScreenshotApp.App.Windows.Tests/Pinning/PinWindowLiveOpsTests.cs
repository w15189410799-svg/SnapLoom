using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowLiveOpsTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PinWindow_CtrlWheelAndOpacityMenu_UpdatesRealWin32LayeredStateAndUnloadsAtOpaque()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(CreateAsymmetricImage(new PixelRect(120, 120, 240, 140)));
            Assert.False(pin.AllowsTransparency);

            nint hwnd = new WindowInteropHelper(pin).Handle;
            Assert.NotEqual(nint.Zero, hwnd);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState initial));
            Assert.False(initial.IsLayered);
            Assert.Equal((byte)255, initial.Alpha);

            // Ctrl + 滚轮向下 3 格 -> 70%，启用 WS_EX_LAYERED 但未穿透
            pin.ModifiersResolverForTesting = () => ModifierKeys.Control;
            MouseWheelEventArgs wheelDown = new(Mouse.PrimaryDevice, 0, -Mouse.MouseWheelDeltaForOneLine * 3)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            };
            pin.RaiseEvent(wheelDown);
            Assert.True(wheelDown.Handled);
            Assert.Equal(0.70, pin.CurrentOpacity, precision: 4);
            Assert.Equal("透明度 70%", pin.StatusBadgeText);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState dimmed));
            Assert.True(dimmed.IsLayered);
            Assert.False(dimmed.IsClickThrough);
            Assert.Equal(PinWindowMath.OpacityToAlphaByte(0.70), dimmed.Alpha);

            // 经历一次完整 Dispatcher 渲染周期后，WS_EX_LAYERED 与 LWA_ALPHA 仍必须稳定保持不被 WPF 剥离
            FlushDispatcher();
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState dimmedAfterRender));
            Assert.True(dimmedAfterRender.IsLayered);
            Assert.Equal(PinWindowMath.OpacityToAlphaByte(0.70), dimmedAfterRender.Alpha);

            // 右键透明度快捷档位 40% -> 勾选 40% 并更新 Win32 alpha
            pin.Opacity40MenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            pin.SyncContextMenuState();
            Assert.Equal(0.40, pin.CurrentOpacity, precision: 4);
            Assert.True(pin.Opacity40MenuItemControl.IsChecked);
            Assert.False(pin.Opacity100MenuItemControl.IsChecked);
            Assert.Equal("透明度 40%", pin.StatusBadgeText);

            // 切回 100% -> 自动卸载 WS_EX_LAYERED 恢复零分层开销
            pin.Opacity100MenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            pin.SyncContextMenuState();
            Assert.Equal(1.00, pin.CurrentOpacity);
            Assert.True(pin.Opacity100MenuItemControl.IsChecked);
            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState opaque));
            Assert.False(opaque.IsLayered);
            Assert.False(opaque.IsClickThrough);
            Assert.Equal((byte)255, opaque.Alpha);

            pin.Close();
        });
    }

    [Fact]
    public void PinWindow_ClickThroughShortcutT_AutoDimsRestoresShowsTealBorderAndTracksManagerCount()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(CreateAsymmetricImage(new PixelRect(120, 120, 240, 140)));
            pin.ModifiersResolverForTesting = () => ModifierKeys.None;
            nint hwnd = new WindowInteropHelper(pin).Handle;
            PresentationSource? source = PresentationSource.FromVisual(pin);
            Assert.NotNull(source);

            // 1. 不透明（100%）按 T 开启穿透 -> 自动降至 75%，青绿边框，启用 Win32 穿透位
            pin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.T) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Assert.True(pin.IsClickThrough);
            Assert.Equal(PinWindowMath.ClickThroughAutoDimOpacity, pin.CurrentOpacity, precision: 4);
            Assert.Equal(PinWindow.ClickThroughBorderColor, pin.CurrentBorderBrush.Color);
            Assert.Equal("鼠标穿透已开启 · Alt+F3 或托盘解除", pin.StatusBadgeText);
            Assert.Equal(1, manager.ClickThroughCount);

            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState ctState));
            Assert.True(ctState.IsLayered);
            Assert.True(ctState.IsClickThrough);
            Assert.True(ctState.IsNoActivate);
            Assert.Equal(PinWindowMath.OpacityToAlphaByte(0.75), ctState.Alpha);

            // 2. 解除穿透 -> 恢复原 100% 并卸载分层样式
            pin.SetClickThrough(false);
            Assert.False(pin.IsClickThrough);
            Assert.Equal(1.00, pin.CurrentOpacity);
            Assert.Equal("已解除穿透", pin.StatusBadgeText);
            Assert.Equal(0, manager.ClickThroughCount);
            Assert.NotEqual(PinWindow.ClickThroughBorderColor, pin.CurrentBorderBrush.Color);

            Assert.True(Win32WindowHelper.TryGetPinLayeredState(hwnd, out PinWindowLayeredState restored));
            Assert.False(restored.IsLayered);
            Assert.False(restored.IsClickThrough);

            // 3. 若原本已是 60% 半透明（< 0.95），开启再关闭穿透均保留 60%
            pin.SetOpacity(0.60, showBadge: false);
            pin.ToggleClickThrough();
            Assert.True(pin.IsClickThrough);
            Assert.Equal(0.60, pin.CurrentOpacity, precision: 4);
            pin.ToggleClickThrough();
            Assert.False(pin.IsClickThrough);
            Assert.Equal(0.60, pin.CurrentOpacity, precision: 4);

            pin.Close();
        });
    }

    [Fact]
    public void PinWindow_ThumbnailCollapseTransformAndQueuePush_UpdatesBoundsCancelsInFlightOcrAndPushesLatestImage()
    {
        RunOnStaThread(() =>
        {
            Win32MonitorService realMonitors = new();
            MonitorInfo primary = realMonitors.GetMonitors()[0];
            List<CapturedImage> queued = [];
            TaskCompletionSource<OcrRecognitionResult> pendingOcr = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedOcrToken = default;

            ControlledFakeOcrService fakeOcr = new((_, ct) =>
            {
                observedOcrToken = ct;
                return pendingOcr.Task;
            });

            using PinWindowManager manager = new(
                realMonitors,
                ocrService: fakeOcr,
                copyTextAction: _ => true,
                pushToQueueAction: img =>
                {
                    queued.Add(img);
                    return true;
                });

            PixelRect selection = new(primary.PhysicalBounds.Left + 100, primary.PhysicalBounds.Top + 100, 240, 120);
            PinWindow pin = manager.PinAtSelection(CreateAsymmetricImage(selection));
            pin.ModifiersResolverForTesting = () => ModifierKeys.None;

            // 放大到 1.4x，再折叠为缩略卡 -> 缩略态忽略滚轮缩放，展开后精确还原位置与 1.4x
            int cx = pin.CurrentPhysicalBounds.Left + (pin.CurrentPhysicalBounds.Width / 2);
            int cy = pin.CurrentPhysicalBounds.Top + (pin.CurrentPhysicalBounds.Height / 2);
            pin.ApplyWheelZoom(+4, cx, cy);
            PixelRect preCollapseBounds = pin.CurrentPhysicalBounds;
            Assert.Equal(1.4, pin.CurrentScale, precision: 4);

            pin.ToggleThumbnailCollapse();
            Assert.True(pin.IsThumbnailCollapsed);
            Assert.True(pin.CurrentPhysicalBounds.Width < preCollapseBounds.Width);
            Assert.Equal(BitmapScalingMode.HighQuality, pin.ImageScalingMode);
            pin.SyncContextMenuState();
            Assert.Equal("展开贴图", pin.ToggleThumbnailMenuItemControl.Header);
            Assert.False(pin.ResetZoomMenuItemControl.IsEnabled);

            // 缩略态下普通滚轮应被忽略，不改变倍率也不改尺寸
            PixelRect collapsedBounds = pin.CurrentPhysicalBounds;
            MouseWheelEventArgs wheelInCollapsed = new(Mouse.PrimaryDevice, 0, Mouse.MouseWheelDeltaForOneLine * 2)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            };
            pin.RaiseEvent(wheelInCollapsed);
            Assert.True(wheelInCollapsed.Handled);
            Assert.Equal(collapsedBounds, pin.CurrentPhysicalBounds);
            Assert.Equal(1.4, pin.CurrentScale, precision: 4);

            // 展开精确恢复折叠前倍率与尺寸
            pin.ToggleThumbnailCollapse();
            Assert.False(pin.IsThumbnailCollapsed);
            Assert.Equal(1.4, pin.CurrentScale, precision: 4);
            Assert.Equal(preCollapseBounds.Width, pin.CurrentPhysicalBounds.Width);
            Assert.Equal(preCollapseBounds.Height, pin.CurrentPhysicalBounds.Height);

            // 恢复 100%，启动 OCR 后按 R 旋转 90° -> 取消旧 OCR、宽高互换并同步真实 HWND
            pin.ResetToOriginalScale();
            _ = pin.ExtractTextAsync();
            Assert.True(pin.IsExtractingText);
            Assert.False(observedOcrToken.IsCancellationRequested);

            PresentationSource? source = PresentationSource.FromVisual(pin);
            Assert.NotNull(source);
            pin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.R) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Assert.True(observedOcrToken.IsCancellationRequested);
            Assert.False(pin.IsExtractingText);
            Assert.Equal(120, pin.SourceWidth);
            Assert.Equal(240, pin.SourceHeight);
            Assert.Equal(122, pin.CurrentPhysicalBounds.Width);
            Assert.Equal(242, pin.CurrentPhysicalBounds.Height);

            nint hwnd = new WindowInteropHelper(pin).Handle;
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect actualRotated));
            Assert.Equal(pin.CurrentPhysicalBounds, actualRotated);

            // 按 H 水平翻转，再按 Space 推送最新变换后图像入队且绝不关闭贴图
            CapturedImage afterRotate = pin.CurrentImage;
            pin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.H) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Assert.NotSame(afterRotate, pin.CurrentImage);
            Assert.Equal(120, pin.SourceWidth);
            Assert.Equal(240, pin.SourceHeight);

            pin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Assert.Same(pin.CurrentImage, Assert.Single(queued));
            Assert.Equal("已加入队列", pin.StatusBadgeText);
            Assert.Equal(1, manager.ActiveCount);
            Assert.True(pin.IsVisible);

            // 校验新增的一级菜单项在打开上下文菜单后矢量图标 Stroke 均正常绑定
            Assert.NotNull(pin.ContextMenu);
            pin.ContextMenu.IsOpen = true;
            FlushDispatcher();
            try
            {
                MenuItem[] newMenuItems =
                [
                    pin.PushToQueueMenuItemControl,
                    pin.OpacitySubMenuItemControl,
                    pin.ClickThroughMenuItemControl,
                    pin.ToggleThumbnailMenuItemControl,
                    pin.Rotate90MenuItemControl,
                    pin.FlipHorizontalMenuItemControl
                ];

                foreach (MenuItem item in newMenuItems)
                {
                    System.Windows.Shapes.Path iconPath = Assert.IsType<System.Windows.Shapes.Path>(item.Icon);
                    Assert.IsType<SolidColorBrush>(iconPath.Stroke);
                }
            }
            finally
            {
                pin.ContextMenu.IsOpen = false;
                FlushDispatcher();
            }

            pin.Close();
        });
    }

    [Fact]
    public void PinWindow_LeftDragThreshold_CapturesMouseReleasesBeforeDragMoveAndClearsOnCancel()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(CreateAsymmetricImage(new PixelRect(120, 120, 200, 120)));
            pin.CollapseToThumbnail();
            Assert.True(pin.IsThumbnailCollapsed);

            bool captured = false;
            bool allowCapture = true;
            bool wasCapturedWhenDragMoveCalled = true;
            int dragMoveCount = 0;
            Point localPos = new(10, 10);
            MouseButtonState leftState = MouseButtonState.Pressed;

            pin.CaptureMouseOverrideForTesting = () =>
            {
                captured = allowCapture;
                return allowCapture;
            };
            pin.ReleaseMouseCaptureOverrideForTesting = () => captured = false;
            pin.LocalMousePositionResolverForTesting = _ => localPos;
            pin.LeftButtonStateResolverForTesting = _ => leftState;
            pin.DragMoveOverrideForTesting = () =>
            {
                wasCapturedWhenDragMoveCalled = captured;
                dragMoveCount++;
            };

            // 1. 缩略态按下左键立即捕获鼠标，即使快速拖出缩略窗外（X=200）也会先静默释放捕获再触发 DragMove
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent
            });
            Assert.True(captured);
            Assert.Equal(0, dragMoveCount);

            localPos = new Point(200, 12);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = UIElement.MouseMoveEvent
            });
            Assert.Equal(1, dragMoveCount);
            Assert.False(wasCapturedWhenDragMoveCalled);
            Assert.False(captured);

            // 2. 按下后未触发拖拽即松开左键，后续外部拖选滑过贴图绝不劫持触发 DragMove
            localPos = new Point(10, 10);
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent
            });
            Assert.True(captured);

            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
            Assert.False(captured);

            localPos = new Point(40, 10);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = UIElement.MouseMoveEvent
            });
            Assert.Equal(1, dragMoveCount);

            // 3. 按下后遭遇外部 LostMouseCapture，清理挂起状态不劫持
            localPos = new Point(10, 10);
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent
            });
            Assert.True(captured);
            captured = false;
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = Mouse.LostMouseCaptureEvent
            });
            localPos = new Point(40, 10);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = UIElement.MouseMoveEvent
            });
            Assert.Equal(1, dragMoveCount);

            // 4. 捕获失败后离窗 MouseLeave 也清理挂起状态，绝不残留悬空拖拽
            allowCapture = false;
            localPos = new Point(10, 10);
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent
            });
            Assert.False(captured);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = UIElement.MouseLeaveEvent
            });
            localPos = new Point(40, 10);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = UIElement.MouseMoveEvent
            });
            Assert.Equal(1, dragMoveCount);

            pin.Close();
        });
    }

    [Fact]
    public void PinWindow_ThumbnailTransformCancelsInFlightOcr_HidesStickyRecognizingBadge()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            TaskCompletionSource<OcrRecognitionResult> pendingOcr = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedToken = default;
            ControlledFakeOcrService fakeOcr = new((_, ct) =>
            {
                observedToken = ct;
                return pendingOcr.Task;
            });

            using PinWindowManager manager = new(
                monitorService,
                ocrService: fakeOcr,
                copyTextAction: _ => true);

            PinWindow pin = manager.PinAtSelection(CreateAsymmetricImage(new PixelRect(120, 120, 220, 120)));
            pin.CollapseToThumbnail();

            _ = pin.ExtractTextAsync();
            Assert.True(pin.IsExtractingText);
            Assert.True(pin.IsStatusBadgeVisible);

            // 缩略态旋转取消 OCR 后，常驻“正在识别文字...”徽标必须立即隐藏而非永久残留
            pin.Rotate90Clockwise();
            Assert.True(observedToken.IsCancellationRequested);
            Assert.False(pin.IsExtractingText);
            Assert.False(pin.IsStatusBadgeVisible);

            // 缩略态水平翻转取消 OCR 同样必须立即隐藏常驻徽标
            TaskCompletionSource<OcrRecognitionResult> secondPending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingOcr = secondPending;
            _ = pin.ExtractTextAsync();
            Assert.True(pin.IsStatusBadgeVisible);

            pin.FlipHorizontal();
            Assert.False(pin.IsExtractingText);
            Assert.False(pin.IsStatusBadgeVisible);

            pin.Close();
        });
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

    private static CapturedImage CreateAsymmetricImage(PixelRect bounds)
    {
        byte[] pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int y = 0; y < bounds.Height; y++)
        {
            for (int x = 0; x < bounds.Width; x++)
            {
                int i = ((y * bounds.Width) + x) * 4;
                pixels[i] = (byte)(x % 251);
                pixels[i + 1] = (byte)(y % 251);
                pixels[i + 2] = (byte)((x + y) % 251);
                pixels[i + 3] = 255;
            }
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

    private sealed class ControlledFakeOcrService(
        Func<OcrImageInput, CancellationToken, Task<OcrRecognitionResult>> handler) : IOcrService
    {
        public OcrAvailability GetAvailability() => new(true, "zh-Hans-CN");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            return handler(image, cancellationToken);
        }
    }

    private sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }
}
