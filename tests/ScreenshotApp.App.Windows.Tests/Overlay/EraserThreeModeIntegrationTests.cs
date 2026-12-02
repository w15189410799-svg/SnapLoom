using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class EraserThreeModeIntegrationTests
{
    private static readonly MonitorInfo Primary100 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        96,
        96,
        IsPrimary: true);

    [Fact]
    public void Overlay_EraserThreeModes_TogglesSubBarCursorPreferencesAndObjectSwipeWithSingleUndo()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            using OverlayCoordinator coordinator = new(
                new FakeMonitorService(Primary100),
                new SolidCaptureService(),
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);

            AnnotationPreferences? savedPrefs = null;
            coordinator.PreferencesChanged += prefs => savedPrefs = prefs;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 选区 (100, 100, 400x300)
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(499, 399);
            coordinator.HandleLeftButtonUp(499, 399);

            // 画 2 个实心矩形
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Rectangle);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleLeftButtonDown(130, 140);
            coordinator.HandlePointerMove(210, 220);
            coordinator.HandleLeftButtonUp(210, 220);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            coordinator.HandleLeftButtonDown(260, 140);
            coordinator.HandlePointerMove(340, 220);
            coordinator.HandleLeftButtonUp(340, 220);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);

            // 切马赛克工具：对象整擦按钮必须隐藏
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
            Assert.True(overlay.IsRegionDrawModeHostVisible);
            Assert.Equal(Visibility.Collapsed, overlay.EraserObjectSubModeButton.Visibility);

            // 切橡皮擦工具：对象整擦按钮可见，切到对象整擦后偏好同步并支持悬停光标与单笔整擦+单步撤销
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
            Assert.True(overlay.IsRegionDrawModeHostVisible);
            Assert.Equal(Visibility.Visible, overlay.EraserObjectSubModeButton.Visibility);

            coordinator.HandleSetEraserMode(AnnotationEraserMode.Object);
            Assert.Equal(AnnotationEraserMode.Object, coordinator.ActiveAnnotations.EraserMode);
            Assert.NotNull(savedPrefs);
            Assert.Equal(AnnotationEraserMode.Object, savedPrefs!.EraserMode);

            // 悬停到图形上切 Hand，移到空白切 Cross
            coordinator.HandlePointerMove(170, 180);
            Assert.Equal(Cursors.Hand, overlay.Cursor);
            coordinator.HandlePointerMove(450, 350);
            Assert.Equal(Cursors.Cross, overlay.Cursor);

            // 对象整擦一笔划过 2 个矩形 -> 全部清除，单次 Undo 完整还原
            coordinator.HandleLeftButtonDown(170, 180);
            coordinator.HandlePointerMove(300, 180);
            coordinator.HandleLeftButtonUp(300, 180);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);

            coordinator.HandleUndoAnnotation();
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);

            coordinator.CancelSession();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_EditMode_EraserObjectModeAndFullEraseCleanup_WorkEndToEnd()
    {
        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            using PinWindowManager manager = new(new FakeMonitorService(Primary100));

            RectangleAnnotation r1 = new(new PixelRect(20, 20, 60, 60), AnnotationColor.Red, 2f, AnnotationShapeFillMode.Fill);
            RectangleAnnotation r2 = new(new PixelRect(120, 20, 60, 60), AnnotationColor.Blue, 2f, AnnotationShapeFillMode.Fill);
            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(100, 100, 220, 140)), [r1, r2]);

            Assert.True(pin.EnterAnnotationEditMode());
            Assert.NotNull(pin.EditSession);
            Assert.NotNull(pin.AnnotationToolbarWindow);

            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Eraser);
            pin.HandleToolbarSetEraserMode(AnnotationEraserMode.Object);
            Assert.Equal(AnnotationEraserMode.Object, pin.EditSession!.EraserMode);

            UIElement objBtn = (UIElement)pin.AnnotationToolbarWindow!.FindName("EraserObjectModeButton");
            Assert.Equal(Visibility.Visible, objBtn.Visibility);

            // 在贴图编辑态用对象整擦划过两个矩形（按宿主真实 DPI 换算逻辑坐标，确保任意系统 DPI 下确定性命中）
            pin.CaptureMouseOverrideForTesting = () => true;
            pin.ReleaseMouseCaptureOverrideForTesting = () => { };
            DpiScale dpi = System.Windows.Media.VisualTreeHelper.GetDpi(pin);
            double scaleX = dpi.DpiScaleX > 0d ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0d ? dpi.DpiScaleY : 1.0;
            Point currentPos = new(50.0 / scaleX, 50.0 / scaleY);
            pin.LocalMousePositionResolverForTesting = _ => currentPos;

            // 先悬停在矩形上校验 Hand 光标反馈
            pin.LeftButtonStateResolverForTesting = _ => MouseButtonState.Released;
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
            Assert.Equal(Cursors.Hand, pin.Cursor);

            pin.LeftButtonStateResolverForTesting = _ => MouseButtonState.Pressed;
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            currentPos = new Point(150.0 / scaleX, 50.0 / scaleY);
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
            pin.LeftButtonStateResolverForTesting = _ => MouseButtonState.Released;
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });

            Assert.Empty(pin.EditSession.CommittedItems);

            pin.HandleToolbarUndo();
            Assert.Equal(2, pin.EditSession.CommittedItems.Count);

            pin.ExitAnnotationEditMode(commitPending: true);
            manager.CloseAll();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 32;
            pixels[i + 1] = 48;
            pixels[i + 2] = 64;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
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

        public PixelRect GetVirtualScreenBounds() => Primary100.PhysicalBounds;

        public MonitorInfo? GetMonitorAtPoint(int physicalX, int physicalY) => _monitors[0];
    }

    private sealed class SolidCaptureService : IScreenCaptureService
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

    private sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }
}
