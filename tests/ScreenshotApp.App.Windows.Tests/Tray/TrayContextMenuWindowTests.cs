using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Tray;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Tray;

public sealed class TrayContextMenuWindowTests
{
    [Fact]
    public void TrayMenuPlacementMath_ClampsRootAndMirrorsSubMenuAcrossMixedDpiAndNegativeMonitors()
    {
        MonitorInfo primary150 = new(
            @"\\.\DISPLAY1",
            new PixelRect(0, 0, 2560, 1440),
            new PixelRect(0, 0, 2560, 1380),
            144,
            144,
            IsPrimary: true);
        MonitorInfo secondaryNeg100 = new(
            @"\\.\DISPLAY2",
            new PixelRect(-1920, 0, 1920, 1080),
            new PixelRect(-1920, 40, 1920, 1040),
            96,
            96,
            IsPrimary: false);

        // 1. 主屏右下托盘区右键：向光标左上方展开并严格钳位在 WorkAreaBounds 内
        PixelRect trayRoot = TrayMenuPlacementMath.ComputeRootMenuBounds(
            cursorPhysicalX: 2540,
            cursorPhysicalY: 1410,
            menuPhysicalWidth: 360,
            menuPhysicalHeight: 420,
            targetMonitor: primary150);
        Assert.True(trayRoot.Left >= primary150.WorkAreaBounds.Left);
        Assert.True(trayRoot.Right <= primary150.WorkAreaBounds.Right);
        Assert.True(trayRoot.Top >= primary150.WorkAreaBounds.Top);
        Assert.True(trayRoot.Bottom <= primary150.WorkAreaBounds.Bottom);

        // 2. 负坐标副屏左上角（顶部任务栏）：自动向右下方翻转，绝不越界到左外缘或跨屏
        MonitorInfo resolvedSecondary = TrayMenuPlacementMath.ResolveTargetMonitor(-1900, 60, [primary150, secondaryNeg100]);
        Assert.Equal(@"\\.\DISPLAY2", resolvedSecondary.DeviceName);

        PixelRect topLeftRoot = TrayMenuPlacementMath.ComputeRootMenuBounds(
            cursorPhysicalX: -1910,
            cursorPhysicalY: 50,
            menuPhysicalWidth: 260,
            menuPhysicalHeight: 300,
            targetMonitor: resolvedSecondary);
        Assert.True(topLeftRoot.Left >= secondaryNeg100.WorkAreaBounds.Left);
        Assert.True(topLeftRoot.Right <= secondaryNeg100.WorkAreaBounds.Right);
        Assert.True(topLeftRoot.Top >= secondaryNeg100.WorkAreaBounds.Top);
        Assert.True(topLeftRoot.Bottom <= secondaryNeg100.WorkAreaBounds.Bottom);

        // 3. 子菜单：父菜单紧贴右边缘时自动镜像到左侧展开；左侧宽裕时在右侧展开
        PixelRect mirroredSub = TrayMenuPlacementMath.ComputeSubMenuBounds(
            parentMenuPhysicalBounds: trayRoot,
            anchorRowPhysicalTop: trayRoot.Top + 120,
            anchorRowPhysicalBottom: trayRoot.Top + 168,
            subMenuPhysicalWidth: 300,
            subMenuPhysicalHeight: 240,
            targetMonitor: primary150);
        Assert.True(mirroredSub.Left < trayRoot.Left);
        Assert.True(mirroredSub.Left >= primary150.WorkAreaBounds.Left);

        PixelRect rightSub = TrayMenuPlacementMath.ComputeSubMenuBounds(
            parentMenuPhysicalBounds: new PixelRect(200, 300, 260, 300),
            anchorRowPhysicalTop: 380,
            anchorRowPhysicalBottom: 420,
            subMenuPhysicalWidth: 240,
            subMenuPhysicalHeight: 180,
            targetMonitor: primary150);
        Assert.True(rightSub.Left >= 200 + 260 - TrayMenuPlacementMath.DefaultSubMenuOverlapPhysical);
        Assert.True(rightSub.Right <= primary150.WorkAreaBounds.Right);
    }

