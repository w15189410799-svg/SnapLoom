using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Selection;

public sealed class SelectionSessionStateTests
{
    private static readonly MonitorInfo LeftSecondary = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 0, 1920, 1080),
        new PixelRect(-1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1540),
        144,
        144,
        IsPrimary: true);

    private static readonly PixelRect VirtualBounds = new(-1920, 0, 4480, 1600);

    [Fact]
    public void HoverDetect_SnapsTopmostZOrderWindow_AndReturnsEmptyOnBlankDesktop()
    {
        PixelRect frontDialog = new(400, 300, 500, 350);
        PixelRect backWindow = new(100, 100, 1200, 900);
        SelectionSessionState state = CreateState(frontDialog, backWindow);

        state.OnPointerMove(500, 400);
        Assert.Equal(frontDialog, state.HoveredWindow);
        Assert.Equal(frontDialog, state.ActiveHighlightRect);

        state.OnPointerMove(150, 150);
        Assert.Equal(backWindow, state.HoveredWindow);

        // 空白桌面落在负坐标副屏上 -> 不再兜底吸附全屏，避免屏幕外圈刺眼蓝框
        state.OnPointerMove(-500, 500);
        Assert.True(state.HoveredWindow.IsEmpty);
        Assert.True(state.ActiveHighlightRect.IsEmpty);

        // 空白桌面无吸附目标时直接按确认/保存/贴图/入队返回 None，右键直接退出
        Assert.Equal(SelectionActionKind.None, state.OnConfirmRequested().Kind);
        Assert.Equal(SelectionActionKind.None, state.OnSaveRequested().Kind);
        Assert.Equal(SelectionActionKind.None, state.OnPinRequested().Kind);
        Assert.Equal(SelectionActionKind.None, state.OnEnqueueRequested().Kind);
        Assert.Equal(SelectionActionKind.ExitSession, state.OnRightButtonClick().Kind);
    }

    [Fact]
    public void HoverDetect_BlankLeftClick_SelectsCurrentMonitorFullscreenWithoutRestoringHoverBlueBox()
    {
        PixelRect smallDialog = new(400, 300, 500, 350);
        PixelRect primaryWallpaper = Primary150.PhysicalBounds;
        SelectionSessionState state = CreateState(smallDialog, primaryWallpaper);

        // 1. 悬停主屏空白/壁纸处：绝不恢复全屏蓝框
        state.OnPointerMove(1800, 1200);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.HoveredWindow.IsEmpty);
        Assert.True(state.ActiveHighlightRect.IsEmpty);

        // 主屏空白处短单击（允许微抖 < 4px）-> 选中主屏整块物理矩形进入 Selected
        state.OnLeftButtonDown(1800, 1200);
        state.OnPointerMove(1802, 1201);
        state.OnLeftButtonUp(1802, 1201);
        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(Primary150.PhysicalBounds, state.Selection);

        // 右键清空回到 HoverDetect 后仍无全屏蓝框
        Assert.Equal(SelectionActionKind.ClearSelection, state.OnRightButtonClick().Kind);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.HoveredWindow.IsEmpty);

        // 2. 移至负坐标副屏空白处：悬停仍无蓝框，短单击选中负坐标副屏物理矩形
        state.OnPointerMove(-500, 500);
        Assert.True(state.HoveredWindow.IsEmpty);
        Assert.True(state.ActiveHighlightRect.IsEmpty);

        state.OnLeftButtonDown(-500, 500);
        state.OnLeftButtonUp(-500, 500);
        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(LeftSecondary.PhysicalBounds, state.Selection);
    }

    [Fact]
    public void HoverDetect_BlankDoubleClick_ConfirmsCurrentMonitorFullscreenOnPrimaryAndNegativeSecondary()
    {
        PixelRect smallDialog = new(400, 300, 500, 350);
        PixelRect fullscreenAppOnPrimary = Primary150.PhysicalBounds;
        PixelRect hiddenBehindFullscreen = new(1200, 800, 500, 300);

        // 1. 直接在 HoverDetect 主屏全屏覆盖处双击 -> 直接确认主屏全屏（绝不透视后层小窗）
        SelectionSessionState directPrimary = CreateState(smallDialog, fullscreenAppOnPrimary, hiddenBehindFullscreen);
        directPrimary.OnPointerMove(1300, 900);
        Assert.True(directPrimary.HoveredWindow.IsEmpty);

        SelectionAction primaryAction = directPrimary.OnLeftDoubleClick(1300, 900);
        Assert.Equal(SelectionActionKind.ConfirmSelection, primaryAction.Kind);
        Assert.Equal(Primary150.PhysicalBounds, primaryAction.Selection);
        Assert.Equal(SelectionPhase.Selected, directPrimary.Phase);

        // 2. 直接在 HoverDetect 负坐标副屏空白处双击 -> 直接确认负坐标副屏全屏
        SelectionSessionState directSecondary = CreateState(smallDialog);
        SelectionAction secondaryAction = directSecondary.OnLeftDoubleClick(-640, 420);
        Assert.Equal(SelectionActionKind.ConfirmSelection, secondaryAction.Kind);
        Assert.Equal(LeftSecondary.PhysicalBounds, secondaryAction.Selection);

        // 3. 模拟真实 WPF 双击事件序列（Down -> Up -> DoubleClick）：第一下锁定副屏全屏，第二下直接确认复制
        SelectionSessionState wpfSequence = CreateState(smallDialog);
        wpfSequence.OnPointerMove(-640, 420);
        Assert.True(wpfSequence.HoveredWindow.IsEmpty);
        wpfSequence.OnLeftButtonDown(-640, 420);
        wpfSequence.OnLeftButtonUp(-640, 420);
        Assert.Equal(SelectionPhase.Selected, wpfSequence.Phase);
        Assert.Equal(LeftSecondary.PhysicalBounds, wpfSequence.Selection);

        SelectionAction confirmed = wpfSequence.OnLeftDoubleClick(-640, 420);
        Assert.Equal(SelectionActionKind.ConfirmSelection, confirmed.Kind);
        Assert.Equal(LeftSecondary.PhysicalBounds, confirmed.Selection);
    }

    [Fact]
    public void SelectedState_ShortClickOutsideSelectionOnBlankDesktop_ClearsSelectionInsteadOfSelectingFullscreen()
    {
        PixelRect otherWindow = new(1400, 200, 500, 400);
        SelectionSessionState state = CreateState(otherWindow);

        // 先拖拽创建常规选区进入 Selected
        state.OnLeftButtonDown(100, 100);
        state.OnPointerMove(399, 349);
        state.OnLeftButtonUp(399, 349);
        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(new PixelRect(100, 100, 300, 250), state.Selection);

        // 1. 在同屏选区外空白处短单击 -> 退回 HoverDetect，绝不误选为主屏全屏
        state.OnLeftButtonDown(800, 800);
        state.OnLeftButtonUp(800, 800);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.Selection.IsEmpty);
        Assert.True(state.HoveredWindow.IsEmpty);

        // 2. 再次进入 Selected 后，在另一块负坐标副屏空白处短单击 -> 同样仅清空选区，不误选成副屏全屏
        state.OnLeftButtonDown(100, 100);
        state.OnPointerMove(399, 349);
        state.OnLeftButtonUp(399, 349);
        Assert.Equal(SelectionPhase.Selected, state.Phase);

        state.OnLeftButtonDown(-500, 400);
        state.OnLeftButtonUp(-500, 400);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.Selection.IsEmpty);
        Assert.True(state.HoveredWindow.IsEmpty);

        // 3. 在 Selected 态点击选区外的非全屏独立窗口 -> 保持原有吸附切换到目标窗口的行为
        state.OnLeftButtonDown(100, 100);
        state.OnPointerMove(399, 349);
        state.OnLeftButtonUp(399, 349);
        Assert.Equal(SelectionPhase.Selected, state.Phase);

        state.OnLeftButtonDown(1500, 300);
        state.OnLeftButtonUp(1500, 300);
        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(otherWindow, state.Selection);
    }

    [Fact]
    public void HoverDetect_RespectsZOrderOcclusionForFullscreenWindows_WhileKeepingVisibleForegroundAndWallpaperFallbackEmpty()
    {
        PixelRect smallDialog = new(300, 200, 400, 300);
        PixelRect maximizedApp = Primary150.WorkAreaBounds; // 不覆盖任务栏的常规最大化应用窗口
        PixelRect primaryWallpaper = Primary150.PhysicalBounds;
        PixelRect secondaryWallpaper = new(-1928, -8, 1936, 1096); // 略微越界的全屏壁纸窗
        PixelRect spanningWallpaper = VirtualBounds;

        // 真实 Z-order：前景小窗 > 常规最大化工作区窗 > 底层桌面壁纸窗
        SelectionSessionState wallpaperState = CreateState(
            smallDialog,
            maximizedApp,
            primaryWallpaper,
            secondaryWallpaper,
            spanningWallpaper);

        // 命中上层小窗 -> 正常吸附小窗
        wallpaperState.OnPointerMove(400, 300);
        Assert.Equal(smallDialog, wallpaperState.HoveredWindow);

        // 命中工作区最大化应用窗（位于底层壁纸之前）-> 正常吸附工作区窗口
        wallpaperState.OnPointerMove(1200, 800);
        Assert.Equal(maximizedApp, wallpaperState.HoveredWindow);

        // 仅被底层壁纸覆盖的副屏桌面空白处 -> 返回空矩形，不画外圈蓝框
        wallpaperState.OnPointerMove(-800, 500);
        Assert.True(wallpaperState.HoveredWindow.IsEmpty);
        Assert.True(wallpaperState.ActiveHighlightRect.IsEmpty);

        // 真实 Z-order 遮挡场景：主屏全屏应用排在同屏后层隐藏小窗之前 -> 必须直接截断，绝不透视吸附后层隐藏小窗，同时不影响副屏可见窗
        PixelRect topFloatingHud = new(100, 100, 220, 160);
        PixelRect fullscreenAppOnPrimary = Primary150.PhysicalBounds;
        PixelRect hiddenBehindFullscreen = new(600, 400, 500, 350);
        PixelRect visibleOnSecondary = new(-1500, 200, 700, 500);

        SelectionSessionState occludedState = CreateState(
            topFloatingHud,
            fullscreenAppOnPrimary,
            hiddenBehindFullscreen,
            visibleOnSecondary);

        // 位于全屏应用之上的浮窗正常吸附
        occludedState.OnPointerMove(180, 150);
        Assert.Equal(topFloatingHud, occludedState.HoveredWindow);

        // 光标位于后层隐藏小窗坐标 -> 首个命中前景全屏应用并截断返回空，绝不透视吸附 hiddenBehindFullscreen
        occludedState.OnPointerMove(750, 500);
        Assert.True(occludedState.HoveredWindow.IsEmpty);
        Assert.True(occludedState.ActiveHighlightRect.IsEmpty);

        // 未全屏副屏上的可见应用窗不受影响，正常吸附
        occludedState.OnPointerMove(-1200, 350);
        Assert.Equal(visibleOnSecondary, occludedState.HoveredWindow);

        // 手动拖拽不受影响，仍可自由拉出整屏选区
        occludedState.OnLeftButtonDown(0, 0);
        occludedState.OnPointerMove(2559, 1599);
        occludedState.OnLeftButtonUp(2559, 1599);
        Assert.Equal(SelectionPhase.Selected, occludedState.Phase);
        Assert.Equal(Primary150.PhysicalBounds, occludedState.Selection);
    }

    [Fact]
    public void LeftClickWithoutDrag_LocksSnappedWindowIntoSelectedPhase()
    {
        PixelRect windowRect = new(200, 150, 800, 600);
        SelectionSessionState state = CreateState(windowRect);

        state.OnPointerMove(300, 300);
        state.OnLeftButtonDown(300, 300);
        state.OnPointerMove(302, 301); // 小于 4px 拖拽阈值
        state.OnLeftButtonUp(302, 301);

        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(windowRect, state.Selection);
    }

    [Fact]
    public void DragAcrossNegativeCoordinateMonitors_ReverseDrag_NormalizesSelection()
    {
        SelectionSessionState state = CreateState();

        state.OnLeftButtonDown(200, 500);
        state.OnPointerMove(-300, 100);
        state.OnLeftButtonUp(-300, 100);

        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(new PixelRect(-300, 100, 501, 401), state.Selection);
    }

    [Fact]
    public void RightClick_SnipasteFeel_ClearsSelectionFirstThenExitsOnSecondRightClick()
    {
        PixelRect windowRect = new(100, 100, 600, 400);
        SelectionSessionState state = CreateState(windowRect);

        // 先单击锁定选区
        state.OnPointerMove(200, 200);
        state.OnLeftButtonDown(200, 200);
        state.OnLeftButtonUp(200, 200);
        Assert.Equal(SelectionPhase.Selected, state.Phase);

        // 第一次右键：取消选区并回到吸附预览态
        SelectionAction firstRight = state.OnRightButtonClick();
        Assert.Equal(SelectionActionKind.ClearSelection, firstRight.Kind);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.Selection.IsEmpty);
        Assert.Equal(windowRect, state.HoveredWindow);

        // 第二次右键（无选区）：直接退出截屏
        SelectionAction secondRight = state.OnRightButtonClick();
        Assert.Equal(SelectionActionKind.ExitSession, secondRight.Kind);
    }

    [Fact]
    public void RightClickWhileDraggingNew_CancelsDragAndReturnsToHoverDetect()
    {
        PixelRect windowRect = new(100, 100, 600, 400);
        SelectionSessionState state = CreateState(windowRect);

        state.OnLeftButtonDown(120, 120);
        state.OnPointerMove(320, 320);
        Assert.Equal(SelectionPhase.DraggingNew, state.Phase);
        Assert.False(state.Selection.IsEmpty);

        SelectionAction cancelDrag = state.OnRightButtonClick();
        Assert.Equal(SelectionActionKind.ClearSelection, cancelDrag.Kind);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.Selection.IsEmpty);
        Assert.Equal(windowRect, state.HoveredWindow);
    }

    [Fact]
    public void Escape_AlwaysClearsInstanceSelectionAndExitsWhetherHoveringOrSelected()
    {
        PixelRect windowRect = new(100, 100, 500, 400);
        SelectionSessionState state = CreateState(windowRect);

        state.OnPointerMove(150, 150);
        SelectionAction hoverEsc = state.OnEscapePressed();
        Assert.Equal(SelectionActionKind.ExitSession, hoverEsc.Kind);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.Selection.IsEmpty);

        state.OnLeftButtonDown(150, 150);
        state.OnLeftButtonUp(150, 150);
        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(windowRect, state.Selection);

        SelectionAction selectedEsc = state.OnEscapePressed();
        Assert.Equal(SelectionActionKind.ExitSession, selectedEsc.Kind);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);
        Assert.True(state.Selection.IsEmpty);
    }

    [Fact]
    public void ConfirmRequestedAndHoverDoubleClick_HandleSelectedHoverAndNoTargetPaths()
    {
        PixelRect windowRect = new(200, 200, 500, 300);
        SelectionSessionState state = CreateState(windowRect);

        // 尚未移动光标（HoveredWindow 为空）-> 确认返回 None
        Assert.Equal(SelectionActionKind.None, state.OnConfirmRequested().Kind);

        // 悬停态按 Enter -> 直接确认悬停窗口
        state.OnPointerMove(250, 250);
        SelectionAction hoverConfirm = state.OnConfirmRequested();
        Assert.Equal(SelectionActionKind.ConfirmSelection, hoverConfirm.Kind);
        Assert.Equal(windowRect, hoverConfirm.Selection);

        // 悬停态双击 -> 直接确认悬停窗口
        SelectionSessionState hoverState = CreateState(windowRect);
        SelectionAction hoverDoubleClick = hoverState.OnLeftDoubleClick(260, 260);
        Assert.Equal(SelectionActionKind.ConfirmSelection, hoverDoubleClick.Kind);
        Assert.Equal(windowRect, hoverDoubleClick.Selection);

        // 选中态按 Enter -> 确认已选区域
        SelectionSessionState selectedState = CreateState();
        selectedState.OnLeftButtonDown(100, 100);
        selectedState.OnPointerMove(299, 249);
        selectedState.OnLeftButtonUp(299, 249);
        SelectionAction selectedConfirm = selectedState.OnConfirmRequested();
        Assert.Equal(SelectionActionKind.ConfirmSelection, selectedConfirm.Kind);
        Assert.Equal(new PixelRect(100, 100, 200, 150), selectedConfirm.Selection);
    }

    [Fact]
    public void DraggingOutsideCommittedSelection_StartsFreshSelection()
    {
        SelectionSessionState state = CreateState();
        state.OnLeftButtonDown(100, 100);
        state.OnPointerMove(299, 299);
        state.OnLeftButtonUp(299, 299);
        Assert.Equal(new PixelRect(100, 100, 200, 200), state.Selection);

        // 在选区外部重新按下并拖拽新选区
        state.OnLeftButtonDown(600, 600);
        Assert.Equal(SelectionPhase.DraggingNew, state.Phase);
        state.OnPointerMove(799, 749);
        state.OnLeftButtonUp(799, 749);

        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(new PixelRect(600, 600, 200, 150), state.Selection);
    }

    [Theory]
    [InlineData(SelectionHandle.TopLeft, 200, 200, 150, 160, 150, 160, 250, 240)]
    [InlineData(SelectionHandle.Top, 300, 200, 300, 140, 200, 140, 200, 260)]
    [InlineData(SelectionHandle.TopRight, 400, 200, 449, 150, 200, 150, 250, 250)]
    [InlineData(SelectionHandle.Right, 400, 300, 479, 300, 200, 200, 280, 200)]
    [InlineData(SelectionHandle.BottomRight, 400, 400, 449, 459, 200, 200, 250, 260)]
    [InlineData(SelectionHandle.Bottom, 300, 400, 300, 469, 200, 200, 200, 270)]
    [InlineData(SelectionHandle.BottomLeft, 200, 400, 160, 439, 160, 200, 240, 240)]
    [InlineData(SelectionHandle.Left, 200, 300, 120, 300, 120, 200, 280, 200)]
    public void ResizeAllEightHandles_UpdatesExpectedEdges(
        SelectionHandle expectedHandle,
        int downX,
        int downY,
        int moveX,
        int moveY,
        int expectedX,
        int expectedY,
        int expectedW,
        int expectedH)
    {
        SelectionSessionState state = CreateState();
        state.OnLeftButtonDown(200, 200);
        state.OnPointerMove(399, 399);
        state.OnLeftButtonUp(399, 399);
        Assert.Equal(new PixelRect(200, 200, 200, 200), state.Selection);
        Assert.Equal(expectedHandle, state.HitTestHandle(downX, downY));

        state.OnLeftButtonDown(downX, downY);
        Assert.Equal(SelectionPhase.ResizingSelection, state.Phase);
        state.OnPointerMove(moveX, moveY);
        state.OnLeftButtonUp(moveX, moveY);

        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(new PixelRect(expectedX, expectedY, expectedW, expectedH), state.Selection);
    }

    [Fact]
    public void ResizeHandleDraggedPastOppositeEdge_FlipsAndNormalizesSelection()
    {
        SelectionSessionState state = CreateState();
        state.OnLeftButtonDown(200, 200);
        state.OnPointerMove(399, 399);
        state.OnLeftButtonUp(399, 399);

        // 拖住右下角 (400,400) 反拉越过左上角 (200,200) 到 (100,100)
        state.OnLeftButtonDown(400, 400);
        state.OnPointerMove(100, 100);
        state.OnLeftButtonUp(100, 100);

        Assert.Equal(SelectionPhase.Selected, state.Phase);
        Assert.Equal(new PixelRect(101, 101, 99, 99), state.Selection);
    }

    [Fact]
    public void SelectedState_SupportsMoveNudgeWithBoundaryClampingAndDoubleClickConfirm()
    {
        SelectionSessionState state = CreateState();
        state.OnLeftButtonDown(100, 100);
        state.OnPointerMove(299, 299);
        state.OnLeftButtonUp(299, 299);
        Assert.Equal(new PixelRect(100, 100, 200, 200), state.Selection);

        // 内部拖拽移动
        state.OnLeftButtonDown(200, 200);
        Assert.Equal(SelectionPhase.MovingSelection, state.Phase);
        state.OnPointerMove(250, 230);
        state.OnLeftButtonUp(250, 230);
        Assert.Equal(new PixelRect(150, 130, 200, 200), state.Selection);

        // 方向键微调到左上边界并验证夹紧后不再变化
        Assert.True(state.NudgeSelection(-5000, -5000));
        Assert.Equal(new PixelRect(VirtualBounds.Left, VirtualBounds.Top, 200, 200), state.Selection);
        Assert.False(state.NudgeSelection(-1, 0));
        Assert.False(state.NudgeSelection(0, -1));

        // 方向键微调到右下边界并验证夹紧后不再变化
        Assert.True(state.NudgeSelection(10000, 10000));
        Assert.Equal(new PixelRect(VirtualBounds.Right - 200, VirtualBounds.Bottom - 200, 200, 200), state.Selection);
        Assert.False(state.NudgeSelection(1, 0));
        Assert.False(state.NudgeSelection(0, 1));

        // 选区内部双击确认
        SelectionAction confirm = state.OnLeftDoubleClick(VirtualBounds.Right - 50, VirtualBounds.Bottom - 50);
        Assert.Equal(SelectionActionKind.ConfirmSelection, confirm.Kind);
        Assert.Equal(new PixelRect(VirtualBounds.Right - 200, VirtualBounds.Bottom - 200, 200, 200), confirm.Selection);
    }

    [Fact]
    public void ToggleColorFormat_SwitchesBetweenHexAndRgb()
    {
        SelectionSessionState state = CreateState();
        Assert.Equal(ColorFormatMode.Hex, state.ColorFormat);
        Assert.Equal("#1D6FE8", SelectionSessionState.FormatColor(29, 111, 232, state.ColorFormat));

        state.ToggleColorFormat();
        Assert.Equal(ColorFormatMode.Rgb, state.ColorFormat);
        Assert.Equal("RGB(29, 111, 232)", SelectionSessionState.FormatColor(29, 111, 232, state.ColorFormat));
    }

    [Fact]
    public void SaveAndPinRequests_WorkInHoverDetectAndSelected_AndIgnoreDuringDrag()
    {
        PixelRect window = new(120, 80, 300, 220);
        SelectionSessionState state = CreateState(window);

        state.OnPointerMove(200, 150);
        Assert.Equal(SelectionPhase.HoverDetect, state.Phase);

        SelectionAction saveFromHover = state.OnSaveRequested();
        Assert.Equal(SelectionActionKind.SaveSelection, saveFromHover.Kind);
        Assert.Equal(window, saveFromHover.Selection);
        Assert.Equal(SelectionPhase.Selected, state.Phase);

        SelectionAction pinFromSelected = state.OnPinRequested();
        Assert.Equal(SelectionActionKind.PinSelection, pinFromSelected.Kind);
        Assert.Equal(window, pinFromSelected.Selection);

        // 开始拖拽新选区时未松手，保存/贴图/入队/确认均应忽略
        state.OnLeftButtonDown(50, 50);
        Assert.Equal(SelectionPhase.DraggingNew, state.Phase);
        Assert.Equal(SelectionActionKind.None, state.OnSaveRequested().Kind);
        Assert.Equal(SelectionActionKind.None, state.OnPinRequested().Kind);
        Assert.Equal(SelectionActionKind.None, state.OnEnqueueRequested().Kind);
        Assert.Equal(SelectionActionKind.None, state.OnConfirmRequested().Kind);
    }

    [Fact]
    public void EnqueueRequest_WorksInHoverDetectAndSelected_AndIgnoresWhenEmpty()
    {
        PixelRect window = new(120, 80, 300, 220);
        SelectionSessionState state = CreateState(window);

        Assert.Equal(SelectionActionKind.None, state.OnEnqueueRequested().Kind);

        state.OnPointerMove(200, 150);
        SelectionAction enqueueFromHover = state.OnEnqueueRequested();
        Assert.Equal(SelectionActionKind.EnqueueSelection, enqueueFromHover.Kind);
        Assert.Equal(window, enqueueFromHover.Selection);
        Assert.Equal(SelectionPhase.Selected, state.Phase);

        SelectionAction enqueueFromSelected = state.OnEnqueueRequested();
        Assert.Equal(SelectionActionKind.EnqueueSelection, enqueueFromSelected.Kind);
        Assert.Equal(window, enqueueFromSelected.Selection);
    }

    [Fact]
    public void PickColorRequest_RequiresCursorPosition()
    {
        SelectionSessionState state = CreateState();
        Assert.Equal(SelectionActionKind.None, state.OnPickColorRequested().Kind);

        state.OnPointerMove(100, 120);
        Assert.Equal(SelectionActionKind.PickColor, state.OnPickColorRequested().Kind);
    }

    private static SelectionSessionState CreateState(params PixelRect[] snapCandidates)
    {
        return new SelectionSessionState(
            VirtualBounds,
            [Primary150, LeftSecondary],
            snapCandidates);
    }
}
