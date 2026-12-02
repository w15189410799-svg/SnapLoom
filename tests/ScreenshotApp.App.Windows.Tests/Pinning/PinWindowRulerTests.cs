using System.Windows;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowRulerTests
{
    [Fact]
    public void PinWindow_RulerModeLifecycleDragMeasurementColorToggleCopyAndEscEscape_WorksEndToEnd()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            List<string> copiedTexts = [];
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(
                monitorService,
                copyTextAction: text =>
                {
                    copiedTexts.Add(text);
                    return true;
                });

            // 构造 100x80 图像：底色 R=30, G=60, B=90，在 (60, 40) 放置特征色 R=240, G=128, B=16 (#F08010)
            CapturedImage img = CreateSolidWithMarker(new PixelRect(120, 120, 100, 80), 30, 60, 90, markerX: 60, markerY: 40, 240, 128, 16);
            PinWindow pin = manager.PinAtSelection(img);

            // 非测距态零覆盖控件实例
            Assert.False(pin.IsRulerMode);
            Assert.Null(pin.RulerCanvasControl);
            Assert.False(pin.AllowsTransparency);

            // 放大至 200% 验证缩放态下像素测距与取色精准对齐
            pin.ApplyWheelZoom(+10, 170, 160);
            Assert.Equal(2.0, pin.CurrentScale, precision: 2);

            // 按 M 进入像素测距与取色模式
            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pin, Key.M);
            Assert.True(pin.IsRulerMode);
            Assert.NotNull(pin.RulerCanvasControl);
            Assert.Equal(PinWindow.RulerModeBorderColor, pin.CurrentBorderBrush.Color);
            Assert.Equal(Cursors.Cross, pin.Cursor);
            Assert.False(pin.IsHoverCloseButtonVisible);

            // 模拟左键拖拽测距：(20, 10) -> (60, 40)，对应 41x31 跨度、Δ(40, 30)、斜距 50.0
            pin.CaptureMouseOverrideForTesting = () => true;
            pin.ReleaseMouseCaptureOverrideForTesting = () => { };

            Point startLogical = ToRulerLogical(pin, 20, 10);
            Point endLogical = ToRulerLogical(pin, 60, 40);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, startLogical);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseMoveEvent, endLogical);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, endLogical);

            PinRulerMeasurement? measurement = pin.CurrentRulerMeasurement;
            Assert.NotNull(measurement);
            Assert.Equal(40, measurement.Value.DeltaX);
            Assert.Equal(30, measurement.Value.DeltaY);
            Assert.Equal(41, measurement.Value.SpanWidth);
            Assert.Equal(31, measurement.Value.SpanHeight);
            Assert.Equal(50.0, measurement.Value.DiagonalLength, precision: 4);

            // 验证终点 (60, 40) 实时取色与 C 复制 HEX / Shift 切 RGB 后再复制
            PinPixelSample? sample = pin.CurrentRulerSample;
            Assert.NotNull(sample);
            Assert.Equal("#F08010", sample.Value.HexText);
            Assert.Equal(ColorFormatMode.Hex, pin.RulerColorFormat);

            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pin, Key.C);
            Assert.Single(copiedTexts);
            Assert.Equal("#F08010", copiedTexts[0]);
            Assert.Contains("#F08010", pin.StatusBadgeText, StringComparison.Ordinal);

            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pin, Key.LeftShift);
            Assert.Equal(ColorFormatMode.Rgb, pin.RulerColorFormat);

            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pin, Key.C);
            Assert.Equal(2, copiedTexts.Count);
            Assert.Equal("RGB(240, 128, 16)", copiedTexts[1]);

            // 测距态双击不触发缩略图折叠
            pin.LocalMousePositionResolverForTesting = _ => endLogical;
            pin.LeftButtonStateResolverForTesting = _ => MouseButtonState.Pressed;
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Assert.False(pin.IsThumbnailCollapsed);

            // Esc 分级逃逸：第 1 次仅清测距结果不退模式，第 2 次退测距模式且绝不误关贴图
            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pin, Key.Escape);
            Assert.True(pin.IsRulerMode);
            Assert.Null(pin.CurrentRulerMeasurement);
            Assert.Equal(1, manager.ActiveCount);

            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pin, Key.Escape);
            Assert.False(pin.IsRulerMode);
            Assert.Null(pin.RulerCanvasControl);
            Assert.Equal(1, manager.ActiveCount);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_RulerModeMutualExclusion_CleansUpAcrossEditDockCollapseClickThroughTransformAndClose()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(monitorService);

            CapturedImage baseImg = PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(200, 200, 120, 100), 20, 40, 60);
            // 附带一个实心红色标注块，验证测距模式采样所见即所得合成图
            RectangleAnnotation redBlock = new(
                new PixelRect(10, 10, 40, 40),
                new AnnotationColor(250, 20, 20, 255),
                2,
                AnnotationShapeFillMode.Fill);
            PinWindow pin = manager.PinAtSelection(baseImg, [redBlock]);

            // 标注编辑态 -> 进入测距自动提交退出标注态，并采样到红色标注像素
            Assert.True(pin.EnterAnnotationEditMode());
            Assert.True(pin.IsAnnotationEditMode);
            Assert.True(pin.EnterRulerMode());
            Assert.False(pin.IsAnnotationEditMode);
            Assert.True(pin.IsRulerMode);

            Point insideRed = ToRulerLogical(pin, 25, 25);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseMoveEvent, insideRed);
            Assert.NotNull(pin.CurrentRulerSample);
            Assert.Equal((byte)250, pin.CurrentRulerSample.Value.R);

            // 进入标注编辑态自动先退出测距
            Assert.True(pin.EnterAnnotationEditMode());
            Assert.False(pin.IsRulerMode);
            Assert.Null(pin.RulerCanvasControl);
            pin.ExitAnnotationEditMode(commitPending: true);

            // 测距态 -> 磁吸 / 穿透 / 旋转 / 翻转 / 批量隐藏均自动退出测距
            Assert.True(pin.EnterRulerMode());
            Assert.True(manager.DockWindowToEdge(pin, PinDockEdge.Left));
            Assert.False(pin.IsRulerMode);
            Assert.Null(pin.RulerCanvasControl);

            // 磁吸态直接进入测距会自动先解除磁吸
            Assert.True(pin.EnterRulerMode());
            Assert.False(pin.IsDocked);
            Assert.True(pin.IsRulerMode);

            pin.SetClickThrough(true, showBadge: false);
            Assert.False(pin.IsRulerMode);
            Assert.True(pin.IsClickThrough);

            // 穿透态直接进入测距会自动先解除穿透
            Assert.True(pin.EnterRulerMode());
            Assert.False(pin.IsClickThrough);
            Assert.True(pin.IsRulerMode);

            pin.Rotate90Clockwise();
            Assert.False(pin.IsRulerMode);

            Assert.True(pin.EnterRulerMode());
            pin.FlipHorizontal();
            Assert.False(pin.IsRulerMode);

            // 缩略折叠态直接进入测距会自动先展开
            pin.CollapseToThumbnail();
            Assert.True(pin.IsThumbnailCollapsed);
            Assert.True(pin.EnterRulerMode());
            Assert.False(pin.IsThumbnailCollapsed);
            Assert.True(pin.IsRulerMode);

            // 批量隐藏自动退出测距
            manager.SetAllHidden(true);
            Assert.False(pin.IsRulerMode);
            Assert.Null(pin.RulerCanvasControl);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_RulerModeAt400PercentZoom_SamplesPixelCenterAndInnerBottomRightWithoutOnePixelShift()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(monitorService);

            CapturedImage img = CreateSolidWithMarker(new PixelRect(120, 120, 100, 80), 30, 60, 90, markerX: 60, markerY: 40, 240, 128, 16);
            PinWindow pin = manager.PinAtSelection(img);
            pin.ApplyWheelZoom(+30, 170, 160);
            Assert.Equal(4.0, pin.CurrentScale, precision: 2);

            Assert.True(pin.EnterRulerMode());
            pin.CaptureMouseOverrideForTesting = () => true;
            pin.ReleaseMouseCaptureOverrideForTesting = () => { };

            // 落在像素 (60, 40) 正中心 (60.5, 40.5) 与右下内侧 (60.9, 40.9) 必须精准命中 (60, 40) 而非 (61, 41)
            Point centerOfMarker = ToRulerLogicalSubpixel(pin, 60.5, 40.5);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseMoveEvent, centerOfMarker);
            Assert.NotNull(pin.CurrentRulerSample);
            Assert.Equal(60, pin.CurrentRulerSample.Value.PixelX);
            Assert.Equal(40, pin.CurrentRulerSample.Value.PixelY);
            Assert.Equal("#F08010", pin.CurrentRulerSample.Value.HexText);

            Point bottomRightInner = ToRulerLogicalSubpixel(pin, 60.9, 40.9);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, bottomRightInner);
            Point dragEndInner = ToRulerLogicalSubpixel(pin, 65.85, 43.85);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseMoveEvent, dragEndInner);
            PinWindowLiveAnnotationsTestSupport.RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, dragEndInner);

            Assert.NotNull(pin.CurrentRulerMeasurement);
            Assert.Equal(new PixelPoint(60, 40), pin.CurrentRulerMeasurement.Value.Start);
            Assert.Equal(new PixelPoint(65, 43), pin.CurrentRulerMeasurement.Value.End);
            Assert.Equal(6, pin.CurrentRulerMeasurement.Value.SpanWidth);
            Assert.Equal(4, pin.CurrentRulerMeasurement.Value.SpanHeight);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static Point ToRulerLogical(PinWindow pin, int pixelX, int pixelY) =>
        ToRulerLogicalSubpixel(pin, pixelX + 0.5, pixelY + 0.5);

    private static Point ToRulerLogicalSubpixel(PinWindow pin, double pixelX, double pixelY)
    {
        double contentW = Math.Max(1.0, pin.ActualWidth - 2.0);
        double contentH = Math.Max(1.0, pin.ActualHeight - 2.0);
        (double sx, double sy) = PinAnnotationMath.ComputeDisplayScale(contentW, contentH, pin.SourceWidth, pin.SourceHeight);
        (double lx, double ly) = PinAnnotationMath.ImagePixelToLogical(pixelX, pixelY, sx, sy);
        return new Point(lx, ly);
    }

    private static CapturedImage CreateSolidWithMarker(
        PixelRect bounds,
        byte r,
        byte g,
        byte b,
        int markerX,
        int markerY,
        byte mr,
        byte mg,
        byte mb)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        int off = (markerY * stride) + (markerX * 4);
        pixels[off] = mb;
        pixels[off + 1] = mg;
        pixels[off + 2] = mr;
        pixels[off + 3] = 255;
        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }
}
