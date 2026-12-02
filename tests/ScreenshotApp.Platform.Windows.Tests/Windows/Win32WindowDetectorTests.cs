using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Interop;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Windows;

public sealed class Win32WindowDetectorTests
{
    private static readonly PixelRect VirtualDesktop = new(-1920, 0, 4480, 1600);

    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1540),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo LeftSecondary = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 0, 1920, 1080),
        new PixelRect(-1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    private static readonly MonitorInfo[] DualMonitors = [Primary150, LeftSecondary];

    [Fact]
    public void WindowCandidateFilter_RejectsCloakedMinimizedSelfAndTransparentWindows()
    {
        PixelRect normalBounds = new(100, 100, 800, 600);

        // Cloaked UWP/virtual-desktop window
        WindowCandidateMetadata cloaked = new(1001, "ApplicationFrameWindow", true, false, IsCloaked: true, 0, false, normalBounds);
        Assert.False(WindowCandidateFilter.TryAcceptCandidate(in cloaked, 9999, VirtualDesktop, out _));

        // Minimized window
        WindowCandidateMetadata iconic = new(1001, "Chrome_WidgetWin_1", true, IsIconic: true, false, 0, false, normalBounds);
        Assert.False(WindowCandidateFilter.TryAcceptCandidate(in iconic, 9999, VirtualDesktop, out _));

        // Own process window
        WindowCandidateMetadata ownProcess = new(9999, "HwndWrapper", true, false, false, 0, false, normalBounds);
        Assert.False(WindowCandidateFilter.TryAcceptCandidate(in ownProcess, 9999, VirtualDesktop, out _));

        // Desktop Progman / WorkerW
        WindowCandidateMetadata desktop = new(1001, "Progman", true, false, false, 0, false, VirtualDesktop);
        Assert.False(WindowCandidateFilter.TryAcceptCandidate(in desktop, 9999, VirtualDesktop, out _));

        // Fully transparent layered ghost window
        WindowCandidateMetadata ghost = new(1001, "SomeOverlay", true, false, false, NativeMethods.WsExLayered, IsFullyTransparentLayered: true, normalBounds);
        Assert.False(WindowCandidateFilter.TryAcceptCandidate(in ghost, 9999, VirtualDesktop, out _));

        // Click-through overlay window
        WindowCandidateMetadata clickThrough = new(1001, "HudWindow", true, false, false, NativeMethods.WsExLayered | NativeMethods.WsExTransparent, false, normalBounds);
        Assert.False(WindowCandidateFilter.TryAcceptCandidate(in clickThrough, 9999, VirtualDesktop, out _));
    }

    [Fact]
    public void WindowCandidateFilter_AcceptsTaskbarAndNegativeCoordinateWindowsAndClampsToVirtualScreen()
    {
        // Primary taskbar (even when carrying WS_EX_TOOLWINDOW)
        PixelRect taskbarBounds = new(0, 1540, 2560, 60);
        WindowCandidateMetadata taskbar = new(
            500,
            "Shell_TrayWnd",
            IsVisible: true,
            IsIconic: false,
            IsCloaked: false,
            ExStyle: NativeMethods.WsExToolWindow,
            IsFullyTransparentLayered: false,
            Bounds: taskbarBounds);

        Assert.True(WindowCandidateFilter.TryAcceptCandidate(in taskbar, 9999, VirtualDesktop, out PixelRect acceptedTaskbar));
        Assert.Equal(taskbarBounds, acceptedTaskbar);

        // Secondary monitor negative-coordinate window partially extending beyond left edge
        PixelRect offEdge = new(-2000, 100, 600, 500);
        WindowCandidateMetadata negativeWin = new(1234, "CabinetWClass", true, false, false, 0, false, offEdge);

        Assert.True(WindowCandidateFilter.TryAcceptCandidate(in negativeWin, 9999, VirtualDesktop, out PixelRect clamped));
        Assert.Equal(new PixelRect(-1920, 100, 520, 500), clamped);
    }

    [Fact]
    public void WindowCandidateFilter_StopsAtDesktopHost_AndRejectsWallpaperAndFullscreenOverlays()
    {
        // 1. Progman 或含 SHELLDLL_DefView 的 WorkerW 属于桌面宿主 -> 必须返回 StopEnumeration 以截断下方动态壁纸窗
        WindowCandidateMetadata progman = new(1001, "Progman", true, false, false, 0, false, Primary150.PhysicalBounds);
        Assert.Equal(
            WindowCandidateDecision.StopEnumeration,
            WindowCandidateFilter.EvaluateCandidate(in progman, 9999, VirtualDesktop, DualMonitors, out _));

        WindowCandidateMetadata desktopWorkerW = new(1001, "WorkerW", true, false, false, 0, false, Primary150.PhysicalBounds, HasDesktopDefView: true);
        Assert.Equal(
            WindowCandidateDecision.StopEnumeration,
            WindowCandidateFilter.EvaluateCandidate(in desktopWorkerW, 9999, VirtualDesktop, DualMonitors, out _));

        // 不含 SHELLDLL_DefView 的普通 WorkerW 仅跳过，不误截断枚举
        WindowCandidateMetadata plainWorkerW = new(1001, "WorkerW", true, false, false, 0, false, new PixelRect(0, 0, 300, 200), HasDesktopDefView: false);
        Assert.Equal(
            WindowCandidateDecision.Skip,
            WindowCandidateFilter.EvaluateCandidate(in plainWorkerW, 9999, VirtualDesktop, DualMonitors, out _));

        // 2. 排在桌面之上的全屏动态壁纸引擎窗（单屏或跨屏拉伸）-> Skip
        WindowCandidateMetadata wallpaperSingle = new(2001, "SDL_app", true, false, false, 0, false, Primary150.PhysicalBounds);
        Assert.Equal(
            WindowCandidateDecision.Skip,
            WindowCandidateFilter.EvaluateCandidate(in wallpaperSingle, 9999, VirtualDesktop, DualMonitors, out _));

        WindowCandidateMetadata wallpaperSpanning = new(2002, "Chrome_WidgetWin_1", true, false, false, 0, false, VirtualDesktop);
        Assert.Equal(
            WindowCandidateDecision.Skip,
            WindowCandidateFilter.EvaluateCandidate(in wallpaperSpanning, 9999, VirtualDesktop, DualMonitors, out _));

        // 3. 覆盖工作区且带 WS_EX_NOACTIVATE / WS_EX_TOOLWINDOW 的桌面整理或壁纸辅助窗 -> Skip
        WindowCandidateMetadata desktopOrganizer = new(
            2003,
            "DesktopOrganizerWnd",
            true,
            false,
            false,
            NativeMethods.WsExToolWindow,
            false,
            Primary150.WorkAreaBounds);
        Assert.Equal(
            WindowCandidateDecision.Skip,
            WindowCandidateFilter.EvaluateCandidate(in desktopOrganizer, 9999, VirtualDesktop, DualMonitors, out _));

        // 4. 系统幽灵壳窗（ForegroundStaging / Shell_LightDismissOverlay / Shell_Dim）-> Skip
        WindowCandidateMetadata lightDismiss = new(1001, "Shell_LightDismissOverlay", true, false, false, 0, false, new PixelRect(0, 0, 800, 600));
        Assert.Equal(
            WindowCandidateDecision.Skip,
            WindowCandidateFilter.EvaluateCandidate(in lightDismiss, 9999, VirtualDesktop, DualMonitors, out _));

        // 5. 常规最大化应用窗口（工作区大小，不带 ToolWindow / NoActivate）-> 保留 Accept
        WindowCandidateMetadata maximizedApp = new(
            3001,
            "Chrome_WidgetWin_1",
            true,
            false,
            false,
            0,
            false,
            Primary150.WorkAreaBounds);
        Assert.Equal(
            WindowCandidateDecision.Accept,
            WindowCandidateFilter.EvaluateCandidate(in maximizedApp, 9999, VirtualDesktop, DualMonitors, out PixelRect acceptedMaximized));
        Assert.Equal(Primary150.WorkAreaBounds, acceptedMaximized);

        // 6. 任务栏仍正常保留 Accept
        PixelRect taskbarBounds = new(0, 1540, 2560, 60);
        WindowCandidateMetadata taskbar = new(500, "Shell_TrayWnd", true, false, false, NativeMethods.WsExToolWindow, false, taskbarBounds);
        Assert.Equal(
            WindowCandidateDecision.Accept,
            WindowCandidateFilter.EvaluateCandidate(in taskbar, 9999, VirtualDesktop, DualMonitors, out PixelRect acceptedTaskbar));
        Assert.Equal(taskbarBounds, acceptedTaskbar);
    }

    [Fact]
    public void WindowCandidateCollector_TracksOpaqueFullscreenOcclusionAcrossMonitors_WithoutBlockingAuxiliaryOverlays()
    {
        WindowCandidateCollector collector = new(9999, VirtualDesktop, DualMonitors);

        // 1. 排在全屏应用之上的主屏前景小浮窗 -> 正常保留
        PixelRect foregroundPopup = new(100, 100, 320, 220);
        WindowCandidateMetadata popupMeta = new(3001, "PopupWnd", true, false, false, 0, false, foregroundPopup);
        Assert.Equal(WindowCandidateDecision.Accept, collector.ProcessCandidate(in popupMeta));

        // 2. 带 WS_EX_LAYERED / WS_EX_NOACTIVATE / WS_EX_TOOLWINDOW 的全屏辅助覆盖层 -> 仅 Skip，不得遮挡后层正常窗口
        WindowCandidateMetadata layeredHud = new(
            3002,
            "GameOverlayHud",
            true,
            false,
            false,
            NativeMethods.WsExLayered,
            false,
            Primary150.PhysicalBounds);
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in layeredHud));

        PixelRect visibleUnderHud = new(1200, 200, 500, 360);
        WindowCandidateMetadata visibleUnderHudMeta = new(3003, "NormalApp", true, false, false, 0, false, visibleUnderHud);
        Assert.Equal(WindowCandidateDecision.Accept, collector.ProcessCandidate(in visibleUnderHudMeta));

        // 3. 主屏不透明全屏应用（如 F11 全屏或自动隐藏任务栏下的最大化窗口）-> 不返回外圈蓝框，但标记主屏已遮挡，且继续枚举副屏
        WindowCandidateMetadata opaquePrimaryFullscreen = new(
            3004,
            "Chrome_WidgetWin_1",
            true,
            false,
            false,
            0,
            false,
            Primary150.PhysicalBounds);
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in opaquePrimaryFullscreen));

        // 4. 被主屏全屏应用遮挡的同屏后层小窗与任务栏 -> 必须 Skip，杜绝透视吸附
        WindowCandidateMetadata hiddenPrimaryApp = new(3005, "Notepad", true, false, false, 0, false, new PixelRect(400, 400, 600, 400));
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in hiddenPrimaryApp));

        WindowCandidateMetadata hiddenPrimaryTaskbar = new(500, "Shell_TrayWnd", true, false, false, NativeMethods.WsExToolWindow, false, new PixelRect(0, 1540, 2560, 60));
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in hiddenPrimaryTaskbar));

        // 5. 跨屏窗口横跨“已遮挡主屏”与“未遮挡副屏” -> 仅保留未遮挡副屏侧可见切片，不延伸入主屏全屏区
        PixelRect spanningApp = new(-600, 150, 1200, 500);
        WindowCandidateMetadata spanningMeta = new(3006, "SpanningEditor", true, false, false, 0, false, spanningApp);
        Assert.Equal(WindowCandidateDecision.Accept, collector.ProcessCandidate(in spanningMeta));

        // 6. 另一块未全屏副屏上的正常应用窗 -> 不受主屏全屏影响，完整保留
        PixelRect secondaryApp = new(-1600, 120, 800, 600);
        WindowCandidateMetadata secondaryMeta = new(3007, "SecondaryIde", true, false, false, 0, false, secondaryApp);
        Assert.Equal(WindowCandidateDecision.Accept, collector.ProcessCandidate(in secondaryMeta));

        // 7. 副屏也出现不透明全屏窗口 -> 全部显示器均被遮挡，立即 StopEnumeration 提前终止
        WindowCandidateMetadata opaqueSecondaryFullscreen = new(
            3008,
            "VideoPlayerWnd",
            true,
            false,
            false,
            0,
            false,
            LeftSecondary.PhysicalBounds);
        Assert.Equal(WindowCandidateDecision.StopEnumeration, collector.ProcessCandidate(in opaqueSecondaryFullscreen));

        Assert.Equal(
            [
                foregroundPopup,
                visibleUnderHud,
                new PixelRect(-600, 150, 600, 500),
                secondaryApp
            ],
            collector.Results);
    }

    [Fact]
    public void GetVisibleWindowBounds_LiveDesktop_ReturnsValidBoundsInsideVirtualDesktop()
    {
        Win32MonitorService monitorService = new();
        IReadOnlyList<MonitorInfo> monitors = monitorService.GetMonitors();
        PixelRect virtualBounds = monitorService.GetVirtualScreenBounds();
        Win32WindowDetector detector = new(monitorService);

        IReadOnlyList<PixelRect> windows = detector.GetVisibleWindowBounds();

        Assert.NotNull(windows);
        foreach (PixelRect rect in windows)
        {
            Assert.False(rect.IsEmpty);
            Assert.True(rect.Width > 1 && rect.Height > 1);
            Assert.True(rect.Left >= virtualBounds.Left);
            Assert.True(rect.Top >= virtualBounds.Top);
            Assert.True(rect.Right <= virtualBounds.Right);
            Assert.True(rect.Bottom <= virtualBounds.Bottom);

            foreach (MonitorInfo monitor in monitors)
            {
                bool coversFullMonitor = rect.Left <= monitor.PhysicalBounds.Left &&
                                         rect.Top <= monitor.PhysicalBounds.Top &&
                                         rect.Right >= monitor.PhysicalBounds.Right &&
                                         rect.Bottom >= monitor.PhysicalBounds.Bottom;
                Assert.False(coversFullMonitor, $"Full-monitor window {rect} should not be returned as snap candidate for monitor {monitor.PhysicalBounds}.");
            }
        }
    }
}
