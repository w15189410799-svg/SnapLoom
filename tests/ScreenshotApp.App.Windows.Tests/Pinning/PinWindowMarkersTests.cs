using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowMarkersTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PinWindow_SetAndClearMarker_UpdatesVisualsAndKeepsCompositeOutputPixelsByteIdentical()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(
                CreatePatternImage(new PixelRect(200, 180, 220, 150)));

            // 初始无标记：徽章严格隐藏
            Assert.True(pin.Marker.IsEmpty);
            Assert.False(pin.IsMarkerBadgeVisible);
            byte[] baselinePixels = pin.GetCompositeImageForOutput().GetPixelBytes().ToArray();

            // 设置颜色 + 序号 + 书签 -> 边框与徽章同步更新
            pin.SetMarker(new PinMarker { Color = PinMarkerColor.Blue, Number = 1, Bookmark = " 主页面 " }, showBadge: false);
            Assert.Equal(PinMarkerColor.Blue, pin.Marker.Color);
            Assert.Equal(1, pin.Marker.Number);
            Assert.Equal("主页面", pin.Marker.Bookmark);
            Assert.Equal(PinMarkerVisuals.BlueColor, pin.CurrentBorderBrush.Color);
            Assert.True(pin.IsMarkerBadgeVisible);
            Assert.Equal("#1 · 主页面", pin.MarkerBadgeText);

            // 输出纯净红线：带标记的贴图调用 GetCompositeImageForOutput 逐字节 100% 一致
            byte[] markedPixels = pin.GetCompositeImageForOutput().GetPixelBytes().ToArray();
            Assert.True(baselinePixels.AsSpan().SequenceEqual(markedPixels));

            // 清除标记后恢复隐藏且边框退出色标态
            pin.ClearMarker(showBadge: false);
            Assert.True(pin.Marker.IsEmpty);
            Assert.False(pin.IsMarkerBadgeVisible);
            Assert.NotEqual(PinMarkerVisuals.BlueColor, pin.CurrentBorderBrush.Color);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindow_InlineMarkerEditor_KOpensEnterSavesEscCancelsWithoutClosingPinAndBlocksShortcuts()
    {
        RunOnStaThread(() =>
        {
            FakeMonitorService monitorService = new(Primary150);
            using PinWindowManager manager = new(monitorService);

            PinWindow pin = manager.PinAtSelection(
                CreatePatternImage(new PixelRect(240, 200, 320, 200)));

            PresentationSource? source = PresentationSource.FromVisual(pin);
            Assert.NotNull(source);

            // 按 K 打开内联标记编辑条
            RaiseKey(pin, source!, Key.K);
            Assert.True(pin.IsMarkerEditorOpen);
            Assert.NotNull(pin.MarkerBookmarkTextBoxControl);

            // 编辑态下拦截单键快捷键 E / B / T / Space，绝不误触标注编辑/美化/穿透/缩略折叠
            RaiseKey(pin, source!, Key.E);
            RaiseKey(pin, source!, Key.B);
            RaiseKey(pin, source!, Key.T);
            RaiseKey(pin, source!, Key.Space);
            Assert.True(pin.IsMarkerEditorOpen);
            Assert.False(pin.IsAnnotationEditMode);
            Assert.Equal(0, manager.ActiveBeautifyCount);
            Assert.False(pin.IsClickThrough);
            Assert.False(pin.IsThumbnailCollapsed);
            Assert.False(pin.IsClosed);

            // 输入书签并按 Enter 保存提交
            pin.MarkerBookmarkTextBoxControl!.Text = "登录接口";
            RaiseKey(pin, source!, Key.Enter);
            Assert.False(pin.IsMarkerEditorOpen);
            Assert.Equal("登录接口", pin.Marker.Bookmark);
            Assert.True(pin.IsMarkerBadgeVisible);
            Assert.Equal("登录接口", pin.MarkerBadgeText);

            // 再次按 K 打开并修改文本，但按 Esc 仅关闭编辑条、不关闭贴图且不覆盖已存书签
            RaiseKey(pin, source!, Key.K);
            Assert.True(pin.IsMarkerEditorOpen);
            pin.MarkerBookmarkTextBoxControl!.Text = "放弃的草稿";
            RaiseKey(pin, source!, Key.Escape);
            Assert.False(pin.IsMarkerEditorOpen);
            Assert.False(pin.IsClosed);
            Assert.Equal(1, manager.ActiveCount);
            Assert.Equal("登录接口", pin.Marker.Bookmark);

            // 自动分配序号跨工作台填补空缺（贴图1 设为 #1，贴图2 自动分到 #2）
            pin.SetMarker(pin.Marker with { Color = PinMarkerColor.Green, Number = 1 }, showBadge: false);
            PinWindow pin2 = manager.PinAtSelection(
                CreatePatternImage(new PixelRect(620, 200, 220, 150)));
            Assert.Equal(2, pin2.AllocateNextMarkerNumberForSelf());

            // 工作台快照导出与恢复完整保留 PinMarker
            PinWorkspaceSnapshot snapshot = manager.ExportWorkspaceSnapshot();
            Assert.Equal(2, snapshot.Items.Count);
            Assert.Equal(PinMarkerColor.Green, snapshot.Items[0].Marker?.Color);
            Assert.Equal(1, snapshot.Items[0].Marker?.Number);
            Assert.Equal("登录接口", snapshot.Items[0].Marker?.Bookmark);
            Assert.Null(snapshot.Items[1].Marker);

            manager.CloseAll();
            int restoredCount = manager.RestoreFromWorkspaceSnapshot(snapshot);
            Assert.Equal(2, restoredCount);
            PinWindow restoredFirst = manager.ActiveWindows[0];
            Assert.Equal(PinMarkerColor.Green, restoredFirst.Marker.Color);
            Assert.Equal(1, restoredFirst.Marker.Number);
            Assert.Equal("登录接口", restoredFirst.Marker.Bookmark);
            Assert.True(restoredFirst.IsMarkerBadgeVisible);
            Assert.Equal("#1 · 登录接口", restoredFirst.MarkerBadgeText);
            Assert.Equal(PinMarkerVisuals.GreenColor, restoredFirst.CurrentBorderBrush.Color);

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

    private static CapturedImage CreatePatternImage(PixelRect bounds)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int y = 0; y < bounds.Height; y++)
        {
            for (int x = 0; x < bounds.Width; x++)
            {
                int offset = (y * stride) + (x * 4);
                pixels[offset] = (byte)((x * 3) & 0xFF);
                pixels[offset + 1] = (byte)((y * 5) & 0xFF);
                pixels[offset + 2] = (byte)(((x + y) * 2) & 0xFF);
                pixels[offset + 3] = 255;
            }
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
