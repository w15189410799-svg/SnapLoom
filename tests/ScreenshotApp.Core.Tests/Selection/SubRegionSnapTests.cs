using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Selection;

public sealed class SubRegionSnapTests
{
    private static readonly MonitorInfo PrimaryMonitor = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    private static readonly PixelRect VirtualBounds = PrimaryMonitor.PhysicalBounds;
    private static readonly MonitorInfo[] Monitors = [PrimaryMonitor];

    [Fact]
    public void NormalizeHierarchy_ClipsOverflowFiltersTinyNoiseMergesNearDuplicatesAndPreservesOuterWindow()
    {
        PixelRect windowBounds = new(100, 100, 1000, 700);
        PixelRect[] raw =
        [
            new(150, 150, 8, 8),               // < 12x12 噪点 -> 过滤
            new(150, 150, 11, 40),             // 宽 < 12 -> 过滤
            new(140, 140, 120, 40),            // 有效按钮
            new(138, 139, 123, 42),            // 与按钮位置与尺寸差 <= 4px -> 近重复合并
            new(50, 120, 1400, 900),           // Chromium 滚动溢框 -> 裁剪到 windowBounds 交集 (100,120,1000,680)
            new(102, 101, 996, 698)            // 与 windowBounds 差 <= 4px -> 收敛为精准外层窗框
        ];

        IReadOnlyList<PixelRect> normalized = SubRegionSnapMath.NormalizeHierarchy(
            raw,
            windowBounds,
            VirtualBounds,
            isFullscreenWindow: false,
            Monitors);

        Assert.Equal(3, normalized.Count);
        Assert.Equal(new PixelRect(138, 139, 123, 42), normalized[0]);
        Assert.Equal(new PixelRect(100, 120, 1000, 680), normalized[1]);
        Assert.Equal(windowBounds, normalized[2]);
    }

    [Fact]
    public void NormalizeHierarchy_FullscreenWindow_StripsFullMonitorShellWhenSubRegionsExist()
    {
        PixelRect fullMonitor = PrimaryMonitor.PhysicalBounds;
        PixelRect button = new(200, 120, 140, 36);
        PixelRect panel = new(40, 60, 600, 900);
        PixelRect fullNearDup = new(2, 2, 1916, 1076);

        IReadOnlyList<PixelRect> normalized = SubRegionSnapMath.NormalizeHierarchy(
            [button, panel, fullNearDup, fullMonitor],
            fullMonitor,
            VirtualBounds,
            isFullscreenWindow: true,
            Monitors);

        Assert.Equal([button, panel], normalized);
    }

    [Fact]
    public void NormalizeHierarchy_FullscreenWindow_ReturnsEmptyWhenNoSubRegionBelowAreaThreshold()
    {
        PixelRect fullMonitor = PrimaryMonitor.PhysicalBounds;
        // 1900x1060 面积占 1920x1080 的 97.1% (>= 92%)，不构成有效子区域
        PixelRect nearFullCanvas = new(10, 10, 1900, 1060);

        IReadOnlyList<PixelRect> normalized = SubRegionSnapMath.NormalizeHierarchy(
            [nearFullCanvas, fullMonitor],
            fullMonitor,
            VirtualBounds,
            isFullscreenWindow: true,
            Monitors);

        Assert.Empty(normalized);
    }

    [Fact]
    public void NormalizeHierarchy_CapsDepthAtMaxHierarchyDepth_KeepingInnermostAndOutermost()
    {
        PixelRect windowBounds = new(100, 100, 1000, 800);
        List<PixelRect> raw = [];
        for (int i = 0; i < 16; i++)
        {
            raw.Add(new PixelRect(120, 120, 40 + (i * 50), 30 + (i * 40)));
        }

        IReadOnlyList<PixelRect> normalized = SubRegionSnapMath.NormalizeHierarchy(
            raw,
            windowBounds,
            VirtualBounds,
            isFullscreenWindow: false,
            Monitors);

        Assert.Equal(SubRegionSnapMath.MaxHierarchyDepth, normalized.Count);
        Assert.Equal(raw[0], normalized[0]);
        Assert.Equal(windowBounds, normalized[^1]);
    }

