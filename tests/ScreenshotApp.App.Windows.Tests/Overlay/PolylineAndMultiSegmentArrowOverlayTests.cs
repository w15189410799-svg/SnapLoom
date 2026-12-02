using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class PolylineAndMultiSegmentArrowOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void OverlayWindow_ClickPlacingPolyline_HandlesMultiPointEnterRightClickDoubleClickBackspaceEscAndLiveDibs()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidCaptureService capture = new();
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            bool captured = false;
            bool shiftDown = false;
            (int X, int Y) cursor = (0, 0);
            BindSimulatedMouse(overlay, () => captured, v => captured = v, () => cursor, () => shiftDown);

            void LeftDown(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent
                });
            }

            void Move(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                {
                    RoutedEvent = UIElement.MouseMoveEvent
                });
            }

            void LeftUp(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent
                });
            }

            void RightUp(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = UIElement.MouseRightButtonUpEvent
                });
            }

            // 建立选区 (90, 90, 420x300)
            LeftDown(90, 90);
            Move(509, 389);
            LeftUp(509, 389);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
            coordinator.HandleSetLineKind(AnnotationLineKind.Arrow);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);

            // 1. 连续点击 3 个拐点 -> Enter 收口（仅提交 3 个已定顶点，不含悬停尾巴，且绝不触发复制退出！）
            LeftDown(130, 140);
            Assert.True(captured);
            LeftUp(131, 140);
            Assert.False(captured);
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingPolyline);

            Move(250, 140);
            LeftDown(250, 140);
            Assert.False(captured);
            LeftUp(250, 140);

            shiftDown = true;
            Move(258, 240);
            LeftDown(258, 240);
            LeftUp(258, 240);
            shiftDown = false;
            Assert.Equal(3, coordinator.ActiveAnnotations.ClickPlacingFixedPointCount);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 悬停到 (340, 260) 后按 Enter：仅结束折线进入活跃编辑态，不退出截屏
            Move(340, 260);
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Enter, Keyboard.PreviewKeyDownEvent));
            Assert.True(coordinator.IsSessionActive);
            Assert.Null(completed);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            ArrowAnnotation poly1 = Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(3, poly1.Points.Count);
            Assert.Equal(new PixelPoint(250, 240), poly1.End);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 2. 活跃编辑态悬停中间拐点显示 Hand 光标、悬停线段显示 SizeAll 光标，拖中间拐点改位置再拖主体平移
            Move(250, 140);
            Assert.Equal(Cursors.Hand, overlay.Cursor);
            LeftDown(250, 140);
            Move(270, 140);
            LeftUp(270, 140);
            Assert.Equal(new PixelPoint(270, 140), Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).Points[1]);

            Move(200, 140);
            Assert.Equal(Cursors.SizeAll, overlay.Cursor);
            LeftDown(200, 140);
            Move(210, 150);
            LeftUp(210, 150);
            Assert.Equal(new PixelPoint(140, 150), Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).Points[0]);

            // 3. 连线中途 Backspace 退拐点 -> 再连点 -> 选区内双击收口去重（绝不冒泡复制退出）
            LeftDown(150, 300);
            LeftUp(150, 300);
            Move(250, 300);
            LeftDown(250, 300);
            LeftUp(250, 300);
            Move(350, 300);
            LeftDown(350, 300);
            LeftUp(350, 300);
            Assert.Equal(3, coordinator.ActiveAnnotations.ClickPlacingFixedPointCount);

            // Backspace 回退第 3 点 (350,300)
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Back, Keyboard.PreviewKeyDownEvent));
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            Assert.Equal(2, coordinator.ActiveAnnotations.ClickPlacingFixedPointCount);

            // 模拟 150% DPI 下按住 Shift 锁角双击（带 5px 物理手抖）：首击吸附到 (250, 350)，第二击偏移 5px 仍去重不生错向尾巴
            shiftDown = true;
            Move(266, 350);
            LeftDown(266, 350);
            LeftUp(266, 350);
            Assert.True(coordinator.TryHandleAnnotationDoubleClick(271, 350, isShiftPressed: true));
            LeftUp(271, 350);
            shiftDown = false;
            Assert.True(coordinator.IsSessionActive);
            Assert.Null(completed);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            ArrowAnnotation poly2 = Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(3, poly2.Points.Count);
            Assert.Equal(new PixelPoint(250, 350), poly2.Points[2]);

            // 切换为绿色折线（直线）并验证保留全部 3 个顶点
            coordinator.HandleSetLineKind(AnnotationLineKind.Line);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            LineAnnotation convertedPoly2 = Assert.IsType<LineAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(poly2.Points, convertedPoly2.Points);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 4. 连线态按 Esc 仅取消整条未完成折线，不退出截屏且不误删已有 2 条折线
            LeftDown(380, 140);
            LeftUp(380, 140);
            Move(440, 140);
            LeftDown(440, 140);
            LeftUp(440, 140);
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Escape, Keyboard.PreviewKeyDownEvent));
            Assert.True(coordinator.IsSessionActive);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);

            // 4b. 连线态右键收口：仅 1 点时取消预览不退出工具；>= 2 点时提交固定点（不含悬停尾巴）再 Delete 清理
            LeftDown(380, 280);
            LeftUp(380, 280);
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            RightUp(420, 280);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.Equal(AnnotationTool.Line, coordinator.ActiveAnnotations.ActiveTool);

            LeftDown(380, 280);
            LeftUp(380, 280);
            Move(440, 280);
            LeftDown(440, 280);
            LeftUp(440, 280);
            Move(440, 340); // 悬停尾巴，右键收口必须排除
            RightUp(440, 340);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingPolyline);
            LineAnnotation rightFinished = Assert.IsType<LineAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(2, rightFinished.Points.Count);
            Assert.Equal(new PixelPoint(440, 280), rightFinished.End);
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Delete, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);

            // 5. 连线态已定 2 点 + 悬停尾巴时直接复制导出：自动提交 2 点（不含尾巴）、Skia 烘焙并 LiveDIBs=0
            coordinator.HandleSetLineKind(AnnotationLineKind.Arrow);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Blue);
            LeftDown(360, 160);
            LeftUp(360, 160);
            Move(460, 160);
            LeftDown(460, 160);
            LeftUp(460, 160);
            Move(460, 260); // 悬停尾巴，绝不可被烘焙
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingPolyline);

            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed.Image.GetPixelBytes();
            int stride = completed.Image.Stride;

            // 第 1 条红折线箭头拐点附近 (280, 150) -> 选区局部 (190, 60) 应为红色
            (byte r1, byte g1, byte b1) = ReadRgb(skiaPixels, stride, 190, 60);
            Assert.True(r1 > 180 && g1 < 90, $"Expected baked red polyline arrow at (190,60), got ({r1},{g1},{b1})");

            // 第 2 条绿折线第二段 (250, 325) -> 选区局部 (160, 235) 应为绿色
            (byte r2, byte g2, byte b2) = ReadRgb(skiaPixels, stride, 160, 235);
            Assert.True(g2 > 160 && r2 < 80, $"Expected baked green polyline at (160,235), got ({r2},{g2},{b2})");

            // 第 3 条蓝折线箭头已定段 (410, 160) -> 选区局部 (320, 70) 为蓝色；未落定悬停尾巴 (460, 220) -> (370, 130) 为底图色
            (byte r3, byte g3, byte b3) = ReadRgb(skiaPixels, stride, 320, 70);
            Assert.True(b3 > 200 && r3 < 40, $"Expected baked blue auto-committed segment at (320,70), got ({r3},{g3},{b3})");
            Assert.Equal((24, 28, 36), ReadRgb(skiaPixels, stride, 370, 130));
        });
    }

    private static void BindSimulatedMouse(
        OverlayWindow overlay,
        Func<bool> getCaptured,
        Action<bool> setCaptured,
        Func<(int X, int Y)> getCursor,
        Func<bool> getShift)
    {
        overlay.IsMouseCapturedOverrideForTesting = getCaptured;
        overlay.CaptureMouseOverrideForTesting = () =>
        {
            setCaptured(true);
            return true;
        };
        overlay.ReleaseMouseCaptureOverrideForTesting = () =>
        {
            if (!getCaptured())
            {
                return;
            }

            setCaptured(false);
            overlay.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = Mouse.LostMouseCaptureEvent
            });
        };
        overlay.PhysicalCursorResolverForTesting = _ => getCursor();
        overlay.IsShiftPressedOverrideForTesting = getShift;
    }

    private static void RenderOverlayCanvas(OverlayCanvasElement canvas)
    {
        double w = canvas.Width > 0 ? canvas.Width : 320.0;
        double h = canvas.Height > 0 ? canvas.Height : 240.0;
        canvas.Measure(new Size(w, h));
        canvas.Arrange(new Rect(0, 0, w, h));
        RenderTargetBitmap rtb = new(320, 240, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(canvas);
    }

    private static (byte R, byte G, byte B) ReadRgb(ReadOnlySpan<byte> bgra, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }

    private static KeyEventArgs CreateKeyArgs(Visual target, Key key, RoutedEvent routedEvent)
    {
        PresentationSource source = PresentationSource.FromVisual(target)!;
        return new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = routedEvent
        };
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

    private sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }

    private sealed class SolidCaptureService : IScreenCaptureService
    {
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            Interlocked.Increment(ref _liveFrames);
            return new SolidFrame(physicalRegion, () => Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class SolidFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;
            private readonly Action _onDisposed;
            private int _disposed;

            public SolidFrame(PixelRect bounds, Action onDisposed)
            {
                Bounds = bounds;
                _onDisposed = onDisposed;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
                for (int i = 0; i < _pixels.Length; i += 4)
                {
                    _pixels[i] = 36;
                    _pixels[i + 1] = 28;
                    _pixels[i + 2] = 24;
                    _pixels[i + 3] = 255;
                }
            }

            public PixelRect Bounds { get; }

            public int Width => Bounds.Width;

            public int Height => Bounds.Height;

            public int Stride => Bounds.Width * 4;

            public ReadOnlySpan<byte> GetPixelBytes() => _pixels;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _onDisposed();
                }
            }
        }
    }
}
