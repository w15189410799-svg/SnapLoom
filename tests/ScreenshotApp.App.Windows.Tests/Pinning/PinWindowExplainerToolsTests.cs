using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowExplainerToolsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_PinExplainer_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void PinWindow_EditMode8And9_DrawBakeAndWorkspaceSnapshotRoundTripReedit_WorksEndToEnd()
    {
        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitorService = new(Primary100);
            PinWorkspaceSnapshotStore store = new(_tempDir);
            using PinWindowManager manager = new(monitorService);

            CapturedImage baseImg = CreateSolidImage(new PixelRect(120, 120, 320, 240), r: 160, g: 180, b: 200);
            PinWindow pin = manager.PinAtSelection(baseImg);

            // 1. 按 E 进入贴图原地编辑态，按 8 激活步骤序号，校验伴生工具条步进器
            RaiseKeyDown(pin, Key.E);
            Assert.True(pin.IsAnnotationEditMode);
            PinAnnotationToolbarWindow toolbar = pin.AnnotationToolbarWindow!;

            RaiseKeyDown(pin, Key.D8);
            Assert.Equal(AnnotationTool.StepCounter, pin.EditSession!.ActiveTool);
            Assert.True(toolbar.IsStepCounterSubModeHostVisible);
            Assert.False(toolbar.IsSpotlightSubModeHostVisible);
            Assert.Equal("1", toolbar.StepNumberDisplayText);

            // 点击步进器 + -> 2，原地落点提交序号 2，再拖拽落点提交带尖尾序号 3
            ClickButton(toolbar.StepIncrementButtonControl);
            Assert.Equal("2", toolbar.StepNumberDisplayText);

            Point pt1 = ImagePixelToPinLogical(pin, 60, 60);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, pt1);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, pt1);
            Assert.Equal("3", toolbar.StepNumberDisplayText);

            Point pt2Start = ImagePixelToPinLogical(pin, 240, 60);
            Point pt2Tip = ImagePixelToPinLogical(pin, 290, 100);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, pt2Start);
            RaiseMouse(pin, UIElement.MouseMoveEvent, pt2Tip);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, pt2Tip);
            Assert.Equal("4", toolbar.StepNumberDisplayText);

            // 2. 按 9 激活聚光灯，切矩形 + 轻度暗幕，框选亮区 (40..160, 110..200)
            RaiseKeyDown(pin, Key.D9);
            Assert.Equal(AnnotationTool.Spotlight, pin.EditSession.ActiveTool);
            Assert.True(toolbar.IsSpotlightSubModeHostVisible);
            Assert.True(toolbar.IsSpotlightDimHostVisible);
            Assert.False(toolbar.IsStepCounterSubModeHostVisible);

            ClickButton(toolbar.SpotlightRectButtonControl);
            ClickButton(toolbar.SpotlightDimButtons[0]); // 轻 (96)

            Point spotStart = ImagePixelToPinLogical(pin, 40, 110);
            Point spotEnd = ImagePixelToPinLogical(pin, 159, 199);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, spotStart);
            RaiseMouse(pin, UIElement.MouseMoveEvent, spotEnd);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, spotEnd);

            // 退出编辑模式并校验烘焙像素：亮区内部 (100, 150) 保持原底图，外围 (10, 10) 按轻度 96 压暗一次
            RaiseKeyDown(pin, Key.E);
            Assert.False(pin.IsAnnotationEditMode);
            Assert.Equal(3, pin.CommittedAnnotations.Count);

            CapturedImage baked = pin.GetCompositeImageForOutput();
            AssertPixelRgb(baked, 100, 150, 160, 180, 200);
            double keep = (255.0 - 96.0) / 255.0;
            ReadOnlySpan<byte> px = baked.GetPixelBytes();
            int outOffset = (10 * baked.Stride) + (10 * 4);
            Assert.InRange(Math.Abs(px[outOffset + 2] - (byte)Math.Round(160 * keep)), 0, 2);
            Assert.InRange(Math.Abs(px[outOffset + 1] - (byte)Math.Round(180 * keep)), 0, 2);
            Assert.InRange(Math.Abs(px[outOffset] - (byte)Math.Round(200 * keep)), 0, 2);

            // 3. 工作台快照持久化往返恢复 -> 重新按 E 进入二次编辑仍完整保留 StepAnnotation 与 SpotlightAnnotation
            PinWorkspaceSnapshot snapshot = manager.ExportWorkspaceSnapshot();
            Assert.True(store.Save(snapshot).Succeeded);
            PinWorkspaceSnapshotLoadResult loaded = store.Load();
            Assert.True(loaded.HasItems);
            Assert.Equal(1, manager.RestoreFromWorkspaceSnapshot(loaded.Snapshot!));

            PinWindow restored = Assert.Single(manager.ActiveWindows);
            Assert.NotSame(pin, restored);
            AssertPixelRgb(restored.CurrentImage, 100, 150, 160, 180, 200);

            RaiseKeyDown(restored, Key.E);
            Assert.True(restored.IsAnnotationEditMode);
            Assert.Equal(3, restored.EditSession!.CommittedItems.Count);
            Assert.Equal(4, restored.EditSession.NextStepNumber); // 自动续接最大序号 3 -> 4

            StepAnnotation restoredStep = Assert.IsType<StepAnnotation>(restored.EditSession.CommittedItems[1]);
            Assert.Equal(3, restoredStep.Number);
            Assert.NotNull(restoredStep.TailTip);

            SpotlightAnnotation restoredSpot = Assert.IsType<SpotlightAnnotation>(restored.EditSession.CommittedItems[2]);
            Assert.Equal(AnnotationSpotlightShape.Rectangle, restoredSpot.Shape);
            Assert.Equal((byte)96, restoredSpot.DimAlpha);

            // Select 工具选中已恢复的 StepAnnotation 并在二级栏重置编号为 1，再选中 SpotlightAnnotation 切深暗
            RaiseKeyDown(restored, Key.V);
            Point restoredStepPt = ImagePixelToPinLogical(restored, 240, 60);
            RaiseMouse(restored, UIElement.MouseLeftButtonDownEvent, restoredStepPt);
            RaiseMouse(restored, UIElement.MouseLeftButtonUpEvent, restoredStepPt);
            Assert.True(restored.AnnotationToolbarWindow!.IsStepCounterSubModeHostVisible);
            Assert.Equal("3", restored.AnnotationToolbarWindow.StepNumberDisplayText);
            ClickButton(restored.AnnotationToolbarWindow.StepResetButtonControl);
            Assert.Equal(1, Assert.IsType<StepAnnotation>(restored.EditSession.CommittedItems[1]).Number);

            Point restoredSpotPt = ImagePixelToPinLogical(restored, 100, 150);
            RaiseMouse(restored, UIElement.MouseLeftButtonDownEvent, restoredSpotPt);
            RaiseMouse(restored, UIElement.MouseLeftButtonUpEvent, restoredSpotPt);
            Assert.True(restored.AnnotationToolbarWindow.IsSpotlightSubModeHostVisible);
            ClickButton(restored.AnnotationToolbarWindow.SpotlightDimButtons[2]); // 深 (196)
            Assert.Equal((byte)196, Assert.IsType<SpotlightAnnotation>(restored.EditSession.CommittedItems[2]).DimAlpha);

            restored.ExitAnnotationEditMode(commitPending: true);
            restored.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_EraserBeforeMosaicUnderSpotlight_PreservesMosaicInLivePreviewMatchingSkiaBake()
    {
        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            using PinWindowManager manager = new(new FakeMonitorService(Primary100));

            // 1px 高对比棋盘底图：原始单像素为 250 或 10，马赛克格均色约 130
            PixelRect bounds = new(120, 120, 240, 180);
            int stride = bounds.Width * 4;
            byte[] stripePixels = new byte[stride * bounds.Height];
            for (int y = 0; y < bounds.Height; y++)
            {
                for (int x = 0; x < bounds.Width; x++)
                {
                    byte v = ((x + y) & 1) == 0 ? (byte)250 : (byte)10;
                    int idx = (y * stride) + (x * 4);
                    stripePixels[idx] = v;
                    stripePixels[idx + 1] = v;
                    stripePixels[idx + 2] = v;
                    stripePixels[idx + 3] = 255;
                }
            }

            CapturedImage baseImg = new(bounds, bounds.Width, bounds.Height, stride, stripePixels);
            AnnotationItem[] initialStack =
            [
                new RectangleAnnotation(new PixelRect(20, 20, 120, 100), AnnotationColor.Green, 2f, AnnotationShapeFillMode.Fill),
                new EraserRectAnnotation(new PixelRect(60, 30, 70, 80)),
                new MosaicRectAnnotation(new PixelRect(70, 40, 50, 60), BlockSize: 12),
                new SpotlightAnnotation(new PixelRect(10, 10, 140, 120), AnnotationSpotlightShape.Rectangle, DimAlpha: 148)
            ];

            PinWindow pin = manager.PinAtSelection(baseImg, initialStack);
            RaiseKeyDown(pin, Key.E);
            Assert.True(pin.IsAnnotationEditMode);

            PinAnnotationCanvasElement canvas = pin.AnnotationCanvasControl!;
            canvas.Measure(new Size(bounds.Width, bounds.Height));
            canvas.Arrange(new Rect(0, 0, bounds.Width, bounds.Height));
            canvas.UpdateLayout();

            RenderTargetBitmap rtb = new(bounds.Width, bounds.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(canvas);
            byte[] previewPixels = new byte[stride * bounds.Height];
            rtb.CopyPixels(previewPixels, stride, 0);

            CapturedImage baked = pin.GetCompositeImageForOutput();
            ReadOnlySpan<byte> skiaPixels = baked.GetPixelBytes();

            // 采样 E1 ∩ M1 ∩ S1 内部像素 (95, 70)：WPF 实时画布必须呈现马赛克均色 (~130) 与 SkiaSharp 一致，绝不反穿暴露原条纹
            int offset = (70 * stride) + (95 * 4);
            byte previewR = previewPixels[offset + 2];
            byte skiaR = skiaPixels[offset + 2];
            Assert.InRange(Math.Abs(previewR - skiaR), 0, 3);
            Assert.InRange(previewR, 90, 170);

            pin.ExitAnnotationEditMode(commitPending: true);
            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_SpotlightForegroundEraser_NoWhiteHalo_PreservesRim_AndReleasesCacheOnExit()
    {
        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            using PinWindowManager manager = new(new FakeMonitorService(Primary100));

            CapturedImage baseImg = CreateSolidImage(new PixelRect(120, 120, 260, 200), r: 220, g: 220, b: 220);
            AnnotationItem[] initialStack =
            [
                new SpotlightAnnotation(new PixelRect(20, 20, 100, 140), AnnotationSpotlightShape.Rectangle, DimAlpha: 148),
                new PenAnnotation([new PixelPoint(90, 90), new PixelPoint(220, 90)], AnnotationColor.Red, StrokeWidth: 10f)
            ];

            PinWindow pin = manager.PinAtSelection(baseImg, initialStack);
            RaiseKeyDown(pin, Key.E);
            Assert.True(pin.IsAnnotationEditMode);
            PinAnnotationCanvasElement canvas = pin.AnnotationCanvasControl!;

            // 尚未有前景后橡皮擦，零快照构建
            RenderPinComposite(pin, 260, 200);
            Assert.False(canvas.HasCachedSpotlightEraserSnapshot);
            Assert.Equal(0, canvas.SpotlightEraserSnapshotBuildCount);

            // 切橡皮擦自由涂抹，跨越聚光灯右边界 (x=120) 与暗区红笔：多帧拖动须零重建
            RaiseKeyDown(pin, Key.D7);
            Point eStart = ImagePixelToPinLogical(pin, 85, 90);
            Point eMid = ImagePixelToPinLogical(pin, 155, 90);
            Point eEnd = ImagePixelToPinLogical(pin, 225, 90);

            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, eStart);
            RenderPinComposite(pin, 260, 200);
            Assert.True(canvas.HasCachedSpotlightEraserSnapshot);
            Assert.Equal(1, canvas.SpotlightEraserSnapshotBuildCount);

            RaiseMouse(pin, UIElement.MouseMoveEvent, eMid);
            RenderPinComposite(pin, 260, 200);
            RaiseMouse(pin, UIElement.MouseMoveEvent, eEnd);
            RenderPinComposite(pin, 260, 200);
            Assert.Equal(1, canvas.SpotlightEraserSnapshotBuildCount);

            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, eEnd);
            // 移开鼠标避免橡皮擦光标环落入像素扫描区
            RaiseMouse(pin, UIElement.MouseMoveEvent, ImagePixelToPinLogical(pin, 10, 10));
            byte[] previewPixels = RenderPinComposite(pin, 260, 200);
            Assert.Equal(1, canvas.SpotlightEraserSnapshotBuildCount);

            // 校验与 SkiaSharp 烘焙 1:1 一致：暗区及橡皮擦边缘无白线、1px 高光边 (x=120, y=90) 完好保留、亮区内部原样亮色
            CapturedImage baked = pin.GetCompositeImageForOutput();
            ReadOnlySpan<byte> skiaPixels = baked.GetPixelBytes();
            int stride = 260 * 4;
            double keep = (255.0 - 148.0) / 255.0;
            byte expectedDim = (byte)Math.Round(220 * keep);

            for (int y = 65; y <= 115; y++)
            {
                for (int x = 145; x <= 215; x++)
                {
                    int off = (y * stride) + (x * 4);
                    byte pr = previewPixels[off + 2];
                    byte pg = previewPixels[off + 1];
                    byte pb = previewPixels[off];
                    byte sr = skiaPixels[off + 2];
                    byte sg = skiaPixels[off + 1];
                    byte sb = skiaPixels[off];
                    Assert.True(
                        Math.Abs(pr - sr) <= 3 && Math.Abs(pg - sg) <= 3 && Math.Abs(pb - sb) <= 3,
                        $"Pin preview/bake mismatch at ({x},{y}): preview=({pr},{pg},{pb}) vs skia=({sr},{sg},{sb}), committed={pin.EditSession!.CommittedItems.Count}");
                    Assert.True(
                        pr <= expectedDim + 4 && pg <= expectedDim + 4 && pb <= expectedDim + 4,
                        $"Pin preview white halo at ({x},{y}): ({pr},{pg},{pb}) vs dim={expectedDim}");
                }
            }

            int rimOff = (90 * stride) + (120 * 4);
            Assert.True(
                previewPixels[rimOff + 2] > expectedDim + 15,
                $"Pin preview erased 1px spotlight rim at (120,90): R={previewPixels[rimOff + 2]} vs dim={expectedDim}");
            Assert.InRange(Math.Abs(previewPixels[rimOff + 2] - skiaPixels[rimOff + 2]), 0, 4);

            int brightOff = (90 * stride) + (100 * 4);
            Assert.InRange(Math.Abs(previewPixels[brightOff + 2] - 220), 0, 2);

            // Select 修改聚光灯暗度后缓存自动失效并重建
            RaiseKeyDown(pin, Key.V);
            Point spotPick = ImagePixelToPinLogical(pin, 60, 60);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, spotPick);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, spotPick);
            ClickButton(pin.AnnotationToolbarWindow!.SpotlightDimButtons[2]); // 深 (196)
            RenderPinComposite(pin, 260, 200);
            Assert.Equal(2, canvas.SpotlightEraserSnapshotBuildCount);

            // 退出编辑模式立即触发 ClearState 释放缓存，且 LiveDIBs=0
            pin.ExitAnnotationEditMode(commitPending: true);
            Assert.False(canvas.HasCachedSpotlightEraserSnapshot);
            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    private static byte[] RenderPinComposite(PinWindow pin, int width, int height)
    {
        PinAnnotationCanvasElement canvas = pin.AnnotationCanvasControl!;
        double logicalW = canvas.BoundCanvasWidth > 0 ? canvas.BoundCanvasWidth : width;
        double logicalH = canvas.BoundCanvasHeight > 0 ? canvas.BoundCanvasHeight : height;
        double dpiX = 96.0 * (width / logicalW);
        double dpiY = 96.0 * (height / logicalH);

        UIElement contentGrid = pin.FrameBorder.Child!;
        contentGrid.Measure(new Size(logicalW, logicalH));
        contentGrid.Arrange(new Rect(0, 0, logicalW, logicalH));
        contentGrid.UpdateLayout();

        RenderTargetBitmap rtb = new(width, height, dpiX, dpiY, PixelFormats.Pbgra32);
        rtb.Render(contentGrid);
        byte[] pixels = new byte[width * height * 4];
        rtb.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static void ClickButton(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }
}