    [Fact]
    public void SelectionSessionState_ApplySubRegionHierarchy_UpdatesHoverAndIgnoresStaleOrNonHoverResults()
    {
        PixelRect windowBounds = new(100, 100, 800, 600);
        PixelRect card = new(140, 140, 300, 200);
        PixelRect button = new(160, 160, 100, 36);

        SelectionSessionState state = new(VirtualBounds, Monitors, [windowBounds]);
        state.OnPointerMove(200, 175);
        Assert.Equal(windowBounds, state.HoveredWindow);
        Assert.Equal(0, state.SnapHierarchyCount);

        SubRegionProbeResult fresh = new(200, 175, windowBounds, IsFullscreenWindow: false, [button, card, windowBounds]);
        Assert.True(state.ApplySubRegionHierarchy(fresh));
        Assert.Equal(button, state.HoveredWindow);
        Assert.Equal(3, state.SnapHierarchyCount);
        Assert.Equal(0, state.SnapHierarchyIndex);

        // 幂等重复结果不触发冗余重绘
        Assert.False(state.ApplySubRegionHierarchy(fresh));

        // 鼠标大幅移离查询点且不在原主子块内 -> 过时结果被静默丢弃
        state.OnPointerMove(700, 500);
        Assert.Equal(windowBounds, state.HoveredWindow);
        Assert.Equal(0, state.SnapHierarchyCount);
        Assert.False(state.ApplySubRegionHierarchy(fresh, maxCursorDriftPixels: 16));
        Assert.Equal(windowBounds, state.HoveredWindow);
        Assert.Equal(0, state.SnapHierarchyCount);

        // 进入拖拽态/选中态后，迟到异步回调严格忽略
        state.OnLeftButtonDown(300, 300);
        state.OnPointerMove(500, 450);
        Assert.Equal(SelectionPhase.DraggingNew, state.Phase);
        Assert.False(state.ApplySubRegionHierarchy(new SubRegionProbeResult(500, 450, windowBounds, false, [card])));

        state.OnLeftButtonUp(500, 450);
        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.False(state.ApplySubRegionHierarchy(new SubRegionProbeResult(500, 450, windowBounds, false, [card])));
    }

    [Fact]
    public void SelectionSessionState_StepSnapHierarchy_BidirectionalClampingJitterLockAndLargeMoveUnlock()
    {
        PixelRect windowBounds = new(100, 100, 900, 650);
        PixelRect panel = new(120, 130, 520, 420);
        PixelRect card = new(140, 150, 260, 140);
        PixelRect button = new(160, 170, 90, 34);

        SelectionSessionState state = new(VirtualBounds, Monitors, [windowBounds]);
        state.OnPointerMove(200, 185);
        Assert.True(state.ApplySubRegionHierarchy(
            new SubRegionProbeResult(200, 185, windowBounds, false, [button, card, panel, windowBounds])));
        Assert.Equal(4, state.SnapHierarchyCount);
        Assert.Equal(0, state.SnapHierarchyIndex);
        Assert.Equal(button, state.HoveredWindow);

        // 边界钳位：已在最内层 0 时继续向内缩返回 false
        Assert.False(state.StepSnapHierarchy(-1));
        Assert.Equal(0, state.SnapHierarchyIndex);

        // 向外扩父层：button -> card -> panel -> windowBounds
        Assert.True(state.StepSnapHierarchy(1));
        Assert.Equal(1, state.SnapHierarchyIndex);
        Assert.Equal(card, state.HoveredWindow);

        Assert.True(state.StepSnapHierarchy(1));
        Assert.Equal(2, state.SnapHierarchyIndex);
        Assert.Equal(panel, state.HoveredWindow);

        Assert.True(state.StepSnapHierarchy(1));
        Assert.Equal(3, state.SnapHierarchyIndex);
        Assert.Equal(windowBounds, state.HoveredWindow);

        // 已达最外层边界继续外扩返回 false
        Assert.False(state.StepSnapHierarchy(1));
        Assert.Equal(3, state.SnapHierarchyIndex);

        // 向内缩一层回 panel，并验证 <= 3px 轻微抖动期间不解锁也不被迟到探测覆盖
        Assert.True(state.StepSnapHierarchy(-1));
        Assert.Equal(2, state.SnapHierarchyIndex);
        Assert.Equal(panel, state.HoveredWindow);

        state.OnPointerMove(203, 187);
        Assert.Equal(2, state.SnapHierarchyIndex);
        Assert.Equal(panel, state.HoveredWindow);
        Assert.False(state.ApplySubRegionHierarchy(
            new SubRegionProbeResult(203, 187, windowBounds, false, [button, card, panel, windowBounds])));
        Assert.Equal(panel, state.HoveredWindow);

        // 大幅移动光标（> 3px）自动解锁并清空旧层级，允许新点位重探生效
        state.OnPointerMove(240, 210);
        Assert.Equal(0, state.SnapHierarchyCount);
        Assert.Equal(windowBounds, state.HoveredWindow);
        Assert.True(state.ApplySubRegionHierarchy(
            new SubRegionProbeResult(240, 210, windowBounds, false, [card, panel, windowBounds])));
        Assert.Equal(3, state.SnapHierarchyCount);
        Assert.Equal(0, state.SnapHierarchyIndex);
        Assert.Equal(card, state.HoveredWindow);
    }

