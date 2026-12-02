using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowCompareReviewFixesTests
{
    [Fact]
    public void PinWindow_CompareContextMenu_RealWpfCloseBeforeRenderClick_OpensSelectedTargetAndCleansUpOnBackground()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(dispatcher =>
        {
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(monitorService);

            // 3 张不同宽度贴图：A=70, B=90, C=110，用于精准区分对比窗口是否真的选中了 B（而非兜底的 C）
            PinWindow pinA = manager.PinAtSelection(PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(100, 120, 70, 60), 20, 80, 220));
            PinWindow pinB = manager.PinAtSelection(PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(260, 120, 90, 60), 40, 200, 80));
            PinWindow pinC = manager.PinAtSelection(PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(420, 120, 110, 60), 220, 50, 50));

            pinA.SyncContextMenuState();
            Assert.Equal(Visibility.Visible, pinA.ComparePinsSubMenuItemControl.Visibility);
            Assert.Equal(2, pinA.ComparePinsSubMenuItemControl.Items.Count);

            MenuItem subItemB = Assert.IsType<MenuItem>(pinA.ComparePinsSubMenuItemControl.Items[0]);
            Assert.Contains("90×60", subItemB.Header?.ToString(), StringComparison.Ordinal);

            // 严格模拟 WPF 真实时序：先同步触发 ContextMenu.Closed，再在 DispatcherPriority.Render 派发 MenuItem.Click
            pinA.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            _ = dispatcher.BeginInvoke(
                DispatcherPriority.Render,
                new Action(() => subItemB.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent))));

            FlushDispatcherToPriority(dispatcher, DispatcherPriority.Render);
            Assert.Equal(1, manager.ActiveCompareCount);
            Assert.Equal(90, manager.ActiveCompareWindows[0].CanvasWidth);

            // 刷新至 Background 后动态子菜单项应自动清理释放，避免强引用残留
            FlushDispatcherToPriority(dispatcher, DispatcherPriority.Background);
            Assert.Empty(pinA.ComparePinsSubMenuItemControl.Items);

            // 2 张贴图场景：关闭 C 后仅剩 A、B，先触发 Closed 再在 Render 派发单级菜单 Click 同样应读到 WeakReference 目标
            manager.ActiveCompareWindows[0].Close();
            pinC.Close();
            Assert.Equal(0, manager.ActiveCompareCount);

            pinA.SyncContextMenuState();
            Assert.Equal(Visibility.Visible, pinA.ComparePinsMenuItemControl.Visibility);
            Assert.IsType<WeakReference<PinWindow>>(pinA.ComparePinsMenuItemControl.Tag);

            pinA.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
            _ = dispatcher.BeginInvoke(
                DispatcherPriority.Render,
                new Action(() => pinA.ComparePinsMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent))));

            FlushDispatcherToPriority(dispatcher, DispatcherPriority.Render);
            Assert.Equal(1, manager.ActiveCompareCount);
            Assert.Equal(90, manager.ActiveCompareWindows[0].CanvasWidth);

            FlushDispatcherToPriority(dispatcher, DispatcherPriority.Background);
            Assert.Null(pinA.ComparePinsMenuItemControl.Tag);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinCompareWindow_MixedDpiTransitionAndNarrowDiffHeader_RecomputesPhysicalSizeWithoutClipping()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(monitorService);

            // 异尺寸窄图（80x60 vs 60x80 => 合并画布 80x80），触发最宽差异模式顶栏（"差异 XX.XX% · 尺寸不同" + 4 个容差按钮）
            CapturedImage imgA = PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(120, 120, 80, 60), 100, 120, 140);
            CapturedImage imgB = PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(260, 120, 60, 80), 100, 120, 140);
            PinWindow pinA = manager.PinAtSelection(imgA);
            PinWindow pinB = manager.PinAtSelection(imgB);

            PinCompareWindow compare = manager.OpenCompareWindow(pinA, pinB);
            compare.SetMode(PinCompareMode.PixelDiff);
            Assert.Contains("尺寸不同", compare.DiffSummaryLabelText, StringComparison.Ordinal);

            // 验证最小逻辑宽度足以完整容纳最宽异尺寸差异模式顶栏（含容差档位与右侧图标），无任何裁切
            Assert.True(compare.Width >= PinCompareWindow.MinWindowLogicalWidth);
            compare.HeaderBarControl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(
                compare.HeaderBarControl.DesiredSize.Width <= compare.Width,
                $"HeaderBar desired width ({compare.HeaderBarControl.DesiredSize.Width:F1}) exceeded window logical width ({compare.Width:F1}).");

            nint hwnd = new System.Windows.Interop.WindowInteropHelper(compare).Handle;

            // 模拟 100% DPI 屏：顶栏 36px + 画布 80px + 上下边框 2px = 118px，最小宽 608px
            compare.ApplyDpiScaleChange(1.0, 1.0);
            Assert.Equal(608, compare.CurrentPhysicalBounds.Width);
            Assert.Equal(118, compare.CurrentPhysicalBounds.Height);
            Assert.True(ScreenshotApp.Platform.Windows.Windows.Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect rect100));
            Assert.Equal(608, rect100.Width);
            Assert.Equal(118, rect100.Height);

            // 跨屏切换到 150% DPI：顶栏物理高度 36*1.5=54px（+18px），物理高变为 54+80+2=136px，物理宽 608*1.5=912px
            compare.ApplyDpiScaleChange(1.5, 1.5);
            Assert.Equal(912, compare.CurrentPhysicalBounds.Width);
            Assert.Equal(136, compare.CurrentPhysicalBounds.Height);
            Assert.True(ScreenshotApp.Platform.Windows.Windows.Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect rect150));
            Assert.Equal(912, rect150.Width);
            Assert.Equal(136, rect150.Height);

            // 跨屏切换到 200% DPI：顶栏物理高度 36*2=72px（+36px），物理高变为 72+80+2=154px，物理宽 608*2=1216px
            // 即使在无头 CI 1024x768 虚拟屏或超主屏宽缩放下，WM_GETMINMAXINFO 钩子也必须防止被 OS 硬截断为 1044px
            compare.ApplyDpiScaleChange(2.0, 2.0);
            Assert.Equal(1216, compare.CurrentPhysicalBounds.Width);
            Assert.Equal(154, compare.CurrentPhysicalBounds.Height);
            Assert.True(ScreenshotApp.Platform.Windows.Windows.Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect rect200));
            Assert.Equal(1216, rect200.Width);
            Assert.Equal(154, rect200.Height);

            // 验证超出本机 1920/2560px 与 CI 1024px 物理宽度的窗口设置不会被 Win32 DefWindowProc 截断
            PixelRect ultraWideTarget = new(rect200.X, rect200.Y, 3040, 200);
            Assert.True(ScreenshotApp.Platform.Windows.Windows.Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(hwnd, ultraWideTarget));
            Assert.True(ScreenshotApp.Platform.Windows.Windows.Win32WindowHelper.TryGetWindowPhysicalRect(hwnd, out PixelRect rectUltraWide));
            Assert.Equal(3040, rectUltraWide.Width);
            Assert.Equal(200, rectUltraWide.Height);

            manager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void FlushDispatcherToPriority(Dispatcher dispatcher, DispatcherPriority priority)
    {
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
