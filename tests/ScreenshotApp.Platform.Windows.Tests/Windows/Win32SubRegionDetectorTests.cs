using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Interop;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Windows;

public sealed class Win32SubRegionDetectorTests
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
    public void WindowCandidateCollector_ProbeTargets_IncludesOpaqueFullscreenAndExcludesShellTransparentOwnProcessAndOccluded()
    {
        WindowCandidateCollector collector = new(excludedProcessId: 9999, VirtualDesktop, DualMonitors);

        // 1. 本进程窗口 -> 忽略
        WindowCandidateMetadata ownProcess = new(9999, "HwndWrapper", true, false, false, 0, false, new PixelRect(10, 10, 400, 300), WindowHandle: new nint(0x1001));
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in ownProcess));

        // 2. 透明点击穿透覆盖层 -> 忽略
        WindowCandidateMetadata clickThrough = new(
            3001,
            "HudOverlay",
            true,
            false,
            false,
            NativeMethods.WsExLayered | NativeMethods.WsExTransparent,
            false,
            Primary150.PhysicalBounds,
            WindowHandle: new nint(0x1002));
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in clickThrough));

        // 3. 前景不透明全屏应用（如覆盖整块主屏的 Antigravity/浏览器）-> Results 不画全屏蓝框，但纳入 ProbeTargets 且 IsFullscreenWindow=true
        WindowCandidateMetadata opaqueFullscreen = new(
            3002,
            "Chrome_WidgetWin_1",
            true,
            false,
            false,
            0,
            false,
            Primary150.PhysicalBounds,
            WindowHandle: new nint(0x1003));
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in opaqueFullscreen));

        // 4. 被主屏不透明全屏应用完全遮挡的后方窗口 -> 既不进 Results 也不进 ProbeTargets
        WindowCandidateMetadata occludedBehind = new(
            3003,
            "Notepad",
            true,
            false,
            false,
            0,
            false,
            new PixelRect(200, 200, 800, 600),
            WindowHandle: new nint(0x1004));
        Assert.Equal(WindowCandidateDecision.Skip, collector.ProcessCandidate(in occludedBehind));

        // 5. 副屏普通窗口 -> 正常纳入 Results 与 ProbeTargets（IsFullscreenWindow=false）
        PixelRect secondaryBounds = new(-1600, 100, 900, 600);
        WindowCandidateMetadata secondaryApp = new(
            3004,
            "CabinetWClass",
            true,
            false,
            false,
            0,
            false,
            secondaryBounds,
            WindowHandle: new nint(0x1005));
        Assert.Equal(WindowCandidateDecision.Accept, collector.ProcessCandidate(in secondaryApp));

        // 6. 桌面宿主 Progman / 含 SHELLDLL_DefView 的 WorkerW -> 截断枚举且不纳入 ProbeTargets
        WindowCandidateMetadata desktopWorkerW = new(
            1000,
            "WorkerW",
            true,
            false,
            false,
            0,
            false,
            VirtualDesktop,
            HasDesktopDefView: true,
            WindowHandle: new nint(0x1006));
        Assert.Equal(WindowCandidateDecision.StopEnumeration, collector.ProcessCandidate(in desktopWorkerW));

        Assert.Equal([secondaryBounds], collector.Results);
        Assert.Equal(2, collector.ProbeTargets.Count);

        Assert.Equal(new WindowProbeTarget(new nint(0x1003), "Chrome_WidgetWin_1", Primary150.PhysicalBounds, IsFullscreenWindow: true), collector.ProbeTargets[0]);
        Assert.Equal(new WindowProbeTarget(new nint(0x1005), "CabinetWClass", secondaryBounds, IsFullscreenWindow: false), collector.ProbeTargets[1]);
    }

    [Fact]
    public void ChildWindowRouting_FiltersIntermediateD3DWindowAndOrdersHighPriorityRenderHostsFirst()
    {
        PixelRect parentBounds = new(0, 0, 1920, 1080);
        ChildWindowCandidate[] children =
        [
            new(new nint(0x2001), "Intermediate D3D Window", new PixelRect(0, 0, 1920, 1080)),
            new(new nint(0x2002), "CustomPanelClass", new PixelRect(100, 100, 400, 300)),
            new(new nint(0x2003), "SysListView32", new PixelRect(0, 60, 1200, 900)),
            new(new nint(0x2004), "DirectUIHWND", new PixelRect(0, 50, 1920, 1030)),
            new(new nint(0x2005), "Chrome_RenderWidgetHostHWND", new PixelRect(0, 40, 1920, 1040)),
            new(new nint(0x2006), "Windows.UI.Core.CoreWindow", new PixelRect(0, 0, 1920, 1080)),
            new(new nint(0x2007), "SHELLDLL_DefView", new PixelRect(0, 60, 1500, 950)),
            new(new nint(0x2008), "Chrome_RenderWidgetHostHWND", new PixelRect(1200, 800, 500, 200)) // 不包含测试点 (200,200)
        ];

        IReadOnlyList<ChildWindowCandidate> orderedRoots = Win32SubRegionChildRouting.SelectOrderedProbeRootsAtPoint(
            children,
            parentBounds,
            physicalX: 200,
            physicalY: 200);

        Assert.Equal(6, orderedRoots.Count);
        Assert.DoesNotContain(orderedRoots, static c => c.ClassName == "Intermediate D3D Window");
        Assert.Equal("Chrome_RenderWidgetHostHWND", orderedRoots[0].ClassName);
        Assert.Equal("Windows.UI.Core.CoreWindow", orderedRoots[1].ClassName);
        Assert.Equal("DirectUIHWND", orderedRoots[2].ClassName);
        Assert.Equal("SHELLDLL_DefView", orderedRoots[3].ClassName);
        Assert.Equal("SysListView32", orderedRoots[4].ClassName);
        Assert.Equal("CustomPanelClass", orderedRoots[5].ClassName);

        IReadOnlyList<PixelRect> fallbackBounds = Win32SubRegionChildRouting.CollectFallbackChildBoundsAtPoint(
            children,
            parentBounds,
            physicalX: 200,
            physicalY: 200);
        Assert.Equal(6, fallbackBounds.Count);
        Assert.Equal(new PixelRect(100, 100, 400, 300), fallbackBounds[0]);
    }

    [Fact]
    public void Win32SubRegionProbeSession_LiveProbesAndDispose_ExitsMtaThreadWithZeroComAndGdiLeaks()
    {
        // 1. 空目标会话：真实启动 MTA 线程 + COM 初始化 + 发起探测 + Dispose 退出
        using (ManualResetEventSlim emptyDone = new(false))
        {
            SubRegionProbeResult? emptyResult = null;
            Win32SubRegionProbeSession emptySession = new([]);
            try
            {
                emptySession.RequestProbe(100, 100, r =>
                {
                    emptyResult = r;
                    emptyDone.Set();
                });
                Assert.True(emptyDone.Wait(TimeSpan.FromSeconds(2)), "Expected empty-target probe callback within 2s.");
                Assert.NotNull(emptyResult);
                Assert.True(emptyResult.WindowBounds.IsEmpty);
                Assert.Empty(emptyResult.HierarchyRects);
            }
            finally
            {
                emptySession.Dispose();
            }

            Assert.False(emptySession.IsWorkerThreadAlive);
            Assert.Equal(0, Win32UiaInterop.LiveComObjects);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }

        // 2. 真实桌面探测目标会话：无死锁、无泄漏，退出后 COM 指针与线程严格归零
        Win32MonitorService monitorService = new();
        Win32WindowDetector windowDetector = new(monitorService);
        Win32SubRegionDetector detector = new(windowDetector);
        IReadOnlyList<WindowProbeTarget> targets = detector.CaptureProbeTargets();

        Win32SubRegionProbeSession liveSession = (Win32SubRegionProbeSession)detector.CreateSession(targets);
        try
        {
            if (targets.Count > 0)
            {
                WindowProbeTarget first = targets[0];
                int probeX = first.VisibleBounds.Left + (first.VisibleBounds.Width / 2);
                int probeY = first.VisibleBounds.Top + (first.VisibleBounds.Height / 2);

                using ManualResetEventSlim probed = new(false);
                SubRegionProbeResult? liveResult = null;
                liveSession.RequestProbe(probeX, probeY, r =>
                {
                    liveResult = r;
                    probed.Set();
                });

                Assert.True(probed.Wait(TimeSpan.FromSeconds(3)), "Expected live UIA2 probe callback within 3s.");
                Assert.NotNull(liveResult);
                Assert.Equal(probeX, liveResult.QueryX);
                Assert.Equal(probeY, liveResult.QueryY);
            }
        }
        finally
        {
            liveSession.Dispose();
        }

        Assert.False(liveSession.IsWorkerThreadAlive);
        Assert.Equal(0, Win32UiaInterop.LiveComObjects);
        Assert.Equal(0, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public void ProbeCacheAndLeafEvaluation_RejectsComFailureOrTruncatedLeaf_AndUsesSmallestContainingInnermostRect()
    {
        // 1. COM 调用失败（findHr < 0 / lengthHr < 0）不得误标自然叶，且必须标记 probeFailed=true
        Assert.False(Win32SubRegionProbeSession.EvaluateTerminalLeafStatus(
            findHr: unchecked((int)0x80004005),
            lengthHr: 0,
            totalChildCount: 0,
            scannedChildCount: 0,
            budgetExceeded: false,
            foundMatchingChild: false,
            out bool findFailed));
        Assert.True(findFailed);

        Assert.False(Win32SubRegionProbeSession.EvaluateTerminalLeafStatus(
            findHr: 0,
            lengthHr: unchecked((int)0x80070005),
            totalChildCount: 0,
            scannedChildCount: 0,
            budgetExceeded: false,
            foundMatchingChild: false,
            out bool lengthFailed));
        Assert.True(lengthFailed);

        // 2. 子节点数超过单层上限被截断未命中，或预算耗尽，均不得标为自然叶
        Assert.False(Win32SubRegionProbeSession.EvaluateTerminalLeafStatus(
            findHr: 0,
            lengthHr: 0,
            totalChildCount: 200,
            scannedChildCount: 150,
            budgetExceeded: false,
            foundMatchingChild: false,
            out bool truncatedFailed));
        Assert.False(truncatedFailed);

        Assert.False(Win32SubRegionProbeSession.EvaluateTerminalLeafStatus(
            findHr: 0,
            lengthHr: 0,
            totalChildCount: 10,
            scannedChildCount: 4,
            budgetExceeded: true,
            foundMatchingChild: false,
            out bool budgetFailed));
        Assert.False(budgetFailed);

        // 3. COM 成功且无子元素 / 完整遍历所有子节点无命中 -> 确认为自然叶
        Assert.True(Win32SubRegionProbeSession.EvaluateTerminalLeafStatus(
            findHr: 0,
            lengthHr: 0,
            totalChildCount: 0,
            scannedChildCount: 0,
            budgetExceeded: false,
            foundMatchingChild: false,
            out bool emptyChildFailed));
        Assert.False(emptyChildFailed);

        Assert.True(Win32SubRegionProbeSession.EvaluateTerminalLeafStatus(
            findHr: 0,
            lengthHr: 0,
            totalChildCount: 12,
            scannedChildCount: 12,
            budgetExceeded: false,
            foundMatchingChild: false,
            out bool fullScanFailed));
        Assert.False(fullScanFailed);

        // 4. UIA 仅命中外层大窗 + EnumChildWindows 命中更小子按钮时，合并按面积升序且缓存 InnermostRect 取小按钮
        PixelRect outerWindow = new(0, 0, 1000, 700);
        PixelRect smallButton = new(100, 100, 80, 30);
        List<PixelRect> merged = Win32SubRegionProbeSession.BuildMergedHierarchy([outerWindow], [smallButton]);
        Assert.Equal([smallButton, outerWindow], merged);

        Win32SubRegionProbeSession.CachedProbeEntry entry = Win32SubRegionProbeSession.CreateCacheEntry(
            physicalX: 179,
            physicalY: 115,
            merged,
            reachedNaturalLeaf: true);
        Assert.Equal(smallButton, entry.InnermostRect);
        Assert.True(entry.IsCompactNaturalLeaf);

        // 光标仍在小按钮内 -> 命中缓存；微移 3px 离开小按钮（但仍在大窗内）-> 绝不误命中
        Assert.True(Win32SubRegionProbeSession.MatchesCacheEntry(in entry, 120, 115));
        Assert.False(Win32SubRegionProbeSession.MatchesCacheEntry(in entry, 182, 115));
    }
}
