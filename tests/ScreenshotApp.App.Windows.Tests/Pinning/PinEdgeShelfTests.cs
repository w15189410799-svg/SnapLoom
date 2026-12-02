using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

public sealed class PinEdgeShelfTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PinEdgeShelf_MultiPinDrawerCompositeThumbnailCardUndockCardCloseDragEscAndSnapshotRestore_WorksEndToEnd()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);
            Assert.Empty(manager.ActiveEdgeShelves);

            // 贴图 1：纯蓝底图，叠加覆盖全图的实心红色矩形矢量标注（验证抽屉缩略图取自实时合成图而非裸底图）
            RectangleAnnotation redOverlay = new(
                new PixelRect(0, 0, 200, 140),
                AnnotationColor.Red,
                StrokeWidth: 2f,
                AnnotationShapeFillMode.Fill);
            PinWindow p1 = manager.PinAtSelection(
                CreateSolidImage(new PixelRect(200, 220, 200, 140), b: 220, g: 40, r: 20),
                [redOverlay]);

            // 贴图 2：纯绿底图
            PinWindow p2 = manager.PinAtSelection(
                CreateSolidImage(new PixelRect(460, 260, 200, 140), b: 40, g: 210, r: 30));

            Assert.True(manager.DockWindowToEdge(p1, PinDockEdge.Right));
            Assert.True(manager.DockWindowToEdge(p2, PinDockEdge.Right));

            // 同侧两张严格合并为唯一 PinEdgeShelfWindow（AllowsTransparency=False）
            PinEdgeShelfWindow shelf = Assert.Single(manager.ActiveEdgeShelves);
            Assert.False(shelf.AllowsTransparency);
            Assert.Equal(2, shelf.ItemCount);
            Assert.Equal("2", shelf.BadgeText);
            Assert.False(p1.IsVisible);
            Assert.False(p2.IsVisible);
            Assert.False(shelf.IsDrawerExpanded);

            // >= 2 张时左键短单击把手原地展开缩略预览抽屉
            int cursorY = shelf.PreferredCenterY;
            shelf.CaptureMouseOverrideForTesting = () => true;
            shelf.ReleaseMouseCaptureOverrideForTesting = () => { };
            shelf.PhysicalCursorYProviderForTesting = () => cursorY;

            UIElement handleRoot = (UIElement)shelf.FindName("HandleRoot");
            handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });

            Assert.True(shelf.IsDrawerExpanded);
            Assert.Equal(2, shelf.CardsPanelControl.Children.Count);

            // 校验贴图 1 的缩略图确实包含红色矢量覆盖（R 远大于 B），严禁直接画裸蓝色底图导致脱敏泄露
            CapturedImage? p1Thumb = shelf.GetRenderedThumbnailForTesting(p1);
            Assert.NotNull(p1Thumb);
            ReadOnlySpan<byte> thumbPixels = p1Thumb!.GetPixelBytes();
            int centerOffset = ((p1Thumb.Height / 2) * p1Thumb.Stride) + ((p1Thumb.Width / 2) * 4);
            byte thumbB = thumbPixels[centerOffset];
            byte thumbR = thumbPixels[centerOffset + 2];
            Assert.True(thumbR > 180 && thumbB < 100, $"Expected red composite thumbnail, got B={thumbB}, R={thumbR}");

            // 模拟 Alt+F4 外部关闭 -> 取消关闭并自动收起抽屉，不丢弃已收纳贴图
            shelf.Close();
            Assert.False(shelf.IsClosed);
            Assert.False(shelf.IsDrawerExpanded);
            Assert.Equal(2, manager.DockedCount);

            // 上下拖拽把手调高度 -> 记忆新 PreferredCenterY，不误触展开抽屉
            int beforeDragY = shelf.PreferredCenterY;
            handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            cursorY = beforeDragY + 180;
            handleRoot.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
            handleRoot.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Assert.False(shelf.IsDrawerExpanded);
            Assert.True(shelf.PreferredCenterY > beforeDragY + 100);

            // 快照导出并恢复（SchemaVersion = 1）：两张同侧收纳贴图恢复后自动聚合进唯一聚合窗
            PinWorkspaceSnapshot snapshot = manager.ExportWorkspaceSnapshot();
            Assert.Equal(PinWorkspaceSnapshot.CurrentSchemaVersion, snapshot.SchemaVersion);
            Assert.Equal(2, snapshot.Items.Count);
            manager.CloseAll();
            Assert.Empty(manager.ActiveEdgeShelves);
            Assert.True(shelf.IsClosed);

            int restored = manager.RestoreFromWorkspaceSnapshot(snapshot);
            Assert.Equal(2, restored);
            PinEdgeShelfWindow restoredShelf = Assert.Single(manager.ActiveEdgeShelves);
            Assert.Equal(2, restoredShelf.ItemCount);
            Assert.Equal("2", restoredShelf.BadgeText);

            // 展开抽屉 -> 单击第一张缩略卡精准放出该张，再关闭剩余最后一张 -> 归零即销毁聚合窗
            restoredShelf.ExpandDrawer();
            Assert.True(restoredShelf.IsDrawerExpanded);
            Border firstCard = Assert.IsType<Border>(restoredShelf.CardsPanelControl.Children[0]);
            PinWindow firstPin = Assert.IsType<PinWindow>(firstCard.Tag);
            firstCard.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });

            Assert.False(firstPin.IsDocked);
            Assert.True(firstPin.IsVisible);
            Assert.False(restoredShelf.IsDrawerExpanded);
            Assert.Equal(1, restoredShelf.ItemCount);
            Assert.Equal("1", restoredShelf.BadgeText);

            // 关闭剩余那张处于收纳态的贴图 -> 自动摘除并立即销毁空聚合窗
            PinWindow remainingPin = Assert.Single(restoredShelf.Items);
            remainingPin.Close();
            Assert.Equal(0, manager.DockedCount);
            Assert.Empty(manager.ActiveEdgeShelves);
            Assert.True(restoredShelf.IsClosed);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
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
