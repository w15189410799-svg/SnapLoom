using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Overlay;

public enum SelectionOutcomeKind
{
    CopyToClipboard,
    SaveAsPng,
    QuickSave,
    PinToScreen,
    EnqueueToStaging,
    RunCustomAction,
    Beautify
}

public sealed record SelectionCompletedInfo(
    PixelRect PhysicalSelection,
    SelectionOutcomeKind Outcome,
    CapturedImage Image,
    double LastActivationMs,
    IReadOnlyList<AnnotationItem>? InitialPinAnnotations = null,
    string SourceWindowTitle = "",
    CustomActionConfig? CustomAction = null,
    int RedactionCount = 0,
    string SourceProcessName = "");

public sealed record ColorPickedInfo(
    int PhysicalX,
    int PhysicalY,
    byte R,
    byte G,
    byte B,
    string FormattedColor);

public sealed record RecordingRequestedInfo(
    PixelRect SelectionBounds,
    string SourceWindowTitle = "",
    string SourceProcessName = "");

/// <summary>
/// 协调多屏 Per-Monitor 1:1 覆盖窗生命周期、DWM 窗口吸附、选区状态机、浮动操作栏与空闲 N 分钟自动销毁机制。
/// 保证在任何退出/异常路径下所有 ICapturedFrame 均被释放（LiveDIBs=0），且在释放帧前已完成独立像素裁剪。
/// </summary>
public sealed partial class OverlayCoordinator : IDisposable
{
    private readonly IMonitorService _monitorService;
    private readonly IScreenCaptureService _captureService;
    private readonly IWindowDetector _windowDetector;
    private readonly OverlayPoolLifecycleController _lifecycleController;
    private readonly TimeProvider _timeProvider;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _idleDestroyTimer;

    private readonly List<OverlayWindow> _overlayWindows = [];
    private readonly List<ICapturedFrame> _activeFrames = [];
    private readonly List<MonitorInfo> _lastPresentationOrder = [];
    private readonly AnnotationSessionState _activeAnnotations = new();

    private SelectionSessionState? _activeSession;
    private OverlayToolbarPreferences _overlayToolbarPreferences = OverlayToolbarPreferences.CreateDefault();
    private ColorFormatMode _preferredColorFormat = ColorFormatMode.Hex;
    private nint _previousForegroundHwnd;
    private bool _captureSuspendedNotified;
    private int _disposed;

    public OverlayCoordinator(
        IMonitorService monitorService,
        IScreenCaptureService captureService,
        IWindowDetector windowDetector,
        OverlayLifecycleOptions? lifecycleOptions = null,
        Dispatcher? dispatcher = null,
        TimeProvider? timeProvider = null,
        AnnotationPreferences? initialAnnotationPreferences = null,
        IOcrService? ocrService = null,
        PrivacyPreferences? initialPrivacyPreferences = null,
        ISubRegionDetector? subRegionDetector = null,
        OverlayToolbarPreferences? initialOverlayToolbarPreferences = null)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        ArgumentNullException.ThrowIfNull(captureService);
        ArgumentNullException.ThrowIfNull(windowDetector);

        _monitorService = monitorService;
        _captureService = captureService;
        _windowDetector = windowDetector;
        _ocrService = ocrService;
        _subRegionDetector = subRegionDetector;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lifecycleController = new OverlayPoolLifecycleController(lifecycleOptions, _timeProvider);
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;

        if (initialAnnotationPreferences is not null)
        {
            ApplyAnnotationPreferences(initialAnnotationPreferences);
        }

        if (initialPrivacyPreferences is not null)
        {
            ApplyPrivacyPreferences(initialPrivacyPreferences);
        }

        if (initialOverlayToolbarPreferences is not null)
        {
            _overlayToolbarPreferences = initialOverlayToolbarPreferences.Normalize();
        }

        _idleDestroyTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _idleDestroyTimer.Tick += OnIdleTimerTick;

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public event Action? BeforeScreenCapture;

    public event Action? CaptureSessionEnded;

    public event Action<SelectionCompletedInfo>? SelectionCompleted;

    public event Action<PixelRect>? ScrollingCaptureRequested;

    public event Action<RecordingRequestedInfo>? RecordingRequested;

    public event Action<ColorPickedInfo>? ColorPicked;

    public event Action? SessionCancelled;

    public event Action? WarmPoolDestroyed;

    public event Action<Exception>? OperationFailed;

    public event Action<AnnotationPreferences>? PreferencesChanged;

    public Func<int>? StagingQueueCountProvider { get; set; }

    /// <summary>外部会话互斥守卫（例如滚动长截图进行中返回 false，防止覆盖层并发冲突）。</summary>
    public Func<bool>? CanStartCaptureGuard { get; set; }

    public OverlayToolbarPreferences CurrentOverlayToolbarPreferences => _overlayToolbarPreferences;

    public void ApplyOverlayToolbarPreferences(OverlayToolbarPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        OverlayToolbarPreferences normalized = preferences.Normalize();
        if (_overlayToolbarPreferences.Equals(normalized))
        {
            return;
        }

        _overlayToolbarPreferences = normalized;
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            _overlayWindows[i].ApplyToolbarPreferences(normalized);
        }

