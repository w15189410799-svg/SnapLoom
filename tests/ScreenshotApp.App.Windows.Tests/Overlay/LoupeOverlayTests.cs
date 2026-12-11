using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class LoupeOverlayTests
{
    private static readonly MonitorInfo Primary100 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 800, 600),
        new PixelRect(0, 0, 800, 560),
        96,
        96,
        IsPrimary: true);

    [Fact]
    public void Overlay_KeyD0_SwitchesLoupe_SecondaryZoomColorSyncAndTextEditGuard_WorkCorrectly()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary100);
            SplitRedGreenCaptureService capture = new(splitX: 190);
            List<AnnotationPreferences> emittedPrefs = [];

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.PreferencesChanged += emittedPrefs.Add;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 选区 (100, 100, 400x300)
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(499, 399);
            coordinator.HandleLeftButtonUp(499, 399);

            // 1. 文字输入态按 0 不误切放大镜
            RaiseOverlayKeyDown(overlay, Key.D6);
            coordinator.HandleLeftButtonDown(140, 140);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            RaiseOverlayKeyDown(overlay, Key.D0);
            Assert.Equal(AnnotationTool.Text, coordinator.ActiveAnnotations.ActiveTool);
            coordinator.HandleCancelTextEdit();
            Assert.False(coordinator.ActiveAnnotations.IsEditingText);

            // 2. 非文字态按 0 切换放大镜并展示 1.5x / 2x / 3x 与 6 色板
            RaiseOverlayKeyDown(overlay, Key.D0);
            Assert.Equal(AnnotationTool.Loupe, coordinator.ActiveAnnotations.ActiveTool);
            Assert.True(overlay.IsLoupeZoomHostVisible);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.Equal(3, overlay.LoupeZoomButtons.Count);

            // 点击 3× 倍率与红色镜环 -> 触发偏好持久化
            ClickButton(overlay.LoupeZoomButtons[2]);
            ClickButton(overlay.ColorSwatchButtons[0]); // Red
            Assert.Equal(3.0f, coordinator.ActiveAnnotations.LoupeZoomFactor);
            Assert.Equal(AnnotationColor.Red, coordinator.ActiveAnnotations.Color);
            Assert.NotEmpty(emittedPrefs);
            Assert.Equal(3.0f, emittedPrefs[^1].LoupeZoomFactor);

            // 3. 轻点落镜（无马赛克 -> 不分配安全采样缓存）
            coordinator.HandleLeftButtonDown(280, 240);
            coordinator.HandleLeftButtonUp(280, 240);
            Assert.IsType<LoupeAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));

            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary100);
            Assert.False(overlay.CanvasElement.HasCachedLoupeSafeSample);
            Assert.Equal(0, overlay.CanvasElement.LoupeSafeSampleBuildCount);

            // 4. Select 选中已有放大镜：二级栏同步高亮并原地修改为 1.5x
            RaiseOverlayKeyDown(overlay, Key.V);
            coordinator.HandleLeftButtonDown(295, 240);
            coordinator.HandleLeftButtonUp(295, 240);
            Assert.True(overlay.IsLoupeZoomHostVisible);
            ClickButton(overlay.LoupeZoomButtons[0]); // 1.5x
            Assert.Equal(1.5f, Assert.IsType<LoupeAnnotation>(coordinator.ActiveAnnotations.ActiveAnnotation).ZoomFactor);
            Assert.Equal(3.0f, coordinator.ActiveAnnotations.LoupeZoomFactor); // 历史选中修改不污染默认偏好

            coordinator.CancelSession();
            Assert.False(overlay.CanvasElement.HasCachedLoupeSafeSample);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void Overlay_LoupeOverMosaic_CachesSafeSampleReusesOnDragRespectsAltPeekAndClearsOnCancel()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary100);
            // 分界线 x=190：左侧红 (220,20,20)，右侧绿 (20,220,20)；选区从 x=100 开始，blockSize=20 时第 5 格覆盖 [180..200) 一半红一半绿
            SplitRedGreenCaptureService capture = new(splitX: 190);

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(499, 399);
            coordinator.HandleLeftButtonUp(499, 399);

            // 注入一块智能脱敏马赛克覆盖 [160..220, 160..240)
            MosaicRectAnnotation autoRedacted = new(
                new PixelRect(160, 160, 60, 80),
                BlockSize: 20,
                IsAutoRedacted: true,
                AutoRedactionLabel: "Secret");
            Assert.Equal(1, coordinator.ActiveAnnotations.AddCommittedBatch([autoRedacted]));

            // 在右侧 (320, 200) 画放大镜，再从圆心把源点拉到 (190, 200)
            RaiseOverlayKeyDown(overlay, Key.D0);
            coordinator.HandleLeftButtonDown(320, 200);
            coordinator.HandleLeftButtonUp(320, 200);
            coordinator.HandleLeftButtonDown(320, 200);
            coordinator.HandlePointerMove(190, 200);
            coordinator.HandleLeftButtonUp(190, 200);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            // 首次渲染：触发安全采样缓存构建 1 次，且镜心 (320, 200) 预览像素必须为马赛克混合色 (R≈120,G≈120) 绝不泄密
            byte[] previewPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary100);
            Assert.True(overlay.CanvasElement.HasCachedLoupeSafeSample);
            Assert.Equal(1, overlay.CanvasElement.LoupeSafeSampleBuildCount);

            (byte r, byte g, byte b) = ReadRgb(previewPixels, Primary100.PhysicalBounds.Width * 4, 320, 200);
            Assert.InRange(r, 95, 145);
            Assert.InRange(g, 95, 145);
            Assert.InRange(b, 0, 45);

            // 拖动放大镜镜体平移 -> 命中既有安全采样缓存，BuildCount 保持为 1
            RaiseOverlayKeyDown(overlay, Key.V);
            coordinator.HandleLeftButtonDown(345, 200);
            coordinator.HandlePointerMove(365, 210);
            coordinator.HandleLeftButtonUp(365, 210);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary100);
            Assert.Equal(1, overlay.CanvasElement.LoupeSafeSampleBuildCount);

            // 按住 Alt 透视智能脱敏：因唯一马赛克为自动脱敏块，此时自动切换直采原图（缓存即时清空）
            coordinator.SetAutoRedactionPeekActive(true);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary100);
            Assert.False(overlay.CanvasElement.HasCachedLoupeSafeSample);

            // 取消会话彻底清理缓存且 LiveDIBs 零残留
            coordinator.CancelSession();
            Assert.False(overlay.CanvasElement.HasCachedLoupeSafeSample);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void RaiseOverlayKeyDown(OverlayWindow overlay, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(overlay)!;
        overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent
        });
    }

    private static void ClickButton(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static byte[] RenderOverlayCompositePhysicalPixels(OverlayWindow overlay, MonitorInfo monitor)
    {
        int physW = monitor.PhysicalBounds.Width;
        int physH = monitor.PhysicalBounds.Height;
        UIElement root = (UIElement)overlay.Content;
        root.Measure(new Size(overlay.Width, overlay.Height));
        root.Arrange(new Rect(0, 0, overlay.Width, overlay.Height));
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

    private sealed class SplitRedGreenCaptureService(int splitX) : IScreenCaptureService
    {
        public ICapturedFrame CaptureRegion(PixelRect physicalRegion) => new SplitFrame(physicalRegion, splitX);

        private sealed class SplitFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;

            public SplitFrame(PixelRect bounds, int splitX)
            {
                Bounds = bounds;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
                for (int y = 0; y < bounds.Height; y++)
                {
                    for (int x = 0; x < bounds.Width; x++)
                    {
                        bool left = (bounds.Left + x) < splitX;
                        int idx = (y * Stride) + (x * 4);
                        _pixels[idx] = 20;
                        _pixels[idx + 1] = left ? (byte)20 : (byte)220;
                        _pixels[idx + 2] = left ? (byte)220 : (byte)20;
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
            }
        }
    }
}
