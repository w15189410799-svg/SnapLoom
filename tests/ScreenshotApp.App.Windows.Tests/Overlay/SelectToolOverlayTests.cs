using System.Windows;
using System.Windows.Controls;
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

public sealed class SelectToolOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void SelectTool_ShortcutVToggle_RightClickExit_HoverCursors_AndOneMotionDrag()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidCaptureService capture = new(r: 24, g: 28, b: 36);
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

            // 绘制 [0] 空心红矩形 (120..240, 120..200) 与 [1] 三点绿色箭头折线
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Rectangle);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            LeftDown(120, 120);
            Move(239, 199);
            LeftUp(239, 199);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            LeftDown(260, 150);
            LeftUp(260, 150);
            LeftDown(340, 150);
            LeftUp(340, 150);
            LeftDown(340, 230);
            LeftUp(340, 230);
            RightUp(360, 240);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);

            // 1. V 快捷键切换选择工具开关，1~7 原绘制快捷键保持不变
            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.V, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Select, coordinator.ActiveAnnotations.ActiveTool);
            Assert.Same(overlay.FindResource("ToolbarToolActiveButtonStyle"), overlay.SelectToolButtonControl.Style);

            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.V, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.None, coordinator.ActiveAnnotations.ActiveTool);

            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.D1, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationToolGroup.Shape, coordinator.ActiveAnnotations.ActiveToolGroup);

            overlay.RaiseEvent(CreateKeyArgs(overlay, Key.V, Keyboard.PreviewKeyDownEvent));
            Assert.Equal(AnnotationTool.Select, coordinator.ActiveAnnotations.ActiveTool);

            // 2. 悬停实时切换光标：空白处 Arrow、空心内部 Arrow、未选中边框 SizeAll
            Move(460, 340);
            Assert.Equal(Cursors.Arrow, overlay.Cursor);
            Move(180, 160);
            Assert.Equal(Cursors.Arrow, overlay.Cursor);
            Move(160, 120);
            Assert.Equal(Cursors.SizeAll, overlay.Cursor);

            // 3. 一次动作完成“选中 + 平移”，并校验选中后锚点缩放光标
            LeftDown(160, 120);
            Assert.True(captured);
            Assert.Equal(0, coordinator.ActiveAnnotations.ActiveAnnotationIndex);
            Move(190, 140);
            LeftUp(190, 140);
            Assert.False(captured);
            RectangleAnnotation movedRect = Assert.IsType<RectangleAnnotation>(coordinator.ActiveAnnotations.CommittedItems[0]);
            Assert.Equal(new PixelRect(150, 140, 120, 80), movedRect.Bounds);

            Move(150, 140);
            Assert.Equal(Cursors.SizeNWSE, overlay.Cursor);
            Move(210, 140);
            Assert.Equal(Cursors.SizeNS, overlay.Cursor);
            Move(150, 180);
            Assert.Equal(Cursors.SizeWE, overlay.Cursor);

            // 4. 选中折线后顶点悬停显示 Hand 光标；点空白处仅取消选中且留在选择工具待选态，不改主选区
            Move(340, 190);
            Assert.Equal(Cursors.SizeAll, overlay.Cursor);
            LeftDown(340, 190);
            LeftUp(340, 190);
            Assert.Equal(1, coordinator.ActiveAnnotations.ActiveAnnotationIndex);
            Move(340, 150);
            Assert.Equal(Cursors.Hand, overlay.Cursor);

            LeftDown(460, 340);
            Assert.False(captured);
            LeftUp(460, 340);
            Assert.False(coordinator.ActiveAnnotations.HasActiveAnnotation);
            Assert.Equal(AnnotationTool.Select, coordinator.ActiveAnnotations.ActiveTool);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);

            // 5. 选中后右键安全收口并退回主选区微调态
            LeftDown(210, 140);
            LeftUp(210, 140);
            Assert.True(coordinator.ActiveAnnotations.HasActiveAnnotation);
            RightUp(210, 140);
            Assert.Equal(AnnotationTool.None, coordinator.ActiveAnnotations.ActiveTool);
            Assert.False(coordinator.ActiveAnnotations.HasActiveAnnotation);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void SelectTool_DynamicSecondaryBarEcho_TextReedit_AndZOrderPreviewBakeConsistency()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidCaptureService capture = new(r: 16, g: 24, b: 220);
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

            // [0] 实心蓝椭圆 (120..240, 120..220)，记录 Large 线宽以测试切回空心回显
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Ellipse);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Blue);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(239, 219);
            coordinator.HandleLeftButtonUp(239, 219);

            // [1] 拉框马赛克 (160..210, 150..200) 盖在 [0] 正中央
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleLeftButtonDown(160, 150);
            coordinator.HandlePointerMove(209, 199);
            coordinator.HandleLeftButtonUp(209, 199);

            // [2] 细琥珀黄直线 (280, 140) -> (420, 140)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
            coordinator.HandleSetLineKind(AnnotationLineKind.Line);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Amber);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);
            coordinator.HandleLeftButtonDown(280, 140);
            coordinator.HandlePointerMove(420, 140);
            coordinator.HandleLeftButtonUp(420, 140);

            // [3] 大号白色文字 "OldText" at (280, 220)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            coordinator.HandleSetAnnotationColor(AnnotationColor.White);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleLeftButtonDown(280, 220);
            coordinator.HandleUpdateTextDraft("OldText");
            coordinator.HandleCommitTextEdit();

            // 将全局偏好重置为 空心红矩形 中号（验证选择工具回显来自历史对象本身而非全局偏好）
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Rectangle);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Medium);

            Style activeStyle = (Style)overlay.FindResource("ToolbarToolActiveButtonStyle");

            // 1. 选择工具未选中标注时：隐藏色板/线宽/子类型控件，仅展示简短操作提示
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
            Assert.True(overlay.IsAnnotationStyleBarVisible);
            Assert.False(overlay.IsShapeSubModeHostVisible);
            Assert.False(overlay.IsLineSubModeHostVisible);
            Assert.False(overlay.IsRegionDrawModeHostVisible);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.False(overlay.IsColorPaletteVisible);
            Assert.False(string.IsNullOrWhiteSpace(overlay.AnnotationHintTextContent));

            // 2. 选中 [0] 实心蓝椭圆：回显椭圆/实心/隐藏线宽/蓝色高亮，改色为绿色并保持紧凑宽度
            coordinator.HandleLeftButtonDown(138, 170);
            coordinator.HandleLeftButtonUp(138, 170);
            Assert.Equal(0, coordinator.ActiveAnnotations.ActiveAnnotationIndex);
            Assert.True(overlay.IsShapeSubModeHostVisible);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.Same(activeStyle, overlay.ShapeSubModeButtons[2].Style); // Ellipse
            Assert.Same(activeStyle, overlay.ShapeSubModeButtons[4].Style); // Fill
            Assert.Equal(2.0, overlay.ColorSwatchButtons[3].BorderThickness.Left); // Blue

            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.Same(activeStyle, overlay.SizePresetButtons[2].Style); // 回显 Large
            Assert.True(
                overlay.ActionToolbarPlacement.Width < 600.0,
                $"Expected Select Shape toolbar width < 600, got {overlay.ActionToolbarPlacement.Width:0.0}");

            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            Assert.Equal(2.0, overlay.ColorSwatchButtons[2].BorderThickness.Left); // Green

            // 3. 选中 [2] 细琥珀黄直线：回显直线/细线宽/琥珀黄，切为箭头并验证撤销回显
            coordinator.HandleLeftButtonDown(350, 140);
            coordinator.HandleLeftButtonUp(350, 140);
            Assert.Equal(2, coordinator.ActiveAnnotations.ActiveAnnotationIndex);
            Assert.True(overlay.IsLineSubModeHostVisible);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.Same(activeStyle, overlay.LineSubModeButtons[1].Style); // Straight Line
            Assert.Same(activeStyle, overlay.SizePresetButtons[0].Style); // Small
            Assert.Equal(2.0, overlay.ColorSwatchButtons[1].BorderThickness.Left); // Amber

            coordinator.HandleSetLineKind(AnnotationLineKind.Arrow);
            Assert.Same(activeStyle, overlay.LineSubModeButtons[0].Style);
            coordinator.HandleUndoAnnotation();
            Assert.Same(activeStyle, overlay.LineSubModeButtons[1].Style);

            // 4. 选中 [3] 大号白色文字并双击重编：验证字号回显、无重影隐藏索引与操作级撤销
            coordinator.HandleLeftButtonDown(300, 232);
            coordinator.HandleLeftButtonUp(300, 232);
            Assert.Equal(3, coordinator.ActiveAnnotations.ActiveAnnotationIndex);
            Assert.False(overlay.IsShapeSubModeHostVisible);
            Assert.False(overlay.IsLineSubModeHostVisible);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.Equal("大号字号", overlay.SizePresetButtons[2].ToolTip);
            Assert.Same(activeStyle, overlay.SizePresetButtons[2].Style);
            Assert.Equal(2.0, overlay.ColorSwatchButtons[4].BorderThickness.Left); // White

            Assert.True(coordinator.TryHandleAnnotationDoubleClick(300, 232));
            Assert.True(overlay.IsInlineTextEditorVisible);
            Assert.Equal(3, coordinator.ActiveAnnotations.HiddenReeditTextIndex);
            coordinator.HandleUpdateTextDraft("EditedText");
            coordinator.HandleCommitTextEdit();
            Assert.Equal("EditedText", Assert.IsType<TextAnnotation>(coordinator.ActiveAnnotations.CommittedItems[3]).Text);
            Assert.Equal(-1, coordinator.ActiveAnnotations.HiddenReeditTextIndex);

            // 5. 回选底层 [0] 绿色实心椭圆，校验 WPF 实时预览与 SkiaSharp 烘焙均严格保持 [1] 马赛克盖在 [0] 之上且 LiveDIBs=0
            coordinator.HandleLeftButtonDown(138, 170);
            coordinator.HandleLeftButtonUp(138, 170);
            Assert.Equal(0, coordinator.ActiveAnnotations.ActiveAnnotationIndex);

            byte[] wpfPreviewPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            int wpfStride = Primary150.PhysicalBounds.Width * 4;

            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed.Image.GetPixelBytes();
            int skiaStride = completed.Image.Stride;

            // 未被马赛克覆盖的 [0] 左侧内部 (138, 170) -> 选区局部 (48, 80)：WPF 预览与 Skia 烘焙均为绿色
            (byte wgr, byte wgg, byte wgb) = ReadRgb(wpfPreviewPixels, wpfStride, 138, 170);
            (byte sgr, byte sgg, byte sgb) = ReadRgb(skiaPixels, skiaStride, 48, 80);
            Assert.True(wgg > 170 && wgr < 80, $"Expected WPF preview green ellipse at (138,170), got ({wgr},{wgg},{wgb})");
            Assert.True(sgg > 170 && sgr < 80, $"Expected Skia baked green ellipse at (48,80), got ({sgr},{sgg},{sgb})");

            // 被 [1] 马赛克覆盖的中心 (185, 175) -> 选区局部 (95, 85)：WPF 预览与 Skia 烘焙均为原蓝底色（绝不被底层 [0] 覆盖）
            (byte wmr, byte wmg, byte wmb) = ReadRgb(wpfPreviewPixels, wpfStride, 185, 175);
            (byte smr, byte smg, byte smb) = ReadRgb(skiaPixels, skiaStride, 95, 85);
            Assert.True(wmb > 190 && wmg < 60, $"Expected WPF preview mosaic blue over edited ellipse at (185,175), got ({wmr},{wmg},{wmb})");
            Assert.Equal((16, 24, 220), (smr, smg, smb));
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

    private sealed class SolidCaptureService(byte r, byte g, byte b) : IScreenCaptureService
    {
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            Interlocked.Increment(ref _liveFrames);
            return new SolidFrame(physicalRegion, r, g, b, () => Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class SolidFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;
            private readonly Action _onDisposed;
            private int _disposed;

            public SolidFrame(PixelRect bounds, byte r, byte g, byte b, Action onDisposed)
            {
                Bounds = bounds;
                _onDisposed = onDisposed;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
                for (int i = 0; i < _pixels.Length; i += 4)
                {
                    _pixels[i] = b;
                    _pixels[i + 1] = g;
                    _pixels[i + 2] = r;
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
