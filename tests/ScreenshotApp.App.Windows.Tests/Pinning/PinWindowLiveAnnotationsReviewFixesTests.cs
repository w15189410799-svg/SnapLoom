using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowLiveAnnotationsReviewFixesTests
{
    [Fact]
    public void PinWindow_EditModeZoom40Percent250PercentAndReset100_KeepsCanvasInlineTextAndHitTestAligned()
    {
        RunOnStaThread(dispatcher =>
        {
            using PinWindowManager manager = new(new FakeMonitorService(Primary100));
            RectangleAnnotation initialRect = new(new PixelRect(40, 30, 80, 50), AnnotationColor.Red, 4f, AnnotationShapeFillMode.Fill);
            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 200, 140), 20, 40, 80), [initialRect]);
            pin.CaptureMouseOverrideForTesting = () => true;
            pin.ReleaseMouseCaptureOverrideForTesting = () => { };

            Assert.True(pin.EnterAnnotationEditMode());
            FlushDispatcher(dispatcher);

            PinAnnotationCanvasElement canvas = pin.AnnotationCanvasControl!;
            double scale100X = canvas.DisplayScaleX;
            double scale100Y = canvas.DisplayScaleY;

            // 开启内联文字框并校验缩放前位置/字号
            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Text);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, ImagePixelToPinLogical(pin, 100, 70));
            Assert.True(pin.EditSession!.IsEditingText);
            double font100 = pin.InlineTextBoxControl!.FontSize;
            double left100 = Canvas.GetLeft(pin.InlineTextBorderControl!);

            // 1. 缩放至 40%（-6 格）：同步立即更新且异步布局完成后仍精确对齐 0.4x
            int anchorX = pin.CurrentPhysicalBounds.Left + (pin.CurrentPhysicalBounds.Width / 2);
            int anchorY = pin.CurrentPhysicalBounds.Top + (pin.CurrentPhysicalBounds.Height / 2);
            pin.ApplyWheelZoom(-6, anchorX, anchorY);
            Assert.Equal(0.4, pin.CurrentScale, precision: 2);
            Assert.InRange(canvas.DisplayScaleX / scale100X, 0.36, 0.44);
            Assert.InRange(pin.InlineTextBoxControl.FontSize / font100, 0.36, 0.44);
            Assert.True(Canvas.GetLeft(pin.InlineTextBorderControl!) < left100 * 0.55);

            FlushDispatcher(dispatcher);
            Assert.InRange(canvas.DisplayScaleX / scale100X, 0.36, 0.44);
            Assert.InRange(canvas.DisplayScaleY / scale100Y, 0.36, 0.44);

            // 40% 缩放下切回 Select 工具，点击历史矩形中心应精确命中选中
            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Select);
            Point hitAt40 = ImagePixelToPinLogical(pin, 80, 55);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, hitAt40);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, hitAt40);
            Assert.True(pin.EditSession.HasActiveAnnotation);
            Assert.Equal(0, pin.EditSession.ActiveAnnotationIndex);

            // 2. 放大至 250%（先跨过 100% 吸附点再 +15 格）：画布比例与文字框同步放大且布局后精确对齐 2.5x
            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Text);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, ImagePixelToPinLogical(pin, 100, 70));
            pin.ApplyWheelZoom(+6, anchorX, anchorY);
            pin.ApplyWheelZoom(+15, anchorX, anchorY);
            Assert.Equal(2.5, pin.CurrentScale, precision: 2);
            Assert.InRange(canvas.DisplayScaleX / scale100X, 2.35, 2.65);
            Assert.InRange(pin.InlineTextBoxControl.FontSize / font100, 2.35, 2.65);
            FlushDispatcher(dispatcher);
            Assert.InRange(canvas.DisplayScaleX / scale100X, 2.35, 2.65);

            // 3. Ctrl+0 恢复 100%：比例与文字框精确回归 1.0x
            pin.ResetToOriginalScale();
            Assert.Equal(1.0, pin.CurrentScale, precision: 2);
            Assert.InRange(canvas.DisplayScaleX / scale100X, 0.95, 1.05);
            FlushDispatcher(dispatcher);
            Assert.InRange(canvas.DisplayScaleX / scale100X, 0.95, 1.05);
            Assert.InRange(pin.InlineTextBoxControl.FontSize / font100, 0.95, 1.05);

            pin.Close();
        });
    }

    [Fact]
    public void PinWindow_EditModeToolbar_BindsOwnerPreservesNoActivateAndSurvivesExternalCloseWithoutGhost()
    {
        RunOnStaThread(_ =>
        {
            using PinWindowManager manager = new(new FakeMonitorService(Primary100));
            // 模拟贴近工作区全高的滚动长截图，工具条将内缩叠放在贴图内部
            PinWindow tallPin = manager.PinFitted(CreateSolidImage(new PixelRect(100, 10, 320, 1600), 30, 60, 90));

            Assert.True(tallPin.EnterAnnotationEditMode());
            PinAnnotationToolbarWindow toolbar = tallPin.AnnotationToolbarWindow!;
            Assert.NotNull(toolbar);
            Assert.Same(tallPin, toolbar.Owner);
            Assert.True(toolbar.IsVisible);
            Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(toolbar.WindowHandle));

            // 再次激活贴图后，工具条仍与贴图绑定 Owner 且保持可见、不破坏 WS_EX_NOACTIVATE
            tallPin.Activate();
            Assert.Same(tallPin, toolbar.Owner);
            Assert.True(toolbar.IsVisible);
            Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(toolbar.WindowHandle));

            // 在编辑中写入一条标注后，直接外部关闭工具条（模拟 Alt+F4 / WM_CLOSE）
            tallPin.EditSession!.AddCommittedBatch([new RectangleAnnotation(new PixelRect(10, 10, 40, 30), AnnotationColor.Amber, 3f)]);
            toolbar.Close();

            // 工具条必须彻底关闭销毁（绝无幽灵滞留），贴图优雅退出编辑态且保留已提交标注
            Assert.False(toolbar.IsVisible);
            Assert.Equal(nint.Zero, toolbar.WindowHandle);
            Assert.False(tallPin.IsAnnotationEditMode);
            Assert.Null(tallPin.AnnotationToolbarWindow);
            Assert.True(tallPin.IsVisible);
            Assert.Single(tallPin.CommittedAnnotations);

            tallPin.Close();
        });
    }

    [Fact]
    public void PinWindow_ExitEditModeDuringInFlightSmartRedaction_CancelsAndClearsScanningBadge()
    {
        RunOnStaThread(dispatcher =>
        {
            bool cancelObserved = false;
            TaskCompletionSource<OcrRecognitionResult> pendingTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

            FakeOcrService fakeOcr = new((_, token) =>
            {
                token.Register(() =>
                {
                    cancelObserved = true;
                    pendingTcs.TrySetCanceled(token);
                });
                return pendingTcs.Task;
            });

            using PinWindowManager manager = new(
                new FakeMonitorService(Primary100),
                ocrService: fakeOcr,
                privacyPreferencesProvider: () => new PrivacyPreferences());

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(140, 140, 220, 120), 40, 60, 80));
            Assert.True(pin.EnterAnnotationEditMode());

            Task inFlight = pin.SmartRedactAsync();
            Assert.True(pin.IsSmartRedacting);
            Assert.True(pin.IsStatusBadgeVisible);
            Assert.Equal(SensitiveRedactionSummaryFormatter.ScanningSensitiveMessage, pin.StatusBadgeText);

            // 扫描未结束时按 E 退出编辑模式：必须立即取消扫描并清除永久“正在本地扫描敏感信息...”徽章
            RaiseKeyDown(pin, Key.E);
            FlushUntil(dispatcher, () => inFlight.IsCompleted);

            Assert.True(cancelObserved);
            Assert.False(pin.IsAnnotationEditMode);
            Assert.False(pin.IsSmartRedacting);
            Assert.False(pin.IsStatusBadgeVisible);

            pin.Close();
        });
    }

    private static void FlushDispatcher(Dispatcher dispatcher)
    {
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