    [Fact]
    public void TrayContextMenuWindow_RendersMetadataExecutesCommandAndDestroysCleanly()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            int captureClicks = 0;

            TrayMenuItem[] items =
            [
                TrayMenuItem.Command("截屏", () => captureClicks++, iconKey: "IconCaptureCropGeometry", shortcutText: "Ctrl+Tab"),
                TrayMenuItem.Command("不可用状态", static () => { }, isEnabled: false),
                TrayMenuItem.Separator(),
                TrayMenuItem.SubMenu(
                    "贴图工作台",
                    [
                        TrayMenuItem.Command("退出时自动保存", static () => { }, isChecked: true)
                    ],
                    iconKey: "IconWorkspaceLayersGeometry"),
                TrayMenuItem.Separator(),
                TrayMenuItem.Command("退出", static () => { }, iconKey: "IconPowerExitGeometry", isDanger: true)
            ];

            StubMonitorService monitorService = new();
            TrayContextMenuWindow menu = new(items);
            try
            {
                menu.ShowAtPhysicalPoint(1880, 1020, monitorService);

                Assert.Equal(4, menu.RowCount);
                Assert.Equal(2, menu.SeparatorCount);
                Assert.Equal(188.0, menu.MenuFrameBorder.MinWidth);
                Assert.Equal(248.0, menu.MenuFrameBorder.MaxWidth);
                Assert.Equal(new Thickness(4), menu.MenuFrameBorder.Padding);
                Assert.True(menu.LastPhysicalBounds.Right <= 1920);
                Assert.True(menu.LastPhysicalBounds.Bottom <= 1040);

                // 验证紧凑尺寸（28px 行高 / 12px Regular 字号 / 13.5px 细线图标）与危险项「默认中性、仅悬停柔和微红」
                TrayContextMenuWindow.MenuRowEntry dangerRow = menu.Rows[3];
                Assert.Equal(28.0, dangerRow.Container.Height);
                Assert.Equal(12.0, dangerRow.TitleText.FontSize);
                Assert.Equal(FontWeights.Normal, dangerRow.TitleText.FontWeight);
                Assert.NotNull(dangerRow.IconPath);
                Assert.Equal(13.5, dangerRow.IconPath!.Width);
                Assert.Same(Brushes.Transparent, dangerRow.Container.Background);
                Assert.Same(TrayContextMenuWindow.DangerIdleTextBrush, dangerRow.TitleText.Foreground);
                Assert.Same(TrayContextMenuWindow.DangerIdleIconBrush, dangerRow.IconPath.Stroke);

                menu.SetHighlightedIndexForTesting(3);
                Assert.Same(TrayContextMenuWindow.DangerHoverRowBrush, dangerRow.Container.Background);
                Assert.Same(TrayContextMenuWindow.DangerHoverTextBrush, dangerRow.TitleText.Foreground);
                Assert.Same(TrayContextMenuWindow.DangerHoverTextBrush, dangerRow.IconPath.Stroke);

                menu.SetHighlightedIndexForTesting(-1);
                Assert.Same(Brushes.Transparent, dangerRow.Container.Background);
                Assert.Same(TrayContextMenuWindow.DangerIdleTextBrush, dangerRow.TitleText.Foreground);
                Assert.Same(TrayContextMenuWindow.DangerIdleIconBrush, dangerRow.IconPath.Stroke);

                // 点击第一条命令：执行回调并立即自动销毁窗体
                Assert.True(menu.InvokeRowForTesting(0));
                Assert.Equal(1, captureClicks);
                Assert.True(menu.IsClosed);
            }
            finally
            {
                if (!menu.IsClosed)
                {
                    menu.CloseEntireMenuTree();
                }
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void TrayContextMenuWindow_SubMenuAndKeyboardNavigation_EscapeClosesEntireTreeCleanly()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            int keyboardClicks = 0;

            TrayMenuItem[] items =
            [
                TrayMenuItem.Command("禁用项", static () => { }, isEnabled: false),
                TrayMenuItem.Command("设置...", () => keyboardClicks++, iconKey: "IconSettingsSlidersGeometry"),
                TrayMenuItem.SubMenu(
                    "离线 OCR 引擎",
                    [
                        TrayMenuItem.Command("自动模式", static () => { }, isChecked: true),
                        TrayMenuItem.Command("仅系统内置", static () => { })
                    ],
                    iconKey: "IconExtractTextGeometry")
            ];

            StubMonitorService monitorService = new();
            TrayContextMenuWindow menu = new(items);
            TrayContextMenuWindow? child = null;
            try
            {
                menu.ShowAtPhysicalPoint(1880, 1020, monitorService);
                PresentationSource source = PresentationSource.FromVisual(menu)!;

                // Down 应自动跳过 index=0 的禁用项，直接高亮 index=1「设置...」
                menu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Down)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                });
                Assert.Equal(1, menu.HighlightedIndex);

                // 再按 Down 移动至 index=2「离线 OCR 引擎」并打开子菜单
                menu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Down)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                });
                Assert.Equal(2, menu.HighlightedIndex);

                child = menu.OpenSubMenuAtIndexForTesting(2, activateChild: true);
                Assert.NotNull(child);
                Assert.False(child!.IsClosed);
                Assert.Equal(2, child.RowCount);

                // 按 Esc 必须联动关闭子菜单与父菜单整棵树
                PresentationSource childSource = PresentationSource.FromVisual(child)!;
                child.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, childSource, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                });
                Assert.True(child.IsClosed);
                Assert.True(menu.IsClosed);
                Assert.Equal(0, keyboardClicks);
            }
            finally
            {
                if (!menu.IsClosed)
                {
                    menu.CloseEntireMenuTree();
                }
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void TrayContextMenuWindow_ActivatedSubMenuCloseAndHoverSwitch_RestoresParentFocusAndPreservesEscapeDismissal()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;

            TrayMenuItem[] items =
            [
                TrayMenuItem.Command("截屏", static () => { }, iconKey: "IconCaptureCropGeometry"),
                TrayMenuItem.SubMenu(
                    "贴图工作台",
                    [
                        TrayMenuItem.Command("保存当前贴图工作台", static () => { })
                    ],
                    iconKey: "IconWorkspaceLayersGeometry"),
                TrayMenuItem.SubMenu(
                    "离线 OCR 引擎",
                    [
                        TrayMenuItem.Command("状态：就绪", static () => { }, isEnabled: false),
                        TrayMenuItem.Command("自动模式", static () => { }, isChecked: true)
                    ],
                    iconKey: "IconExtractTextGeometry")
            ];

            StubMonitorService monitorService = new();
            TrayContextMenuWindow menu = new(items);
            try
            {
                menu.ShowAtPhysicalPoint(1880, 1020, monitorService);

                // 1. 激活态打开子菜单 A，模拟定时收起（鼠标回到父菜单非子菜单项）：父菜单必须在子菜单销毁前收回前台焦点且不被误关闭
                TrayContextMenuWindow? subA = menu.OpenSubMenuAtIndexForTesting(1, activateChild: true);
                Assert.NotNull(subA);
                Assert.Same(menu, subA!.Owner);
                Assert.True(menu.IsFocusWithinMenuTreeForTesting());

                menu.CloseActiveSubMenuForTesting();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Input);
                Assert.True(subA.IsClosed);
                Assert.False(menu.IsClosed);
                Assert.Null(menu.ActiveSubMenu);
                Assert.True(menu.IsFocusWithinMenuTreeForTesting());

                // 2. 再次激活态打开子菜单 A，随后悬停非激活切换至子菜单 B：先还焦点给父菜单再关 A 开 B，父菜单仍保持激活并可响应 Esc 关闭整棵树
                TrayContextMenuWindow? subA2 = menu.OpenSubMenuAtIndexForTesting(1, activateChild: true);
                Assert.NotNull(subA2);

                TrayContextMenuWindow? subB = menu.OpenSubMenuAtIndexForTesting(2, activateChild: false);
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Input);
                Assert.NotNull(subB);
                Assert.True(subA2!.IsClosed);
                Assert.False(subB!.IsClosed);
                Assert.Same(menu, subB.Owner);
                Assert.True(menu.IsFocusWithinMenuTreeForTesting());

                PresentationSource rootSource = PresentationSource.FromVisual(menu)!;
                menu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, rootSource, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                });
                Assert.True(subB.IsClosed);
                Assert.True(menu.IsClosed);
            }
            finally
            {
                if (!menu.IsClosed)
                {
                    menu.CloseEntireMenuTree();
                }
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void TrayContextMenuWindow_CommandExecutionAndCaptureCloseHelper_FlushDwmAfterClosingMenu()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            List<string> events = [];

            // 1. 需定格屏幕的菜单项（如「截屏」）：必须先关闭菜单树 -> 刷新 DWM 合成帧 -> 再执行业务动作（防底图截入托盘菜单残影）
            TrayContextMenuWindow? menuRef = null;
            TrayMenuItem[] items =
            [
                TrayMenuItem.Command(
                    "截屏",
                    () =>
                    {
                        Assert.True(menuRef!.IsClosed);
                        events.Add("CaptureAction");
                    },
                    requiresDwmFlushBeforeInvoke: true),
                TrayMenuItem.Command(
                    "设置...",
                    () =>
                    {
                        events.Add("SettingsAction");
                    })
            ];

            StubMonitorService monitorService = new();
            menuRef = new TrayContextMenuWindow(items)
            {
                FlushDwmCompositionOverrideForTesting = () =>
                {
                    Assert.True(menuRef!.IsClosed);
                    events.Add("FlushDwm");
                }
            };
            menuRef.ShowAtPhysicalPoint(1880, 1020, monitorService);
            Assert.True(menuRef.InvokeRowForTesting(0));
            Assert.Equal(["FlushDwm", "CaptureAction"], events);

            // 1b. 非截屏菜单项（如「设置...」「历史记录...」）：关闭菜单后直接执行，严禁触发额外 DwmFlush 卡 VSync
            events.Clear();
            TrayContextMenuWindow? nonCaptureMenu = null;
            TrayMenuItem[] nonCaptureItems =
            [
                TrayMenuItem.Command("设置...", () =>
                {
                    Assert.True(nonCaptureMenu!.IsClosed);
                    events.Add("SettingsAction");
                }),
                TrayMenuItem.Command("历史记录...", () =>
                {
                    Assert.True(nonCaptureMenu!.IsClosed);
                    events.Add("HistoryAction");
                })
            ];

            nonCaptureMenu = new TrayContextMenuWindow(nonCaptureItems)
            {
                FlushDwmCompositionOverrideForTesting = () => events.Add("UnexpectedFlushDwm")
            };
            nonCaptureMenu.ShowAtPhysicalPoint(1880, 1020, monitorService);
            Assert.True(nonCaptureMenu.InvokeRowForTesting(0));
            Assert.Equal(["SettingsAction"], events);

            events.Clear();
            nonCaptureMenu = new TrayContextMenuWindow(nonCaptureItems)
            {
                FlushDwmCompositionOverrideForTesting = () => events.Add("UnexpectedFlushDwm")
            };
            nonCaptureMenu.ShowAtPhysicalPoint(1880, 1020, monitorService);
            Assert.True(nonCaptureMenu.InvokeRowForTesting(1));
            Assert.Equal(["HistoryAction"], events);

            // 2. 全局热键 / MCP 抓屏前置清理辅助：打开态关闭并刷新 DWM，空态直接跳过零开销
            TrayContextMenuWindow? activeMenu = new([TrayMenuItem.Command("设置...", static () => { })]);
            EventHandler dummyHandler = static (_, _) => { };
            activeMenu.Closed += dummyHandler;
            activeMenu.ShowAtPhysicalPoint(1880, 1020, monitorService);

            int flushCalls = 0;
            Assert.True(App.CloseTrayMenuIfOpenCore(ref activeMenu, dummyHandler, flushDwmIfClosed: true, () => flushCalls++));
            Assert.Null(activeMenu);
            Assert.Equal(1, flushCalls);

            // 再次调用（无打开菜单时）不得重复刷新 DWM
            Assert.False(App.CloseTrayMenuIfOpenCore(ref activeMenu, dummyHandler, flushDwmIfClosed: true, () => flushCalls++));
            Assert.Equal(1, flushCalls);

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void TrayContextMenuWindow_CascadingSubMenu_RelaxesMaxWidthForLongOcrLabelsWithoutClipping()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;

            TrayMenuItem[] items =
            [
                TrayMenuItem.Command("截屏", static () => { }, iconKey: "IconCaptureCropGeometry", shortcutText: "F1"),
                TrayMenuItem.SubMenu(
                    "离线 OCR 引擎",
                    [
                        TrayMenuItem.Command("状态：高精度已就绪（PP-OCRv5 Mobile · 中日英繁）", static () => { }, isEnabled: false),
                        TrayMenuItem.SubMenu(
                            "管理 / 下载语言包",
                            [
                                TrayMenuItem.Command("下载 中日英繁多语包 (PP-OCRv5 Mobile · ~21~27 MB)", static () => { })
                            ],
                            iconKey: "IconFolderOpenGeometry")
                    ],
                    iconKey: "IconExtractTextGeometry")
            ];

            StubMonitorService monitorService = new();
            TrayContextMenuWindow menu = new(items);
            try
            {
                menu.ShowAtPhysicalPoint(1880, 1020, monitorService);
                Assert.Equal(TrayContextMenuWindow.MaxMenuWidthDip, menu.MenuFrameBorder.MaxWidth);

                TrayContextMenuWindow? ocrSub = menu.OpenSubMenuAtIndexForTesting(1, activateChild: false);
                Assert.NotNull(ocrSub);
                Assert.Equal(TrayContextMenuWindow.SubMenuMaxMenuWidthDip, ocrSub!.MenuFrameBorder.MaxWidth);
                Assert.True(ocrSub.ActualWidth > TrayContextMenuWindow.MaxMenuWidthDip);
                Assert.True(ocrSub.ActualWidth <= TrayContextMenuWindow.SubMenuMaxMenuWidthDip + 1.0);

                var statusTitle = ocrSub.Rows[0].TitleText;
                statusTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(statusTitle.DesiredSize.Width <= statusTitle.ActualWidth + 1.0);

                TrayContextMenuWindow? packsSub = ocrSub.OpenSubMenuAtIndexForTesting(1, activateChild: false);
                Assert.NotNull(packsSub);
                Assert.Equal(TrayContextMenuWindow.SubMenuMaxMenuWidthDip, packsSub!.MenuFrameBorder.MaxWidth);
                Assert.True(packsSub.ActualWidth > TrayContextMenuWindow.MaxMenuWidthDip);
                Assert.True(packsSub.ActualWidth <= TrayContextMenuWindow.SubMenuMaxMenuWidthDip + 1.0);

                var packTitle = packsSub.Rows[0].TitleText;
                packTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(packTitle.DesiredSize.Width <= packTitle.ActualWidth + 1.0);
            }
            finally
            {
                if (!menu.IsClosed)
                {
                    menu.CloseEntireMenuTree();
                }
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    private sealed class StubMonitorService : IMonitorService
    {
        private static readonly MonitorInfo Primary = new(
            @"\\.\DISPLAY1",
            new PixelRect(0, 0, 1920, 1080),
            new PixelRect(0, 0, 1920, 1040),
            96,
            96,
            IsPrimary: true);

        public IReadOnlyList<MonitorInfo> GetMonitors() => [Primary];

        public PixelRect GetVirtualScreenBounds() => Primary.PhysicalBounds;
    }
}
