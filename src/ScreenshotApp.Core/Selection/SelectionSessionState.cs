using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Selection;

public enum SelectionPhase
{
    HoverDetect,
    DraggingNew,
    Selected,
    MovingSelection,
    ResizingSelection
}

public enum SelectionHandle
{
    None,
    Move,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left
}

public enum ColorFormatMode
{
    Hex,
    Rgb
}

public enum SelectionActionKind
{
    None,
    ClearSelection,
    ConfirmSelection,
    SaveSelection,
    QuickSaveSelection,
    PinSelection,
    EnqueueSelection,
    StartScrollingCapture,
    StartRecording,
    BeautifySelection,
    PickColor,
    ExitSession
}

public readonly record struct SelectionAction(SelectionActionKind Kind, PixelRect Selection)
{
    public static SelectionAction None => new(SelectionActionKind.None, PixelRect.Empty);

    public static SelectionAction ClearSelection => new(SelectionActionKind.ClearSelection, PixelRect.Empty);

    public static SelectionAction ExitSession => new(SelectionActionKind.ExitSession, PixelRect.Empty);

    public static SelectionAction Confirm(PixelRect selection) => new(SelectionActionKind.ConfirmSelection, selection);

    public static SelectionAction Save(PixelRect selection) => new(SelectionActionKind.SaveSelection, selection);

    public static SelectionAction QuickSave(PixelRect selection) => new(SelectionActionKind.QuickSaveSelection, selection);

    public static SelectionAction Pin(PixelRect selection) => new(SelectionActionKind.PinSelection, selection);

    public static SelectionAction Enqueue(PixelRect selection) => new(SelectionActionKind.EnqueueSelection, selection);

    public static SelectionAction StartScrollingCapture(PixelRect selection) => new(SelectionActionKind.StartScrollingCapture, selection);

    public static SelectionAction StartRecording(PixelRect selection) => new(SelectionActionKind.StartRecording, selection);

    public static SelectionAction Beautify(PixelRect selection) => new(SelectionActionKind.BeautifySelection, selection);

    public static SelectionAction PickColor => new(SelectionActionKind.PickColor, PixelRect.Empty);
}

/// <summary>
/// 截屏覆盖层选区纯状态机（Snipaste 经典手感）：
/// 1. 悬停按 Z-order 自动吸附顶层独立可见窗口（未命中独立窗口或桌面空白处不画全屏兜底框）；
/// 2. 单击锁定吸附窗口（HoverDetect 空白处短单击选中当前整块显示器全屏，双击直接复制全屏），拖拽自由框选（完整支持负坐标跨屏）；
/// 3. 选区固定后支持 8 个控制点缩放、内部拖动、方向键微调及外部重画（选区外空白处短单击仅取消选区不误选全屏）；
/// 4. 有选区时右键取消回到吸附态，无选区时右键直接退出；Esc 任意时刻直接退出。
/// </summary>
public sealed class SelectionSessionState
{
    public const int DefaultDragThresholdPixels = 4;
    public const int DefaultHandleHitRadiusPixels = 7;
    public const int DefaultHierarchyLockDriftTolerancePixels = 3;

    private readonly IReadOnlyList<MonitorInfo> _monitors;
    private readonly IReadOnlyList<PixelRect> _snapCandidates;
    private readonly List<PixelRect> _snapHierarchy = [];
    private readonly int _dragThreshold;

    private int _dragStartX;
    private int _dragStartY;
    private bool _hasExceededDragThreshold;
    private bool _startedDragFromHoverDetect;
    private PixelRect _pendingSnapTarget;
    private PixelRect _initialEditRect;
    private SelectionHandle _activeHandle;
    private bool _isSnapHierarchyLocked;
    private int _snapHierarchyLockX;
    private int _snapHierarchyLockY;
    private PixelRect _snapHierarchyTopLevelFallback = PixelRect.Empty;

    public SelectionSessionState(
        PixelRect virtualBounds,
        IReadOnlyList<MonitorInfo> monitors,
        IReadOnlyList<PixelRect> snapCandidates,
        int dragThresholdPixels = DefaultDragThresholdPixels,
        ColorFormatMode initialColorFormat = ColorFormatMode.Hex)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(snapCandidates);