        if (_activeSession is not null)
        {
            RefreshAllOverlays();
        }
    }

    public AnnotationPreferences CurrentAnnotationPreferences => new()
    {
        ColorHex = AnnotationPreferences.FormatColorHex(_activeAnnotations.FallbackColor),
        SizePreset = _activeAnnotations.FallbackSizePreset,
        PickerColorFormat = _preferredColorFormat,
        ShapeKind = _activeAnnotations.ShapeKind,
        ShapeFillMode = _activeAnnotations.ShapeFillMode,
        LineKind = _activeAnnotations.LineKind,
        MosaicDrawMode = _activeAnnotations.MosaicDrawMode,
        HighlighterDrawMode = _activeAnnotations.HighlighterDrawMode,
        EraserDrawMode = _activeAnnotations.EraserDrawMode,
        EraserMode = _activeAnnotations.EraserMode,
        SpotlightShape = _activeAnnotations.SpotlightShape,
        LoupeZoomFactor = _activeAnnotations.LoupeZoomFactor,
        TextFontSize = _activeAnnotations.CurrentTextLogicalFontSize,
        TextFontFamily = _activeAnnotations.CurrentTextFontFamily,
        ToolStyles = AnnotationToolStylesPreferences.FromToolStyleSet(_activeAnnotations.GetToolStylesSnapshot())
    };

    public void ApplyAnnotationPreferences(AnnotationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        AnnotationPreferences normalized = preferences.Normalize();
        AnnotationToolStylesPreferences toolStyles = normalized.GetEffectiveToolStyles();
        _activeAnnotations.ApplyToolStyles(
            toolStyles.ToToolStyleSet(),
            fallbackColor: normalized.GetColor(),
            fallbackSizePreset: normalized.SizePreset);
        _activeAnnotations.ApplyTextStylePreferences(
            normalized.GetEffectiveTextFontSize(),
            normalized.GetEffectiveTextFontFamily());
        _ = _activeAnnotations.SetShapeKind(normalized.ShapeKind);
        _ = _activeAnnotations.SetShapeFillMode(normalized.ShapeFillMode);
        _ = _activeAnnotations.SetLineKind(normalized.LineKind);
        _ = _activeAnnotations.SetRegionDrawMode(AnnotationTool.Mosaic, normalized.MosaicDrawMode);
        _ = _activeAnnotations.SetRegionDrawMode(AnnotationTool.Highlighter, normalized.HighlighterDrawMode);
        _ = _activeAnnotations.SetRegionDrawMode(AnnotationTool.Eraser, normalized.EraserDrawMode);
        _ = _activeAnnotations.SetEraserMode(normalized.GetEffectiveEraserMode());
        _ = _activeAnnotations.SetSpotlightShape(normalized.SpotlightShape);
        _ = _activeAnnotations.SetLoupeZoomFactor(normalized.LoupeZoomFactor);
        _preferredColorFormat = normalized.PickerColorFormat;

        if (_activeSession is not null)
        {
            if (_activeSession.ColorFormat != _preferredColorFormat)
            {
                _activeSession.ToggleColorFormat();
            }

            RefreshAllOverlays();
        }
    }

    public bool IsSessionActive => _activeSession is not null;

    public OverlayPoolState PoolState => _lifecycleController.State;

    public int CachedOverlayWindowCount => _overlayWindows.Count;

    public double LastActivationElapsedMs { get; private set; }

    internal int CurrentStagingQueueCount => Math.Max(0, StagingQueueCountProvider?.Invoke() ?? 0);

    internal AnnotationSessionState ActiveAnnotations => _activeAnnotations;

    internal IReadOnlyList<OverlayWindow> OverlayWindows => _overlayWindows;

    internal IReadOnlyList<MonitorInfo> LastPresentationOrder => _lastPresentationOrder;

    internal bool IsIdleTimerRunning => _idleDestroyTimer.IsEnabled;

    internal TimeSpan CurrentIdleTimerInterval => _idleDestroyTimer.Interval;

    internal Func<(bool HasCursor, int PhysicalX, int PhysicalY)>? InitialCursorProviderForTesting { get; set; }

    public TimeSpan IdleDestroyTimeout
    {
        get => _lifecycleController.Options.IdleDestroyTimeout;
        set
        {
            _lifecycleController.Options.IdleDestroyTimeout = value;
            if (_lifecycleController.State == OverlayPoolState.WarmHidden)
            {
                if (_lifecycleController.TryDestroyIfIdle(out TimeSpan remaining))
                {
                    _idleDestroyTimer.Stop();
                    DestroyOverlayWindowsInternal();
                    ReclaimManagedMemory();
                    WarmPoolDestroyed?.Invoke();
                }
                else if (remaining > TimeSpan.Zero)
                {
                    RestartIdleTimer(remaining);
                }
            }
        }
    }

    public bool StartCaptureSession()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (IsSessionActive)
        {
            return false;
        }

        if (CanStartCaptureGuard is not null && !CanStartCaptureGuard())
        {
            return false;
        }

        Stopwatch sw = Stopwatch.StartNew();
        _previousForegroundHwnd = Win32WindowHelper.GetForegroundWindowHandle();
        CaptureSourceWindowTitleOnce(_previousForegroundHwnd);

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            return false;
        }

        PixelRect virtualBounds = MonitorTopologyCalculator.ComputeVirtualBounds(monitors);
        if (virtualBounds.IsEmpty)
        {
            return false;
        }

        // 在显示覆盖窗与抓屏前先通知外部悬浮组件（如队列胶囊）隐藏并刷新 DWM，杜绝残影被截入画面或干扰 DWM 吸附。
        CancelActiveOcrOperation(clearFeedback: true);
        _activeAnnotations.ClearAll();
        ResetAutoRedactionUxState();
        _captureSuspendedNotified = true;
        BeforeScreenCapture?.Invoke();

        List<ICapturedFrame> capturedFrames = new(monitors.Count);

        try
        {
            // 在显示覆盖窗之前先完成 DWM 顶层窗口枚举、可探测目标快照与全屏抓取（严禁同步调用 UIA）。
            IReadOnlyList<PixelRect> visibleWindows = _windowDetector.GetVisibleWindowBounds();
            IReadOnlyList<WindowProbeTarget> probeTargets = CaptureSubRegionProbeTargetsBeforeShow();

            foreach (MonitorInfo monitor in monitors)
            {
                ICapturedFrame frame = _captureService.CaptureRegion(monitor.PhysicalBounds);
                capturedFrames.Add(frame);
            }

            _idleDestroyTimer.Stop();

            OverlaySessionActivation activation = _lifecycleController.BeginSession(monitors);
            if (activation.NeedsRecreateWindows || _overlayWindows.Count != monitors.Count)
            {
                DestroyOverlayWindowsInternal();
                foreach (MonitorInfo monitor in monitors)
                {
                    _overlayWindows.Add(new OverlayWindow(monitor, this));
                }
            }

            _activeFrames.AddRange(capturedFrames);
            capturedFrames.Clear();

            SelectionSessionState session = new(
                virtualBounds,
                monitors,
                visibleWindows,
                initialColorFormat: _preferredColorFormat);

            (bool hasCursor, int rawCursorX, int rawCursorY) = InitialCursorProviderForTesting is not null
                ? InitialCursorProviderForTesting()
                : (Win32WindowHelper.TryGetPhysicalCursorPosition(out int cx, out int cy), cx, cy);
            (int initialX, int initialY, MonitorInfo activeMonitor) = ResolveInitialCursorAndMonitor(
                monitors,
                hasCursor,
                rawCursorX,
                rawCursorY);
            session.OnPointerMove(initialX, initialY);

            _activeSession = session;

            int activeIndex = 0;
            for (int i = 0; i < _overlayWindows.Count; i++)
            {
                if (_overlayWindows[i].Monitor == activeMonitor)
                {
                    activeIndex = i;
                    break;
                }
            }

            int badgeOwnerIndex = ComputeBadgeOwnerIndex(session.ActiveHighlightRect);
            int toolbarOwnerIndex = ComputeToolbarOwnerIndex(session);
            int entryHintOwnerIndex = ComputeEntryHintOwnerIndex(session);
            _lastPresentationOrder.Clear();

            // 先展示所有非活跃副屏（ShowActivated=False + SWP_NOACTIVATE），最后展示并激活光标所在屏，防止副屏抢焦点。
            for (int i = 0; i < _overlayWindows.Count; i++)
            {
                if (i == activeIndex)
                {
                    continue;
                }

                OverlayWindow window = _overlayWindows[i];
                window.PresentFrame(
                    _activeFrames[i],
                    session,
                    _activeAnnotations,
                    SampleMosaicCellColor,
                    activate: false,
                    showSizeBadge: i == badgeOwnerIndex,
                    showActionToolbar: i == toolbarOwnerIndex,
                    showEntryShortcutHint: i == entryHintOwnerIndex);
                _lastPresentationOrder.Add(window.Monitor);
            }

            OverlayWindow activeWindow = _overlayWindows[activeIndex];
            activeWindow.PresentFrame(
                _activeFrames[activeIndex],
                session,
                _activeAnnotations,
                SampleMosaicCellColor,
                activate: true,
                showSizeBadge: activeIndex == badgeOwnerIndex,
                showActionToolbar: activeIndex == toolbarOwnerIndex,
                showEntryShortcutHint: activeIndex == entryHintOwnerIndex);
            _lastPresentationOrder.Add(activeWindow.Monitor);
            BeginSubRegionProbeSession(probeTargets, initialX, initialY);

            sw.Stop();
            LastActivationElapsedMs = sw.Elapsed.TotalMilliseconds;
            return true;
        }
        catch
        {
            foreach (ICapturedFrame frame in capturedFrames)
            {
                frame.Dispose();
            }

            EndSessionInternal(
                confirmedSelection: null,
                outcome: SelectionOutcomeKind.CopyToClipboard,
                pickedColor: null,
                notifyCancelled: false,
                restorePreviousForeground: true);
            throw;
        }
    }

    public void CancelSession()
    {
        if (!IsSessionActive)
        {
            return;
        }

        EndSessionInternal(
            confirmedSelection: null,
            outcome: SelectionOutcomeKind.CopyToClipboard,
            pickedColor: null,
            notifyCancelled: true,
            restorePreviousForeground: true);
    }

    /// <summary>
    /// 主动将隐藏覆盖窗销毁至冷态（压低常驻内存）。
    /// </summary>
    public bool DestroyWarmWindowsNow()
    {
        if (IsSessionActive)
        {
            return false;
        }

        _idleDestroyTimer.Stop();
        bool changed = _lifecycleController.ForceDestroyToCold();
        bool hadWindows = _overlayWindows.Count > 0;
        DestroyOverlayWindowsInternal();

        if (changed || hadWindows)
        {
            ReclaimManagedMemory();
            WarmPoolDestroyed?.Invoke();
            return true;
        }

        return false;
    }

    internal void HandleUnexpectedWindowClosed(OverlayWindow closedWindow)
    {
        _ = _overlayWindows.Remove(closedWindow);

        if (IsSessionActive)
        {
            EndSessionInternal(
                confirmedSelection: null,
                outcome: SelectionOutcomeKind.CopyToClipboard,
                pickedColor: null,
                notifyCancelled: true,
                restorePreviousForeground: true);
        }

        _idleDestroyTimer.Stop();
        DestroyOverlayWindowsInternal();
        _ = _lifecycleController.ForceDestroyToCold();
    }

    internal void SimulateIdleTimerTickForTesting()
    {
        OnIdleTimerTick(_idleDestroyTimer, EventArgs.Empty);
    }

    internal void HandleDisplayTopologyChangedForTesting()
    {
        ProcessDisplayTopologyChanged();
    }

    internal void HandlePointerMove(int physicalX, int physicalY, bool isShiftPressed = false, bool allowAutoRedactionHover = true)
    {
        if (_activeSession is null)
        {
            return;
        }

        _isPointerSuppressedByOverlayChrome = !allowAutoRedactionHover;

        if (TryHandlePendingAutoRedactionRemovalOnPointerMove(physicalX, physicalY))
        {
            return;
        }

        if (_activeAnnotations.IsDraggingActiveHandle && _activeSession.Phase == SelectionPhase.Selected)
        {
            _activeSession.OnPointerMove(physicalX, physicalY);
            _ = _activeAnnotations.UpdateActiveHandleEdit(physicalX, physicalY, _activeSession.Selection, isShiftPressed);
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsDrawing && _activeSession.Phase == SelectionPhase.Selected)
        {
            _activeSession.OnPointerMove(physicalX, physicalY);
            _ = _activeAnnotations.UpdateStroke(physicalX, physicalY, _activeSession.Selection, isShiftPressed);
            RefreshAllOverlays();
            return;
        }

        PixelRect previousSelection = _activeSession.Selection;
        SelectionPhase previousPhase = _activeSession.Phase;
        _activeSession.OnPointerMove(physicalX, physicalY);
        if (_activeSession.Phase == SelectionPhase.HoverDetect)
        {
            RequestSubRegionProbeIfActive(physicalX, physicalY);
        }

        CancelOcrIfSelectionChanged(previousSelection, previousPhase);
        RefreshAllOverlays();
    }

    internal void HandleLeftButtonDown(int physicalX, int physicalY, bool isShiftPressed = false)
    {
        if (_activeSession is null)
        {
            return;
        }

        // Snipaste 手感：激活标注工具后锁定选区防误拖，支持单点定位、活跃标注微调与选区空白处固化起新笔。
        if (_activeSession.Phase == SelectionPhase.Selected &&
            !_activeSession.Selection.IsEmpty &&
            _activeAnnotations.IsAnnotationModeActive)
        {
            ClearAutoRedactionDoubleClickGuard();
            HandleAnnotationModeLeftButtonDown(physicalX, physicalY, isShiftPressed);
            return;
        }

        if (_activeSession.Phase == SelectionPhase.Selected &&
            !_activeSession.Selection.IsEmpty &&
            !_activeAnnotations.IsAnnotationModeActive &&
            TryBeginPendingAutoRedactionRemoval(physicalX, physicalY, startedInNoneMode: true))
        {
            return;
        }

        ClearAutoRedactionDoubleClickGuard();
        PixelRect previousSelection = _activeSession.Selection;
        SelectionPhase previousPhase = _activeSession.Phase;
        bool wasSelected = previousPhase == SelectionPhase.Selected;
        _activeSession.OnLeftButtonDown(physicalX, physicalY);
        CancelOcrIfSelectionChanged(previousSelection, previousPhase);
        if (wasSelected && _activeSession.Phase == SelectionPhase.DraggingNew)
        {
            _activeAnnotations.ClearAll();
            ResetAutoRedactionUxState();
        }

        RefreshAllOverlays();
    }

    internal void HandleLeftButtonUp(int physicalX, int physicalY, bool isShiftPressed = false)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (TryHandlePendingAutoRedactionRemovalOnLeftButtonUp(physicalX, physicalY))
        {
            return;
        }

        if (_activeAnnotations.IsDraggingActiveHandle)
        {
            _activeSession.OnPointerMove(physicalX, physicalY);
            _ = _activeAnnotations.UpdateActiveHandleEdit(physicalX, physicalY, _activeSession.Selection, isShiftPressed);
            _activeAnnotations.EndActiveHandleEdit();
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsDrawing)
        {
            if (_activeAnnotations.IsClickPlacingLine)
            {
                RefreshAllOverlays();
                return;
            }

            _activeSession.OnPointerMove(physicalX, physicalY);
            _ = _activeAnnotations.CompleteOrEnterClickPlacement(
                physicalX,
                physicalY,
                _activeSession.Selection,
                isShiftPressed);
            RefreshAllOverlays();
            return;
        }

        if (_activeSession.Phase == SelectionPhase.Selected && _activeAnnotations.IsAnnotationModeActive)
        {
            RefreshAllOverlays();
            return;
        }

        PixelRect previousSelection = _activeSession.Selection;
        SelectionPhase previousPhase = _activeSession.Phase;
        _activeSession.OnLeftButtonUp(physicalX, physicalY);
        CancelOcrIfSelectionChanged(previousSelection, previousPhase);
        RefreshAllOverlays();
    }

    internal void HandleShiftStateChanged(bool isShiftPressed)
    {
        if (_activeSession is null || _activeSession.Phase != SelectionPhase.Selected)
        {
            return;
        }

        if (_activeAnnotations.IsDraggingActiveHandle)
        {
            if (_activeAnnotations.UpdateActiveHandleConstraint(_activeSession.Selection, isShiftPressed))
            {
                RefreshAllOverlays();
            }

            return;
        }

        if (_activeAnnotations.IsDrawing &&
            _activeAnnotations.UpdateActiveStrokeConstraint(_activeSession.Selection, isShiftPressed))
        {
            RefreshAllOverlays();
        }
    }

    internal void HandleLeftDoubleClick(int physicalX, int physicalY)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_activeSession.Phase == SelectionPhase.Selected && _activeAnnotations.IsAnnotationModeActive)
        {
            // 标注态内禁止双击触发复制退出，避免打码或双击选词时误退出截屏。
            return;
        }

        if (ShouldSuppressLeftDoubleClickConfirm(physicalX, physicalY))
        {
            return;
        }

        SelectionAction action = _activeSession.OnLeftDoubleClick(physicalX, physicalY);
        ApplySelectionAction(action);
    }

    internal void HandleRightButtonClick()
    {
        if (_activeSession is null)
        {
            return;
        }

        ClearPendingAutoRedactionRemoval();

        if (_activeAnnotations.IsDraggingActiveHandle)
        {
            _activeAnnotations.CancelActiveHandleEdit();
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsClickPlacingLine)
        {
            _ = _activeAnnotations.FinishOrCancelClickPlacingPolyline();
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsDrawing)
        {
            _activeAnnotations.CancelStroke();
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsAnnotationModeActive)
        {
            // Snipaste 手感：标注态右键自动提交文字、固化活跃标注并退出当前标注工具回到选区调整态。
            _ = _activeAnnotations.DeactivateTool();
            RefreshAllOverlays();
            return;
        }

        SelectionAction action = _activeSession.OnRightButtonClick();
        ApplySelectionAction(action);
    }

    internal void HandleEscape()
    {
        if (_activeSession is null)
        {
            return;
        }

        if (TryCloseOpenTextStylePopupsOnOverlays())
        {
            return;
        }

        ClearPendingAutoRedactionRemoval();

        if (_activeAnnotations.IsEditingText)
        {
            // 文字输入态按 Esc 仅取消当前文字草稿；非文字/单点态按 Esc 直接退出截屏。
            _ = _activeAnnotations.CancelTextEdit();
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsClickPlacingLine)
        {
            // 单点待落终点态按 Esc 仅取消本次未落地预览，不直接退出截屏。
            _activeAnnotations.CancelStroke();
            RefreshAllOverlays();
            return;
        }

        SelectionAction action = _activeSession.OnEscapePressed();
        ApplySelectionAction(action);
    }

    internal void HandleConfirmKey()
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_activeAnnotations.IsClickPlacingLine)
        {
            _ = _activeAnnotations.FinishOrCancelClickPlacingPolyline();
            RefreshAllOverlays();
            return;
        }

        HandleCopySelection();
    }

    internal void HandleCopySelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnConfirmRequested();
        ApplySelectionAction(action);
    }

    internal void HandleSaveSelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnSaveRequested();
        ApplySelectionAction(action);
    }

    internal void HandleQuickSaveSelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnQuickSaveRequested();
        ApplySelectionAction(action);
    }

    internal void HandlePinSelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnPinRequested();
        ApplySelectionAction(action);
    }

    internal void HandleEnqueueSelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnEnqueueRequested();
        ApplySelectionAction(action);
    }

    internal void HandleScrollingCaptureSelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnScrollingCaptureRequested();
        ApplySelectionAction(action);
    }

    internal void HandleStartRecordingSelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnRecordingRequested();
        ApplySelectionAction(action);
    }

    internal void HandleBeautifySelection()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnBeautifyRequested();
        ApplySelectionAction(action);
    }

    internal void HandleSelectAnnotationTool(AnnotationTool tool)
    {
        if (_activeSession is null || _activeSession.Phase != SelectionPhase.Selected || _activeSession.Selection.IsEmpty)
        {
            return;
        }

        AnnotationShapeKind prevShape = _activeAnnotations.ShapeKind;
        AnnotationLineKind prevLine = _activeAnnotations.LineKind;

        ClearPendingAutoRedactionRemoval();
        _activeAnnotations.SelectTool(tool);
        RefreshAllOverlays();

        if (_activeAnnotations.ShapeKind != prevShape || _activeAnnotations.LineKind != prevLine)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleSetAnnotationColor(AnnotationColor color)
    {
        if (_activeSession is null)
        {
            return;
        }

        AnnotationPreferences previousPreferences = CurrentAnnotationPreferences;
        _activeAnnotations.SetColor(color);
        RefreshAllOverlays();
        RestoreFocusToActiveTextEditor();
        AnnotationPreferences updatedPreferences = CurrentAnnotationPreferences;
        if (updatedPreferences != previousPreferences)
        {
            PreferencesChanged?.Invoke(updatedPreferences);
        }
    }

    internal void HandleSetAnnotationSizePreset(AnnotationSizePreset preset)
    {
        if (_activeSession is null)
        {
            return;
        }

        double dpiScale = ResolveActiveStyleDpiScale();

        AnnotationPreferences previousPreferences = CurrentAnnotationPreferences;
        _activeAnnotations.SetSizePreset(preset, dpiScale, _activeSession.Selection);
        RefreshAllOverlays();
        RestoreFocusToActiveTextEditor();
        AnnotationPreferences updatedPreferences = CurrentAnnotationPreferences;
        if (updatedPreferences != previousPreferences)
        {
            PreferencesChanged?.Invoke(updatedPreferences);
        }
    }

    internal void HandleMouseCaptureLost()
    {
        if (_activeSession is null)
        {
            return;
        }

        if (HasPendingAutoRedactionRemoval)
        {
            ClearPendingAutoRedactionRemoval();
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsDraggingActiveHandle)
        {
            _activeAnnotations.EndActiveHandleEdit();
            RefreshAllOverlays();
            return;
        }

        if (_activeAnnotations.IsDrawing && !_activeAnnotations.IsClickPlacingLine)
        {
            _activeAnnotations.CancelStroke();
            RefreshAllOverlays();
            return;
        }

        if (_activeSession.Phase is SelectionPhase.DraggingNew or SelectionPhase.MovingSelection or SelectionPhase.ResizingSelection)
        {
            _activeSession.OnLeftButtonUp(_activeSession.CursorX, _activeSession.CursorY);
            RefreshAllOverlays();
        }
    }

    internal void RestoreFocusToActiveTextEditor()
    {
        if (_activeSession is null || _activeAnnotations.ActiveTextDraft is not { } draft)
        {
            return;
        }

        foreach (OverlayWindow window in _overlayWindows)
        {
            if (ContainsPoint(window.Monitor.PhysicalBounds, draft.Anchor.X, draft.Anchor.Y))
            {
                window.FocusInlineTextEditor();
                break;
            }
        }
    }

    internal void NotifyUiOperationFailed(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        OperationFailed?.Invoke(exception);
    }

    internal void HandleUndoAnnotation(bool? isShiftPressed = null)
    {
        if (_activeSession is null)
        {
            return;
        }

        ClearPendingAutoRedactionRemoval();

        if (_activeAnnotations.IsClickPlacingLine)
        {
            if (_activeAnnotations.StepBackClickPlacingVertex(_activeSession.Selection, isShiftPressed))
            {
                RefreshAllOverlays();
            }

            return;
        }

        if (_activeAnnotations.Undo())
        {
            RefreshAllOverlays();
        }
    }

    internal void HandleRedoAnnotation()
    {
        if (_activeSession is null)
        {
            return;
        }

        ClearPendingAutoRedactionRemoval();

        if (_activeAnnotations.Redo())
        {
            RefreshAllOverlays();
        }
    }

    internal void HandleUpdateTextDraft(string? text)
    {
        if (_activeSession is null)
        {
            return;
        }

        _activeAnnotations.UpdateTextDraft(text);
    }

    internal void HandleCommitTextEdit()
    {
        if (_activeSession is null || !_activeAnnotations.IsEditingText)
        {
            return;
        }

        _ = _activeAnnotations.CommitTextEdit();
        RefreshAllOverlays();
    }

    internal void HandleCancelTextEdit()
    {
        if (_activeSession is null || !_activeAnnotations.IsEditingText)
        {
            return;
        }

        _ = _activeAnnotations.CancelTextEdit();
        RefreshAllOverlays();
    }

    internal void HandleToggleColorFormat()
    {
        if (_activeSession is null || _activeAnnotations.IsAnnotationModeActive)
        {
            return;
        }

        _activeSession.ToggleColorFormat();
        _preferredColorFormat = _activeSession.ColorFormat;
        RefreshAllOverlays();
        PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
    }

    internal void HandlePickColor()
    {
        if (_activeSession is null)
        {
            return;
        }

        SelectionAction action = _activeSession.OnPickColorRequested();
        ApplySelectionAction(action);
    }

    internal void HandleNudge(int deltaX, int deltaY)
    {
        if (_activeSession is null || _activeAnnotations.IsAnnotationModeActive)
        {
            return;
        }

        ClearPendingAutoRedactionRemoval();

        if (_activeSession.NudgeSelection(deltaX, deltaY))
        {
            CancelActiveOcrOperation(clearFeedback: true);
            RefreshAllOverlays();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _idleDestroyTimer.Stop();
        _idleDestroyTimer.Tick -= OnIdleTimerTick;

        CancelActiveOcrOperation(clearFeedback: true);
        DisposeSubRegionProbeSession();
        _activeSession = null;
        _activeAnnotations.ClearAll();
        ResetAutoRedactionUxState();
        _captureSuspendedNotified = false;
        try
        {
            DestroyOverlayWindowsInternal();
        }
        finally
        {
            ReleaseActiveFrames();
            _ = _lifecycleController.ForceDestroyToCold();
        }
    }

    private int ComputeBadgeOwnerIndex(PixelRect highlight)
    {
        if (highlight.IsEmpty || _overlayWindows.Count == 0)
        {
            return -1;
        }

        MonitorInfo[] monitors = CollectOverlayMonitors();
        return SelectionMath.SelectBadgeOwnerMonitorIndex(highlight, monitors);
    }

    private int ComputeToolbarOwnerIndex(SelectionSessionState session)
    {
        if (session.Phase != SelectionPhase.Selected || session.Selection.IsEmpty || _overlayWindows.Count == 0)
        {
            return -1;
        }

        MonitorInfo[] monitors = CollectOverlayMonitors();
        return ToolbarPlacementMath.SelectToolbarOwnerMonitorIndex(session.Selection, monitors);
    }

    private int ComputeEntryHintOwnerIndex(SelectionSessionState session)
    {
        if (session.Phase != SelectionPhase.HoverDetect || _overlayWindows.Count == 0)
        {
            return -1;
        }

        if (session.HasCursorPosition)
        {
            for (int i = 0; i < _overlayWindows.Count; i++)
            {
                if (ContainsPoint(_overlayWindows[i].Monitor.PhysicalBounds, session.CursorX, session.CursorY))
                {
                    return i;
                }
            }
        }

        return 0;
    }

    private static (int PhysicalX, int PhysicalY, MonitorInfo Monitor) ResolveInitialCursorAndMonitor(
        IReadOnlyList<MonitorInfo> monitors,
        bool hasSystemCursor,
        int rawCursorX,
        int rawCursorY)
    {
        if (hasSystemCursor)
        {
            MonitorInfo? containing = MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, rawCursorX, rawCursorY);
            if (containing is not null)
            {
                return (rawCursorX, rawCursorY, containing);
            }

            // 异形 L 型多屏虚空区或极右/极下边界：回退至欧氏距离最近的显示器并钳位至其有效物理像素内，确保首帧放大镜必现。
            MonitorInfo nearest = monitors[0];
            long bestDistSq = long.MaxValue;
            int bestX = nearest.PhysicalBounds.Left;
            int bestY = nearest.PhysicalBounds.Top;

            foreach (MonitorInfo monitor in monitors)
            {
                PixelRect b = monitor.PhysicalBounds;
                int clampedX = Math.Clamp(rawCursorX, b.Left, b.Right - 1);
                int clampedY = Math.Clamp(rawCursorY, b.Top, b.Bottom - 1);
                long dx = (long)rawCursorX - clampedX;
                long dy = (long)rawCursorY - clampedY;
                long distSq = (dx * dx) + (dy * dy);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    nearest = monitor;
                    bestX = clampedX;
                    bestY = clampedY;
                }
            }

            return (bestX, bestY, nearest);
        }

        MonitorInfo primary = monitors[0];
        return (
            primary.PhysicalBounds.Left + (primary.PhysicalBounds.Width / 2),
            primary.PhysicalBounds.Top + (primary.PhysicalBounds.Height / 2),
            primary);
    }

    private MonitorInfo[] CollectOverlayMonitors()
    {
        MonitorInfo[] monitors = new MonitorInfo[_overlayWindows.Count];
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            monitors[i] = _overlayWindows[i].Monitor;
        }

        return monitors;
    }

    private void ApplySelectionAction(SelectionAction action)
    {
        switch (action.Kind)
        {
            case SelectionActionKind.ClearSelection:
                CancelActiveOcrOperation(clearFeedback: true);
                _activeAnnotations.ClearAll();
                ResetAutoRedactionUxState();
                RefreshAllOverlays();
                if (_activeSession is { Phase: SelectionPhase.HoverDetect, HasCursorPosition: true })
                {
                    RequestSubRegionProbeIfActive(_activeSession.CursorX, _activeSession.CursorY);
                }

                break;

            case SelectionActionKind.ConfirmSelection:
                EndSessionInternal(
                    confirmedSelection: action.Selection,
                    outcome: SelectionOutcomeKind.CopyToClipboard,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: true);
                break;

            case SelectionActionKind.SaveSelection:
                // 保存场景随后需弹出系统 SaveFileDialog，切勿把前台焦点抢回截屏前的外部窗口。
                EndSessionInternal(
                    confirmedSelection: action.Selection,
                    outcome: SelectionOutcomeKind.SaveAsPng,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: false);
                break;

            case SelectionActionKind.QuickSaveSelection:
                // 静默快速保存无需弹窗，直接烘焙退出遮罩并立即归还桌面焦点。
                EndSessionInternal(
                    confirmedSelection: action.Selection,
                    outcome: SelectionOutcomeKind.QuickSave,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: true);
                break;

            case SelectionActionKind.PinSelection:
                // 原位贴图场景随后将激活贴图窗，不抢回外部前景窗焦点。
                EndSessionInternal(
                    confirmedSelection: action.Selection,
                    outcome: SelectionOutcomeKind.PinToScreen,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: false);
                break;

            case SelectionActionKind.EnqueueSelection:
                // 连拍入队后立即退出遮罩并归还桌面焦点，悬浮队列胶囊不抢焦点浮现。
                EndSessionInternal(
                    confirmedSelection: action.Selection,
                    outcome: SelectionOutcomeKind.EnqueueToStaging,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: true);
                break;

            case SelectionActionKind.StartScrollingCapture:
                // 滚动长截图针对动态页面本身，不叠加静态单帧标注：立即释放冻结帧并恢复前景窗焦点后交接给长截图协调器。
                EndSessionInternal(
                    confirmedSelection: null,
                    outcome: SelectionOutcomeKind.CopyToClipboard,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: true,
                    scrollingCaptureSelection: action.Selection);
                break;

            case SelectionActionKind.StartRecording:
                // 区域录屏针对动态桌面本身，不叠加静态单帧标注：立即退出遮罩、归还桌面焦点并释放全部冻结帧后交接给录屏协调器。
                EndSessionInternal(
                    confirmedSelection: null,
                    outcome: SelectionOutcomeKind.CopyToClipboard,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: true,
                    recordingSelection: action.Selection);
                break;

            case SelectionActionKind.BeautifySelection:
                // 选区直达美化预览随后将激活美化预览窗，不抢回外部前景窗焦点。
                EndSessionInternal(
                    confirmedSelection: action.Selection,
                    outcome: SelectionOutcomeKind.Beautify,
                    pickedColor: null,
                    notifyCancelled: false,
                    restorePreviousForeground: false);
                break;

            case SelectionActionKind.PickColor:
                if (TrySampleCurrentCursorColor(out ColorPickedInfo? picked))
                {
                    // Snipaste 经典手感：按 C 取色后写入剪贴板并立即退出截屏归还焦点。
                    EndSessionInternal(
                        confirmedSelection: null,
                        outcome: SelectionOutcomeKind.CopyToClipboard,
                        pickedColor: picked,
                        notifyCancelled: false,
                        restorePreviousForeground: true);
                }

                break;

            case SelectionActionKind.ExitSession:
                EndSessionInternal(
                    confirmedSelection: null,
                    outcome: SelectionOutcomeKind.CopyToClipboard,
                    pickedColor: null,
                    notifyCancelled: true,
                    restorePreviousForeground: true);
                break;
        }
    }

    private bool TrySampleCurrentCursorColor(out ColorPickedInfo? picked)
    {
        picked = null;
        if (_activeSession is null || !_activeSession.HasCursorPosition)
        {
            return false;
        }

        int px = _activeSession.CursorX;
        int py = _activeSession.CursorY;

        foreach (OverlayWindow window in _overlayWindows)
        {
            if (window.TrySamplePixelColor(px, py, out byte r, out byte g, out byte b))
            {
                string formatted = SelectionSessionState.FormatColor(r, g, b, _activeSession.ColorFormat);
                picked = new ColorPickedInfo(px, py, r, g, b, formatted);
                return true;
            }
        }

        return false;
    }

    private void RefreshAllOverlays()
    {
        if (_activeSession is null)
        {
            return;
        }

        SyncAutoRedactionStateBeforeRefresh();

        int badgeOwnerIndex = ComputeBadgeOwnerIndex(_activeSession.ActiveHighlightRect);
        int toolbarOwnerIndex = ComputeToolbarOwnerIndex(_activeSession);
        int entryHintOwnerIndex = ComputeEntryHintOwnerIndex(_activeSession);
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            _overlayWindows[i].RefreshOverlay(
                _activeSession,
                _activeAnnotations,
                showSizeBadge: i == badgeOwnerIndex,
                showActionToolbar: i == toolbarOwnerIndex,
                showEntryShortcutHint: i == entryHintOwnerIndex);
        }
    }

    private AnnotationColor SampleMosaicCellColor(PixelRect globalCellBounds)
    {
        if (globalCellBounds.IsEmpty || _activeFrames.Count == 0)
        {
            return AnnotationColor.Black;
        }

        long sumR = 0;
        long sumG = 0;
        long sumB = 0;
        long totalPixels = 0;

        foreach (ICapturedFrame frame in _activeFrames)
        {
            PixelRect overlap = SelectionMath.Clamp(globalCellBounds, frame.Bounds);
            if (overlap.IsEmpty)
            {
                continue;
            }

            PixelRect local = new(
                overlap.Left - frame.Bounds.Left,
                overlap.Top - frame.Bounds.Top,
                overlap.Width,
                overlap.Height);

            AnnotationColor partAvg = AnnotationGeometryMath.SampleAverageBgra(
                frame.GetPixelBytes(),
                frame.Width,
                frame.Height,
                frame.Stride,
                local);

            long weight = (long)local.Width * local.Height;
            sumR += partAvg.R * weight;
            sumG += partAvg.G * weight;
            sumB += partAvg.B * weight;
            totalPixels += weight;
        }

        if (totalPixels == 0)
        {
            return AnnotationColor.Black;
        }

        return new AnnotationColor(
            (byte)(sumR / totalPixels),
            (byte)(sumG / totalPixels),
            (byte)(sumB / totalPixels),
            255);
    }

    private double ResolveDpiScaleAt(int physicalX, int physicalY)
    {
        foreach (OverlayWindow window in _overlayWindows)
        {
            if (ContainsPoint(window.Monitor.PhysicalBounds, physicalX, physicalY))
            {
                return window.Monitor.ScaleX;
            }
        }

        return _overlayWindows.Count > 0 ? _overlayWindows[0].Monitor.ScaleX : 1.0;
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    private void EndSessionInternal(
        PixelRect? confirmedSelection,
        SelectionOutcomeKind outcome,
        ColorPickedInfo? pickedColor,
        bool notifyCancelled,
        bool restorePreviousForeground,
        PixelRect? scrollingCaptureSelection = null,
        PixelRect? recordingSelection = null,
        OcrTextExtractedInfo? extractedOcrText = null,
        CustomActionConfig? customAction = null)
    {
        CancelActiveOcrOperation(clearFeedback: true);

        CapturedImage? croppedImage = null;
        IReadOnlyList<AnnotationItem>? initialPinAnnotations = null;
        int redactionCount = 0;
        Exception? cropException = null;
        string sourceWindowTitle = _capturedSourceWindowTitle;
        string sourceProcessName = _capturedSourceProcessName;
        bool shouldNotifyCaptureEnded = _captureSuspendedNotified;
        _captureSuspendedNotified = false;

        try
        {
            if (confirmedSelection is { IsEmpty: false } rectToCrop && _activeFrames.Count > 0)
            {
                IReadOnlyList<AnnotationItem> annotationsToBake = _activeAnnotations.CommitPendingAndGetSnapshot();
                redactionCount = CountRedactionAnnotations(annotationsToBake);

                // 必须在释放底层 GDI DIBSection 之前完成独立像素裁剪；任何异常均不得跳过后续清理。
                croppedImage = ImageCropper.Crop(rectToCrop, _activeFrames);
                if (annotationsToBake.Count > 0)
                {
                    if (outcome == SelectionOutcomeKind.PinToScreen)
                    {
                        initialPinAnnotations = AnnotationCoordinateTransform.TranslateAll(
                            annotationsToBake,
                            -rectToCrop.Left,
                            -rectToCrop.Top);
                    }
                    else
                    {
                        croppedImage = AnnotationRenderer.Render(croppedImage, annotationsToBake);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            cropException = ex;
        }
        finally
        {
            HandleCommitTextFontSizePreview(restoreTextEditorFocus: false);
            InvalidateSubRegionProbeSessionGeneration();
            _activeSession = null;
            _activeAnnotations.ClearAll();
            ResetAutoRedactionUxState();

            try
            {
                foreach (OverlayWindow window in _overlayWindows)
                {
                    try
                    {
                        window.HideAndReleaseFrame();
                    }
                    catch
                    {
                        // 单窗隐藏失败不得跳过其余窗口清理与底层帧释放。
                    }
                }
            }
            finally
            {
                // 退出截屏会话时立即释放全部抓屏 DIBSection，确保 LiveDIBs 严格归零。
                ReleaseActiveFrames();
                // 遮罩隐藏与 GDI 帧归还后再回收后台探测会话，避免慢速跨进程 COM 调用卡住覆盖窗消失。
                DisposeSubRegionProbeSession();
            }

            nint previousHwnd = _previousForegroundHwnd;
            _previousForegroundHwnd = nint.Zero;
            _capturedSourceWindowTitle = string.Empty;
            _capturedSourceProcessName = string.Empty;
            if (restorePreviousForeground || cropException is not null)
            {
                _ = Win32WindowHelper.TryRestoreForegroundWindow(previousHwnd);
            }

            TimeSpan idleTimeout = _lifecycleController.EndSession();
            if (idleTimeout > TimeSpan.Zero)
            {
                RestartIdleTimer(idleTimeout);
            }
        }

        try
        {
            if (cropException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cropException).Throw();
            }

            if (pickedColor is not null)
            {
                ColorPicked?.Invoke(pickedColor);
                return;
            }

            if (extractedOcrText is not null)
            {
                OcrTextExtracted?.Invoke(extractedOcrText);
                return;
            }

            if (scrollingCaptureSelection is { IsEmpty: false } scrollingRect)
            {
                _pendingScrollingSourceWindowTitle = sourceWindowTitle;
                _pendingScrollingSourceProcessName = sourceProcessName;
                ScrollingCaptureRequested?.Invoke(scrollingRect);
                return;
            }

            if (recordingSelection is { IsEmpty: false } recordRect)
            {
                RecordingRequested?.Invoke(new RecordingRequestedInfo(
                    recordRect,
                    sourceWindowTitle,
                    sourceProcessName));
                return;
            }

            if (confirmedSelection is { IsEmpty: false } rect && croppedImage is not null)
            {
                SelectionCompleted?.Invoke(new SelectionCompletedInfo(
                    rect,
                    outcome,
                    croppedImage,
                    LastActivationElapsedMs,
                    initialPinAnnotations,
                    sourceWindowTitle,
                    customAction,
                    redactionCount,
                    sourceProcessName));
            }
            else if (notifyCancelled)
            {
                SessionCancelled?.Invoke();
            }
        }
        finally
        {
            if (shouldNotifyCaptureEnded)
            {
                CaptureSessionEnded?.Invoke();
            }
        }
    }

    private static int CountRedactionAnnotations(IReadOnlyList<AnnotationItem> annotations)
    {
        int count = 0;
        for (int i = 0; i < annotations.Count; i++)
        {
            if (annotations[i].Tool == AnnotationTool.Mosaic)
            {
                count++;
            }
        }

        return count;
    }

    private void ReleaseActiveFrames()
    {
        foreach (ICapturedFrame frame in _activeFrames)
        {
            frame.Dispose();
        }

        _activeFrames.Clear();
    }

    private void DestroyOverlayWindowsInternal()
    {
        OverlayWindow[] snapshot = _overlayWindows.ToArray();
        _overlayWindows.Clear();

        foreach (OverlayWindow window in snapshot)
        {
            try
            {
                window.CloseForDisposal();
            }
            catch
            {
                // 忽略已关闭窗口异常，继续清理剩余窗口。
            }
        }
    }

    private void RestartIdleTimer(TimeSpan timeout)
    {
        _idleDestroyTimer.Stop();
        _idleDestroyTimer.Interval = timeout;
        _idleDestroyTimer.Start();
    }

    private void OnIdleTimerTick(object? sender, EventArgs e)
    {
        _idleDestroyTimer.Stop();

        if (_lifecycleController.TryDestroyIfIdle(out TimeSpan remaining))
        {
            DestroyOverlayWindowsInternal();
            ReclaimManagedMemory();
            WarmPoolDestroyed?.Invoke();
        }
        else if (remaining > TimeSpan.Zero)
        {
            // DispatcherTimer 受 ~15.6ms 调度粒度影响可能略早于单调时钟到期；按剩余时间重设以防永久失效。
            RestartIdleTimer(remaining);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ProcessDisplayTopologyChanged();
        });
    }

    private void ProcessDisplayTopologyChanged()
    {
        if (_lifecycleController.OnDisplayTopologyChanged())
        {
            _idleDestroyTimer.Stop();
            DestroyOverlayWindowsInternal();
            ReclaimManagedMemory();
            WarmPoolDestroyed?.Invoke();
        }
    }

    private static void ReclaimManagedMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
    }
}
