using System.Windows;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowLiveAnnotationsTests
{
    [Fact]
    public void PinWindow_WithInitialAnnotations_PreservesLosslessBaseImageAndOutputsCompositeAcrossAllExits()
    {
        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            CapturedImage? copied = null;
            CapturedImage? saved = null;
            CapturedImage? queued = null;
            byte[]? ocrPixels = null;

            FakeOcrService fakeOcr = new((input, _) =>
            {
                ocrPixels = input.BgraPixels.ToArray();
                return Task.FromResult(OcrRecognitionResult.NoTextFound("zh-CN"));
            });

            using PinWindowManager manager = new(
                new FakeMonitorService(Primary100),
                copyImageAction: img => { copied = img; return true; },
                saveImageAction: (img, _) => saved = img,
                ocrService: fakeOcr,
                copyTextAction: _ => true,
                pushToQueueAction: img => { queued = img; return true; });

            CapturedImage baseImg = CreateSolidImage(new PixelRect(100, 100, 120, 80), r: 20, g: 40, b: 200);
            RectangleAnnotation localFill = new(
                new PixelRect(10, 10, 40, 30),
                new AnnotationColor(239, 68, 68, 255),
                2f,
                AnnotationShapeFillMode.Fill);

            PinWindow pin = manager.PinAtSelection(baseImg, [localFill]);

            // 底图保持 100% 无损，输出合成图包含标注
            AssertPixelRgb(pin.BaseImage, 25, 25, 20, 40, 200);
            AssertPixelRgb(pin.CurrentImage, 25, 25, 239, 68, 68);
            AssertPixelRgb(pin.CurrentImage, 90, 60, 20, 40, 200);

            Assert.True(pin.CopyImage());
            pin.SaveImage();
            Assert.True(pin.PushToQueue());
            IReadOnlyList<CapturedImage> batchQueue = manager.GetSnapshotImagesForQueue();
            pin.ExtractTextAsync().GetAwaiter().GetResult();

            AssertPixelRgb(copied!, 25, 25, 239, 68, 68);
            AssertPixelRgb(saved!, 25, 25, 239, 68, 68);
            AssertPixelRgb(queued!, 25, 25, 239, 68, 68);
            AssertPixelRgb(Assert.Single(batchQueue), 25, 25, 239, 68, 68);

            Assert.NotNull(ocrPixels);
            int ocrOffset = (25 * baseImg.Stride) + (25 * 4);
            Assert.Equal((byte)68, ocrPixels![ocrOffset]);
            Assert.Equal((byte)68, ocrPixels[ocrOffset + 1]);
            Assert.Equal((byte)239, ocrPixels[ocrOffset + 2]);

            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_EditModeLifecycle_LazyCreatesNoActivateToolbarAndDisposesOnAllTransitions()
    {
        RunOnStaThread(_ =>
        {
            using PinWindowManager manager = new(new FakeMonitorService(Primary100));
            PinWindow pin1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 220, 140), 30, 50, 90));
            PinWindow pin2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(420, 120, 220, 140), 60, 80, 110));

            // 非编辑态零工具条、零画布实例
            Assert.False(pin1.AllowsTransparency);
            Assert.False(pin1.IsAnnotationEditMode);
            Assert.Null(pin1.AnnotationToolbarWindow);
            Assert.Null(pin1.AnnotationCanvasControl);

            // 按 E 进入编辑模式：懒创建 NoActivate 硬件加速工具条与翡翠绿边框
            RaiseKeyDown(pin1, Key.E);
            Assert.True(pin1.IsAnnotationEditMode);
            Assert.NotNull(pin1.AnnotationToolbarWindow);
            Assert.NotNull(pin1.AnnotationCanvasControl);
            Assert.False(pin1.AnnotationToolbarWindow!.AllowsTransparency);
            Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(pin1.AnnotationToolbarWindow.WindowHandle));
            Assert.Equal(PinWindow.EditModeBorderColor, pin1.CurrentBorderBrush.Color);
            pin1.SyncContextMenuState();
            Assert.Equal("完成标注", pin1.AnnotateMenuItemControl.Header);
            Assert.False(pin1.Rotate90MenuItemControl.IsEnabled);
            Assert.False(pin1.FlipHorizontalMenuItemControl.IsEnabled);
            Assert.False(pin1.ClickThroughMenuItemControl.IsEnabled);
            Assert.False(pin1.ToggleThumbnailMenuItemControl.IsEnabled);

            // 第 2 张贴图进入编辑模式 -> 自动收口退出第 1 张贴图的编辑模式并销毁第 1 个工具条
            Assert.True(pin2.EnterAnnotationEditMode());
            Assert.False(pin1.IsAnnotationEditMode);
            Assert.Null(pin1.AnnotationToolbarWindow);
            Assert.True(pin2.IsAnnotationEditMode);
            Assert.NotNull(pin2.AnnotationToolbarWindow);

            // 批量隐藏 -> 自动退出编辑并销毁工具条
            manager.SetAllHidden(true);
            Assert.False(pin2.IsAnnotationEditMode);
            Assert.Null(pin2.AnnotationToolbarWindow);
            manager.SetAllHidden(false);

            // 贴边收纳 -> 自动退出编辑；从磁吸态进入编辑 -> 自动展开再进入编辑
            Assert.True(pin2.EnterAnnotationEditMode());
            Assert.True(manager.DockWindowToEdge(pin2, PinDockEdge.Right));
            Assert.True(pin2.IsDocked);
            Assert.False(pin2.IsAnnotationEditMode);
            Assert.Null(pin2.AnnotationToolbarWindow);

            Assert.True(pin2.EnterAnnotationEditMode());
            Assert.False(pin2.IsDocked);
            Assert.True(pin2.IsAnnotationEditMode);

            // 开启穿透 -> 自动退出编辑并销毁工具条
            pin2.SetClickThrough(true, showBadge: false);
            Assert.False(pin2.IsAnnotationEditMode);
            Assert.Null(pin2.AnnotationToolbarWindow);
            pin2.SetClickThrough(false, showBadge: false);

            // 从缩略折叠态进入编辑 -> 自动展开
            pin2.CollapseToThumbnail();
            Assert.True(pin2.IsThumbnailCollapsed);
            Assert.True(pin2.EnterAnnotationEditMode());
            Assert.False(pin2.IsThumbnailCollapsed);
            Assert.True(pin2.IsAnnotationEditMode);

            // 关窗自动销毁工具条
            PinAnnotationToolbarWindow toolbarRef = pin2.AnnotationToolbarWindow!;
            pin2.Close();
            Assert.False(pin2.IsAnnotationEditMode);
            Assert.Null(pin2.AnnotationToolbarWindow);
            Assert.False(toolbarRef.IsVisible);
        });
    }

    [Fact]
    public void PinWindow_EditModeDrawingUndoRedoEscTieredEscapeAndTransformAutoBake()
    {
        RunOnStaThread(_ =>
        {
            using PinWindowManager manager = new(new FakeMonitorService(Primary100));
            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 160, 100), 10, 20, 30));
            pin.CaptureMouseOverrideForTesting = () => true;
            pin.ReleaseMouseCaptureOverrideForTesting = () => { };

            Assert.True(pin.EnterAnnotationEditMode());
            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Shape);
            pin.HandleToolbarSetShapeFillMode(AnnotationShapeFillMode.Fill);
            pin.HandleToolbarSetColor(AnnotationColor.Green);

            // 鼠标绘制填充绿矩形（按宿主真实 DPI 换算逻辑坐标，确保任意 DPI 环境下确定性命中）
            Point p1 = ImagePixelToPinLogical(pin, 20, 20);
            Point p2 = ImagePixelToPinLogical(pin, 80, 60);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, p1);
            RaiseMouse(pin, UIElement.MouseMoveEvent, p2);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, p2);
            Assert.Single(pin.CommittedAnnotations);
            Assert.True(pin.EditSession!.HasActiveAnnotation);

            // Ctrl+Z 撤销 -> Ctrl+Y 重做
            RaiseKeyDown(pin, Key.Z, ModifierKeys.Control);
            Assert.Empty(pin.CommittedAnnotations);
            RaiseKeyDown(pin, Key.Y, ModifierKeys.Control);
            Assert.Single(pin.CommittedAnnotations);

            // Esc 分级安全逃逸：先退出文字草稿 -> 再固化活跃标注 -> 再退出编辑模式（严禁误关贴图！）
            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Text);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, ImagePixelToPinLogical(pin, 10, 10));
            Assert.True(pin.EditSession.IsEditingText);

            RaiseKeyDown(pin, Key.Escape);
            Assert.False(pin.EditSession.IsEditingText);
            Assert.True(pin.IsAnnotationEditMode);

            // 再次选中并触发 Esc 仅取消选中，不退出编辑
            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Select);
            Assert.True(pin.EditSession.TrySelectAnnotationAt(40, 40, new PixelRect(0, 0, 160, 100), 1.0));
            Assert.True(pin.EditSession.HasActiveAnnotation);

            RaiseKeyDown(pin, Key.Escape);
            Assert.False(pin.EditSession.HasActiveAnnotation);
            Assert.True(pin.IsAnnotationEditMode);

            // 无活跃动作时按 Esc -> 退出编辑模式但贴图保持打开
            RaiseKeyDown(pin, Key.Escape);
            Assert.False(pin.IsAnnotationEditMode);
            Assert.True(pin.IsVisible);
            Assert.Single(pin.CommittedAnnotations);
            AssertPixelRgb(pin.CurrentImage, 40, 40, AnnotationColor.Green.R, AnnotationColor.Green.G, AnnotationColor.Green.B);

            // 编辑态外旋转 90° -> 自动烘焙标注并清空矢量栈
            pin.Rotate90Clockwise();
            Assert.Empty(pin.CommittedAnnotations);
            Assert.Equal("已烘焙标注并顺时针旋转 90°", pin.StatusBadgeText);
            Assert.Equal(100, pin.SourceWidth);
            Assert.Equal(160, pin.SourceHeight);

            // 再加一条标注后水平翻转 -> 自动烘焙标注并提示
            Assert.True(pin.EnterAnnotationEditMode());
            pin.EditSession!.AddCommittedBatch([new RectangleAnnotation(new PixelRect(10, 10, 30, 30), AnnotationColor.Red, 2f, AnnotationShapeFillMode.Fill)]);
            pin.ExitAnnotationEditMode(commitPending: true);
            pin.FlipHorizontal();
            Assert.Empty(pin.CommittedAnnotations);
            Assert.Equal("已烘焙标注并水平翻转", pin.StatusBadgeText);

            // 回到普通态后再按 Esc 才关闭贴图
            RaiseKeyDown(pin, Key.Escape);
            Assert.False(pin.IsVisible);
        });
    }
}