    [Fact]
    public void SelectionSessionState_ClickAndDoubleClick_LockAndConfirmSnappedSubRegion()
    {
        // 全屏应用（snapCandidates 为空）下通过子区域探测吸附内部面板并单/双击锁定
        PixelRect fullMonitor = PrimaryMonitor.PhysicalBounds;
        PixelRect innerPanel = new(300, 180, 620, 400);
        PixelRect innerCard = new(340, 220, 280, 140);

        SelectionSessionState state = new(VirtualBounds, Monitors, []);
        state.OnPointerMove(400, 260);
        Assert.True(state.HoveredWindow.IsEmpty);

        Assert.True(state.ApplySubRegionHierarchy(
            new SubRegionProbeResult(400, 260, fullMonitor, IsFullscreenWindow: true, [innerCard, innerPanel, fullMonitor])));
        Assert.Equal(2, state.SnapHierarchyCount);
        Assert.Equal(innerCard, state.HoveredWindow);

        // 滚轮/Tab 外扩至 innerPanel 后单击锁定
        Assert.True(state.StepSnapHierarchy(1));
        Assert.Equal(innerPanel, state.HoveredWindow);

        state.OnLeftButtonDown(400, 260);
        state.OnLeftButtonUp(400, 260);
        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(innerPanel, state.Selection);
        Assert.Equal(0, state.SnapHierarchyCount);

        // 右键取消回 HoverDetect 并清理层级
        SelectionAction clear = state.OnRightButtonClick();
        Assert.Equal(SelectionActionKind.ClearSelection, clear.Kind);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.Equal(0, state.SnapHierarchyCount);

        // 再次吸附后双击直接确认当前子区域
        Assert.True(state.ApplySubRegionHierarchy(
            new SubRegionProbeResult(400, 260, fullMonitor, IsFullscreenWindow: true, [innerCard, innerPanel, fullMonitor])));
        SelectionAction confirm = state.OnLeftDoubleClick(400, 260);
        Assert.Equal(SelectionActionKind.ConfirmSelection, confirm.Kind);
        Assert.Equal(innerCard, confirm.Selection);
    }

