using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinEdgeShelfPreviewAndMarkersTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PinEdgeShelf_MarkersLiveSyncAndHandleDotsAndIdleOpacity_WorkEndToEnd()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(200, 220, 320, 220), b: 220, g: 40, r: 20));
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(560, 220, 320, 220), b: 40, g: 210, r: 30));

            p1.SetMarker(new PinMarker { Color = PinMarkerColor.Amber, Number = 1, Bookmark = "订单页" }, showBadge: false);

            Assert.True(manager.DockWindowToEdge(p1, PinDockEdge.Right));
            Assert.True(manager.DockWindowToEdge(p2, PinDockEdge.Right));

            PinEdgeShelfWindow shelf = Assert.Single(manager.ActiveEdgeShelves);
            Assert.Equal(PinEdgeShelfWindow.HandleIdleAlphaByte, shelf.EffectiveAlphaByte);
            _ = Assert.Single(shelf.HandleColorDotsPanelControl.Children);
            Assert.Equal(Visibility.Visible, shelf.HandleColorDotsPanelControl.Visibility);

            // 展开抽屉 -> 恢复 100% 不透明，且 p1 卡片展示 3px 琥珀色条与标记胶囊，p2 无色条无胶囊
            shelf.ExpandDrawer();
            Assert.Equal(255, shelf.EffectiveAlphaByte);
            Assert.Null(shelf.ActivePreviewWindow);

            Border? p1Badge = shelf.GetCardMarkerBadgeForTesting(p1);
            Border? p1Strip = shelf.GetCardColorStripForTesting(p1);
            Assert.NotNull(p1Badge);
            Assert.Equal("#1 · 订单页", p1Badge!.Tag as string);
            Assert.NotNull(p1Strip);
            Assert.Equal(PinMarkerVisuals.AmberColor, ((SolidColorBrush)p1Strip!.Background).Color);
            Assert.Null(shelf.GetCardMarkerBadgeForTesting(p2));
            Assert.Null(shelf.GetCardColorStripForTesting(p2));

            // 收纳态动态更新 p2 标记 -> 抽屉卡片与把手迷你色点实时刷新
            p2.SetMarker(new PinMarker { Color = PinMarkerColor.Purple, Number = 2, Bookmark = "支付日志" }, showBadge: false);
            Assert.Equal(2, shelf.HandleColorDotsPanelControl.Children.Count);

            Border? p2Badge = shelf.GetCardMarkerBadgeForTesting(p2);
            Border? p2Strip = shelf.GetCardColorStripForTesting(p2);
            Assert.NotNull(p2Badge);
            Assert.Equal("#2 · 支付日志", p2Badge!.Tag as string);
            Assert.NotNull(p2Strip);
            Assert.Equal(PinMarkerVisuals.PurpleColor, ((SolidColorBrush)p2Strip!.Background).Color);

            manager.CloseAll();
            Assert.Empty(manager.ActiveEdgeShelves);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinEdgeShelf_CardPreviewButtonRendersCompositeHighResInwardEscClosesPreviewFirstAndUndockDisposesPreview()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            // 蓝色底图覆盖全图实心红色标注（代表脱敏/矢量标注，侧边大图预览绝不可泄露未脱敏底图）
            RectangleAnnotation redOverlay = new(
                new PixelRect(0, 0, 960, 600),
                AnnotationColor.Red,
                StrokeWidth: 2f,
                AnnotationShapeFillMode.Fill);
            PinWindow p1 = manager.PinAtSelection(
                CreateSolidImage(new PixelRect(120, 140, 960, 600), b: 220, g: 30, r: 20),
                [redOverlay]);
            p1.SetMarker(new PinMarker { Color = PinMarkerColor.Cyan, Number = 3, Bookmark = "脱敏截图" }, showBadge: false);

            PinWindow p2 = manager.PinAtSelection(
                CreateSolidImage(new PixelRect(480, 260, 400, 280), b: 40, g: 200, r: 30));

            Assert.True(manager.DockWindowToEdge(p1, PinDockEdge.Right));
            Assert.True(manager.DockWindowToEdge(p2, PinDockEdge.Right));

            PinEdgeShelfWindow shelf = Assert.Single(manager.ActiveEdgeShelves);
            shelf.ExpandDrawer();
            Assert.False(shelf.HasActivePreview);

            // 点击卡片「放大预览」微按钮 -> 懒创建 PinShelfPreviewWindow 并定位在右侧抽屉的左侧内侧
            Button? previewBtn = shelf.GetCardPreviewButtonForTesting(p1);
            Assert.NotNull(previewBtn);
            previewBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            PinShelfPreviewWindow? preview = shelf.ActivePreviewWindow;
            Assert.NotNull(preview);
            Assert.True(shelf.HasActivePreview);
            Assert.False(preview!.AllowsTransparency);
            Assert.Same(p1, preview.CurrentPin);
            Assert.Equal("#3 · 脱敏截图", preview.MarkerTextForTesting);
            Assert.Equal("960 × 600", preview.ResolutionTextForTesting);
            Assert.True(preview.CurrentPhysicalBounds.Right < shelf.CurrentPhysicalBounds.Left);

            // 高清晰合成图校验：分辨率大于抽屉缩略图，且像素呈现红色覆盖绝不泄露蓝底
            CapturedImage? thumbImg = shelf.GetRenderedThumbnailForTesting(p1);
            CapturedImage? previewImg = preview.RenderedPreviewImageForTesting;
            Assert.NotNull(thumbImg);
            Assert.NotNull(previewImg);
            Assert.True(previewImg!.Width > thumbImg!.Width);
            ReadOnlySpan<byte> px = previewImg.GetPixelBytes();
            int center = ((previewImg.Height / 2) * previewImg.Stride) + ((previewImg.Width / 2) * 4);
            Assert.True(px[center + 2] > 180 && px[center] < 100, $"Expected red composite preview, got B={px[center]}, R={px[center + 2]}");

            // 按 Esc 优先关闭预览窗并保持抽屉展开，再按一次 Esc 才收起抽屉
            PresentationSource? previewSource = PresentationSource.FromVisual(preview);
            Assert.NotNull(previewSource);
            RaiseKey(preview, previewSource!, Key.Escape);
            Assert.True(preview.IsClosed);
            Assert.False(shelf.HasActivePreview);
            Assert.Null(shelf.ActivePreviewWindow);
            Assert.True(shelf.IsDrawerExpanded);

            PresentationSource? shelfSource = PresentationSource.FromVisual(shelf);
            Assert.NotNull(shelfSource);
            RaiseKey(shelf, shelfSource!, Key.Escape);
            Assert.False(shelf.IsDrawerExpanded);

            // 再次展开抽屉 -> 打开预览 -> 点击预览窗「展开到桌面」精准放出目标贴图并同步销毁预览窗
            shelf.ExpandDrawer();
            Button? previewBtnAgain = shelf.GetCardPreviewButtonForTesting(p1);
            Assert.NotNull(previewBtnAgain);
            previewBtnAgain!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            PinShelfPreviewWindow? preview2 = shelf.ActivePreviewWindow;
            Assert.NotNull(preview2);
            preview2!.UndockButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.True(preview2.IsClosed);
            Assert.False(shelf.HasActivePreview);
            Assert.False(shelf.IsDrawerExpanded);
            Assert.False(p1.IsDocked);
            Assert.True(p1.IsVisible);
            Assert.Equal(1, shelf.ItemCount);

            // 移除剩余贴图 -> 彻底销毁抽屉且 LiveDIBs == 0
            p2.Close();
            Assert.True(shelf.IsClosed);
            Assert.Empty(manager.ActiveEdgeShelves);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinShelfPreviewWindow_ExternalCloseViaAltF4_DoesNotThrowDisposesPreviewAndKeepsDrawerExpanded()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 140, 480, 320), b: 180, g: 80, r: 40));
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(480, 260, 400, 280), b: 40, g: 200, r: 30));
            Assert.True(manager.DockWindowToEdge(p1, PinDockEdge.Right));
            Assert.True(manager.DockWindowToEdge(p2, PinDockEdge.Right));

            PinEdgeShelfWindow shelf = Assert.Single(manager.ActiveEdgeShelves);
            shelf.ExpandDrawer();

            Button? previewBtn = shelf.GetCardPreviewButtonForTesting(p1);
            Assert.NotNull(previewBtn);
            previewBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            PinShelfPreviewWindow? preview = shelf.ActivePreviewWindow;
            Assert.NotNull(preview);
            Assert.True(shelf.HasActivePreview);

            // 直接调用 preview.Close() 模拟聚焦态 Alt+F4 / WM_CLOSE，绝不抛出重入 Close() 的 InvalidOperationException
            preview!.Close();

            Assert.True(preview.IsClosed);
            Assert.False(shelf.HasActivePreview);
            Assert.Null(shelf.ActivePreviewWindow);
            Assert.True(shelf.IsDrawerExpanded);

            // 关闭后可再次正常打开预览
            previewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(shelf.ActivePreviewWindow);
            Assert.False(shelf.ActivePreviewWindow!.IsClosed);

            manager.CloseAll();
            Assert.Empty(manager.ActiveEdgeShelves);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinEdgeShelf_HandleDragReleasedOutsideOrLostCapture_ResetsHoverAndRestoresIdleOpacity()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow p1 = manager.PinAtSelection(CreateSolidImage(new PixelRect(200, 220, 320, 220), b: 220, g: 40, r: 20));
            PinWindow p2 = manager.PinAtSelection(CreateSolidImage(new PixelRect(560, 220, 320, 220), b: 40, g: 210, r: 30));
            Assert.True(manager.DockWindowToEdge(p1, PinDockEdge.Right));
            Assert.True(manager.DockWindowToEdge(p2, PinDockEdge.Right));

            PinEdgeShelfWindow shelf = Assert.Single(manager.ActiveEdgeShelves);
            int cursorY = shelf.PreferredCenterY;
            shelf.CaptureMouseOverrideForTesting = () => true;
            shelf.ReleaseMouseCaptureOverrideForTesting = () => { };
            shelf.PhysicalCursorYProviderForTesting = () => cursorY;

            UIElement handleRoot = (UIElement)shelf.FindName("HandleRoot");
            Assert.False(shelf.IsHandleHovered);
            Assert.Equal(PinEdgeShelfWindow.HandleIdleAlphaByte, shelf.EffectiveAlphaByte);

            // 悬停 -> 拖拽期间移出把手 -> 在把手外松开左键，必须恢复非悬停与 224 半透明态
            handleRoot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
            Assert.True(shelf.IsHandleHovered);
            Assert.Equal(255, shelf.EffectiveAlphaByte);

            handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            cursorY += 120;
            handleRoot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
            handleRoot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
            Assert.True(shelf.IsHandleHovered);

            handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Assert.False(shelf.IsHandleHovered);
            Assert.Equal(PinEdgeShelfWindow.HandleIdleAlphaByte, shelf.EffectiveAlphaByte);

            // 悬停 -> 拖拽途中意外丢失鼠标捕获（LostMouseCapture）-> 同样必须复位悬停与 224 半透明态
            handleRoot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
            Assert.True(shelf.IsHandleHovered);
            handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            cursorY -= 80;
            handleRoot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
            handleRoot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.LostMouseCaptureEvent });

            Assert.False(shelf.IsHandleHovered);
            Assert.Equal(PinEdgeShelfWindow.HandleIdleAlphaByte, shelf.EffectiveAlphaByte);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void RaiseKey(UIElement target, PresentationSource source, Key key)
    {
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent
        });
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte b, byte g, byte r)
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

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }

    private static void RunOnStaThread(Action testBody)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                testBody();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() => Primary150.PhysicalBounds;

        public MonitorInfo? GetMonitorAtPoint(int physicalX, int physicalY) => _monitors[0];
    }
}
