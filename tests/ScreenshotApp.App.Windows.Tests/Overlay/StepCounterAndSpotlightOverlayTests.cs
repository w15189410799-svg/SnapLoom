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
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class StepCounterAndSpotlightOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void Overlay_Shortcuts8And9_SecondaryControlsAnd150DpiPreviewBakeParity_WorkEndToEnd()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidCaptureService capture = new(r: 180, g: 160, b: 140);
            List<AnnotationPreferences> emittedPrefs = [];

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.PreferencesChanged += emittedPrefs.Add;

            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 选区 (90, 90, 420x300)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(509, 389);
            coordinator.HandleLeftButtonUp(509, 389);

            // 1. 按键 8 切换至步骤序号，校验二级步进器与 +/-/重置 1 按钮
            RaiseOverlayKeyDown(overlay, Key.D8);
            Assert.Equal(AnnotationTool.StepCounter, coordinator.ActiveAnnotations.ActiveTool);
            Assert.True(overlay.IsStepCounterSubModeHostVisible);
            Assert.False(overlay.IsSpotlightSubModeHostVisible);
            Assert.False(overlay.IsSpotlightDimHostVisible);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.Equal("1", overlay.StepNumberDisplayText);
            Assert.Contains("单击打编号", overlay.AnnotationHintTextContent, StringComparison.Ordinal);

            ClickButton(overlay.StepIncrementButtonControl);
            Assert.Equal("2", overlay.StepNumberDisplayText);
            ClickButton(overlay.StepDecrementButtonControl);
            Assert.Equal("1", overlay.StepNumberDisplayText);

            // 原地单击落 1，再拖拽拉尖尾落 2
            coordinator.HandleLeftButtonDown(150, 150);
            coordinator.HandleLeftButtonUp(150, 150);
            Assert.Equal("2", overlay.StepNumberDisplayText);

            coordinator.HandleLeftButtonDown(280, 160);
            coordinator.HandlePointerMove(340, 210);
            coordinator.HandleLeftButtonUp(340, 210);
            Assert.Equal("3", overlay.StepNumberDisplayText);

            ClickButton(overlay.StepResetButtonControl);
            Assert.Equal("1", overlay.StepNumberDisplayText);

            // 2. 按键 9 切换至聚光灯，校验形状切换 + 轻/中/深三档暗度 + 偏好持久化
            RaiseOverlayKeyDown(overlay, Key.D9);
            Assert.Equal(AnnotationTool.Spotlight, coordinator.ActiveAnnotations.ActiveTool);
            Assert.True(overlay.IsSpotlightSubModeHostVisible);
            Assert.True(overlay.IsSpotlightDimHostVisible);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.False(overlay.IsColorPaletteVisible);
            Assert.False(overlay.IsStepCounterSubModeHostVisible);
            Assert.Contains("拖拽框选高亮区", overlay.AnnotationHintTextContent, StringComparison.Ordinal);

            // 先画矩形高亮区 1 (110..230, 110..230)，再画圆角高亮区 2 (200..360, 220..340) 并设深暗
            ClickButton(overlay.SpotlightRectButtonControl);
            Assert.Equal(AnnotationSpotlightShape.Rectangle, coordinator.ActiveAnnotations.SpotlightShape);
            coordinator.HandleLeftButtonDown(110, 110);
            coordinator.HandlePointerMove(229, 229);
            coordinator.HandleLeftButtonUp(229, 229);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            ClickButton(overlay.SpotlightRoundedRectButtonControl);
            ClickButton(overlay.SpotlightDimButtons[2]); // 深 (196)
            coordinator.HandleLeftButtonDown(200, 220);
            coordinator.HandlePointerMove(359, 339);
            coordinator.HandleLeftButtonUp(359, 339);

            // 先固化活跃标注再比较 WPF 预览与 SkiaSharp 烘焙 1:1 像素一致性
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());
            coordinator.HandlePointerMove(490, 370);
            byte[] wpfPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);

            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed!.Image.GetPixelBytes();
            int skiaStride = completed.Image.Stride;
            int wpfStride = Primary150.PhysicalBounds.Width * 4;

            // 校验亮区内部 (130, 200)、(280, 280) 保持原底图色，且外围暗幕 (450, 350) 仅压暗一次且 WPF 与 SkiaSharp 1:1 匹配
            (int GlobalX, int GlobalY, string Label)[] checkpoints =
            [
                (130, 200, "Spotlight 1 interior"),
                (280, 280, "Spotlight 2 interior"),
                (450, 350, "Outer dimmed backdrop (once only)"),
                (150 + 12, 150, "Step 1 red badge fill")
            ];

            foreach ((int gx, int gy, string label) in checkpoints)
            {
                (byte wr, byte wg, byte wb) = ReadRgb(wpfPixels, wpfStride, gx, gy);
                (byte sr, byte sg, byte sb) = ReadRgb(skiaPixels, skiaStride, gx - 90, gy - 90);
                Assert.True(
                    Math.Abs(wr - sr) <= 3 && Math.Abs(wg - sg) <= 3 && Math.Abs(wb - sb) <= 3,
                    $"Preview/Bake mismatch at {label} ({gx},{gy}): WPF=({wr},{wg},{wb}) vs Skia=({sr},{sg},{sb})");
            }

            // 亮区内部必须 100% 与原底图 (180, 160, 140) 一致
            Assert.Equal((180, 160, 140), ReadRgb(skiaPixels, skiaStride, 130 - 90, 200 - 90));
            Assert.Equal((180, 160, 140), ReadRgb(skiaPixels, skiaStride, 280 - 90, 280 - 90));

            // 外围暗幕必须精确按 DimAlpha=196 仅压暗一次
            double keep = (255.0 - 196.0) / 255.0;
            (byte outR, byte outG, byte outB) = ReadRgb(skiaPixels, skiaStride, 450 - 90, 350 - 90);
            Assert.InRange(Math.Abs(outR - (byte)Math.Round(180 * keep)), 0, 2);
            Assert.InRange(Math.Abs(outG - (byte)Math.Round(160 * keep)), 0, 2);
            Assert.InRange(Math.Abs(outB - (byte)Math.Round(140 * keep)), 0, 2);

            Assert.NotEmpty(emittedPrefs);
            Assert.Equal(AnnotationSpotlightShape.RoundedRectangle, emittedPrefs[^1].SpotlightShape);
            Assert.Equal(AnnotationSizePreset.Large, emittedPrefs[^1].GetEffectiveToolStyles().GetSizePreset(AnnotationToolGroup.Spotlight));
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
}
