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

public sealed class ExtendedAnnotationOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void OverlayWindow_GroupedHotkeysD1ToD7AndShiftConstraints_CommitAccuratelyWithMouseCaptureEvents()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidPatternCaptureService capture = new();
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
            overlay.IsMouseCapturedOverrideForTesting = () => captured;
            overlay.CaptureMouseOverrideForTesting = () =>
            {
                captured = true;
                return true;
            };
            overlay.ReleaseMouseCaptureOverrideForTesting = () =>
            {
                if (!captured)
                {
                    return;
                }

                captured = false;
                overlay.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                {
                    RoutedEvent = Mouse.LostMouseCaptureEvent
                });
            };
            overlay.PhysicalCursorResolverForTesting = _ => cursor;
            overlay.IsShiftPressedOverrideForTesting = () => shiftDown;

            void RaiseLeftDown(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent
                });
            }

            void RaiseMove(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                {
                    RoutedEvent = UIElement.MouseMoveEvent
                });
            }

            void RaiseLeftUp(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent
                });
            }

            // 拖出选区 (100, 100, 400x300)
            RaiseLeftDown(100, 100);
            RaiseMove(499, 399);
            RaiseLeftUp(499, 399);

            // 0. 快捷键 1 激活图形大类，中途按下/松开 Shift 实时切换正形约束
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D1, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Rectangle, coordinator.ActiveAnnotations.ActiveTool);
            RaiseLeftDown(120, 120);
            RaiseMove(240, 170);
            Assert.Equal(121, Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.InProgressItem).Bounds.Width);
            Assert.Equal(51, Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.InProgressItem).Bounds.Height);

            shiftDown = true;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyDownEvent));
            RectangleAnnotation lockedShape = Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.InProgressItem);
            Assert.Equal(lockedShape.Bounds.Width, lockedShape.Bounds.Height);
            Assert.Equal(121, lockedShape.Bounds.Width);

            shiftDown = false;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyUpEvent));
            Assert.Equal(51, Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.InProgressItem).Bounds.Height);
            RaiseLeftUp(240, 170);
            Assert.IsType<RectangleAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));

            // 1. 快捷键 2 激活线条大类（默认箭头支持 Shift 45° 锁角），再切直线验证中途按下/松开 Shift 实时切换锁角
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D2, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Arrow, coordinator.ActiveAnnotations.ActiveTool);

            RaiseLeftDown(150, 150);
            RaiseMove(290, 162);
            shiftDown = true;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(new PixelPoint(290, 150), Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);
            RaiseLeftUp(290, 162);
            ArrowAnnotation committedArrow = Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);
            Assert.Equal(new PixelPoint(290, 150), committedArrow.End);
            shiftDown = false;

            coordinator.HandleSetLineKind(AnnotationLineKind.Line);
            Assert.Equal(AnnotationTool.Line, coordinator.ActiveAnnotations.ActiveTool);

            RaiseLeftDown(150, 180);
            RaiseMove(310, 196);
            Assert.Equal(new PixelPoint(310, 196), Assert.IsType<LineAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);

            shiftDown = true;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(new PixelPoint(310, 180), Assert.IsType<LineAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);

            shiftDown = false;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyUpEvent));
            Assert.Equal(new PixelPoint(310, 196), Assert.IsType<LineAnnotation>(coordinator.ActiveAnnotations.InProgressItem).End);

            shiftDown = true;
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.LeftShift, Keyboard.PreviewKeyDownEvent));
            RaiseLeftUp(310, 196);
            LineAnnotation committedLine = Assert.IsType<LineAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);
            Assert.Equal(new PixelPoint(150, 180), committedLine.Start);
            Assert.Equal(new PixelPoint(310, 180), committedLine.End);
            shiftDown = false;

            // 2. 快捷键 3 激活自由画笔并绘制提交
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D3, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Pen, coordinator.ActiveAnnotations.ActiveTool);
            RaiseLeftDown(150, 230);
            RaiseMove(210, 250);
            RaiseMove(270, 230);
            RaiseLeftUp(270, 230);
            Assert.IsType<PenAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);

            // 3. 快捷键 4 激活记号笔并绘制提交
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D4, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Highlighter, coordinator.ActiveAnnotations.ActiveTool);
            RaiseLeftDown(150, 290);
            RaiseMove(310, 290);
            RaiseLeftUp(310, 290);
            HighlighterAnnotation committedHighlighter = Assert.IsType<HighlighterAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);
            Assert.Equal(AnnotationStyleMetrics.HighlighterAlpha, committedHighlighter.Color.A);

            // 4. 快捷键 5/6 分别激活马赛克与文字大类
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D5, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Mosaic, coordinator.ActiveAnnotations.ActiveTool);
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D6, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Text, coordinator.ActiveAnnotations.ActiveTool);

            // 5. 快捷键 7 激活橡皮擦并局部擦除，再测试 Ctrl+Z / Ctrl+Y 撤销重做
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D7, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Eraser, coordinator.ActiveAnnotations.ActiveTool);
            RaiseLeftDown(230, 180);
            RaiseMove(245, 180);
            RaiseLeftUp(245, 180);
            Assert.Equal(6, coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.IsType<EraserAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);

            coordinator.HandleUndoAnnotation();
            Assert.Equal(5, coordinator.ActiveAnnotations.CommittedItems.Count);
            coordinator.HandleRedoAnnotation();
            Assert.Equal(6, coordinator.ActiveAnnotations.CommittedItems.Count);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void OverlayPreviewAndSkiaBaking_MatchPixelForPixelAt150DpiAcrossAllExtendedTools()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidPatternCaptureService capture = new();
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

            // 在 150% DPI 屏幕上选中 (90, 90, 360x270)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(449, 359);
            coordinator.HandleLeftButtonUp(449, 359);

            // 1. 绿色水平直线 (y=135, x=120..360)
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Line);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleLeftButtonDown(120, 135, isShiftPressed: true);
            coordinator.HandlePointerMove(360, 148, isShiftPressed: true);
            coordinator.HandleLeftButtonUp(360, 148, isShiftPressed: true);

            // 2. 红色自由画笔 (y=210, x=120..300)
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Pen);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleLeftButtonDown(120, 210);
            coordinator.HandlePointerMove(210, 210);
            coordinator.HandlePointerMove(300, 210);
            coordinator.HandleLeftButtonUp(300, 210);

            // 3. 琥珀黄半透明记号笔 (y=285, x=120..330)
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Highlighter);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Amber);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Medium);
            coordinator.HandleLeftButtonDown(120, 285);
            coordinator.HandlePointerMove(330, 285);
            coordinator.HandleLeftButtonUp(330, 285);

            // 4. 橡皮擦局部擦过绿色直线中段 (240, 135)
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Eraser);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Medium);
            coordinator.HandleLeftButtonDown(240, 135);
            coordinator.HandlePointerMove(246, 135);
            coordinator.HandleLeftButtonUp(246, 135);

            // 先在选区外移光标避免橡皮擦预览圆环干扰采样点，然后把完整 WPF 背景+覆盖层渲染到 1:1 物理像素位图
            coordinator.HandlePointerMove(420, 340);
            byte[] wpfPreviewPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);

            // 顺带验证光标位于选区内时渲染橡皮擦预览环无任何异常
            coordinator.HandlePointerMove(240, 135);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);

            // 复制提交触发 SkiaSharp 烘焙
            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed.Image.GetPixelBytes();
            int skiaStride = completed.Image.Stride;
            int wpfStride = Primary150.PhysicalBounds.Width * 4;

            // 逐点对比 WPF 150% 预览与 SkiaSharp 烘焙像素（容差 ≤ 3，覆盖 8-bit 预乘量化差异）
            (int GlobalX, int GlobalY, string Label)[] checkpoints =
            [
                (165, 135, "Line un-erased green center"),
                (240, 135, "Eraser restored background over line"),
                (210, 210, "Pen red stroke center"),
                (225, 285, "Highlighter translucent blend over dark base")
            ];

            foreach ((int gx, int gy, string label) in checkpoints)
            {
                (byte wr, byte wg, byte wb) = ReadRgb(wpfPreviewPixels, wpfStride, gx, gy);
                (byte sr, byte sg, byte sb) = ReadRgb(skiaPixels, skiaStride, gx - 90, gy - 90);

                Assert.True(
                    Math.Abs(wr - sr) <= 3 && Math.Abs(wg - sg) <= 3 && Math.Abs(wb - sb) <= 3,
                    $"Preview/Bake mismatch at {label} ({gx},{gy}): WPF=({wr},{wg},{wb}) vs Skia=({sr},{sg},{sb})");
            }

            // 显式确认橡皮擦还原点 (240, 135) 精准等于位置编码原始底图色，证明 ImageBrush 与 Skia Shader 零像素错位
            (byte expectedBaseR, byte expectedBaseG, byte expectedBaseB) = ComputePatternRgb(240, 135);
            (byte restoredR, byte restoredG, byte restoredB) = ReadRgb(skiaPixels, skiaStride, 240 - 90, 135 - 90);
            Assert.Equal((expectedBaseR, expectedBaseG, expectedBaseB), (restoredR, restoredG, restoredB));
            (byte wpfRestoredR, byte wpfRestoredG, byte wpfRestoredB) = ReadRgb(wpfPreviewPixels, wpfStride, 240, 135);
            Assert.Equal((expectedBaseR, expectedBaseG, expectedBaseB), (wpfRestoredR, wpfRestoredG, wpfRestoredB));
        });
    }

    private static (byte R, byte G, byte B) ComputePatternRgb(int globalX, int globalY)
    {
        byte r = (byte)(20 + (Math.Abs(globalX) % 180));
        byte g = (byte)(30 + (Math.Abs(globalY) % 160));
        byte b = 90;
        return (r, g, b);
    }

    private static byte[] RenderOverlayCompositePhysicalPixels(OverlayWindow overlay, MonitorInfo monitor)
    {
        int physW = monitor.PhysicalBounds.Width;
        int physH = monitor.PhysicalBounds.Height;
        double logW = overlay.Width;
        double logH = overlay.Height;

        UIElement root = (UIElement)overlay.Content;
        root.Measure(new Size(logW, logH));
        root.Arrange(new Rect(0, 0, logW, logH));
        root.UpdateLayout();

        RenderTargetBitmap rtb = new(physW, physH, monitor.DpiX, monitor.DpiY, PixelFormats.Pbgra32);
        rtb.Render(root);

        byte[] pixels = new byte[physW * physH * 4];
        rtb.CopyPixels(pixels, physW * 4, 0);
        return pixels;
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

    private sealed class SolidPatternCaptureService : IScreenCaptureService
    {
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            Interlocked.Increment(ref _liveFrames);
            return new PatternFrame(physicalRegion, () => Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class PatternFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;
            private readonly Action _onDisposed;
            private int _disposed;

            public PatternFrame(PixelRect bounds, Action onDisposed)
            {
                Bounds = bounds;
                _onDisposed = onDisposed;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
                for (int y = 0; y < bounds.Height; y++)
                {
                    int gy = bounds.Top + y;
                    for (int x = 0; x < bounds.Width; x++)
                    {
                        int gx = bounds.Left + x;
                        int idx = (y * Stride) + (x * 4);
                        (byte r, byte g, byte b) = ComputePatternRgb(gx, gy);
                        _pixels[idx] = b;
                        _pixels[idx + 1] = g;
                        _pixels[idx + 2] = r;
                        _pixels[idx + 3] = 255;
                    }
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
