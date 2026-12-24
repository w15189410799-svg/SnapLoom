using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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

public sealed class TextStyleOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo Secondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(960, 0, 960, 600),
        new PixelRect(960, 0, 960, 560),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void Overlay_TextToolShowsTextStyleHost_SupportsFreeSizeFontWheelLayeredEscapeAndCleanup()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            List<AnnotationPreferences> emitted = [];

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.PreferencesChanged += emitted.Add;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 建立选区 (90, 90, 500x360)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(589, 449);
            coordinator.HandleLeftButtonUp(589, 449);

            // 1. 切到文字工具：隐藏 3 圆点 SizePresetHost、显示 TextStyleHost；切回矩形恢复 SizePresetHost
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsTextStyleHostVisible);
            Assert.Equal("20", overlay.TextFontSizeDisplayText);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.False(overlay.IsTextStyleHostVisible);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsTextStyleHostVisible);

            // 2. 起草文字，验证 + / - / 预设芯片 / 滑块 / 滚轮 / Ctrl+滚轮 与字体切换实时同步到 InlineTextBox 且保持焦点
            coordinator.HandleLeftButtonDown(180, 180);
            Assert.True(overlay.IsInlineTextEditorVisible);
            Assert.True(overlay.IsInlineTextEditorFocused);

            ClickButton(overlay.FontSizeIncrementButtonControl); // 20 -> 22
            Assert.Equal("22", overlay.TextFontSizeDisplayText);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(22f, 1.5), coordinator.ActiveAnnotations.ActiveTextDraft!.FontSize);
            Assert.Equal(22.0, overlay.InlineTextBoxControl.FontSize, precision: 2);
            Assert.True(overlay.IsInlineTextEditorFocused);

            ClickButton(overlay.FontSizeDecrementButtonControl); // 22 -> 20
            Assert.Equal("20", overlay.TextFontSizeDisplayText);

            // 打开字号弹层，拖动滑块至 37px（任意整数）并验证芯片点击
            ClickButton(overlay.FontSizeValueButtonControl);
            Assert.True(overlay.IsFontSizePopupOpen);
            overlay.FontSizeSliderControl.Value = 37;
            Assert.Equal("37", overlay.TextFontSizeDisplayText);
            Assert.Equal(37.0, overlay.InlineTextBoxControl.FontSize, precision: 2);

            Button chip48 = overlay.FontSizePresetButtons.First(b => (b.Tag as string) == "48");
            ClickButton(chip48);
            Assert.False(overlay.IsFontSizePopupOpen);
            Assert.Equal("48", overlay.TextFontSizeDisplayText);
            Assert.Equal(48.0, overlay.InlineTextBoxControl.FontSize, precision: 2);

            // 字号控制区悬停滚轮 ±1px 精细步进
            RaiseWheel(overlay.TextFontSizeStepperHostControl, delta: 120);
            Assert.Equal("49", overlay.TextFontSizeDisplayText);
            Assert.Equal(49.0, overlay.InlineTextBoxControl.FontSize, precision: 2);

            // 字号输入框自由键入整数并回车应用
            ClickButton(overlay.FontSizeValueButtonControl);
            Assert.True(overlay.IsFontSizePopupOpen);
            overlay.FontSizeInputTextBoxControl.Text = "56";
            RaiseKeyDownOnElement(overlay.FontSizeInputTextBoxControl, Key.Enter);
            Assert.False(overlay.IsFontSizePopupOpen);
            Assert.Equal("56", overlay.TextFontSizeDisplayText);
            Assert.Equal(56.0, overlay.InlineTextBoxControl.FontSize, precision: 2);

            // Overlay 内 Ctrl + 滚轮 ±1px 精细步进
            overlay.ModifiersResolverForTesting = () => ModifierKeys.Control;
            RaiseWheel(overlay, delta: -120); // 56 -> 55
            overlay.ModifiersResolverForTesting = null;
            Assert.Equal("55", overlay.TextFontSizeDisplayText);

            // 切换本机字体 -> 实时同步 InlineTextBox.FontFamily 与状态机
            coordinator.HandleSetTextFontFamily("Consolas");
            Assert.Equal("Consolas", coordinator.ActiveAnnotations.ActiveTextDraft.FontFamily);
            Assert.Contains("Consolas", overlay.InlineTextBoxControl.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Consolas", overlay.TextFontFamilyDisplayText);

            // 3. 分层 Esc：打开字号弹层后按 Esc 仅关闭弹层，绝不取消文字草稿，更不退出截屏会话
            ClickButton(overlay.FontSizeValueButtonControl);
            Assert.True(overlay.IsFontSizePopupOpen);
            RaiseOverlayEscape(overlay);
            Assert.False(overlay.IsFontSizePopupOpen);
            Assert.True(coordinator.IsSessionActive);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);

            // 4. 打开字体弹层后取消会话/隐藏窗口 -> 自动关闭弹层无桌面残留
            ClickButton(overlay.TextFontFamilyButtonControl);
            Assert.True(overlay.IsFontFamilyPopupOpen);
            coordinator.CancelSession();
            Assert.False(overlay.IsFontFamilyPopupOpen);
            Assert.False(overlay.IsFontSizePopupOpen);

            // 验证偏好已发出并记录自由字号与字体
            Assert.NotEmpty(emitted);
            Assert.Equal(55f, coordinator.CurrentAnnotationPreferences.TextFontSize);
            Assert.Equal("Consolas", coordinator.CurrentAnnotationPreferences.TextFontFamily);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void Overlay_SliderDragCoalescesUndoAndPersistsOnce_InputEnterNoReentryAndCrossScreenEscapeClosesPopup()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            List<AnnotationPreferences> emitted = [];

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.PreferencesChanged += emitted.Add;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 建立选区并提交一条历史文字（靠近右下角用于验证锚点回弹/还原）
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(490, 350);
            coordinator.HandleLeftButtonUp(490, 350);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            coordinator.HandleLeftButtonDown(380, 290);
            coordinator.HandleUpdateTextDraft("HistoryText");
            coordinator.HandleCommitTextEdit();

            TextAnnotation original = Assert.IsType<TextAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));
            PixelPoint originalAnchor = original.Anchor;
            float originalPhysicalSize = original.FontSize;

            // 1. Select 选中历史文字 -> 拖动滑块多次变化：不抢焦关弹层、不触发偏好写盘、单次 Ctrl+Z 完整还原
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
            Assert.True(coordinator.ActiveAnnotations.TrySelectAnnotationByIndex(0));
            emitted.Clear();

            ClickButton(overlay.FontSizeValueButtonControl);
            Assert.True(overlay.IsFontSizePopupOpen);

            RaiseSliderDragStarted(overlay.FontSizeSliderControl);
            overlay.FontSizeSliderControl.Value = 30;
            overlay.FontSizeSliderControl.Value = 48;
            overlay.FontSizeSliderControl.Value = 72;
            Assert.True(overlay.IsFontSizePopupOpen);
            Assert.Empty(emitted);

            RaiseSliderDragCompleted(overlay.FontSizeSliderControl);
            Assert.True(overlay.IsFontSizePopupOpen);
            Assert.Empty(emitted);
            Assert.Equal("72", overlay.TextFontSizeDisplayText);

            overlay.CloseTextStylePopups();
            coordinator.HandleUndoAnnotation();

            TextAnnotation restored = Assert.IsType<TextAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));
            Assert.Equal(originalPhysicalSize, restored.FontSize);
            Assert.Equal(originalAnchor, restored.Anchor);
            Assert.Empty(emitted);

            // 2. 起草文字态连续拖滑块：拖拽期间零写盘且弹层保持打开，DragCompleted 仅触发 1 次偏好回调
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            coordinator.HandleLeftButtonDown(140, 140);
            Assert.True(overlay.IsInlineTextEditorVisible);
            emitted.Clear();

            ClickButton(overlay.FontSizeValueButtonControl);
            Assert.True(overlay.IsFontSizePopupOpen);

            RaiseSliderDragStarted(overlay.FontSizeSliderControl);
            overlay.FontSizeSliderControl.Value = 26;
            overlay.FontSizeSliderControl.Value = 38;
            overlay.FontSizeSliderControl.Value = 54;
            Assert.True(overlay.IsFontSizePopupOpen);
            Assert.Empty(emitted);

            RaiseSliderDragCompleted(overlay.FontSizeSliderControl);
            Assert.Single(emitted);
            Assert.Equal(54f, emitted[0].TextFontSize);

            // 3. 字号输入框按 Enter：仅提交 1 次（无 LostKeyboardFocus 重入），关闭弹层并归还焦点
            emitted.Clear();
            overlay.FontSizeInputTextBoxControl.Focus();
            overlay.FontSizeInputTextBoxControl.Text = "44";
            RaiseKeyDownOnElement(overlay.FontSizeInputTextBoxControl, Key.Enter);
            Assert.False(overlay.IsFontSizePopupOpen);
            Assert.Equal("44", overlay.TextFontSizeDisplayText);
            Assert.Single(emitted);
            Assert.Equal(44f, emitted[0].TextFontSize);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });

        // 4. 多屏跨屏选区：屏 B 打开字号弹层时，在屏 A 的内联文字输入框按 Esc 先关闭屏 B 弹层，不取消文字草稿
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService dualMonitors = new(Primary150, Secondary100);
            SimpleCaptureService capture = new();
            using OverlayCoordinator coordinator = new(
                dualMonitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(2, coordinator.OverlayWindows.Count);

            // 跨屏选区 (400, 100) -> (1500, 460)
            coordinator.HandleLeftButtonDown(400, 100);
            coordinator.HandlePointerMove(1500, 460);
            coordinator.HandleLeftButtonUp(1500, 460);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            coordinator.HandleLeftButtonDown(480, 180);
            coordinator.HandleUpdateTextDraft("CrossScreenDraft");
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);

            OverlayWindow textOverlay = coordinator.OverlayWindows.First(w => w.IsInlineTextEditorVisible);
            OverlayWindow otherOverlay = coordinator.OverlayWindows.First(w => !ReferenceEquals(w, textOverlay));

            ClickButton(otherOverlay.FontSizeValueButtonControl);
            Assert.True(otherOverlay.IsFontSizePopupOpen);
            Assert.False(textOverlay.IsFontSizePopupOpen);

            RaiseKeyDownOnElement(textOverlay.InlineTextBoxControl, Key.Escape);
            Assert.False(otherOverlay.IsFontSizePopupOpen);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.Equal("CrossScreenDraft", coordinator.ActiveAnnotations.ActiveTextDraft!.Text);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    private static void RaiseSliderDragStarted(Slider slider)
    {
        slider.RaiseEvent(new DragStartedEventArgs(0, 0)
        {
            RoutedEvent = Thumb.DragStartedEvent,
            Source = slider
        });
    }

    private static void RaiseSliderDragCompleted(Slider slider)
    {
        slider.RaiseEvent(new DragCompletedEventArgs(0, 0, canceled: false)
        {
            RoutedEvent = Thumb.DragCompletedEvent,
            Source = slider
        });
    }

    private static void ClickButton(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static void RaiseWheel(UIElement target, int delta)
    {
        MouseWheelEventArgs args = new(Mouse.PrimaryDevice, Environment.TickCount, delta)
        {
            RoutedEvent = UIElement.PreviewMouseWheelEvent,
            Source = target
        };
        target.RaiseEvent(args);
    }

    private static void RaiseOverlayEscape(OverlayWindow overlay)
    {
        RaiseKeyDownOnElement(overlay, Key.Escape);
    }

    private static void RaiseKeyDownOnElement(UIElement target, Key key)
    {
        PresentationSource? source = PresentationSource.FromVisual(target);
        if (source is null && target is FrameworkElement fe)
        {
            source = PresentationSource.FromVisual(Window.GetWindow(fe));
        }

        KeyEventArgs args = new(Keyboard.PrimaryDevice, source!, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent,
            Source = target
        };
        target.RaiseEvent(args);
    }

    private sealed class SimpleCaptureService : IScreenCaptureService
    {
        public int LiveFrames { get; private set; }

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            LiveFrames++;
            return new FakeFrame(physicalRegion, () => LiveFrames--);
        }

        private sealed class FakeFrame(PixelRect bounds, Action onDispose) : ICapturedFrame
        {
            private readonly byte[] _pixels = new byte[bounds.Width * bounds.Height * 4];
            private int _disposed;

            public PixelRect Bounds => bounds;

            public int Width => bounds.Width;

            public int Height => bounds.Height;

            public int Stride => bounds.Width * 4;

            public ReadOnlySpan<byte> GetPixelBytes() => _pixels;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    onDispose();
                }
            }
        }
    }
}