    [Fact]
    public void SelectionSessionState_ApplySubRegionHierarchy_DropsStaleAdjacentControlWithinDriftRadius()
    {
        PixelRect windowBounds = new(100, 100, 800, 600);
        PixelRect buttonA = new(160, 160, 40, 30);
        PixelRect buttonB = new(204, 160, 40, 30);

        SelectionSessionState state = new(VirtualBounds, Monitors, [windowBounds]);
        state.OnPointerMove(198, 175);
        Assert.Equal(windowBounds, state.HoveredWindow);

        // 光标仅右移 10px（<= 16px 默认漂移阈值），但已离开 buttonA 进入相邻 buttonB
        state.OnPointerMove(208, 175);
        SubRegionProbeResult staleButtonA = new(198, 175, windowBounds, IsFullscreenWindow: false, [buttonA, windowBounds]);
        Assert.False(state.ApplySubRegionHierarchy(staleButtonA, maxCursorDriftPixels: 16));
        Assert.Equal(windowBounds, state.HoveredWindow);
        Assert.Equal(0, state.SnapHierarchyCount);

        // 新的 buttonB 结果包含当前光标，正常生效
        SubRegionProbeResult freshButtonB = new(208, 175, windowBounds, IsFullscreenWindow: false, [buttonB, windowBounds]);
        Assert.True(state.ApplySubRegionHierarchy(freshButtonB, maxCursorDriftPixels: 16));
        Assert.Equal(buttonB, state.HoveredWindow);
        Assert.Equal(2, state.SnapHierarchyCount);
    }

    [Fact]
    public void SelectionSessionState_ApplySubRegionHierarchy_NeverAllowsBehindFullscreenOrOtherWindowToOverrideFrontWindow()
    {
        PixelRect fullMonitor = PrimaryMonitor.PhysicalBounds;
        PixelRect behindPanel = new(100, 100, 1200, 800);
        PixelRect frontWindow = new(400, 300, 400, 300);
        PixelRect otherWindow = new(900, 300, 300, 300);

        // 前层普通窗口 frontWindow 覆盖在后层全屏应用（不进入 _snapCandidates）上方
        SelectionSessionState state = new(VirtualBounds, Monitors, [frontWindow, otherWindow]);
        state.OnPointerMove(420, 350);
        Assert.Equal(frontWindow, state.HoveredWindow);

        // 1. 后层全屏底窗返回非空面板（即使包含当前光标 (420,350)），绝不能覆写前层普通窗
        SubRegionProbeResult behindFullscreenNonEmpty = new(
            380,
            350,
            fullMonitor,
            IsFullscreenWindow: true,
            [behindPanel, fullMonitor]);
        Assert.False(state.ApplySubRegionHierarchy(behindFullscreenNonEmpty));
        Assert.Equal(frontWindow, state.HoveredWindow);

        // 2. 后层全屏底窗返回空层级，绝不能把已吸附上的前层普通窗抹成 Empty
        SubRegionProbeResult behindFullscreenEmpty = new(
            395,
            350,
            fullMonitor,
            IsFullscreenWindow: true,
            []);
        Assert.False(state.ApplySubRegionHierarchy(behindFullscreenEmpty));
        Assert.Equal(frontWindow, state.HoveredWindow);

        // 3. 另一顶层窗口或桌面空白处的迟到结果同样不得覆盖 frontWindow
        Assert.False(state.ApplySubRegionHierarchy(new SubRegionProbeResult(420, 350, otherWindow, false, [otherWindow])));
        Assert.False(state.ApplySubRegionHierarchy(new SubRegionProbeResult(410, 350, PixelRect.Empty, false, [])));
        Assert.Equal(frontWindow, state.HoveredWindow);
    }

    [Fact]
    public void AppConfig_EnableSmartSubRegionSnap_DefaultsTrueCompatWithLegacyJsonAndRoundTripsFalse()
    {
        Assert.True(AppConfig.CreateDefault().EnableSmartSubRegionSnap);

        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_SubRegionCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            // 旧版 config.json 缺少 enableSmartSubRegionSnap 字段 -> 向后兼容平滑默认 true
            File.WriteAllText(configPath, """{"schemaVersion":1,"idleDestroyTimeoutSeconds":300}""");
            AppConfigLoadResult legacy = store.Load();
            Assert.True(legacy.LoadedFromDisk);
            Assert.True(legacy.Config.EnableSmartSubRegionSnap);

            // 显式关闭后持久化往返严格保留 false
            AppConfig disabled = legacy.Config with { EnableSmartSubRegionSnap = false };
            store.Save(disabled);

            AppConfigLoadResult reloaded = store.Load();
            Assert.True(reloaded.LoadedFromDisk);
            Assert.False(reloaded.Config.EnableSmartSubRegionSnap);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
