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

public sealed class PinWindowLoupeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_PinLoupe_{Guid.NewGuid():N}");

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
    public void PinWindow_EditModeKeyD0_ActivatesLoupeWithoutBreakingCtrl0ScaleReset()
    {
        RunOnStaThread(dispatcher =>
        {
            _ = dispatcher;
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitorService = new(Primary100);
            using PinWindowManager manager = new(monitorService);

            CapturedImage baseImg = CreateSolidImage(new PixelRect(120, 120, 320, 240), r: 160, g: 180, b: 200);
            PinWindow pin = manager.PinAtSelection(baseImg);

            // 1. 先放大贴图到 > 100%
            pin.ApplyWheelZoom(wheelSteps: 2, anchorPhysicalX: 280, anchorPhysicalY: 240);
            Assert.True(pin.CurrentScale > 1.05);

            // 2. 按 E 进入编辑模式，按无修饰 0 切换放大镜工具
            RaiseKeyDown(pin, Key.E);
            Assert.True(pin.IsAnnotationEditMode);
            PinAnnotationToolbarWindow toolbar = pin.AnnotationToolbarWindow!;

            RaiseKeyDown(pin, Key.D0);
            Assert.Equal(AnnotationTool.Loupe, pin.EditSession!.ActiveTool);
            Assert.True(toolbar.IsLoupeZoomHostVisible);
            Assert.Equal("放大镜 (0)", toolbar.LoupeToolButtonControl.ToolTip as string);

            // 3. 在编辑模式中按 Ctrl+0 -> 必须重置贴图缩放回 100%，且不意外退掉放大镜工具！
            RaiseKeyDown(pin, Key.D0, ModifierKeys.Control);
            Assert.Equal(1.0, pin.CurrentScale, precision: 3);
            Assert.Equal(AnnotationTool.Loupe, pin.EditSession.ActiveTool);

            // 4. 在二级栏切换倍率 3× 并确认无马赛克时安全缓存零分配
            ClickButton(toolbar.LoupeZoomButtons[2]);
            Assert.Equal(3.0f, pin.EditSession.LoupeZoomFactor);

            Point clickPt = ImagePixelToPinLogical(pin, 160, 120);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, clickPt);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, clickPt);
            Assert.IsType<LoupeAnnotation>(Assert.Single(pin.EditSession.CommittedItems));

            _ = RenderCanvasPixels(pin.AnnotationCanvasControl!, 320, 240);
            Assert.False(pin.AnnotationCanvasControl!.HasCachedLoupeSafeSample);
            Assert.Equal(0, pin.AnnotationCanvasControl.LoupeSafeSampleBuildCount);

            pin.ExitAnnotationEditMode(commitPending: true);
            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_LoupeOverMosaic_CachesSafeSamplePreventsLeakAndRoundTripsWorkspaceSnapshot()
    {
        RunOnStaThread(dispatcher =>
        {
            _ = dispatcher;
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitorService = new(Primary100);
            PinWorkspaceSnapshotStore store = new(_tempDir);
            using PinWindowManager manager = new(monitorService);

            // 左红 (220,20,20) 右绿 (20,220,20)，分界 x=90，blockSize=20 时格 [80..100) 混色约 (120,120,20)
            CapturedImage baseImg = CreateSplitRedGreenImage(new PixelRect(120, 120, 320, 240), splitX: 90);
            AnnotationItem[] initialStack =
            [
                new MosaicRectAnnotation(new PixelRect(60, 40, 60, 160), BlockSize: 20, IsAutoRedacted: false),
                new LoupeAnnotation(
                    LensCenter: new PixelPoint(220, 120),
                    SourceCenter: new PixelPoint(90, 120),
                    Radius: 48f,
                    ZoomFactor: 2.0f,
                    BorderColor: AnnotationColor.Blue,
                    BorderWidth: 3.0f)
            ];

            PinWindow pin = manager.PinAtSelection(baseImg, initialStack);

            // 1. 进入编辑态渲染实时预览 -> 命中安全采样缓存 1 次，且预览像素为马赛克混色绝不泄密
            RaiseKeyDown(pin, Key.E);
            PinAnnotationCanvasElement canvas = pin.AnnotationCanvasControl!;
            byte[] previewPixels = RenderCanvasPixels(canvas, 320, 240);
            Assert.True(canvas.HasCachedLoupeSafeSample);
            Assert.Equal(1, canvas.LoupeSafeSampleBuildCount);

            (byte pr, byte pg, byte pb) = ReadRgb(previewPixels, 320 * 4, 220, 120);
            Assert.InRange(pr, 95, 145);
            Assert.InRange(pg, 95, 145);
            Assert.InRange(pb, 0, 45);

            // 2. Select 选中放大镜并修改倍率为 1.5x -> 安全采样缓存 100% 命中不重建
            RaiseKeyDown(pin, Key.V);
            Point lensPt = ImagePixelToPinLogical(pin, 220, 120);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, lensPt);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, lensPt);
            Assert.True(pin.AnnotationToolbarWindow!.IsLoupeZoomHostVisible);

            ClickButton(pin.AnnotationToolbarWindow.LoupeZoomButtons[0]); // 1.5x
            Assert.Equal(1.5f, Assert.IsType<LoupeAnnotation>(pin.EditSession!.ActiveAnnotation).ZoomFactor);
            _ = RenderCanvasPixels(canvas, 320, 240);
            Assert.Equal(1, canvas.LoupeSafeSampleBuildCount);

            // 3. 退出编辑态 -> 画布缓存清空，SkiaSharp 烘焙结果同样不泄密
            RaiseKeyDown(pin, Key.E);
            Assert.False(pin.IsAnnotationEditMode);
            Assert.False(canvas.HasCachedLoupeSafeSample);

            CapturedImage baked = pin.GetCompositeImageForOutput();
            (byte br, byte bg, byte bb) = ReadRgb(baked.GetPixelBytes(), baked.Stride, 220, 120);
            Assert.InRange(br, 95, 145);
            Assert.InRange(bg, 95, 145);
            Assert.InRange(bb, 0, 45);

            // 4. 工作台快照持久化往返恢复 -> 重新进入编辑态完整保留错位放大镜与 1.5x 倍率
            PinWorkspaceSnapshot snapshot = manager.ExportWorkspaceSnapshot();
            Assert.True(store.Save(snapshot).Succeeded);
            PinWorkspaceSnapshotLoadResult loaded = store.Load();
            Assert.True(loaded.HasItems);
            Assert.Equal(1, manager.RestoreFromWorkspaceSnapshot(loaded.Snapshot!));

            PinWindow restored = Assert.Single(manager.ActiveWindows);
            RaiseKeyDown(restored, Key.E);
            LoupeAnnotation restoredLoupe = Assert.IsType<LoupeAnnotation>(restored.EditSession!.CommittedItems[1]);
            Assert.Equal(new PixelPoint(220, 120), restoredLoupe.LensCenter);
            Assert.Equal(new PixelPoint(90, 120), restoredLoupe.SourceCenter);
            Assert.Equal(1.5f, restoredLoupe.ZoomFactor);

            restored.ExitAnnotationEditMode(commitPending: true);
            restored.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void ClickButton(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static byte[] RenderCanvasPixels(PinAnnotationCanvasElement canvas, int width, int height)
    {
        double logicalW = canvas.ActualWidth > 0 ? canvas.ActualWidth : canvas.BoundCanvasWidth;
        double logicalH = canvas.ActualHeight > 0 ? canvas.ActualHeight : canvas.BoundCanvasHeight;
        if (logicalW <= 0 || logicalH <= 0)
        {
            logicalW = width;
            logicalH = height;
            canvas.Measure(new Size(logicalW, logicalH));
            canvas.Arrange(new Rect(0, 0, logicalW, logicalH));
        }

        canvas.UpdateLayout();

        double dpiX = 96.0 * (width / logicalW);
        double dpiY = 96.0 * (height / logicalH);
        RenderTargetBitmap rtb = new(width, height, dpiX, dpiY, PixelFormats.Pbgra32);
        rtb.Render(canvas);

        byte[] pixels = new byte[width * height * 4];
        rtb.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static CapturedImage CreateSplitRedGreenImage(PixelRect sourceBounds, int splitX)
    {
        int stride = sourceBounds.Width * 4;
        byte[] pixels = new byte[stride * sourceBounds.Height];
        for (int y = 0; y < sourceBounds.Height; y++)
        {
            for (int x = 0; x < sourceBounds.Width; x++)
            {
                bool left = x < splitX;
                int idx = (y * stride) + (x * 4);
                pixels[idx] = 20;
                pixels[idx + 1] = left ? (byte)20 : (byte)220;
                pixels[idx + 2] = left ? (byte)220 : (byte)20;
                pixels[idx + 3] = 255;
            }
        }

        return new CapturedImage(sourceBounds, sourceBounds.Width, sourceBounds.Height, stride, pixels);
    }

    private static (byte R, byte G, byte B) ReadRgb(ReadOnlySpan<byte> bgra, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }
}
