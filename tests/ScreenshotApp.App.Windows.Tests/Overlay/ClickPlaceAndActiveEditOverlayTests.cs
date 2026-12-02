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

public sealed class ClickPlaceAndActiveEditOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void OverlayWindow_ClickPlaceLine_ReleasesCaptureSafelyHandlesShiftRightClickEscAndDrag()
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
            Assert.Equal(AnnotationTool.Arrow, coordinator.ActiveAnnotations.ActiveTool);

            // 1. 短单击 (< 4px) 进入单点待落终点态：必须安全释放鼠标捕获且不得被同步 LostMouseCapture 误取消
            LeftDown(150, 150);
            Assert.True(captured);
            LeftUp(151, 151);
            Assert.False(captured);
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingLine);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 光标移动实时跟随，且中途按/松 Shift 实时切换 0°/45°/90° 锁角；连线态下 Redo 不得误毁预览
            Move(310, 166);
            Assert.Equal(new PixelPoint(310, 166), Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);
            coordinator.HandleRedoAnnotation();
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingLine);
            Assert.Equal(new PixelPoint(310, 166), Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);
            shiftDown = true;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(new PixelPoint(310, 150), Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);
            shiftDown = false;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyUpEvent));
            Assert.Equal(new PixelPoint(310, 166), Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);

            // 2. 单点预览态按 Esc 仅取消本次预览，不退出截屏
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Escape, Keyboard.PreviewKeyDownEvent));
            Assert.True(coordinator.IsSessionActive);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingLine);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);

            // 3. 单点预览态（仅 1 顶点）按右键仅取消本次预览，不退出线条工具
            LeftDown(160, 200);
            LeftUp(160, 200);
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingLine);
            RightUp(240, 200);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingLine);
            Assert.Equal(AnnotationTool.Arrow, coordinator.ActiveAnnotations.ActiveTool);

            // 4. 单点定位追加第 2 顶点后右键完成（不含悬停尾巴）并进入活跃编辑态
            LeftDown(160, 200);
            LeftUp(161, 200);
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingLine);
            shiftDown = true;
            Move(340, 214);
            LeftDown(340, 214);
            Assert.False(captured);
            LeftUp(340, 214);
            shiftDown = false;
            Assert.True(coordinator.ActiveAnnotations.IsClickPlacingLine);
            Move(360, 260);
            RightUp(360, 260);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingLine);
            ArrowAnnotation placedArrow = Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(new PixelPoint(160, 200), placedArrow.Start);
            Assert.Equal(new PixelPoint(340, 200), placedArrow.End);

            // 5. 长按拖拽 >= 4px 在空白处先固化前一条箭头并直接拖拽完成新箭头
            LeftDown(160, 280);
            Assert.True(captured);
            Move(300, 280);
            LeftUp(300, 280);
            Assert.False(captured);
            Assert.False(coordinator.ActiveAnnotations.IsClickPlacingLine);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.True(coordinator.ActiveAnnotations.HasActiveAnnotation);

            // 6. 活跃编辑态下按 Esc 保持原有语义直接退出截屏并零帧泄漏
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Escape, Keyboard.PreviewKeyDownEvent));
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void OverlayWindow_ActiveEditInteractions_HandlesCursorsStyleSyncTextReeditDeleteAndSkiaBake()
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

            // 选区 (90, 90, 420x300)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(509, 389);
            coordinator.HandleLeftButtonUp(509, 389);

            // 1. 绘制空心红色矩形 (120..240, 120..200) -> 保持活跃可编辑态
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Rectangle);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(239, 199);
            coordinator.HandleLeftButtonUp(239, 199);
            Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);

            // 悬停不同锚点/边框/空心内部实时切换光标
            coordinator.HandlePointerMove(120, 120);
            Assert.Equal(Cursors.SizeNWSE, overlay.Cursor);
            coordinator.HandlePointerMove(240, 120);
            Assert.Equal(Cursors.SizeNESW, overlay.Cursor);
            coordinator.HandlePointerMove(180, 120);
            Assert.Equal(Cursors.SizeNS, overlay.Cursor);
            coordinator.HandlePointerMove(120, 160);
            Assert.Equal(Cursors.SizeWE, overlay.Cursor);
            coordinator.HandlePointerMove(150, 122);
            Assert.Equal(Cursors.SizeAll, overlay.Cursor);
            coordinator.HandlePointerMove(180, 160);
            Assert.Equal(Cursors.Cross, overlay.Cursor);

            // 零位移单击 BottomRight 锚点中心与命中圈边缘不得导致 +1px 放大或跳变
            PixelRect beforeZeroClick = Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).Bounds;
            coordinator.HandleLeftButtonDown(240, 200);
            coordinator.HandleLeftButtonUp(240, 200);
            Assert.Equal(beforeZeroClick, Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).Bounds);
            coordinator.HandleLeftButtonDown(245, 204);
            coordinator.HandleLeftButtonUp(245, 204);
            Assert.Equal(beforeZeroClick, Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).Bounds);

            // 拖右下角并按 Shift 正形放大，再拖边框整体平移，再实时改为实心蓝色椭圆
            coordinator.HandleLeftButtonDown(240, 200);
            coordinator.HandlePointerMove(269, 220, isShiftPressed: true);
            coordinator.HandleLeftButtonUp(269, 220, isShiftPressed: true);
            RectangleAnnotation resized = Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(resized.Bounds.Width, resized.Bounds.Height);
            Assert.Equal(150, resized.Bounds.Width);

            coordinator.HandleLeftButtonDown(150, 122);
            coordinator.HandlePointerMove(190, 142);
            coordinator.HandleLeftButtonUp(190, 142);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Ellipse);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Blue);
            EllipseAnnotation editedEllipse = Assert.IsType<EllipseAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(160, editedEllipse.Bounds.Left);
            Assert.Equal(140, editedEllipse.Bounds.Top);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 2. 在选区空白处左键起新笔 -> 自动固化前一个活跃图形并立即开始绘制第二个图形（零多余点击）
            coordinator.HandleLeftButtonDown(350, 120);
            coordinator.HandlePointerMove(430, 180);
            coordinator.HandleLeftButtonUp(430, 180);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.True(coordinator.ActiveAnnotations.HasActiveAnnotation);

            // Delete 键直接删除第二个活跃图形，Ctrl+Z 撤销恢复，Backspace 再次删除
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Delete, Keyboard.PreviewKeyDownEvent));
            Assert.Single(coordinator.ActiveAnnotations.CommittedItems);
            coordinator.HandleUndoAnnotation();
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.Back, Keyboard.PreviewKeyDownEvent));
            Assert.Single(coordinator.ActiveAnnotations.CommittedItems);

            // 3. 线条端点拖拽光标与箭头->直线实时切换
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
            coordinator.HandleSetLineKind(AnnotationLineKind.Arrow);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleLeftButtonDown(120, 330);
            coordinator.HandlePointerMove(260, 330);
            coordinator.HandleLeftButtonUp(260, 330);
            coordinator.HandlePointerMove(260, 330);
            Assert.Equal(Cursors.Hand, overlay.Cursor);
            coordinator.HandleLeftButtonDown(260, 330);
            coordinator.HandlePointerMove(360, 344, isShiftPressed: true);
            coordinator.HandleLeftButtonUp(360, 344, isShiftPressed: true);
            coordinator.HandleSetLineKind(AnnotationLineKind.Line);
            LineAnnotation editedLine = Assert.IsType<LineAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(new PixelPoint(360, 330), editedLine.End);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 4. 文字提交进入活跃编辑态 -> 平移 -> 双击重编修正错别字 -> 提交并渲染虚线框
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            coordinator.HandleSetAnnotationColor(AnnotationColor.White);
            coordinator.HandleLeftButtonDown(340, 220);
            coordinator.HandleUpdateTextDraft("Helo");
            coordinator.HandleCommitTextEdit();
            Assert.IsType<TextAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation);
            RenderOverlayCanvas(overlay.CanvasElement);

            coordinator.HandlePointerMove(355, 232);
            Assert.Equal(Cursors.SizeAll, overlay.Cursor);
            coordinator.HandleLeftButtonDown(355, 232);
            coordinator.HandlePointerMove(375, 242);
            coordinator.HandleLeftButtonUp(375, 242);
            Assert.Equal(new PixelPoint(360, 230), Assert.IsType<TextAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).Anchor);

            Assert.True(coordinator.TryHandleAnnotationDoubleClick(375, 242));
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.True(overlay.IsInlineTextEditorVisible);
            Assert.Equal("Helo", overlay.InlineTextBoxControl.Text);
            coordinator.HandleUpdateTextDraft("Hello");
            coordinator.HandleCommitTextEdit();
            Assert.Equal("Hello", Assert.IsType<TextAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).Text);

            // 5. 直接复制提交 -> 自动固化活跃标注且 SkiaSharp 烘焙 100% 包含最新微调结果，全程 LiveDIBs=0
            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed.Image.GetPixelBytes();
            int stride = completed.Image.Stride;

            // 移动并切换为实心蓝椭圆的新中心 (235, 215) -> 选区局部 (145, 125) 必为蓝色
            (byte er, byte eg, byte eb) = ReadRgb(skiaPixels, stride, 145, 125);
            Assert.True(eb > 200 && er < 40, $"Expected baked moved blue ellipse at (145,125), got ({er},{eg},{eb})");

            // 拉伸并切换为绿色直线的新右段 (340, 330) -> 选区局部 (250, 240) 必为绿色
            (byte lr, byte lg, byte lb) = ReadRgb(skiaPixels, stride, 250, 240);
            Assert.True(lg > 170 && lr < 80, $"Expected baked extended green line at (250,240), got ({lr},{lg},{lb})");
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
