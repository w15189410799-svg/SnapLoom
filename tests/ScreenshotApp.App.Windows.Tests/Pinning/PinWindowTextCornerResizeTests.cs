using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Text;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowTextCornerResizeTests
{
    [Fact]
    public async Task PinWindow_FontPickerDirtyCheckAndRealItemClick_SelectsNonDefaultFontCleanly()
    {
        IReadOnlyList<SystemFontOption> catalog = await SystemFontCatalog.GetFontsAsync();
        Assert.NotEmpty(catalog);

        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitorService = new(Primary100);
            AnnotationPreferences storedPrefs = new();
            List<AnnotationPreferences> persistedPrefs = [];

            using PinWindowManager manager = new(
                monitorService,
                annotationPreferencesProvider: () => storedPrefs,
                annotationPreferencesChangedHandler: updated =>
                {
                    storedPrefs = updated;
                    persistedPrefs.Add(updated);
                });

            CapturedImage baseImg = CreateSolidImage(new PixelRect(120, 120, 480, 320), r: 24, g: 24, b: 28);
            PinWindow pin = manager.PinAtSelection(baseImg);

            RaiseKeyDown(pin, Key.E);
            PinAnnotationToolbarWindow toolbar = pin.AnnotationToolbarWindow!;
            RaiseKeyDown(pin, Key.D6);

            Point clickPt = ImagePixelToPinLogical(pin, 80, 80);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, clickPt);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, clickPt);
            Assert.True(pin.EditSession!.IsEditingText);

            // 打开字体弹层并验证 ItemsSource 在后续贴图鼠标移动刷新中不被无谓重建
            ClickButton(toolbar.TextFontFamilyButtonControl);
            Assert.True(toolbar.IsFontFamilyPopupOpen);
            toolbar.FontFamilyListBoxControl.UpdateLayout();

            IEnumerable? itemsSourceBefore = toolbar.FontFamilyListBoxControl.ItemsSource;
            Assert.NotNull(itemsSourceBefore);

            Point movePt = ImagePixelToPinLogical(pin, 160, 140);
            RaiseMouseMove(pin, movePt);
            Assert.Same(itemsSourceBefore, toolbar.FontFamilyListBoxControl.ItemsSource);

            FontPickerItemViewModel targetVm = toolbar.FontFamilyListBoxControl.Items
                .OfType<FontPickerItemViewModel>()
                .First(item => !string.Equals(item.FamilyKey, AnnotationStyleMetrics.DefaultTextFontFamily, StringComparison.OrdinalIgnoreCase));

            toolbar.FontFamilyListBoxControl.ScrollIntoView(targetVm);
            toolbar.FontFamilyListBoxControl.UpdateLayout();
            DependencyObject? container = toolbar.FontFamilyListBoxControl.ItemContainerGenerator.ContainerFromItem(targetVm);
            Assert.NotNull(container);
            Button? itemButton = FindFirstVisualDescendant<Button>(container!);
            Assert.NotNull(itemButton);

            ClickButton(itemButton!);

            Assert.False(toolbar.IsFontFamilyPopupOpen);
            Assert.Equal(targetVm.FamilyKey, pin.EditSession.CurrentTextFontFamily);
            Assert.Equal(targetVm.FamilyKey, pin.EditSession.ActiveTextDraft!.FontFamily);
            Assert.Equal(targetVm.DisplayName, toolbar.TextFontFamilyDisplayText);
            Assert.Contains(targetVm.FamilyKey, pin.InlineTextBoxControl!.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(persistedPrefs, p => string.Equals(p.TextFontFamily, targetVm.FamilyKey, StringComparison.OrdinalIgnoreCase));

            pin.ExitAnnotationEditMode(commitPending: true);
            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(0, Win32UiaInterop.LiveComObjects);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void PinWindow_TextCornerHandles_ShowDiagonalCursorsResizeProportionallySyncToolbarAndUndoInOneStep()
    {
        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitorService = new(Primary100);
            using PinWindowManager manager = new(monitorService);

            CapturedImage baseImg = CreateSolidImage(new PixelRect(120, 120, 520, 360), r: 24, g: 24, b: 28);
            PinWindow pin = manager.PinAtSelection(baseImg);

            RaiseKeyDown(pin, Key.E);
            PinAnnotationToolbarWindow toolbar = pin.AnnotationToolbarWindow!;
            double pinDpiScale = VisualTreeHelper.GetDpi(pin).DpiScaleX;
            double hitDpiScale = PinAnnotationMath.ComputeSelectHitDpiScale(pinDpiScale, pin.CurrentScale);

            // 创建并提交一条文字
            RaiseKeyDown(pin, Key.D6);
            Point textAnchorPt = ImagePixelToPinLogical(pin, 180, 140);
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, textAnchorPt);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, textAnchorPt);
            pin.InlineTextBoxControl!.Text = "PinCorner";
            Assert.True(pin.EditSession!.CommitTextEdit());

            TextAnnotation original = Assert.IsType<TextAnnotation>(Assert.Single(pin.CommittedAnnotations));
            PixelRect originalBounds = AnnotationTextMetrics.MeasureTextBounds(original);

            pin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Select);
            Assert.True(pin.EditSession.TrySelectAnnotationByIndex(0));

            (AnnotationEditHandle Handle, PixelPoint Position)[] corners =
                AnnotationEditMath.GetTextCornerHandlePoints(original, hitDpiScale);
            PixelPoint tl = corners.First(c => c.Handle == AnnotationEditHandle.TopLeft).Position;
            PixelPoint tr = corners.First(c => c.Handle == AnnotationEditHandle.TopRight).Position;
            PixelPoint br = corners.First(c => c.Handle == AnnotationEditHandle.BottomRight).Position;
            PixelPoint bl = corners.First(c => c.Handle == AnnotationEditHandle.BottomLeft).Position;

            // 悬停四角切斜向光标
            RaiseMouseMove(pin, ImagePixelToPinLogical(pin, tl.X, tl.Y));
            Assert.Equal(Cursors.SizeNWSE, pin.Cursor);
            RaiseMouseMove(pin, ImagePixelToPinLogical(pin, tr.X, tr.Y));
            Assert.Equal(Cursors.SizeNESW, pin.Cursor);
            RaiseMouseMove(pin, ImagePixelToPinLogical(pin, bl.X, bl.Y));
            Assert.Equal(Cursors.SizeNESW, pin.Cursor);
            RaiseMouseMove(pin, ImagePixelToPinLogical(pin, br.X, br.Y));
            Assert.Equal(Cursors.SizeNWSE, pin.Cursor);

            // 拖动右下角多步放大，工具条字号实时跟随，左上角对角锚定不漂移
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, ImagePixelToPinLogical(pin, br.X, br.Y));
            Assert.True(pin.EditSession.IsDraggingActiveHandle);
            Assert.Equal(AnnotationEditHandle.BottomRight, pin.EditSession.ActiveEditHandle);

            RaiseMouseMove(pin, ImagePixelToPinLogical(pin, br.X + 40, br.Y + 20));
            int midDisplayedSize = int.Parse(toolbar.TextFontSizeDisplayText, CultureInfo.InvariantCulture);
            Assert.True(midDisplayedSize > 20, $"Expected toolbar font size > 20 during drag, got {midDisplayedSize}.");

            RaiseMouseMove(pin, ImagePixelToPinLogical(pin, br.X + 100, br.Y + 50));
            int finalDisplayedSize = int.Parse(toolbar.TextFontSizeDisplayText, CultureInfo.InvariantCulture);
            Assert.True(finalDisplayedSize > midDisplayedSize);

            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, ImagePixelToPinLogical(pin, br.X + 100, br.Y + 50));
            TextAnnotation resized = Assert.IsType<TextAnnotation>(Assert.Single(pin.CommittedAnnotations));
            Assert.True(resized.FontSize > original.FontSize);
            PixelRect resizedBounds = AnnotationTextMetrics.MeasureTextBounds(resized);
            Assert.Equal(originalBounds.Left, resizedBounds.Left);
            Assert.Equal(originalBounds.Top, resizedBounds.Top);

            // 单次 Undo 一步完整还原字号与原始锚点
            pin.HandleToolbarUndo();
            TextAnnotation restored = Assert.IsType<TextAnnotation>(Assert.Single(pin.CommittedAnnotations));
            Assert.Equal(original.FontSize, restored.FontSize);
            Assert.Equal(original.Anchor, restored.Anchor);
            Assert.Equal("20", toolbar.TextFontSizeDisplayText);

            pin.ExitAnnotationEditMode(commitPending: true);
            pin.Close();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(0, Win32UiaInterop.LiveComObjects);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void PinAnnotationCanvas_HighDpiZoomedIn_TextCornerRenderFrameMatchesHitTestExactly()
    {
        RunOnStaThread(_ =>
        {
            const double monitorDpiScale = 2.0; // 200% DPI
            const double pinZoomScale = 3.0;    // 3.0x 放大贴图
            CapturedImage baseImg = CreateSolidImage(new PixelRect(0, 0, 400, 300), r: 24, g: 24, b: 28);
            System.Windows.Media.Imaging.WriteableBitmap bmp = new(400, 300, 192, 192, PixelFormats.Bgra32, null);
            AnnotationSessionState session = new();

            double contentLogicalW = baseImg.Width * pinZoomScale / monitorDpiScale;
            double contentLogicalH = baseImg.Height * pinZoomScale / monitorDpiScale;

            PinAnnotationCanvasElement canvas = new();
            canvas.BindState(baseImg, bmp, session, contentLogicalW, contentLogicalH, monitorDpiScale, BitmapScalingMode.NearestNeighbor);

            double expectedHitDpiScale = PinAnnotationMath.ComputeSelectHitDpiScale(monitorDpiScale, pinZoomScale);
            double renderedHitDpiScale = canvas.ComputeTextHitDpiScale();
            Assert.Equal(expectedHitDpiScale, renderedHitDpiScale, precision: 6);

            TextAnnotation text = new(
                new PixelPoint(120, 100),
                "HighDpiZoom",
                AnnotationColor.Red,
                AnnotationStyleMetrics.GetPhysicalFontSize(20f, monitorDpiScale),
                "Microsoft YaHei UI");

            PixelRect renderedFrame = AnnotationEditMath.GetTextFrameBounds(text, renderedHitDpiScale);
            PixelRect hitFrame = AnnotationEditMath.GetTextFrameBounds(text, expectedHitDpiScale);
            Assert.Equal(hitFrame, renderedFrame);

            (AnnotationEditHandle Handle, PixelPoint Position)[] renderedCorners =
                AnnotationEditMath.GetTextCornerHandlePoints(renderedFrame);
            foreach ((AnnotationEditHandle expectedHandle, PixelPoint pos) in renderedCorners)
            {
                Assert.Equal(expectedHandle, AnnotationEditMath.HitTest(text, pos.X, pos.Y, expectedHitDpiScale));
            }
        });
    }

    private static void RaiseMouseMove(PinWindow pin, Point pos)
    {
        RaiseMouse(pin, UIElement.MouseMoveEvent, pos);
    }

    private static void ClickButton(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static T? FindFirstVisualDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched)
            {
                return matched;
            }

            T? nested = FindFirstVisualDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
