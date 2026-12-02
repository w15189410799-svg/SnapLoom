using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowCompareTests
{
    [Fact]
    public void PinWindow_DragOverlapPromptMenuStatesEdgePriorityAndShortcutCompare_WorksEndToEnd()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(monitorService);

            // 仅 1 张贴图时菜单置灰并标示需 >= 2 张
            PinWindow pinA = manager.PinAtSelection(PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(300, 200, 120, 100), 220, 40, 40));
            pinA.SyncContextMenuState();
            Assert.Equal(Visibility.Visible, pinA.ComparePinsMenuItemControl.Visibility);
            Assert.False(pinA.ComparePinsMenuItemControl.IsEnabled);
            Assert.Contains("≥ 2", pinA.ComparePinsMenuItemControl.Header?.ToString(), StringComparison.Ordinal);

            // 第 2 张贴图出现后，右键直接可用单级菜单项
            PinWindow pinB = manager.PinAtSelection(PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(600, 200, 120, 100), 40, 80, 230));
            pinA.SyncContextMenuState();
            Assert.True(pinA.ComparePinsMenuItemControl.IsEnabled);
            Assert.Equal(Visibility.Collapsed, pinA.ComparePinsSubMenuItemControl.Visibility);

            // 拖拽 A 与 B 重叠 < 50% (右移到 510, 重叠宽 32 / 122 ≈ 26%) -> 不弹提示
            SimulateDragTo(pinA, new PixelRect(510, 199, pinA.CurrentPhysicalBounds.Width, pinA.CurrentPhysicalBounds.Height));
            Assert.False(pinA.IsComparePromptVisible);

            // 拖拽 A 与 B 重叠 >= 50% (完全重合) -> 浮现非侵入式对比提示胶囊，且原贴图均保留
            SimulateDragTo(pinA, pinB.CurrentPhysicalBounds);
            Assert.True(pinA.IsComparePromptVisible);
            Assert.Equal(2, manager.ActiveCount);

            // 拖拽 A 触发左外侧边缘磁吸（即使左侧边上放有贴图 pinEdge 重叠 >= 50%）-> 磁吸优先，绝不弹对比提示
            PinWindow pinEdge = manager.PinAtSelection(PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(10, 200, 120, 100), 40, 190, 80));
            pinA.SyncContextMenuState();
            Assert.Equal(Visibility.Visible, pinA.ComparePinsSubMenuItemControl.Visibility);
            Assert.Equal(2, pinA.ComparePinsSubMenuItemControl.Items.Count);

            SimulateDragTo(pinA, new PixelRect(4, 199, pinA.CurrentPhysicalBounds.Width, pinA.CurrentPhysicalBounds.Height));
            Assert.True(pinA.IsDocked);
            Assert.False(pinA.IsComparePromptVisible);
            pinEdge.Close();

            // 展开 A 后拖到中间贴图 C 上触发对比提示，验证目标贴图关闭时自动清理提示不泄漏
            Assert.True(manager.UndockWindow(pinA));
            PinWindow pinC = manager.PinAtSelection(PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(420, 200, 120, 100), 40, 190, 80));
            SimulateDragTo(pinA, pinC.CurrentPhysicalBounds);
            Assert.True(pinA.IsComparePromptVisible);
            pinC.Close();
            Assert.False(pinA.IsComparePromptVisible);

            // 拖到 B 上浮现提示后，按 D 直接开启 PinCompareWindow，原两张贴图无损保留
            SimulateDragTo(pinA, pinB.CurrentPhysicalBounds);
            Assert.True(pinA.IsComparePromptVisible);
            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pinA, Key.D);

            Assert.Equal(1, manager.ActiveCompareCount);
            Assert.False(pinA.IsComparePromptVisible);
            Assert.Equal(2, manager.ActiveCount);
            Assert.False(pinA.IsClosed);
            Assert.False(pinB.IsClosed);

            manager.CloseAll();
            Assert.Equal(0, manager.ActiveCount);
            Assert.Equal(0, manager.ActiveCompareCount);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinCompareWindow_ModesToleranceBlendSwapExportAndCloseAll_WorksEndToEnd()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            List<CapturedImage> copiedImages = [];
            List<CapturedImage> queuedImages = [];
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(
                monitorService,
                copyImageAction: img =>
                {
                    copiedImages.Add(img);
                    return true;
                },
                pushToQueueAction: img =>
                {
                    queuedImages.Add(img);
                    return true;
                });

            // A: 80x60 灰底 (100,100,100)；B: 80x60 同底，左上 10x10 差值=8，右下 10x10 差值=150
            CapturedImage imgA = PinWindowLiveAnnotationsTestSupport.CreateSolidImage(new PixelRect(120, 120, 80, 60), 100, 100, 100);
            CapturedImage imgB = CreateDiffFixture(new PixelRect(260, 120, 80, 60));

            PinWindow pinA = manager.PinAtSelection(imgA);
            PinWindow pinB = manager.PinAtSelection(imgB);

            PinCompareWindow compare = manager.OpenCompareWindow(pinA, pinB);
            Assert.Equal(1, manager.ActiveCompareCount);
            Assert.False(compare.AllowsTransparency);
            Assert.True(compare.Topmost);
            Assert.False(compare.ShowInTaskbar);
            Assert.Equal(PinCompareMode.SplitCurtain, compare.Mode);

            // 卷帘模式：调整分割线 + 切换方向 + 互换 A/B + Ctrl+C 复制原分辨率高清图
            compare.SetSplitRatio(0.5);
            compare.ToggleCurtainOrientation();
            Assert.Equal(PinCurtainOrientation.Horizontal, compare.CurtainOrientation);
            compare.SwapImages();
            RaiseCompareKeyDown(compare, Key.C, ModifierKeys.Control);

            Assert.Single(copiedImages);
            Assert.Equal(80, copiedImages[0].Width);
            Assert.Equal(60, copiedImages[0].Height);
            // 互换后 A 是含强差异块的 B，上半 y<30 含原 B 左上角 (2, 2) = (108, 100, 100)
            PinWindowLiveAnnotationsTestSupport.AssertPixelRgb(copiedImages[0], 2, 2, 108, 100, 100);

            // 快捷键 2 切到像素差异热力图：tol=0 检出 200 像素，tol=16 过滤 100 微抖像素剩 100 像素
            RaiseCompareKeyDown(compare, Key.D2);
            Assert.Equal(PinCompareMode.PixelDiff, compare.Mode);
            Assert.NotNull(compare.LatestDiffResult);
            Assert.Equal(200, compare.LatestDiffResult!.ChangedPixels);
            Assert.Contains("差异", compare.DiffSummaryLabelText, StringComparison.Ordinal);

            compare.SetDiffTolerance(16);
            Assert.Equal(100, compare.LatestDiffResult!.ChangedPixels);

            // 快捷键 Space 一键入队高清热力图
            RaiseCompareKeyDown(compare, Key.Space);
            Assert.Single(queuedImages);
            Assert.Equal(80, queuedImages[0].Width);
            Assert.Equal(60, queuedImages[0].Height);

            // 快捷键 3 切到叠透模式并调节叠透比例，校验高清导出线性混合
            RaiseCompareKeyDown(compare, Key.D3);
            Assert.Equal(PinCompareMode.OnionSkin, compare.Mode);
            compare.SetBlendAlpha(0.5);
            CapturedImage blended = compare.RenderCurrentHighResImage();
            // 互换后 A(75,55)=250, B(75,55)=100 => 50% 混合 = 175
            PinWindowLiveAnnotationsTestSupport.AssertPixelRgb(blended, 75, 55, 175, 100, 100);

            // CloseAll 同步关闭全部贴图窗与对比窗，不留孤儿窗且 LiveDIBs=0
            manager.CloseAll();
            Assert.True(compare.IsClosed);
            Assert.Equal(0, manager.ActiveCompareCount);
            Assert.Equal(0, manager.ActiveCount);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void SimulateDragTo(PinWindow pin, PixelRect targetPhysicalBounds)
    {
        nint hwnd = new WindowInteropHelper(pin).Handle;
        Point pos = new(10, 10);
        pin.CaptureMouseOverrideForTesting = () => true;
        pin.ReleaseMouseCaptureOverrideForTesting = () => { };
        pin.LocalMousePositionResolverForTesting = _ => pos;
        pin.LeftButtonStateResolverForTesting = _ => MouseButtonState.Pressed;
        pin.DragMoveOverrideForTesting = () =>
            _ = Win32WindowHelper.SetTopmostPhysicalBounds(hwnd, targetPhysicalBounds, activate: false);

        pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        pos = new Point(24, 24);
        pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
        pin.DragMoveOverrideForTesting = null;
    }

    private static void RaiseCompareKeyDown(PinCompareWindow window, Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        window.ModifiersResolverForTesting = () => modifiers;
        PresentationSource source = PresentationSource.FromVisual(window)!;
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
    }

    private static CapturedImage CreateDiffFixture(PixelRect bounds)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int y = 0; y < bounds.Height; y++)
        {
            for (int x = 0; x < bounds.Width; x++)
            {
                int off = (y * stride) + (x * 4);
                byte r = 100;
                if (x < 10 && y < 10)
                {
                    r = 108; // 差值 8（10x10 = 100 像素）
                }
                else if (x >= bounds.Width - 10 && y >= bounds.Height - 10)
                {
                    r = 250; // 差值 150（10x10 = 100 像素）
                }

                pixels[off] = 100;
                pixels[off + 1] = 100;
                pixels[off + 2] = r;
                pixels[off + 3] = 255;
            }
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }
}
