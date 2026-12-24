using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowTextStyleTests
{
    [Fact]
    public void PinWindow_TextStyleToolbar_AdjustsFreeSizeAndFontWithoutInterruptingInlineTextAndBakesOutput()
    {
        RunOnStaThread(dispatcher =>
        {
            _ = dispatcher;
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitorService = new(Primary100);
            AnnotationPreferences storedPrefs = new()
            {
                TextFontSize = 24f,
                TextFontFamily = "SimSun"
            };
            List<AnnotationPreferences> persistedPrefs = [];

            using PinWindowManager manager = new(
                monitorService,
                annotationPreferencesProvider: () => storedPrefs,
                annotationPreferencesChangedHandler: updated =>
                {
                    storedPrefs = updated;
                    persistedPrefs.Add(updated);
                });

            CapturedImage baseImg = CreateSolidImage(new PixelRect(120, 120, 360, 260), r: 24, g: 24, b: 28);
            PinWindow pin = manager.PinAtSelection(baseImg);

            // 1. 按 E 进入编辑模式，验证容器炭黑底色与初始偏好自动注入
            RaiseKeyDown(pin, Key.E);
            Assert.True(pin.IsAnnotationEditMode);
            PinAnnotationToolbarWindow toolbar = pin.AnnotationToolbarWindow!;
            SolidColorBrush bg = Assert.IsType<SolidColorBrush>(toolbar.Background);
            Assert.Equal(Color.FromRgb(0x11, 0x11, 0x14), bg.Color);

            // 2. 切文字工具隐藏 3 圆点、显示 TextStyleHost 并回显已存偏好；切图形恢复 3 圆点
            RaiseKeyDown(pin, Key.D6);
            Assert.False(toolbar.IsSizePresetHostVisible);
            Assert.True(toolbar.IsTextStyleHostVisible);
            Assert.Equal("24", toolbar.TextFontSizeDisplayText);
            Assert.Equal("SimSun", pin.EditSession!.CurrentTextFontFamily);

            RaiseKeyDown(pin, Key.D1);
            Assert.True(toolbar.IsSizePresetHostVisible);
            Assert.False(toolbar.IsTextStyleHostVisible);

            RaiseKeyDown(pin, Key.D6);
            Assert.False(toolbar.IsSizePresetHostVisible);
            Assert.True(toolbar.IsTextStyleHostVisible);

            // 3. 在贴图画布点落文字起草输入
            Point clickPt = ImagePixelToPinLogical(pin, 40, 40);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, clickPt);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, clickPt);
            Assert.True(pin.EditSession.IsEditingText);
            Assert.NotNull(pin.InlineTextBoxControl);
            pin.InlineTextBoxControl!.Text = "PinFontTest";

            // 4. 在 WS_EX_NOACTIVATE 工具条上连续调字号（+/滑块/芯片/滚轮）与切字体 -> 绝不中断内联输入或退出编辑态
            double pinDpiScale = VisualTreeHelper.GetDpi(pin).DpiScaleX;
            ClickButton(toolbar.FontSizeIncrementButtonControl); // 24 -> 26
            Assert.True(pin.IsAnnotationEditMode);
            Assert.True(pin.EditSession.IsEditingText);
            Assert.Equal("PinFontTest", pin.EditSession.ActiveTextDraft!.Text);
            Assert.Equal("26", toolbar.TextFontSizeDisplayText);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(26f, pinDpiScale), pin.EditSession.ActiveTextDraft.FontSize);

            ClickButton(toolbar.FontSizeValueButtonControl);
            Assert.True(toolbar.IsFontSizePopupOpen);
            toolbar.FontSizeSliderControl.Value = 35;
            Assert.Equal("35", toolbar.TextFontSizeDisplayText);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(35f, pinDpiScale), pin.EditSession.ActiveTextDraft.FontSize);
            Assert.True(pin.EditSession.IsEditingText);

            Button chip32 = toolbar.FontSizePresetButtons.First(b => (b.Tag as string) == "32");
            ClickButton(chip32);
            Assert.False(toolbar.IsFontSizePopupOpen);
            Assert.Equal("32", toolbar.TextFontSizeDisplayText);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(32f, pinDpiScale), pin.EditSession.ActiveTextDraft.FontSize);

            // 悬停字号区滚轮 +1px -> 33px
            RaiseWheel(toolbar.TextFontSizeStepperHostControl, delta: 120);
            Assert.Equal("33", toolbar.TextFontSizeDisplayText);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(33f, pinDpiScale), pin.EditSession.ActiveTextDraft.FontSize);

            // 贴图窗内编辑文字态 Ctrl + 滚轮优先调字号且不误改透明度
            double opacityBefore = pin.CurrentOpacity;
            pin.ModifiersResolverForTesting = () => ModifierKeys.Control;
            RaiseWheel(pin, delta: 120); // 33 -> 34
            pin.ModifiersResolverForTesting = null;
            Assert.Equal("34", toolbar.TextFontSizeDisplayText);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(34f, pinDpiScale), pin.EditSession.ActiveTextDraft.FontSize);
            Assert.Equal(opacityBefore, pin.CurrentOpacity, precision: 3);

            // 切换字体至 Consolas -> 实时反映到 InlineTextBox 与草稿，草稿不丢失
            pin.HandleToolbarSetTextFontFamily("Consolas");
            Assert.True(pin.EditSession.IsEditingText);
            Assert.Equal("Consolas", pin.EditSession.ActiveTextDraft.FontFamily);
            Assert.Contains("Consolas", pin.InlineTextBoxControl.FontFamily.Source, StringComparison.OrdinalIgnoreCase);

            // 5. 分层 Esc：先关弹层，绝不取消草稿也不退编辑态
            ClickButton(toolbar.FontSizeValueButtonControl);
            Assert.True(toolbar.IsFontSizePopupOpen);
            RaiseKeyDown(pin, Key.Escape);
            Assert.False(toolbar.IsFontSizePopupOpen);
            Assert.True(pin.IsAnnotationEditMode);
            Assert.True(pin.EditSession.IsEditingText);

            // 6. 提交文字并验证画布预览渲染与 SkiaSharp 烘焙输出 + 偏好持久化
            Assert.True(pin.EditSession.CommitTextEdit());
            TextAnnotation committed = Assert.IsType<TextAnnotation>(Assert.Single(pin.CommittedAnnotations));
            Assert.Equal("PinFontTest", committed.Text);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(34f, pinDpiScale), committed.FontSize);
            Assert.Equal("Consolas", committed.FontFamily);

            _ = RenderCanvasPixels(pin.AnnotationCanvasControl!, 360, 260);
            CapturedImage composite = pin.GetCompositeImageForOutput(commitPendingIfEditing: true);
            Assert.True(HasAnyDiffPixel(baseImg, composite), "Expected composite output to contain rendered text pixels.");

            Assert.NotEmpty(persistedPrefs);
            Assert.Equal(34f, storedPrefs.TextFontSize);
            Assert.Equal("Consolas", storedPrefs.TextFontFamily);

            // 7. 打开弹层后退出编辑态 -> 自动收起弹层并彻底释放工具条
            ClickButton(toolbar.TextFontFamilyButtonControl);
            Assert.True(toolbar.IsFontFamilyPopupOpen);
            pin.ExitAnnotationEditMode(commitPending: true);
            Assert.False(toolbar.IsFontFamilyPopupOpen);
            Assert.False(pin.IsAnnotationEditMode);
            Assert.Null(pin.AnnotationToolbarWindow);

            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(0, Win32UiaInterop.LiveComObjects);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void PinWindow_SliderDragCoalescesHistoryUndoAndPersistsPreferenceOnce()
    {
        RunOnStaThread(dispatcher =>
        {
            _ = dispatcher;
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitorService = new(Primary100);
            AnnotationPreferences storedPrefs = new()
            {
                TextFontSize = 24f,
                TextFontFamily = "Microsoft YaHei UI"
            };
            List<AnnotationPreferences> persistedPrefs = [];

            using PinWindowManager manager = new(
                monitorService,
                annotationPreferencesProvider: () => storedPrefs,
                annotationPreferencesChangedHandler: updated =>
                {
                    storedPrefs = updated;
                    persistedPrefs.Add(updated);
                });

            CapturedImage baseImg = CreateSolidImage(new PixelRect(120, 120, 360, 260), r: 24, g: 24, b: 28);
            PinWindow pin = manager.PinAtSelection(baseImg);

            RaiseKeyDown(pin, Key.E);
            PinAnnotationToolbarWindow toolbar = pin.AnnotationToolbarWindow!;
            double pinDpiScale = VisualTreeHelper.GetDpi(pin).DpiScaleX;

            // 提交一条历史文字
            RaiseKeyDown(pin, Key.D6);
            Point clickPt = ImagePixelToPinLogical(pin, 220, 190);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, clickPt);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, clickPt);
            pin.InlineTextBoxControl!.Text = "PinSliderHistory";
            Assert.True(pin.EditSession!.CommitTextEdit());

            TextAnnotation original = Assert.IsType<TextAnnotation>(Assert.Single(pin.CommittedAnnotations));
            PixelPoint originalAnchor = original.Anchor;
            float originalSize = original.FontSize;

            // 1. Select 选中历史文字 -> 连续拖动滑块多次变化 -> DragCompleted 后单次 Ctrl+Z 完整还原，0 次偏好写盘
            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Select);
            Assert.True(pin.EditSession.TrySelectAnnotationByIndex(0));
            persistedPrefs.Clear();

            ClickButton(toolbar.FontSizeValueButtonControl);
            Assert.True(toolbar.IsFontSizePopupOpen);

            RaiseSliderDragStarted(toolbar.FontSizeSliderControl);
            toolbar.FontSizeSliderControl.Value = 32;
            toolbar.FontSizeSliderControl.Value = 48;
            toolbar.FontSizeSliderControl.Value = 68;
            Assert.Empty(persistedPrefs);

            RaiseSliderDragCompleted(toolbar.FontSizeSliderControl);
            Assert.Empty(persistedPrefs);
            Assert.Equal("68", toolbar.TextFontSizeDisplayText);

            toolbar.CloseTextStylePopups();
            pin.HandleToolbarUndo();

            TextAnnotation restored = Assert.IsType<TextAnnotation>(Assert.Single(pin.CommittedAnnotations));
            Assert.Equal(originalSize, restored.FontSize);
            Assert.Equal(originalAnchor, restored.Anchor);
            Assert.Empty(persistedPrefs);

            // 2. 文字工具态连续拖动滑块多次变化 -> 拖拽期间 0 次写盘，DragCompleted 仅触发 1 次写盘
            RaiseKeyDown(pin, Key.D6);
            ClickButton(toolbar.FontSizeValueButtonControl);
            Assert.True(toolbar.IsFontSizePopupOpen);

            RaiseSliderDragStarted(toolbar.FontSizeSliderControl);
            toolbar.FontSizeSliderControl.Value = 30;
            toolbar.FontSizeSliderControl.Value = 42;
            toolbar.FontSizeSliderControl.Value = 58;
            Assert.Empty(persistedPrefs);

            RaiseSliderDragCompleted(toolbar.FontSizeSliderControl);
            Assert.Single(persistedPrefs);
            Assert.Equal(58f, persistedPrefs[0].TextFontSize);
            Assert.Equal(AnnotationStyleMetrics.GetPhysicalFontSize(58f, pinDpiScale), AnnotationStyleMetrics.GetPhysicalFontSize(pin.EditSession.CurrentTextLogicalFontSize, pinDpiScale));

            pin.ExitAnnotationEditMode(commitPending: true);
            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(0, Win32UiaInterop.LiveComObjects);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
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

    private static byte[] RenderCanvasPixels(FrameworkElement canvas, int width, int height)
    {
        canvas.Measure(new Size(width, height));
        canvas.Arrange(new Rect(0, 0, width, height));
        canvas.UpdateLayout();

        RenderTargetBitmap rtb = new(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(canvas);
        byte[] pixels = new byte[width * height * 4];
        rtb.CopyPixels(pixels, width * 4, 0);
        return pixels;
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

    private static bool HasAnyDiffPixel(CapturedImage left, CapturedImage right)
    {
        ReadOnlySpan<byte> a = left.GetPixelBytes();
        ReadOnlySpan<byte> b = right.GetPixelBytes();
        int len = Math.Min(a.Length, b.Length);
        for (int i = 0; i < len; i++)
        {
            if (a[i] != b[i])
            {
                return true;
            }
        }

        return false;
    }
}
