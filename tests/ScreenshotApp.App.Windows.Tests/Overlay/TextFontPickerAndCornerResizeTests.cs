using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Text;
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

public sealed class TextFontPickerAndCornerResizeTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1200, 800),
        new PixelRect(0, 0, 1200, 760),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public async Task Overlay_FontPicker_SuppressesMouseMoveRebuildAndSelectsNonDefaultFontViaRealItemButton()
    {
        IReadOnlyList<SystemFontOption> catalog = await SystemFontCatalog.GetFontsAsync();
        Assert.NotEmpty(catalog);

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

            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(900, 620);
            coordinator.HandleLeftButtonUp(900, 620);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            coordinator.HandleLeftButtonDown(240, 220);
            Assert.True(overlay.IsInlineTextEditorVisible);

            // 1. 打开字体下拉弹层
            ClickButton(overlay.TextFontFamilyButtonControl);
            Assert.True(overlay.IsFontFamilyPopupOpen);
            overlay.FontFamilyListBoxControl.UpdateLayout();

            IEnumerable? itemsSourceBefore = overlay.FontFamilyListBoxControl.ItemsSource;
            Assert.NotNull(itemsSourceBefore);

            // 2. 在弹层列表上派发真实 MouseMove + 触发底层指针移动刷新：
            // MouseMove 必须被弹层拦截，且 ItemsSource 引用保持不变（禁止重建按钮导致 Click 哑火）
            MouseEventArgs moveInPopup = new(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = UIElement.MouseMoveEvent,
                Source = overlay.FontFamilyListBoxControl
            };
            overlay.FontFamilyListBoxControl.RaiseEvent(moveInPopup);
            Assert.True(moveInPopup.Handled, "Expected MouseMove inside FontFamilyPopup to be handled before reaching OverlayWindow.");

            coordinator.HandlePointerMove(360, 320);
            Assert.Same(itemsSourceBefore, overlay.FontFamilyListBoxControl.ItemsSource);

            // 3. 在真实 ListBox 可视化树中定位非默认字体行的 Button 并触发 Click
            FontPickerItemViewModel targetVm = overlay.FontFamilyListBoxControl.Items
                .OfType<FontPickerItemViewModel>()
                .First(item => !string.Equals(item.FamilyKey, AnnotationStyleMetrics.DefaultTextFontFamily, StringComparison.OrdinalIgnoreCase));

            overlay.FontFamilyListBoxControl.ScrollIntoView(targetVm);
            overlay.FontFamilyListBoxControl.UpdateLayout();
            DependencyObject? container = overlay.FontFamilyListBoxControl.ItemContainerGenerator.ContainerFromItem(targetVm);
            Assert.NotNull(container);
            Button? itemButton = FindFirstVisualDescendant<Button>(container!);
            Assert.NotNull(itemButton);

            ClickButton(itemButton!);

            Assert.False(overlay.IsFontFamilyPopupOpen);
            Assert.Equal(targetVm.FamilyKey, coordinator.ActiveAnnotations.CurrentTextFontFamily);
            Assert.Equal(targetVm.FamilyKey, coordinator.ActiveAnnotations.ActiveTextDraft!.FontFamily);
            Assert.Equal(targetVm.DisplayName, overlay.TextFontFamilyDisplayText);
            Assert.Contains(targetVm.FamilyKey, overlay.InlineTextBoxControl.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(emitted, p => string.Equals(p.TextFontFamily, targetVm.FamilyKey, StringComparison.OrdinalIgnoreCase));

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void Overlay_TextCornerHandles_ShowDiagonalCursorsResizeProportionallySyncToolbarAndUndoInOneStep()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(1000, 680);
            coordinator.HandleLeftButtonUp(1000, 680);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            coordinator.HandleLeftButtonDown(320, 260);
            coordinator.HandleUpdateTextDraft("CornerOverlay");
            coordinator.HandleCommitTextEdit();

            TextAnnotation original = Assert.IsType<TextAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));
            PixelRect originalBounds = AnnotationTextMetrics.MeasureTextBounds(original);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
            Assert.True(coordinator.ActiveAnnotations.TrySelectAnnotationByIndex(0));

            (AnnotationEditHandle Handle, PixelPoint Position)[] corners =
                AnnotationEditMath.GetTextCornerHandlePoints(original, Primary150.ScaleX);
            PixelPoint tl = corners.First(c => c.Handle == AnnotationEditHandle.TopLeft).Position;
            PixelPoint tr = corners.First(c => c.Handle == AnnotationEditHandle.TopRight).Position;
            PixelPoint br = corners.First(c => c.Handle == AnnotationEditHandle.BottomRight).Position;
            PixelPoint bl = corners.First(c => c.Handle == AnnotationEditHandle.BottomLeft).Position;

            // 悬停四角切斜向光标
            coordinator.HandlePointerMove(tl.X, tl.Y);
            Assert.Equal(Cursors.SizeNWSE, overlay.Cursor);
            coordinator.HandlePointerMove(br.X, br.Y);
            Assert.Equal(Cursors.SizeNWSE, overlay.Cursor);
            coordinator.HandlePointerMove(tr.X, tr.Y);
            Assert.Equal(Cursors.SizeNESW, overlay.Cursor);
            coordinator.HandlePointerMove(bl.X, bl.Y);
            Assert.Equal(Cursors.SizeNESW, overlay.Cursor);

            // 拖动右下角多步放大：左上对角固定、工具条字号实时跟随
            coordinator.HandleLeftButtonDown(br.X, br.Y);
            Assert.True(coordinator.ActiveAnnotations.IsDraggingActiveHandle);
            Assert.Equal(AnnotationEditHandle.BottomRight, coordinator.ActiveAnnotations.ActiveEditHandle);

            coordinator.HandlePointerMove(br.X + 40, br.Y + 20);
            int midDisplayedSize = int.Parse(overlay.TextFontSizeDisplayText, CultureInfo.InvariantCulture);
            Assert.True(midDisplayedSize > 20, $"Expected toolbar font size to grow during drag, got {midDisplayedSize}.");

            coordinator.HandlePointerMove(br.X + 120, br.Y + 60);
            int finalDisplayedSize = int.Parse(overlay.TextFontSizeDisplayText, CultureInfo.InvariantCulture);
            Assert.True(finalDisplayedSize > midDisplayedSize);

            coordinator.HandleLeftButtonUp(br.X + 120, br.Y + 60);
            TextAnnotation resized = Assert.IsType<TextAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));
            Assert.True(resized.FontSize > original.FontSize);
            PixelRect resizedBounds = AnnotationTextMetrics.MeasureTextBounds(resized);
            Assert.Equal(originalBounds.Left, resizedBounds.Left);
            Assert.Equal(originalBounds.Top, resizedBounds.Top);

            // 单次 Ctrl+Z 一步完整还原字号与锚点
            coordinator.HandleUndoAnnotation();
            TextAnnotation restored = Assert.IsType<TextAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));
            Assert.Equal(original.FontSize, restored.FontSize);
            Assert.Equal(original.Anchor, restored.Anchor);
            Assert.Equal("20", overlay.TextFontSizeDisplayText);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void Overlay_HoverAutoRedactionThenEnterActionToolbar_ClearsHoverAndSuppressesMouseMove()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                new EmptyWindowDetector(),
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(900, 620);
            coordinator.HandleLeftButtonUp(900, 620);

            PixelRect redactRect = new(240, 260, 160, 48);
            Assert.Equal(1, coordinator.ActiveAnnotations.AddCommittedBatch(
            [
                new MosaicRectAnnotation(redactRect, BlockSize: 12, IsAutoRedacted: true, AutoRedactionLabel: "手机号")
            ]));

            // 1. 悬停在自动脱敏块上 -> 命中悬停索引 0
            coordinator.HandlePointerMove(300, 280);
            Assert.Equal(0, coordinator.HoveredAutoRedactedIndex);
            Assert.True(coordinator.IsHoveringRemovableAutoRedaction);

            // 2. 光标直接移入 ActionToolbar -> MouseEnter 立即清空自动脱敏悬停，MouseMove 被工具栏拦截不冗余重绘
            MouseEventArgs enterToolbar = new(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = UIElement.MouseEnterEvent,
                Source = overlay.ActionToolbarControl
            };
            overlay.ActionToolbarControl.RaiseEvent(enterToolbar);
            Assert.Equal(-1, coordinator.HoveredAutoRedactedIndex);
            Assert.False(coordinator.IsHoveringRemovableAutoRedaction);

            MouseEventArgs moveInToolbar = new(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = UIElement.MouseMoveEvent,
                Source = overlay.ActionToolbarControl
            };
            overlay.ActionToolbarControl.RaiseEvent(moveInToolbar);
            Assert.True(moveInToolbar.Handled);
            Assert.Equal(-1, coordinator.HoveredAutoRedactedIndex);

            // 3. 光标离开工具栏回到自动脱敏块上 -> 悬停正常恢复
            coordinator.HandlePointerMove(300, 280);
            Assert.Equal(0, coordinator.HoveredAutoRedactedIndex);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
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
