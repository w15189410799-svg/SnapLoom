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

    [Fact]
    public void Overlay_MultiSpotlightDimEcho_AndEraserBeforeMosaicUnderSpotlight_MatchSkiaPreviewPixelForPixel()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            // 棋盘底图：使马赛克格均色 (128, 128, 128) 与亮白/纯黑单像素底图产生明显色差，严格校验马赛克未被旧橡皮擦穿孔
            HighContrastStripeCaptureService capture = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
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

            // 1. 先画前景绿色矩形 P1 (110..260, 110..210)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleLeftButtonDown(110, 110);
            coordinator.HandlePointerMove(259, 209);
            coordinator.HandleLeftButtonUp(259, 209);

            // 2. 用拉框橡皮擦 E1 擦除 P1 右半部 (180..250, 120..200)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleLeftButtonDown(180, 120);
            coordinator.HandlePointerMove(249, 199);
            coordinator.HandleLeftButtonUp(249, 199);

            // 3. 在 E1 区域之上再打拉框马赛克 M1 (190..240, 130..190)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleLeftButtonDown(190, 130);
            coordinator.HandlePointerMove(239, 189);
            coordinator.HandleLeftButtonUp(239, 189);

            // 4. 画两个聚光灯：S0 (轻度 96，盖住左侧 100..260, 100..240) 与 S1 (深度 196，右侧 300..420, 140..260)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Spotlight);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(259, 239);
            coordinator.HandleLeftButtonUp(259, 239);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleLeftButtonDown(300, 140);
            coordinator.HandlePointerMove(419, 259);
            coordinator.HandleLeftButtonUp(419, 259);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            // 5. Select 选中非顶层聚光灯 S0：二级栏必须回显实际画布有效暗度「深」(196)，点击「轻」(96) 后实时同步全局暗度
            Style activeStyle = (Style)overlay.FindResource("ToolbarToolActiveButtonStyle");
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
            coordinator.HandleLeftButtonDown(140, 225);
            coordinator.HandleLeftButtonUp(140, 225);
            Assert.Equal(3, coordinator.ActiveAnnotations.ActiveAnnotationIndex);
            Assert.Same(activeStyle, overlay.SpotlightDimButtons[2].Style); // 回显「深」而非冲突的「轻」

            ClickButton(overlay.SpotlightDimButtons[0]); // 切换为「轻」(96)
            Assert.Same(activeStyle, overlay.SpotlightDimButtons[0].Style);
            Assert.Equal((byte)96, AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(coordinator.ActiveAnnotations.CommittedItems));

            // 6. 拖拽中的 EraserRectAnnotation 在聚光灯下渲染无异常，松手前取消保持画布纯净
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleLeftButtonDown(320, 160);
            coordinator.HandlePointerMove(390, 220);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            coordinator.ActiveAnnotations.CancelStroke();

            coordinator.HandlePointerMove(490, 370);
            byte[] wpfPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed!.Image.GetPixelBytes();
            int skiaStride = completed.Image.Stride;
            int wpfStride = Primary150.PhysicalBounds.Width * 4;

            // 关键像素 (210, 160) 位于 E1 ∩ M1 ∩ S0：WPF 预览必须保留马赛克均色 (~128)，与 SkiaSharp 烘焙一致，绝不被 E1 穿孔露出 250/10 原始条纹
            (byte wpR, byte wpG, byte wpB) = ReadRgb(wpfPixels, wpfStride, 210, 160);
            (byte skR, byte skG, byte skB) = ReadRgb(skiaPixels, skiaStride, 210 - 90, 160 - 90);
            Assert.InRange(Math.Abs(wpR - skR), 0, 3);
            Assert.InRange(Math.Abs(wpG - skG), 0, 3);
            Assert.InRange(Math.Abs(wpB - skB), 0, 3);
            Assert.InRange(wpR, 80, 180);

            // 外围暗幕 (460, 340) 在选中 S0 切「轻」后必须生效为 96（非旧的 196），且 WPF 与 SkiaSharp 一致
            (byte outWR, byte outWG, byte outWB) = ReadRgb(wpfPixels, wpfStride, 460, 340);
            (byte outSR, byte outSG, byte outSB) = ReadRgb(skiaPixels, skiaStride, 460 - 90, 340 - 90);
            Assert.InRange(Math.Abs(outWR - outSR), 0, 3);
            Assert.InRange(Math.Abs(outWG - outSG), 0, 3);
            Assert.InRange(Math.Abs(outWB - outSB), 0, 3);
            Assert.True(outSR > 130, $"Expected light dim (96) on bright stripe pixel (~156), got {outSR}");
        });
    }

    [Fact]
    public void Overlay_SpotlightForegroundEraser_NoWhiteHalo_PreservesRim_AndZeroRebuildDuringDrag()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SolidCaptureService capture = new(r: 220, g: 220, b: 220);

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);

            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            OverlayCanvasElement canvas = overlay.CanvasElement;

            // 选区 (90, 90, 420x300)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(509, 389);
            coordinator.HandleLeftButtonUp(509, 389);

            // 1. 仅画聚光灯 + 前景画笔：尚未出现前景后橡皮擦，不应构建聚光灯底图快照缓存
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Spotlight);
            ClickButton(overlay.SpotlightRectButtonControl);
            ClickButton(overlay.SpotlightDimButtons[1]); // 中 (148)
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(259, 299);
            coordinator.HandleLeftButtonUp(259, 299);
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Pen);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            coordinator.HandleLeftButtonDown(220, 210);
            coordinator.HandlePointerMove(390, 210);
            coordinator.HandleLeftButtonUp(390, 210);

            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.False(canvas.HasCachedSpotlightEraserSnapshot);
            Assert.Equal(0, canvas.SpotlightEraserSnapshotBuildCount);

            // 2. 自由涂抹橡皮擦跨过聚光灯右边界 (x=260) 与暗区红笔：拖动多帧期间须零重建
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
            coordinator.HandleSetEraserMode(AnnotationEraserMode.Brush);
            coordinator.HandleLeftButtonDown(215, 210);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.True(canvas.HasCachedSpotlightEraserSnapshot);
            int buildCountAfterFirstDragFrame = canvas.SpotlightEraserSnapshotBuildCount;
            Assert.Equal(1, buildCountAfterFirstDragFrame);

            coordinator.HandlePointerMove(280, 210);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            coordinator.HandlePointerMove(340, 210);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            coordinator.HandlePointerMove(400, 210);
            _ = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.Equal(buildCountAfterFirstDragFrame, canvas.SpotlightEraserSnapshotBuildCount);

            // 松手提交后再次渲染：依然零重建
            coordinator.HandleLeftButtonUp(400, 210);
            coordinator.HandlePointerMove(490, 370);
            byte[] wpfPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.Equal(buildCountAfterFirstDragFrame, canvas.SpotlightEraserSnapshotBuildCount);

            // 3. 逐像素核对暗区与抗锯齿边缘 (x=290..380, y=180..240)：无亮白边线，且 1px 高光边 (x=260, y=210) 完好保留
            double keep = (255.0 - 148.0) / 255.0;
            byte expectedDim = (byte)Math.Round(220 * keep);
            int wpfStride = Primary150.PhysicalBounds.Width * 4;
            for (int gy = 180; gy <= 240; gy++)
            {
                for (int gx = 290; gx <= 380; gx++)
                {
                    (byte wr, byte wg, byte wb) = ReadRgb(wpfPixels, wpfStride, gx, gy);
                    Assert.True(
                        wr <= expectedDim + 4 && wg <= expectedDim + 4 && wb <= expectedDim + 4,
                        $"White halo detected in WPF preview at ({gx},{gy}): ({wr},{wg},{wb}) vs dim={expectedDim}");
                }
            }

            (byte rimR, byte rimG, byte rimB) = ReadRgb(wpfPixels, wpfStride, 260, 210);
            Assert.True(
                rimR > expectedDim + 15 && rimG > expectedDim + 15 && rimB > expectedDim + 15,
                $"1px spotlight rim highlight was erased in WPF preview at (260,210): ({rimR},{rimG},{rimB}) vs dim={expectedDim}");

            // 亮区内部 (230, 210) 仍为原亮底图 (220,220,220)
            (byte brightR, byte brightG, byte brightB) = ReadRgb(wpfPixels, wpfStride, 230, 210);
            Assert.InRange(Math.Abs(brightR - 220), 0, 2);
            Assert.InRange(Math.Abs(brightG - 220), 0, 2);
            Assert.InRange(Math.Abs(brightB - 220), 0, 2);

            // 4. 修改聚光灯暗度：缓存自动失效并重建
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
            coordinator.HandleLeftButtonDown(180, 180);
            coordinator.HandleLeftButtonUp(180, 180);
            ClickButton(overlay.SpotlightDimButtons[2]); // 深 (196)
            Assert.True(coordinator.ActiveAnnotations.CommitActiveAnnotation());
            coordinator.HandlePointerMove(490, 370);
            byte[] wpfDarkPixels = RenderOverlayCompositePhysicalPixels(overlay, Primary150);
            Assert.Equal(buildCountAfterFirstDragFrame + 1, canvas.SpotlightEraserSnapshotBuildCount);

            // 与 SkiaSharp 烘焙 1:1 校验，并验证会话结束后缓存立即释放且 LiveDIBs=0
            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.False(canvas.HasCachedSpotlightEraserSnapshot);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            ReadOnlySpan<byte> skiaPixels = completed!.Image.GetPixelBytes();
            (byte wDarkR, byte wDarkG, byte wDarkB) = ReadRgb(wpfDarkPixels, wpfStride, 330, 210);
            (byte sDarkR, byte sDarkG, byte sDarkB) = ReadRgb(skiaPixels, completed.Image.Stride, 330 - 90, 210 - 90);
            Assert.InRange(Math.Abs(wDarkR - sDarkR), 0, 3);
            Assert.InRange(Math.Abs(wDarkG - sDarkG), 0, 3);
            Assert.InRange(Math.Abs(wDarkB - sDarkB), 0, 3);

            (byte wRimR, byte wRimG, byte wRimB) = ReadRgb(wpfDarkPixels, wpfStride, 260, 210);
            (byte sRimR, byte sRimG, byte sRimB) = ReadRgb(skiaPixels, completed.Image.Stride, 260 - 90, 210 - 90);
            Assert.InRange(Math.Abs(wRimR - sRimR), 0, 4);
            Assert.InRange(Math.Abs(wRimG - sRimG), 0, 4);
            Assert.InRange(Math.Abs(wRimB - sRimB), 0, 4);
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

    private sealed class HighContrastStripeCaptureService : IScreenCaptureService
    {
        public ICapturedFrame CaptureRegion(PixelRect physicalRegion) => new StripeFrame(physicalRegion);

        private sealed class StripeFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;

            public StripeFrame(PixelRect bounds)
            {
                Bounds = bounds;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
                for (int y = 0; y < bounds.Height; y++)
                {
                    for (int x = 0; x < bounds.Width; x++)
                    {
                        byte v = ((x + y) & 1) == 0 ? (byte)250 : (byte)10;
                        int idx = (y * Stride) + (x * 4);
                        _pixels[idx] = v;
                        _pixels[idx + 1] = v;
                        _pixels[idx + 2] = v;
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