        if (virtualBounds.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(virtualBounds), virtualBounds, "Virtual screen bounds must not be empty.");
        }

        if (dragThresholdPixels < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(dragThresholdPixels), dragThresholdPixels, "Drag threshold must be >= 1 pixel.");
        }

        VirtualBounds = virtualBounds;
        _monitors = monitors;
        _snapCandidates = snapCandidates;
        _dragThreshold = dragThresholdPixels;
        ColorFormat = Enum.IsDefined(initialColorFormat) ? initialColorFormat : ColorFormatMode.Hex;
    }

    public PixelRect VirtualBounds { get; }

    public SelectionPhase Phase { get; private set; } = SelectionPhase.HoverDetect;

    public PixelRect HoveredWindow { get; private set; } = PixelRect.Empty;

    public int SnapHierarchyCount => _snapHierarchy.Count;

    public int SnapHierarchyIndex { get; private set; }

    public PixelRect Selection { get; private set; } = PixelRect.Empty;

    public int CursorX { get; private set; }

    public int CursorY { get; private set; }

    public bool HasCursorPosition { get; private set; }

    public ColorFormatMode ColorFormat { get; private set; } = ColorFormatMode.Hex;

    /// <summary>
    /// 当前应高亮显示的选区矩形：编辑/拖拽态为正式选区，吸附态为悬停窗口。
    /// </summary>
    public PixelRect ActiveHighlightRect => Phase == SelectionPhase.HoverDetect ? HoveredWindow : Selection;

    public bool HasCommittedSelection => Phase is SelectionPhase.Selected or SelectionPhase.MovingSelection or SelectionPhase.ResizingSelection;

    public void ToggleColorFormat()
    {
        ColorFormat = ColorFormat == ColorFormatMode.Hex ? ColorFormatMode.Rgb : ColorFormatMode.Hex;
    }

    public void OnPointerMove(int physicalX, int physicalY)
    {
        int clampedX = ClampX(physicalX);
        int clampedY = ClampY(physicalY);

        CursorX = clampedX;
        CursorY = clampedY;
        HasCursorPosition = true;

        switch (Phase)
        {
            case SelectionPhase.HoverDetect:
                UpdateHoverSnapOnPointerMove(clampedX, clampedY);
                break;

            case SelectionPhase.DraggingNew:
                if (!_hasExceededDragThreshold)
                {
                    int dx = Math.Abs(clampedX - _dragStartX);
                    int dy = Math.Abs(clampedY - _dragStartY);
                    if (dx < _dragThreshold && dy < _dragThreshold)
                    {
                        break;
                    }

                    _hasExceededDragThreshold = true;
                }

                Selection = ComputeDragRect(_dragStartX, _dragStartY, clampedX, clampedY);
                break;

            case SelectionPhase.MovingSelection:
                int offsetX = clampedX - _dragStartX;
                int offsetY = clampedY - _dragStartY;
                Selection = TranslateAndClamp(_initialEditRect, offsetX, offsetY);
                break;

            case SelectionPhase.ResizingSelection:
                Selection = ResizeAndClamp(_initialEditRect, _activeHandle, clampedX, clampedY);
                break;

            case SelectionPhase.Selected:
                break;
        }
    }

    public void OnLeftButtonDown(int physicalX, int physicalY, int handleHitRadius = DefaultHandleHitRadiusPixels)
    {
        int clampedX = ClampX(physicalX);
        int clampedY = ClampY(physicalY);

        CursorX = clampedX;
        CursorY = clampedY;
        HasCursorPosition = true;

        if (Phase == SelectionPhase.Selected && !Selection.IsEmpty)
        {
            SelectionHandle handle = HitTestHandle(clampedX, clampedY, handleHitRadius);
            if (handle == SelectionHandle.Move)
            {
                _dragStartX = clampedX;
                _dragStartY = clampedY;
                _initialEditRect = Selection;
                _activeHandle = SelectionHandle.Move;
                Phase = SelectionPhase.MovingSelection;
                return;
            }

            if (handle != SelectionHandle.None)
            {
                _dragStartX = clampedX;
                _dragStartY = clampedY;
                _initialEditRect = Selection;
                _activeHandle = handle;
                Phase = SelectionPhase.ResizingSelection;
                return;
            }

            // 点在已选区域外：开始新选区框选（非 HoverDetect 发起，空白短单击不误选成全屏）
            _pendingSnapTarget = ResolveSnapTarget(clampedX, clampedY);
            StartNewDrag(clampedX, clampedY, startedFromHoverDetect: false);
            return;
        }

        bool startedFromHoverDetect = Phase == SelectionPhase.HoverDetect;
        PixelRect snapTarget = ResolveActiveHoverSnapTarget(clampedX, clampedY);
        HoveredWindow = snapTarget;
        _pendingSnapTarget = snapTarget;
        StartNewDrag(clampedX, clampedY, startedFromHoverDetect);
    }

    public void OnLeftButtonUp(int physicalX, int physicalY)
    {
        int clampedX = ClampX(physicalX);
        int clampedY = ClampY(physicalY);

        CursorX = clampedX;
        CursorY = clampedY;
        HasCursorPosition = true;

        switch (Phase)
        {
            case SelectionPhase.DraggingNew:
                bool startedFromHoverDetect = _startedDragFromHoverDetect;
                _startedDragFromHoverDetect = false;
                if (!_hasExceededDragThreshold)
                {
                    if (!_pendingSnapTarget.IsEmpty)
                    {
                        Selection = _pendingSnapTarget;
                        Phase = SelectionPhase.Selected;
                    }
                    else if (startedFromHoverDetect)
                    {
                        PixelRect monitorBounds = ResolveMonitorBoundsAt(_dragStartX, _dragStartY);
                        if (!monitorBounds.IsEmpty)
                        {
                            Selection = monitorBounds;
                            Phase = SelectionPhase.Selected;
                        }
                        else
                        {
                            Selection = PixelRect.Empty;
                            Phase = SelectionPhase.HoverDetect;
                            HoveredWindow = ResolveSnapTarget(clampedX, clampedY);
                        }
                    }
                    else
                    {
                        Selection = PixelRect.Empty;
                        Phase = SelectionPhase.HoverDetect;
                        HoveredWindow = ResolveSnapTarget(clampedX, clampedY);
                    }
                }
                else
                {
                    Selection = ComputeDragRect(_dragStartX, _dragStartY, clampedX, clampedY);
                    if (!Selection.IsEmpty)
                    {
                        Phase = SelectionPhase.Selected;
                    }
                    else
                    {
                        Phase = SelectionPhase.HoverDetect;
                        HoveredWindow = ResolveSnapTarget(clampedX, clampedY);
                    }
                }

                break;

            case SelectionPhase.MovingSelection:
            case SelectionPhase.ResizingSelection:
                _activeHandle = SelectionHandle.None;
                Phase = Selection.IsEmpty ? SelectionPhase.HoverDetect : SelectionPhase.Selected;
                break;
        }
    }

    public SelectionAction OnLeftDoubleClick(int physicalX, int physicalY)
    {
        int clampedX = ClampX(physicalX);
        int clampedY = ClampY(physicalY);
        CursorX = clampedX;
        CursorY = clampedY;
        HasCursorPosition = true;

        if (Phase == SelectionPhase.Selected && !Selection.IsEmpty && ContainsPoint(Selection, clampedX, clampedY))
        {
            return SelectionAction.Confirm(Selection);
        }

        if (Phase == SelectionPhase.HoverDetect)
        {
            PixelRect target = ResolveActiveHoverSnapTarget(clampedX, clampedY);
            if (target.IsEmpty)
            {
                target = ResolveMonitorBoundsAt(clampedX, clampedY);
            }

            if (!target.IsEmpty)
            {
                ClearSnapHierarchy();
                Selection = target;
                Phase = SelectionPhase.Selected;
                return SelectionAction.Confirm(target);
            }
        }

        return SelectionAction.None;
    }

    public SelectionAction OnRightButtonClick()
    {
        if (Phase != SelectionPhase.HoverDetect)
        {
            ClearSnapHierarchy();
            Selection = PixelRect.Empty;
            _activeHandle = SelectionHandle.None;
            _hasExceededDragThreshold = false;
            _startedDragFromHoverDetect = false;
            Phase = SelectionPhase.HoverDetect;
            if (HasCursorPosition)
            {
                HoveredWindow = ResolveSnapTarget(CursorX, CursorY);
            }

            return SelectionAction.ClearSelection;
        }

        return SelectionAction.ExitSession;
    }

    public SelectionAction OnEscapePressed()
    {
        ClearSnapHierarchy();
        Selection = PixelRect.Empty;
        _activeHandle = SelectionHandle.None;
        _hasExceededDragThreshold = false;
        _startedDragFromHoverDetect = false;
        Phase = SelectionPhase.HoverDetect;
        return SelectionAction.ExitSession;
    }

    public SelectionAction OnConfirmRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.Confirm(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnSaveRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.Save(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnQuickSaveRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.QuickSave(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnPinRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.Pin(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnEnqueueRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.Enqueue(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnScrollingCaptureRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.StartScrollingCapture(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnRecordingRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.StartRecording(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnBeautifyRequested()
    {
        return TryResolveActionSelection(out PixelRect selection)
            ? SelectionAction.Beautify(selection)
            : SelectionAction.None;
    }

    public SelectionAction OnPickColorRequested()
    {
        if (!HasCursorPosition)
        {
            return SelectionAction.None;
        }

        return SelectionAction.PickColor;
    }

    private bool TryResolveActionSelection(out PixelRect resolved)
    {
        if (Phase == SelectionPhase.Selected && !Selection.IsEmpty)
        {
            resolved = Selection;
            return true;
        }

        if (Phase == SelectionPhase.HoverDetect && !HoveredWindow.IsEmpty)
        {
            ClearSnapHierarchy();
            Selection = HoveredWindow;
            Phase = SelectionPhase.Selected;
            resolved = Selection;
            return true;
        }

        resolved = PixelRect.Empty;
        return false;
    }

    public bool ApplySubRegionHierarchy(SubRegionProbeResult result, int maxCursorDriftPixels = 16)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (Phase != SelectionPhase.HoverDetect || !HasCursorPosition)
        {
            return false;
        }

        int maxDrift = Math.Max(0, maxCursorDriftPixels);
        int driftX = Math.Abs(CursorX - result.QueryX);
        int driftY = Math.Abs(CursorY - result.QueryY);
        bool cursorDrifted = driftX > maxDrift || driftY > maxDrift;

        PixelRect clampedWindow = SelectionMath.Clamp(result.WindowBounds, VirtualBounds);
        PixelRect currentTopLevel = ResolveSnapTarget(CursorX, CursorY);
        bool treatAsFullscreen = result.IsFullscreenWindow ||
                                 (!clampedWindow.IsEmpty && CoversAnyMonitorOrVirtualBounds(clampedWindow));

        if (clampedWindow.IsEmpty)
        {
            if (!currentTopLevel.IsEmpty || cursorDrifted)
            {
                return false;
            }
        }
        else if (treatAsFullscreen)
        {
            // 后层全屏窗口的探测结果不得覆写或抹除位于其上方的前层普通窗口。
            if (!currentTopLevel.IsEmpty)
            {
                return false;
            }
        }
        else if (currentTopLevel != clampedWindow)
        {
            // 非全屏窗口探测结果与当前光标所处的顶层窗口不一致，说明光标已跨窗或离开该窗。
            return false;
        }

        IReadOnlyList<PixelRect> normalized = SubRegionSnapMath.NormalizeHierarchy(
            result.HierarchyRects,
            result.WindowBounds,
            VirtualBounds,
            result.IsFullscreenWindow,
            _monitors);

        if (normalized.Count > 0)
        {
            // 无论偏移是否超过 maxCursorDriftPixels，均强制要求当前光标位于主子区域与所属窗口内。
            if (!ContainsPoint(clampedWindow, CursorX, CursorY) ||
                !ContainsPoint(normalized[0], CursorX, CursorY))
            {
                return false;
            }
        }
        else if (!clampedWindow.IsEmpty && !ContainsPoint(clampedWindow, CursorX, CursorY))
        {
            return false;
        }

        if (_isSnapHierarchyLocked &&
            Math.Abs(CursorX - _snapHierarchyLockX) <= DefaultHierarchyLockDriftTolerancePixels &&
            Math.Abs(CursorY - _snapHierarchyLockY) <= DefaultHierarchyLockDriftTolerancePixels)
        {
            return false;
        }

        if (normalized.Count == 0)
        {
            PixelRect fallback = treatAsFullscreen
                ? PixelRect.Empty
                : currentTopLevel;
            bool changed = _snapHierarchy.Count > 0 ||
                           SnapHierarchyIndex != 0 ||
                           _isSnapHierarchyLocked ||
                           HoveredWindow != fallback;
            ClearSnapHierarchy();
            HoveredWindow = fallback;
            return changed;
        }

        bool isIdentical = !_isSnapHierarchyLocked &&
                           SnapHierarchyIndex == 0 &&
                           HoveredWindow == normalized[0] &&
                           AreSequenceEqual(_snapHierarchy, normalized);
        if (isIdentical)
        {
            return false;
        }

        _snapHierarchy.Clear();
        _snapHierarchy.AddRange(normalized);
        SnapHierarchyIndex = 0;
        _isSnapHierarchyLocked = false;
        _snapHierarchyTopLevelFallback = currentTopLevel;
        HoveredWindow = _snapHierarchy[0];
        return true;
    }

    public bool StepSnapHierarchy(int delta)
    {
        if (Phase != SelectionPhase.HoverDetect || _snapHierarchy.Count <= 1 || delta == 0)
        {
            return false;
        }

        int targetIndex = Math.Clamp(SnapHierarchyIndex + delta, 0, _snapHierarchy.Count - 1);
        if (targetIndex == SnapHierarchyIndex)
        {
            return false;
        }

        SnapHierarchyIndex = targetIndex;
        HoveredWindow = _snapHierarchy[targetIndex];
        _isSnapHierarchyLocked = true;
        _snapHierarchyLockX = CursorX;
        _snapHierarchyLockY = CursorY;
        return true;
    }

    public bool NudgeSelection(int deltaX, int deltaY)
    {
        if (Phase != SelectionPhase.Selected || Selection.IsEmpty)
        {
            return false;
        }

        PixelRect moved = TranslateAndClamp(Selection, deltaX, deltaY);
        if (moved == Selection)
        {
            return false;
        }

        Selection = moved;
        return true;
    }

    public SelectionHandle HitTestHandle(int physicalX, int physicalY, int hitRadius = DefaultHandleHitRadiusPixels)
    {
        if (Phase != SelectionPhase.Selected || Selection.IsEmpty)
        {
            return SelectionHandle.None;
        }

        int radius = Math.Max(1, hitRadius);
        PixelRect rect = Selection;
        int midX = rect.Left + (rect.Width / 2);
        int midY = rect.Top + (rect.Height / 2);

        if (IsNear(physicalX, physicalY, rect.Left, rect.Top, radius))
        {
            return SelectionHandle.TopLeft;
        }

        if (IsNear(physicalX, physicalY, rect.Right, rect.Top, radius))
        {
            return SelectionHandle.TopRight;
        }

        if (IsNear(physicalX, physicalY, rect.Right, rect.Bottom, radius))
        {
            return SelectionHandle.BottomRight;
        }

        if (IsNear(physicalX, physicalY, rect.Left, rect.Bottom, radius))
        {
            return SelectionHandle.BottomLeft;
        }

        if (IsNear(physicalX, physicalY, midX, rect.Top, radius) ||
            (Math.Abs(physicalY - rect.Top) <= radius && physicalX >= rect.Left && physicalX <= rect.Right))
        {
            return SelectionHandle.Top;
        }

        if (IsNear(physicalX, physicalY, midX, rect.Bottom, radius) ||
            (Math.Abs(physicalY - rect.Bottom) <= radius && physicalX >= rect.Left && physicalX <= rect.Right))
        {
            return SelectionHandle.Bottom;
        }

        if (IsNear(physicalX, physicalY, rect.Left, midY, radius) ||
            (Math.Abs(physicalX - rect.Left) <= radius && physicalY >= rect.Top && physicalY <= rect.Bottom))
        {
            return SelectionHandle.Left;
        }

        if (IsNear(physicalX, physicalY, rect.Right, midY, radius) ||
            (Math.Abs(physicalX - rect.Right) <= radius && physicalY >= rect.Top && physicalY <= rect.Bottom))
        {
            return SelectionHandle.Right;
        }

        if (ContainsPoint(rect, physicalX, physicalY))
        {
            return SelectionHandle.Move;
        }

        return SelectionHandle.None;
    }

    public static string FormatColor(byte r, byte g, byte b, ColorFormatMode mode)
    {
        return mode == ColorFormatMode.Hex
            ? $"#{r:X2}{g:X2}{b:X2}"
            : $"RGB({r}, {g}, {b})";
    }

    private void StartNewDrag(int startX, int startY, bool startedFromHoverDetect)
    {
        ClearSnapHierarchy();
        _dragStartX = startX;
        _dragStartY = startY;
        _hasExceededDragThreshold = false;
        _startedDragFromHoverDetect = startedFromHoverDetect;
        _activeHandle = SelectionHandle.None;
        Selection = PixelRect.Empty;
        Phase = SelectionPhase.DraggingNew;
    }

    private void UpdateHoverSnapOnPointerMove(int clampedX, int clampedY)
    {
        if (_isSnapHierarchyLocked)
        {
            if (Math.Abs(clampedX - _snapHierarchyLockX) <= DefaultHierarchyLockDriftTolerancePixels &&
                Math.Abs(clampedY - _snapHierarchyLockY) <= DefaultHierarchyLockDriftTolerancePixels &&
                _snapHierarchy.Count > 0)
            {
                return;
            }

            ClearSnapHierarchy();
            HoveredWindow = ResolveSnapTarget(clampedX, clampedY);
            return;
        }

        PixelRect topLevel = ResolveSnapTarget(clampedX, clampedY);
        if (_snapHierarchy.Count > 0 &&
            !HoveredWindow.IsEmpty &&
            ContainsPoint(HoveredWindow, clampedX, clampedY) &&
            topLevel == _snapHierarchyTopLevelFallback)
        {
            return;
        }

        ClearSnapHierarchy();
        HoveredWindow = topLevel;
    }

    private PixelRect ResolveActiveHoverSnapTarget(int clampedX, int clampedY)
    {
        if (_snapHierarchy.Count > 0 &&
            !HoveredWindow.IsEmpty &&
            ContainsPoint(HoveredWindow, clampedX, clampedY))
        {
            return HoveredWindow;
        }

        return ResolveSnapTarget(clampedX, clampedY);
    }

    private void ClearSnapHierarchy()
    {
        _snapHierarchy.Clear();
        SnapHierarchyIndex = 0;
        _isSnapHierarchyLocked = false;
        _snapHierarchyLockX = 0;
        _snapHierarchyLockY = 0;
        _snapHierarchyTopLevelFallback = PixelRect.Empty;
    }

    private static bool AreSequenceEqual(List<PixelRect> current, IReadOnlyList<PixelRect> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (int i = 0; i < current.Count; i++)
        {
            if (current[i] != next[i])
            {
                return false;
            }
        }

        return true;
    }

    private PixelRect ResolveMonitorBoundsAt(int physicalX, int physicalY)
    {
        foreach (MonitorInfo monitor in _monitors)
        {
            PixelRect clamped = SelectionMath.Clamp(monitor.PhysicalBounds, VirtualBounds);
            if (!clamped.IsEmpty && ContainsPoint(clamped, physicalX, physicalY))
            {
                return clamped;
            }
        }

        // 异形 L 型多屏虚空区回退：选取欧氏距离光标最近的非空显示器物理矩形
        PixelRect nearest = PixelRect.Empty;
        long bestDistSq = long.MaxValue;
        foreach (MonitorInfo monitor in _monitors)
        {
            PixelRect clamped = SelectionMath.Clamp(monitor.PhysicalBounds, VirtualBounds);
            if (clamped.IsEmpty)
            {
                continue;
            }

            int cx = Math.Clamp(physicalX, clamped.Left, clamped.Right - 1);
            int cy = Math.Clamp(physicalY, clamped.Top, clamped.Bottom - 1);
            long dx = (long)physicalX - cx;
            long dy = (long)physicalY - cy;
            long distSq = (dx * dx) + (dy * dy);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = clamped;
            }
        }

        return nearest;
    }

    private PixelRect ResolveSnapTarget(int physicalX, int physicalY)
    {
        foreach (PixelRect candidate in _snapCandidates)
        {
            PixelRect clamped = SelectionMath.Clamp(candidate, VirtualBounds);
            if (clamped.IsEmpty || !ContainsPoint(clamped, physicalX, physicalY))
            {
                continue;
            }

            // 按 Z-order 自顶向下命中首个包含光标的顶层窗口：
            // 若该前景窗口覆盖整块显示器（如全屏应用/无任务栏最大化窗/底层壁纸），直接截断不再透视吸附后方隐藏窗口。
            return CoversAnyMonitorOrVirtualBounds(clamped)
                ? PixelRect.Empty
                : clamped;
        }

        return PixelRect.Empty;
    }

    private bool CoversAnyMonitorOrVirtualBounds(PixelRect rect)
    {
        if (CoversRect(rect, VirtualBounds))
        {
            return true;
        }

        foreach (MonitorInfo monitor in _monitors)
        {
            if (!monitor.PhysicalBounds.IsEmpty && CoversRect(rect, monitor.PhysicalBounds))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CoversRect(PixelRect candidate, PixelRect target)
    {
        return !candidate.IsEmpty &&
               !target.IsEmpty &&
               candidate.Left <= target.Left &&
               candidate.Top <= target.Top &&
               candidate.Right >= target.Right &&
               candidate.Bottom >= target.Bottom;
    }

    private PixelRect ComputeDragRect(int startX, int startY, int endX, int endY)
    {
        int left = Math.Min(startX, endX);
        int top = Math.Min(startY, endY);
        int right = Math.Max(startX, endX) + 1;
        int bottom = Math.Max(startY, endY) + 1;

        return SelectionMath.Clamp(new PixelRect(left, top, right - left, bottom - top), VirtualBounds);
    }

    private PixelRect TranslateAndClamp(PixelRect rect, int deltaX, int deltaY)
    {
        int maxLeft = Math.Max(VirtualBounds.Left, VirtualBounds.Right - rect.Width);
        int maxTop = Math.Max(VirtualBounds.Top, VirtualBounds.Bottom - rect.Height);

        int newLeft = Math.Clamp(rect.Left + deltaX, VirtualBounds.Left, maxLeft);
        int newTop = Math.Clamp(rect.Top + deltaY, VirtualBounds.Top, maxTop);

        return new PixelRect(newLeft, newTop, rect.Width, rect.Height);
    }

    private PixelRect ResizeAndClamp(PixelRect initial, SelectionHandle handle, int cursorX, int cursorY)
    {
        int left = initial.Left;
        int top = initial.Top;
        int right = initial.Right;
        int bottom = initial.Bottom;

        switch (handle)
        {
            case SelectionHandle.TopLeft:
                left = cursorX;
                top = cursorY;
                break;
            case SelectionHandle.Top:
                top = cursorY;
                break;
            case SelectionHandle.TopRight:
                right = cursorX + 1;
                top = cursorY;
                break;
            case SelectionHandle.Right:
                right = cursorX + 1;
                break;
            case SelectionHandle.BottomRight:
                right = cursorX + 1;
                bottom = cursorY + 1;
                break;
            case SelectionHandle.Bottom:
                bottom = cursorY + 1;
                break;
            case SelectionHandle.BottomLeft:
                left = cursorX;
                bottom = cursorY + 1;
                break;
            case SelectionHandle.Left:
                left = cursorX;
                break;
        }

        int normLeft = Math.Min(left, right);
        int normRight = Math.Max(left, right);
        int normTop = Math.Min(top, bottom);
        int normBottom = Math.Max(top, bottom);

        if (normRight <= normLeft)
        {
            normRight = normLeft + 1;
        }

        if (normBottom <= normTop)
        {
            normBottom = normTop + 1;
        }

        PixelRect normalized = new(normLeft, normTop, normRight - normLeft, normBottom - normTop);
        return SelectionMath.Clamp(normalized, VirtualBounds);
    }

    private int ClampX(int x)
    {
        return Math.Clamp(x, VirtualBounds.Left, VirtualBounds.Right - 1);
    }

    private int ClampY(int y)
    {
        return Math.Clamp(y, VirtualBounds.Top, VirtualBounds.Bottom - 1);
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    private static bool IsNear(int x, int y, int targetX, int targetY, int radius)
    {
        return Math.Abs(x - targetX) <= radius && Math.Abs(y - targetY) <= radius;
    }
}
