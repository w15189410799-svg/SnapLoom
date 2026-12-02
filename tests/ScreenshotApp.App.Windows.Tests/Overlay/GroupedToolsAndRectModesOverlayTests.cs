using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class GroupedToolsAndRectModesOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    private static readonly PixelRect TestSelection = new(90, 90, 420, 300);

    [Fact]
    public void OverlayPreviewAndSkiaBaking_MatchPixelForPixelAt150Dpi_ForShapesFillAndThreeRectModes()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            BorderContrastingCaptureService capture = new();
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

            // 选区 (90, 90, 420x300) -> 物理范围 [90..510, 90..390)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(509, 389);
            coordinator.HandleLeftButtonUp(509, 389);

            // 1. 实心绿色矩形 (120..240, 120..210)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Rectangle);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(239, 209);
            coordinator.HandleLeftButtonUp(239, 209);
            // Task 12：图形画完保持活跃可编辑态，先固化当前图形再配置下一图形的样式偏好
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            // 2. 实心蓝色正圆（按住 Shift 锁定正圆，270..350, 120..200）
            coordinator.HandleSetShapeKind(AnnotationShapeKind.Ellipse);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Blue);
            coordinator.HandleLeftButtonDown(270, 120, isShiftPressed: true);
            coordinator.HandlePointerMove(349, 150, isShiftPressed: true);
            coordinator.HandleLeftButtonUp(349, 150, isShiftPressed: true);
            EllipseAnnotation committedCircle = Assert.IsType<EllipseAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);
            Assert.Equal(committedCircle.Bounds.Width, committedCircle.Bounds.Height);
            Assert.Equal(80, committedCircle.Bounds.Width);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            // 3. 空心红色正圆角矩形（Shift 锁定正形，380..450, 120..190）
            coordinator.HandleSetShapeKind(AnnotationShapeKind.RoundedRectangle);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleLeftButtonDown(380, 120, isShiftPressed: true);
            coordinator.HandlePointerMove(449, 160, isShiftPressed: true);
            coordinator.HandleLeftButtonUp(449, 160, isShiftPressed: true);

            // 4. 拉框马赛克贴齐选区左边界 (90..150, 240..330) -> 外部 (x < 90) 为亮洋红，验证不混入选区外像素
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Medium);
            coordinator.HandleLeftButtonDown(90, 240);
            coordinator.HandlePointerMove(149, 329);
            coordinator.HandleLeftButtonUp(149, 329);
            Assert.IsType<MosaicRectAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);

            // 5. 拉框记号笔 (210..330, 250..320)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Amber);
            coordinator.HandleLeftButtonDown(210, 250);
            coordinator.HandlePointerMove(329, 319);
            coordinator.HandleLeftButtonUp(329, 319);
            Assert.IsType<HighlighterRectAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);

            // 6. 拉框橡皮擦覆盖实心绿色矩形中段 (150..210, 145..185)，先在拖拽中触发一次 WPF 渲染验证临时虚线框无异常
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleLeftButtonDown(150, 145);
            coordinator.HandlePointerMove(209, 184);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            coordinator.HandleLeftButtonUp(209, 184);
            Assert.IsType<EraserRectAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);

            // 移开光标到选区右下角空白处再截取 WPF 合成预览，并验证拉框模式下悬停选区内不绘制圆形笔刷环
            coordinator.HandlePointerMove(180, 165);
            byte[] wpfPreviewPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);

            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed.Image.GetPixelBytes();
            int skiaStride = completed.Image.Stride;
            int wpfStride = Primary150.PhysicalBounds.Width * 4;

            (int GlobalX, int GlobalY, string Label)[] checkpoints =
            [
                (130, 130, "Filled green rect un-erased corner"),
                (180, 165, "EraserRect restored background inside green rect"),
                (310, 160, "Filled blue Shift-locked circle center"),
                (271, 121, "Outside filled blue circle corner"),
                (415, 123, "Stroke red rounded rect top edge"),
                (381, 121, "Outside rounded rect corner"),
                (94, 280, "MosaicRect left selection boundary cell"),
                (120, 280, "MosaicRect interior cell"),
                (270, 285, "HighlighterRect translucent blend center")
            ];

            foreach ((int gx, int gy, string label) in checkpoints)
            {
                (byte wr, byte wg, byte wb) = ReadRgb(wpfPreviewPixels, wpfStride, gx, gy);
                (byte sr, byte sg, byte sb) = ReadRgb(skiaPixels, skiaStride, gx - TestSelection.Left, gy - TestSelection.Top);

                Assert.True(
                    Math.Abs(wr - sr) <= 3 && Math.Abs(wg - sg) <= 3 && Math.Abs(wb - sb) <= 3,
                    $"Preview/Bake mismatch at {label} ({gx},{gy}): WPF=({wr},{wg},{wb}) vs Skia=({sr},{sg},{sb})");
            }

            // 验证选区左边界马赛克格子 (94, 280) 绝未混入选区外亮洋红 (255, 0, 255)
            (byte mr, byte mg, byte mb) = ReadRgb(skiaPixels, skiaStride, 94 - TestSelection.Left, 280 - TestSelection.Top);
            Assert.True(mr < 140 && mb < 140, $"Edge MosaicRect cell contaminated by outside magenta: ({mr},{mg},{mb})");

            // 验证拉框橡皮擦还原像素 (180, 165) 1:1 精准等于原始位置编码底图色（且光标悬停在该点时无圆形橡皮环干扰）
            (byte expR, byte expG, byte expB) = ComputeSelectionPatternRgb(180, 165);
            Assert.Equal((expR, expG, expB), ReadRgb(skiaPixels, skiaStride, 180 - TestSelection.Left, 165 - TestSelection.Top));
            Assert.Equal((expR, expG, expB), ReadRgb(wpfPreviewPixels, wpfStride, 180, 165));
        });
    }

    [Fact]
    public void OverlayCoordinator_PersistsRestoresAndRetainsGroupedModePreferencesAcrossSessions()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            BorderContrastingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            AnnotationPreferences initial = new()
            {
                ShapeKind = AnnotationShapeKind.Ellipse,
                ShapeFillMode = AnnotationShapeFillMode.Fill,
                LineKind = AnnotationLineKind.Line,
                MosaicDrawMode = AnnotationRegionDrawMode.Rectangle,
                HighlighterDrawMode = AnnotationRegionDrawMode.Rectangle,
                EraserDrawMode = AnnotationRegionDrawMode.Rectangle
            };

            List<AnnotationPreferences> emitted = [];
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                initialAnnotationPreferences: initial);
            coordinator.PreferencesChanged += emitted.Add;

            Assert.Equal(AnnotationShapeKind.Ellipse, coordinator.ActiveAnnotations.ShapeKind);
            Assert.Equal(AnnotationShapeFillMode.Fill, coordinator.ActiveAnnotations.ShapeFillMode);
            Assert.Equal(AnnotationLineKind.Line, coordinator.ActiveAnnotations.LineKind);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, coordinator.ActiveAnnotations.MosaicDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, coordinator.ActiveAnnotations.HighlighterDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, coordinator.ActiveAnnotations.EraserDrawMode);
            Assert.Empty(emitted);

            // 会话内修改模式触发持久化通知；重复设置相同值不重复触发
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(400, 320);
            coordinator.HandleLeftButtonUp(400, 320);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            Assert.Equal(AnnotationTool.Ellipse, coordinator.ActiveAnnotations.ActiveTool);

            coordinator.HandleSetShapeKind(AnnotationShapeKind.RoundedRectangle);
            coordinator.HandleSetShapeKind(AnnotationShapeKind.RoundedRectangle); // no-op
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            coordinator.HandleSetLineKind(AnnotationLineKind.Arrow);
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Brush);

            Assert.Equal(4, emitted.Count);
            Assert.Equal(AnnotationShapeKind.RoundedRectangle, emitted[^1].ShapeKind);
            Assert.Equal(AnnotationShapeFillMode.Stroke, emitted[^1].ShapeFillMode);
            Assert.Equal(AnnotationLineKind.Arrow, emitted[^1].LineKind);
            Assert.Equal(AnnotationRegionDrawMode.Brush, emitted[^1].MosaicDrawMode);

            // 取消会话并开启新一轮会话，所有记忆偏好必须原样保持
            coordinator.CancelSession();
            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(AnnotationShapeKind.RoundedRectangle, coordinator.CurrentAnnotationPreferences.ShapeKind);
            Assert.Equal(AnnotationShapeFillMode.Stroke, coordinator.CurrentAnnotationPreferences.ShapeFillMode);
            Assert.Equal(AnnotationLineKind.Arrow, coordinator.CurrentAnnotationPreferences.LineKind);
            Assert.Equal(AnnotationRegionDrawMode.Brush, coordinator.CurrentAnnotationPreferences.MosaicDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, coordinator.CurrentAnnotationPreferences.HighlighterDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, coordinator.CurrentAnnotationPreferences.EraserDrawMode);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void MosaicRectAndHighlighterRect_DrawHighContrastMarqueeWhileDragging_HideOnCommitAndNeverBakeIntoSkia()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidColorCaptureService capture = new(r: 240, g: 240, b: 240);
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
            int wpfStride = Primary150.PhysicalBounds.Width * 4;

            // 选区 (90, 90, 420x300) -> [90..510, 90..390)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(509, 389);
            coordinator.HandleLeftButtonUp(509, 389);

            // 1. 马赛克拉矩形框：在纯白灰底 (240,240,240) 上拉框 (140..280, 140..240)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleLeftButtonDown(140, 140);
            coordinator.HandlePointerMove(279, 239);
            Assert.IsType<MosaicRectAnnotation>(coordinator.ActiveAnnotations.InProgressItem);

            byte[] mosaicDraggingPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.True(
                HasBorderContrastChange(mosaicDraggingPixels, wpfStride, 140, 140, 280, 240, expectedR: 240, expectedG: 240, expectedB: 240),
                "Expected high-contrast marquee border pixels while dragging MosaicRect on a uniform background.");

            // 松手固化后，拖拽边框必须彻底消失
            coordinator.HandleLeftButtonUp(279, 239);
            Assert.Null(coordinator.ActiveAnnotations.InProgressItem);
            Assert.IsType<MosaicRectAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);

            byte[] mosaicCommittedPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.False(
                HasBorderContrastChange(mosaicCommittedPixels, wpfStride, 140, 140, 280, 240, expectedR: 240, expectedG: 240, expectedB: 240),
                "Expected MosaicRect marquee border to disappear immediately after mouse release.");

            // 2. 记号笔拉矩形框：在右侧空白区 (310..440, 150..250) 拖拽验证协调的双层虚线轮廓
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Amber);
            coordinator.HandleLeftButtonDown(310, 150);
            coordinator.HandlePointerMove(439, 249);
            Assert.IsType<HighlighterRectAnnotation>(coordinator.ActiveAnnotations.InProgressItem);

            byte[] highlighterDraggingPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            (byte hlFillR, byte hlFillG, byte hlFillB) = ReadRgb(highlighterDraggingPixels, wpfStride, 375, 200);
            Assert.True(
                HasBorderContrastChange(highlighterDraggingPixels, wpfStride, 310, 150, 440, 250, hlFillR, hlFillG, hlFillB),
                "Expected high-contrast marquee border pixels while dragging HighlighterRect.");

            coordinator.HandleLeftButtonUp(439, 249);
            Assert.Null(coordinator.ActiveAnnotations.InProgressItem);
            Assert.IsType<HighlighterRectAnnotation>(coordinator.ActiveAnnotations.CommittedItems[^1]);

            byte[] highlighterCommittedPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.False(
                HasBorderContrastChange(highlighterCommittedPixels, wpfStride, 310, 150, 440, 250, hlFillR, hlFillG, hlFillB),
                "Expected HighlighterRect marquee border to disappear immediately after mouse release.");

            // 3. SkiaSharp 导出烘焙：严禁出现任何拖拽虚线边框像素
            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed.Image.GetPixelBytes();
            int skiaStride = completed.Image.Stride;
            Assert.False(
                HasBorderContrastChange(
                    skiaPixels,
                    skiaStride,
                    140 - TestSelection.Left,
                    140 - TestSelection.Top,
                    280 - TestSelection.Left,
                    240 - TestSelection.Top,
                    expectedR: 240,
                    expectedG: 240,
                    expectedB: 240),
                "SkiaSharp baked output must never contain MosaicRect drag marquee outline.");

            (byte skiaHlR, byte skiaHlG, byte skiaHlB) = ReadRgb(skiaPixels, skiaStride, 375 - TestSelection.Left, 200 - TestSelection.Top);
            Assert.False(
                HasBorderContrastChange(
                    skiaPixels,
                    skiaStride,
                    310 - TestSelection.Left,
                    150 - TestSelection.Top,
                    440 - TestSelection.Left,
                    250 - TestSelection.Top,
                    skiaHlR,
                    skiaHlG,
                    skiaHlB),
                "SkiaSharp baked output must never contain HighlighterRect drag marquee outline.");
        });
    }

    private static bool HasBorderContrastChange(
        ReadOnlySpan<byte> pixels,
        int stride,
        int left,
        int top,
        int right,
        int bottom,
        byte expectedR,
        byte expectedG,
        byte expectedB)
    {
        bool topChanged = false;
        bool bottomChanged = false;
        bool leftChanged = false;
        bool rightChanged = false;

        for (int x = left + 2; x < right - 2; x++)
        {
            if (IsSignificantlyDifferent(pixels, stride, x, top + 1, expectedR, expectedG, expectedB))
            {
                topChanged = true;
            }

            if (IsSignificantlyDifferent(pixels, stride, x, bottom - 2, expectedR, expectedG, expectedB))
            {
                bottomChanged = true;
            }
        }

        for (int y = top + 2; y < bottom - 2; y++)
        {
            if (IsSignificantlyDifferent(pixels, stride, left + 1, y, expectedR, expectedG, expectedB))
            {
                leftChanged = true;
            }

            if (IsSignificantlyDifferent(pixels, stride, right - 2, y, expectedR, expectedG, expectedB))
            {
                rightChanged = true;
            }
        }

        return topChanged && bottomChanged && leftChanged && rightChanged;
    }

    private static bool IsSignificantlyDifferent(
        ReadOnlySpan<byte> pixels,
        int stride,
        int x,
        int y,
        byte expectedR,
        byte expectedG,
        byte expectedB)
    {
        (byte r, byte g, byte b) = ReadRgb(pixels, stride, x, y);
        return Math.Abs(r - expectedR) > 25 || Math.Abs(g - expectedG) > 25 || Math.Abs(b - expectedB) > 25;
    }

    private static (byte R, byte G, byte B) ComputeSelectionPatternRgb(int globalX, int globalY)
    {
        if (globalX < TestSelection.Left || globalX >= TestSelection.Right ||
            globalY < TestSelection.Top || globalY >= TestSelection.Bottom)
        {
            return (255, 0, 255);
        }

        byte r = (byte)(24 + (Math.Abs(globalX) % 80));
        byte g = (byte)(36 + (Math.Abs(globalY) % 80));
        byte b = 88;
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

    private sealed class BorderContrastingCaptureService : IScreenCaptureService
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
                        (byte r, byte g, byte b) = ComputeSelectionPatternRgb(gx, gy);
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

    private sealed class SolidColorCaptureService(byte r, byte g, byte b) : IScreenCaptureService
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
