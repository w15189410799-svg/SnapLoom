using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图 / 美化窗 / 对比窗向连拍队列推送图像时附带的历史来源上下文（用于拼图美化隐私同构与脱敏计数保真）。
/// </summary>
public sealed record PinQueueEnqueueContext(
    string SourceWindowTitle,
    string SourceProcessName,
    HistoryPinBinding? HistoryBinding,
    int RedactionCount,
    IReadOnlyList<QueueHistorySourceAttribution>? AdditionalSources = null);

/// <summary>
/// 贴图窗对外操作回调（复制图像、保存 PNG、离线提取文字、加入连拍队列、显示器解析、穿透状态变更与关闭全部贴图），
/// 保持 PinWindow 本身不直接耦合剪贴板、OCR 引擎、文件对话框或窗口集合管理。
/// </summary>
public sealed class PinWindowCallbacks
{
    public Func<CapturedImage, bool>? CopyImage { get; init; }

    public Action<CapturedImage, Window?>? SaveImage { get; init; }

    public Func<CapturedImage, Window?, bool>? SaveImageWithResult { get; init; }

    public Func<CapturedImage, Window?, bool>? QuickSaveImage { get; init; }

    public Func<CapturedImage, bool>? PushToQueue { get; init; }

    public Func<CapturedImage, PinQueueEnqueueContext?, bool>? PushToQueueWithContext { get; init; }

    public Func<PixelRect, MonitorInfo?>? ResolveMonitorForBounds { get; init; }

    public Action<PinWindow, bool>? ClickThroughStateChanged { get; init; }

    public Func<PinWindow, PinDockEdge, bool>? CanDockToEdge { get; init; }

    public Action<PinWindow, PinDockEdge>? RequestDockToEdge { get; init; }

    public Action<PinWindow, PixelRect?>? RequestUndock { get; init; }

    public Action<PinWindow, PixelRect>? HandleDragReleased { get; init; }

    public Action<PinWindow, PixelRect>? RealignDockedWindow { get; init; }

    public Func<OcrImageInput, CancellationToken, Task<OcrRecognitionResult>>? RecognizeText { get; init; }

    public Func<string, bool>? CopyText { get; init; }

    public Action<OcrRecognitionResult>? OcrCompleted { get; init; }

    public Func<PrivacyPreferences>? GetPrivacyPreferences { get; init; }

    public Action<PinWindow>? EditModeEntering { get; init; }

    public Func<PinWindow, IReadOnlyList<PinCompareMenuOption>>? GetCompareCandidates { get; init; }

    public Func<PinWindow, PinWindow?, bool>? RequestCompareWithPin { get; init; }

    public Action<PinWindow>? RequestBeautify { get; init; }

    public Func<BeautifyOptions>? GetBeautifyPreferences { get; init; }

    public Action<BeautifyOptions>? UpdateBeautifyPreferences { get; init; }

    public Func<AnnotationPreferences>? GetAnnotationPreferences { get; init; }

    public Action<AnnotationPreferences>? UpdateAnnotationPreferences { get; init; }

    public Func<IReadOnlyList<CustomActionConfig>>? GetSingleCustomActions { get; init; }

    public Action<PinWindow, CustomActionConfig, CapturedImage>? RequestRunCustomAction { get; init; }

    public Action<PinWindow, CapturedImage, HistoryDeliveryKind, int>? PinDelivered { get; init; }

    public Action<PinWindow, string>? ActiveTextExtracted { get; init; }

    public Action<string, string, HistoryPinBinding?, CapturedImage, HistoryDeliveryKind, int>? BeautifyDelivered { get; init; }

    public Action<PinWindow>? PinActivated { get; init; }

    public Action<PinWindow>? MarkerChanged { get; init; }

    public Func<int>? AllocateNextMarkerNumber { get; init; }

    public Action? CloseAll { get; init; }

    public Func<int>? GetActiveCount { get; init; }

    public Action<Exception>? OperationFailed { get; init; }
}

/// <summary>
/// 基础静态置顶贴图窗（支持拖拽移动、滚轮缩放、悬停 × / 中键秒关 / 右键菜单 / Esc 关闭）。
/// 严格按物理像素定位与 1:1 渲染（100% 缩放时使用 NearestNeighbor 保证锐利，非 100% 时使用 HighQuality 平滑缩放）。
/// </summary>
public sealed partial class PinWindow : Window
{
    public const int BorderPhysicalPixels = 1;

    private static readonly SolidColorBrush ActiveBorderBrush = CreateFrozenBrush(Color.FromRgb(0, 168, 255));
    private static readonly SolidColorBrush InactiveBorderBrush = CreateFrozenBrush(Color.FromRgb(108, 122, 137));

    private CapturedImage _baseImage;
    private IReadOnlyList<AnnotationItem> _committedAnnotations;
    private CapturedImage _renderedImage;
    private readonly PinWindowCallbacks? _callbacks;
    private readonly DispatcherTimer _zoomBadgeTimer;

    private nint _hwnd;
    private bool _toolWindowStyleApplied;
    private PixelRect _currentPhysicalBounds;
    private bool _isApplyingPhysicalBounds;
    private double _currentScale;
    private readonly double _minScale;
    private double _dpiScaleX;
    private double _dpiScaleY;
    private bool _middleClosePending;
    private bool _capturedForMiddleClose;
    private bool _suppressLostMouseCapture;
    private bool _leftDragPending;
    private bool _capturedForLeftDrag;
    private Point _leftDragStartPoint;

    public PinWindow(
        CapturedImage image,
        PinPlacementResult initialPlacement,
        double initialDpiScaleX = 1.0,
        double initialDpiScaleY = 1.0,
        PinWindowCallbacks? callbacks = null,
        IReadOnlyList<AnnotationItem>? initialAnnotations = null,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? historyBinding = null)
    {
        ArgumentNullException.ThrowIfNull(image);

        _baseImage = image;
        _committedAnnotations = NormalizeInitialAnnotations(initialAnnotations);
        _renderedImage = BuildRenderedImage(_baseImage, _committedAnnotations);
        _callbacks = callbacks;
        SourceWindowTitle = sourceWindowTitle ?? string.Empty;
        SourceProcessName = sourceProcessName ?? string.Empty;
        HistoryBinding = historyBinding;
        _currentPhysicalBounds = initialPlacement.WindowPhysicalBounds;
        _currentScale = initialPlacement.Scale;
        _minScale = Math.Clamp(Math.Min(PinWindowMath.MinScale, initialPlacement.Scale), PinWindowMath.AbsoluteMinScale, PinWindowMath.MinScale);
        _dpiScaleX = initialDpiScaleX > 0 ? initialDpiScaleX : 1.0;
        _dpiScaleY = initialDpiScaleY > 0 ? initialDpiScaleY : 1.0;

        InitializeComponent();

        PinImage.Source = CreateBitmap(_renderedImage, _dpiScaleX * 96.0, _dpiScaleY * 96.0);
        UpdateScalingRenderMode();
        ApplyLogicalSizingForCurrentDpi();

        _zoomBadgeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(900)
        };
        _zoomBadgeTimer.Tick += OnZoomBadgeTimerTick;

        SourceInitialized += OnSourceInitialized;
        Activated += OnPinActivated;
        Deactivated += OnPinDeactivated;
        MouseEnter += OnPinMouseEnter;
        MouseLeave += OnPinMouseLeave;
        MouseLeftButtonDown += OnPinMouseLeftButtonDown;
        MouseMove += OnPinMouseMove;
        MouseLeftButtonUp += OnPinMouseLeftButtonUp;
        PreviewMouseDown += OnPinPreviewMouseDown;
        PreviewMouseUp += OnPinPreviewMouseUp;
        LostMouseCapture += OnPinLostMouseCapture;
        PreviewMouseWheel += OnPinPreviewMouseWheel;
        PreviewKeyDown += OnPinPreviewKeyDown;
        PreviewKeyUp += OnPinPreviewKeyUp;
        ContextMenuOpening += OnPinContextMenuOpening;
    }

    public PixelRect CurrentPhysicalBounds => _currentPhysicalBounds;

    public double CurrentScale => _currentScale;

    public CapturedImage BaseImage => _baseImage;

    public CapturedImage CurrentImage => GetCompositeImageForOutput();

    public int SourceWidth => _baseImage.Width;

    public int SourceHeight => _baseImage.Height;

    public string SourceWindowTitle { get; }

    public string SourceProcessName { get; }

    internal HistoryPinBinding? HistoryBinding { get; private set; }

    internal string? HistoryEntryId => HistoryBinding?.EntryId;

    internal void AttachHistoryBinding(HistoryPinBinding? binding)
    {
        HistoryBinding = binding;
    }

    internal int CountCurrentRedactions()
    {
        IReadOnlyList<AnnotationItem> annotations = CommittedAnnotations;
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

    internal bool IsHoverCloseButtonVisible => HoverCloseButton.Visibility == Visibility.Visible;

    internal bool IsStatusBadgeVisible => ZoomBadge.Visibility == Visibility.Visible;

    internal string StatusBadgeText => ZoomBadgeText.Text;

    internal Button HoverCloseButtonControl => HoverCloseButton;

    internal MenuItem CopyMenuItemControl => CopyMenuItem;

    internal MenuItem SaveMenuItemControl => SaveMenuItem;

    internal MenuItem BeautifyMenuItemControl => BeautifyMenuItem;

    internal MenuItem ExtractTextMenuItemControl => ExtractTextMenuItem;

    internal MenuItem ResetZoomMenuItemControl => ResetZoomMenuItem;

    internal MenuItem CloseCurrentMenuItemControl => CloseCurrentMenuItem;

    internal MenuItem CloseAllMenuItemControl => CloseAllMenuItem;

    internal BitmapScalingMode ImageScalingMode => RenderOptions.GetBitmapScalingMode(PinImage);

    internal Func<bool>? CaptureMouseOverrideForTesting { get; set; }

    internal Action? ReleaseMouseCaptureOverrideForTesting { get; set; }

    internal Func<MouseEventArgs, Point>? LocalMousePositionResolverForTesting { get; set; }

    internal Func<MouseEventArgs, MouseButtonState>? LeftButtonStateResolverForTesting { get; set; }

    internal Action? DragMoveOverrideForTesting { get; set; }

    internal Func<ModifierKeys>? ModifiersResolverForTesting { get; set; }

    private ModifierKeys CurrentModifiers => ModifiersResolverForTesting?.Invoke() ?? Keyboard.Modifiers;

    public void Present(bool activate = true)
    {
        EnsureHandle();
        bool effectiveActivate = activate && !EffectiveWin32ClickThrough;

        if (!IsVisible)
        {
            ShowActivated = effectiveActivate;
            _ = Win32WindowHelper.PositionWindowHidden(_hwnd, _currentPhysicalBounds);
            SyncDpiFromVisual();
            ApplyLogicalSizingForCurrentDpi();
            Show();
        }

        SyncDpiFromVisual();
        ApplyLogicalSizingForCurrentDpi();
        _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, _currentPhysicalBounds, effectiveActivate);
        ApplyWin32OpacityAndClickThrough();
        UpdateBorderVisual();

        if (effectiveActivate)
        {
            Activate();
            _ = Focus();
        }
    }

    internal void ApplyWheelZoom(int wheelSteps, int anchorPhysicalX, int anchorPhysicalY)
    {
        if (wheelSteps == 0 || _isThumbnailCollapsed || IsDocked)
        {
            return;
        }

        if (_hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actualBounds))
        {
            _currentPhysicalBounds = actualBounds;
        }

        PinPlacementResult zoomed = PinWindowMath.ComputeZoomedBounds(
            _currentPhysicalBounds,
            _baseImage.Width,
            _baseImage.Height,
            _currentScale,
            wheelSteps,
            anchorPhysicalX,
            anchorPhysicalY,
            BorderPhysicalPixels,
            _minScale);

        _currentPhysicalBounds = zoomed.WindowPhysicalBounds;
        _currentScale = zoomed.Scale;

        ApplyScaleVisualAndBounds();
        ShowZoomBadge(_currentScale);
    }

    internal void ResetToOriginalScale()
    {
        if (_isThumbnailCollapsed || IsDocked)
        {
            return;
        }
        if (_hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actualBounds))
        {
            _currentPhysicalBounds = actualBounds;
        }

        int centerX = _currentPhysicalBounds.Left + (_currentPhysicalBounds.Width / 2);
        int centerY = _currentPhysicalBounds.Top + (_currentPhysicalBounds.Height / 2);

        PinPlacementResult reset = PinWindowMath.ComputeBoundsAtScale(
            _currentPhysicalBounds,
            _baseImage.Width,
            _baseImage.Height,
            targetScale: 1.0,
            anchorPhysicalX: centerX,
            anchorPhysicalY: centerY,
            BorderPhysicalPixels,
            _minScale);

        _currentPhysicalBounds = reset.WindowPhysicalBounds;
        _currentScale = reset.Scale;

        ApplyScaleVisualAndBounds();
        ShowZoomBadge(_currentScale);
    }

    internal bool CopyImage()
    {
        if (_callbacks?.CopyImage is null)
        {
            return false;
        }

        CapturedImage output = GetCompositeImageForOutput();
        bool copied = false;
        ExecuteCallbackSafely(() => copied = _callbacks.CopyImage(output));
        if (copied)
        {
            ShowStatusBadge("已复制");
            ExecuteCallbackSafely(() =>
                _callbacks.PinDelivered?.Invoke(this, output, HistoryDeliveryKind.Clipboard, CountCurrentRedactions()));
        }

        return copied;
    }

    internal void SaveImage()
    {
        if (_callbacks?.SaveImage is null)
        {
            return;
        }

        CapturedImage output = GetCompositeImageForOutput();
        ExecuteCallbackSafely(() => _callbacks.SaveImage(output, this));
    }

    internal bool QuickSaveImage()
    {
        if (_callbacks?.QuickSaveImage is null)
        {
            return false;
        }

        CapturedImage output = GetCompositeImageForOutput();
        bool saved = false;
        ExecuteCallbackSafely(() => saved = _callbacks.QuickSaveImage(output, this));
        if (saved)
        {
            ShowStatusBadge("已快速保存");
        }

        return saved;
    }

    internal void RequestBeautify()
    {
        if (_isClosed || _callbacks?.RequestBeautify is null)
        {
            return;
        }

        if (_isRulerMode)
        {
            ExitRulerMode();
        }

        CloseMarkerEditor(commit: true);

        if (_isAnnotationEditMode)
        {
            ExitAnnotationEditMode(commitPending: true);
        }

        DismissComparePrompt();
        ExecuteCallbackSafely(() => _callbacks.RequestBeautify(this));
    }

    internal void CloseAllPins()
    {
        if (_callbacks?.CloseAll is not null)
        {
            ExecuteCallbackSafely(_callbacks.CloseAll);
            return;
        }

        Close();
    }

    internal void UpdateHoverControlsVisibility(bool isPointerInside)
    {
        if (IsDocked)
        {
            HoverCloseButton.Visibility = Visibility.Collapsed;
            SetEdgeTabHovered(isPointerInside);
            return;
        }

        if (_isAnnotationEditMode || _isRulerMode || _isMarkerEditorOpen)
        {
            HoverCloseButton.Visibility = Visibility.Collapsed;
            return;
        }

        HoverCloseButton.Visibility = isPointerInside ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SyncContextMenuState()
    {
        CopyMenuItem.IsEnabled = _callbacks?.CopyImage is not null;
        SaveMenuItem.IsEnabled = _callbacks?.SaveImage is not null;
        QuickSaveMenuItem.IsEnabled = _callbacks?.QuickSaveImage is not null;
        BeautifyMenuItem.IsEnabled = !_isClosed && _callbacks?.RequestBeautify is not null;
        SyncAnnotationMenuState();
        SyncRulerMenuState();
        SyncExtractTextMenuItemState();
        SyncCompareMenuState();
        SyncCustomActionsMenuState();
        SyncMarkerMenuState();
        SyncOpacityAndClickThroughMenuState();
        SyncThumbnailAndQueueMenuState();
        SyncEdgeDockingMenuState();

        bool isOriginalScale = Math.Abs(_currentScale - 1.0) < 0.001;
        int currentPercent = (int)Math.Round(_currentScale * 100.0, MidpointRounding.AwayFromZero);
        ResetZoomMenuItem.Header = isOriginalScale
            ? "原始大小 (100%)"
            : string.Format(CultureInfo.InvariantCulture, "恢复 100% (当前 {0}%)", currentPercent);
        ResetZoomMenuItem.IsEnabled = !_isThumbnailCollapsed && !IsDocked && !isOriginalScale;

        int activeCount = Math.Max(1, _callbacks?.GetActiveCount?.Invoke() ?? 1);
        CloseAllMenuItem.Header = activeCount > 1
            ? string.Format(CultureInfo.InvariantCulture, "关闭全部贴图 ({0})", activeCount)
            : "关闭全部贴图";
        CloseAllMenuItem.IsEnabled = _callbacks?.CloseAll is not null;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        if (newDpi.DpiScaleX > 0 && newDpi.DpiScaleY > 0)
        {
            _dpiScaleX = newDpi.DpiScaleX;
            _dpiScaleY = newDpi.DpiScaleY;
            ApplyLogicalSizingForCurrentDpi();

            // 隐藏预定位阶段严禁发送 SWP_SHOWWINDOW 提前显窗；仅在已可见状态下无闪烁同步物理尺寸。
            if (IsVisible && _hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actual))
            {
                _currentPhysicalBounds = new PixelRect(
                    actual.X,
                    actual.Y,
                    _currentPhysicalBounds.Width,
                    _currentPhysicalBounds.Height);
                _ = Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(_hwnd, _currentPhysicalBounds);
            }

            SyncAnnotationEditVisualsAfterGeometryChange();
            SyncRulerVisualsAfterGeometryChange();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        CleanupMarkerEditorOnClose();
        ExitRulerMode();
        CleanupComparePromptOnClose();
        CleanupAnnotationEditOnClose();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelOcrOnClose();
        CleanupMarkerEditorOnClose();
        ExitRulerMode();
        CleanupComparePromptOnClose();
        CleanupAnnotationEditOnClose();
        CleanupClickThroughOnClose();
        CancelPendingLeftDrag();
        ReleaseMiddleMouseCaptureSilently();
        _middleClosePending = false;
        _isBatchHidden = false;
        _zoomBadgeTimer.Stop();
        _zoomBadgeTimer.Tick -= OnZoomBadgeTimerTick;
        PinImage.Source = null;
        base.OnClosed(e);
    }

    private void ApplyScaleVisualAndBounds()
    {
        _isApplyingPhysicalBounds = true;
        try
        {
            UpdateScalingRenderMode();
            SyncDpiFromVisual();
            ApplyLogicalSizingForCurrentDpi();

            if (_hwnd != nint.Zero)
            {
                if (_isBatchHidden)
                {
                    _ = Win32WindowHelper.PositionWindowHidden(_hwnd, _currentPhysicalBounds);
                }
                else
                {
                    _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, _currentPhysicalBounds, activate: false);
                }
            }
        }
        finally
        {
            _isApplyingPhysicalBounds = false;
        }

        SyncAnnotationEditVisualsAfterGeometryChange();
        SyncRulerVisualsAfterGeometryChange();
    }

    private bool ExecuteCallbackSafely(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            _callbacks?.OperationFailed?.Invoke(ex);
            return false;
        }
    }

    private void EnsureHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_toolWindowStyleApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyOverlayToolWindowStyle(_hwnd);
            _toolWindowStyleApplied = true;
        }

        EnsureLayeredStyleHook();
    }

    private void SyncDpiFromVisual()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
        {
            _dpiScaleX = dpi.DpiScaleX;
            _dpiScaleY = dpi.DpiScaleY;
        }
    }

    private void ApplyLogicalSizingForCurrentDpi()
    {
        double logicalWidth = DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Width, _dpiScaleX);
        double logicalHeight = DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Height, _dpiScaleY);
        Width = logicalWidth;
        Height = logicalHeight;

        double borderX = BorderPhysicalPixels / _dpiScaleX;
        double borderY = BorderPhysicalPixels / _dpiScaleY;
        FrameBorder.BorderThickness = new Thickness(borderX, borderY, borderX, borderY);

        // 极小贴图自适应缩小右上角悬停关闭按钮，确保不被裁切且可点中。
        bool isCompact = logicalWidth < 40.0 || logicalHeight < 40.0;
        HoverCloseButton.Width = isCompact ? 16.0 : 22.0;
        HoverCloseButton.Height = isCompact ? 16.0 : 22.0;
        HoverCloseButton.Margin = isCompact ? new Thickness(1) : new Thickness(5);
        UpdateMarkerBadgeMaxWidth();
    }

    private void UpdateScalingRenderMode()
    {
        BitmapScalingMode mode = !_isThumbnailCollapsed && Math.Abs(_currentScale - 1.0) < 0.001
            ? BitmapScalingMode.NearestNeighbor
            : BitmapScalingMode.HighQuality;
        RenderOptions.SetBitmapScalingMode(PinImage, mode);
    }

    private void ShowZoomBadge(double scale)
    {
        int percent = (int)Math.Round(scale * 100.0, MidpointRounding.AwayFromZero);
        ShowStatusBadge(string.Format(CultureInfo.InvariantCulture, "{0}%", percent));
    }

    private void ShowStatusBadge(string text, TimeSpan? autoHideDuration = null, bool autoHide = true)
    {
        if (IsDocked)
        {
            return;
        }

        ZoomBadgeText.Text = text;
        ZoomBadge.Visibility = Visibility.Visible;

        _zoomBadgeTimer.Stop();
        if (autoHide)
        {
            _zoomBadgeTimer.Interval = autoHideDuration ?? TimeSpan.FromMilliseconds(900);
            _zoomBadgeTimer.Start();
        }
    }

    private void HideStatusBadge()
    {
        _zoomBadgeTimer.Stop();
        ZoomBadge.Visibility = Visibility.Collapsed;
    }

    private void OnZoomBadgeTimerTick(object? sender, EventArgs e)
    {
        HideStatusBadge();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureHandle();
        ApplyWin32OpacityAndClickThrough();
        UpdateBorderVisual();
    }

    private void OnPinActivated(object? sender, EventArgs e)
    {
        UpdateBorderVisual();
        EnsureAnnotationToolbarTopmost();
        _callbacks?.PinActivated?.Invoke(this);
    }

    private void OnPinDeactivated(object? sender, EventArgs e)
    {
        CancelPendingLeftDrag();
        HandleAnnotationWindowDeactivated();
        UpdateBorderVisual();
    }

    private void OnPinMouseEnter(object sender, MouseEventArgs e)
    {
        UpdateHoverControlsVisibility(isPointerInside: true);
    }

    private void OnPinMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_capturedForLeftDrag)
        {
            _leftDragPending = false;
            _edgeTabClickCandidate = false;
        }

        HandleAnnotationMouseLeave();
        HandleRulerMouseLeave();
        UpdateHoverControlsVisibility(isPointerInside: false);
    }

    private void OnHoverCloseButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Close();
    }

    private void OnPinContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (PrepareForContextMenuOpening(e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
        }
    }

    internal bool PrepareForContextMenuOpening(DependencyObject? originalSource)
    {
        if (HandleAnnotationRightClickBeforeContextMenu())
        {
            return true;
        }

        if (_isMarkerEditorOpen && !IsDescendantOf(originalSource, MarkerEditorHost))
        {
            CloseMarkerEditor(commit: true);
        }

        SyncContextMenuState();
        return false;
    }

    private void OnPinContextMenuOpened(object sender, RoutedEventArgs e)
    {
        SyncContextMenuState();
    }

    private void OnPinContextMenuClosed(object sender, RoutedEventArgs e)
    {
        ScheduleClearCompareSubMenuItems();
        ScheduleClearCustomActionSubMenuItems();
        UpdateHoverControlsVisibility(IsMouseOver);
    }

    private void OnCopyMenuItemClick(object sender, RoutedEventArgs e)
    {
        _ = CopyImage();
    }

    private void OnSaveMenuItemClick(object sender, RoutedEventArgs e)
    {
        SaveImage();
    }

    private void OnQuickSaveMenuItemClick(object sender, RoutedEventArgs e)
    {
        _ = QuickSaveImage();
    }

    private void OnBeautifyMenuItemClick(object sender, RoutedEventArgs e)
    {
        RequestBeautify();
    }

    private void OnResetZoomMenuItemClick(object sender, RoutedEventArgs e)
    {
        ResetToOriginalScale();
    }

    private void OnCloseCurrentMenuItemClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnCloseAllMenuItemClick(object sender, RoutedEventArgs e)
    {
        CloseAllPins();
    }

    private void OnPinPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
        {
            return;
        }

        CancelPendingLeftDrag();
        _middleClosePending = true;
        _capturedForMiddleClose = CaptureMouseOverrideForTesting is not null
            ? CaptureMouseOverrideForTesting()
            : CaptureMouse();
        e.Handled = true;
    }

    private void OnPinPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || !_middleClosePending)
        {
            return;
        }

        _middleClosePending = false;
        bool wasCaptured = _capturedForMiddleClose;
        ReleaseMiddleMouseCaptureSilently();
        e.Handled = true;

        if (wasCaptured && ActualWidth > 0 && ActualHeight > 0)
        {
            Point position = LocalMousePositionResolverForTesting is not null
                ? LocalMousePositionResolverForTesting(e)
                : e.GetPosition(this);
            if (position.X < 0 || position.Y < 0 || position.X > ActualWidth || position.Y > ActualHeight)
            {
                return;
            }
        }

        Close();
    }

    private void OnPinLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_suppressLostMouseCapture)
        {
            return;
        }

        _middleClosePending = false;
        _capturedForMiddleClose = false;
        _leftDragPending = false;
        _capturedForLeftDrag = false;
        _edgeTabClickCandidate = false;
        HandleAnnotationLostMouseCapture();
        HandleRulerLostMouseCapture();
    }

    private void CancelPendingLeftDrag()
    {
        _leftDragPending = false;
        _edgeTabClickCandidate = false;
        ReleaseLeftDragMouseCaptureSilently();
    }

    private void ReleaseLeftDragMouseCaptureSilently()
    {
        if (!_capturedForLeftDrag)
        {
            return;
        }

        _capturedForLeftDrag = false;
        if (ReleaseMouseCaptureOverrideForTesting is null && !IsMouseCaptured)
        {
            return;
        }

        _suppressLostMouseCapture = true;
        try
        {
            if (ReleaseMouseCaptureOverrideForTesting is not null)
            {
                ReleaseMouseCaptureOverrideForTesting();
            }
            else
            {
                ReleaseMouseCapture();
            }
        }
        finally
        {
            _suppressLostMouseCapture = false;
        }
    }

    private void ReleaseMiddleMouseCaptureSilently()
    {
        if (!_capturedForMiddleClose)
        {
            return;
        }

        _capturedForMiddleClose = false;
        if (ReleaseMouseCaptureOverrideForTesting is null && !IsMouseCaptured)
        {
            return;
        }

        _suppressLostMouseCapture = true;
        try
        {
            if (ReleaseMouseCaptureOverrideForTesting is not null)
            {
                ReleaseMouseCaptureOverrideForTesting();
            }
            else
            {
                ReleaseMouseCapture();
            }
        }
        finally
        {
            _suppressLostMouseCapture = false;
        }
    }

    private void OnPinMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        MouseButtonState buttonState = LeftButtonStateResolverForTesting is not null
            ? LeftButtonStateResolverForTesting(e)
            : e.ButtonState;
        if (e.Handled || e.ChangedButton != MouseButton.Left || buttonState != MouseButtonState.Pressed)
        {
            return;
        }

        if (IsDescendantOf(e.OriginalSource as DependencyObject, HoverCloseButton) ||
            IsDescendantOf(e.OriginalSource as DependencyObject, ComparePromptBanner) ||
            IsDescendantOf(e.OriginalSource as DependencyObject, MarkerEditorHost))
        {
            return;
        }

        if (_isMarkerEditorOpen)
        {
            CloseMarkerEditor(commit: true);
            e.Handled = true;
            return;
        }

        if (TryHandleRulerLeftButtonDown(e))
        {
            return;
        }

        if (TryHandleAnnotationLeftButtonDown(e))
        {
            return;
        }

        if (!IsDocked && !_isAnnotationEditMode && !_isRulerMode && e.ClickCount >= 2)
        {
            CancelPendingLeftDrag();
            ToggleThumbnailCollapse();
            e.Handled = true;
            return;
        }

        Activate();
        _ = Focus();
        _leftDragPending = true;
        _edgeTabClickCandidate = IsDocked;
        _edgeTabDragStartBounds = _currentPhysicalBounds;
        _leftDragStartPoint = LocalMousePositionResolverForTesting is not null
            ? LocalMousePositionResolverForTesting(e)
            : e.GetPosition(this);
        _capturedForLeftDrag = CaptureMouseOverrideForTesting is not null
            ? CaptureMouseOverrideForTesting()
            : CaptureMouse();
        e.Handled = true;
    }

    private void OnPinMouseMove(object sender, MouseEventArgs e)
    {
        if (TryHandleRulerMouseMove(e))
        {
            return;
        }

        if (TryHandleAnnotationMouseMove(e))
        {
            return;
        }

        if (!_leftDragPending)
        {
            return;
        }

        MouseButtonState leftState = LeftButtonStateResolverForTesting is not null
            ? LeftButtonStateResolverForTesting(e)
            : e.LeftButton;
        if (leftState != MouseButtonState.Pressed)
        {
            CancelPendingLeftDrag();
            return;
        }

        Point current = LocalMousePositionResolverForTesting is not null
            ? LocalMousePositionResolverForTesting(e)
            : e.GetPosition(this);
        if (Math.Abs(current.X - _leftDragStartPoint.X) < 3.0 &&
            Math.Abs(current.Y - _leftDragStartPoint.Y) < 3.0)
        {
            return;
        }

        CancelPendingLeftDrag();
        ExecuteWindowDragMove();
    }

    private void ExecuteWindowDragMove()
    {
        DismissComparePrompt();
        try
        {
            if (DragMoveOverrideForTesting is not null)
            {
                DragMoveOverrideForTesting();
            }
            else
            {
                DragMove();
            }
        }
        catch (InvalidOperationException)
        {
            // 鼠标在进入 DragMove 前已释放时安全忽略。
        }

        SyncPhysicalBoundsFromHwnd();
        HandleDragMoveCompleted();
    }

    private void OnPinMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (TryHandleRulerLeftButtonUp(e))
        {
            return;
        }

        if (TryHandleAnnotationLeftButtonUp(e))
        {
            return;
        }

        bool shouldExpandFromClick = _edgeTabClickCandidate && IsDocked;
        CancelPendingLeftDrag();

        if (shouldExpandFromClick)
        {
            _callbacks?.RequestUndock?.Invoke(this, null);
            e.Handled = true;
        }
    }

    private void OnPinPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (IsDocked)
        {
            // 磁吸 Edge Tab 态忽略滚轮操作，防止破坏收纳前记忆的缩放倍率与透明度。
            e.Handled = true;
            return;
        }
        int steps = e.Delta / Mouse.MouseWheelDeltaForOneLine;
        if (steps == 0)
        {
            steps = Math.Sign(e.Delta);
        }

        if ((CurrentModifiers & ModifierKeys.Control) != 0)
        {
            if (CanAdjustPinTextFontSizeByWheel())
            {
                HandleToolbarStepTextFontSize(steps, stepPixels: 1f);
                e.Handled = true;
                return;
            }

            AdjustOpacityByWheel(steps);
            e.Handled = true;
            return;
        }

        if (_isThumbnailCollapsed)
        {
            // 缩略态忽略滚轮缩放，防止破坏折叠前记忆的倍率。
            e.Handled = true;
            return;
        }

        if (!Win32WindowHelper.TryGetPhysicalCursorPosition(out int anchorX, out int anchorY))
        {
            anchorX = _currentPhysicalBounds.Left + (_currentPhysicalBounds.Width / 2);
            anchorY = _currentPhysicalBounds.Top + (_currentPhysicalBounds.Height / 2);
        }

        ApplyWheelZoom(steps, anchorX, anchorY);
        e.Handled = true;
    }

    private void OnPinPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PinContextMenu.IsOpen)
        {
            return;
        }

        if (TryHandleMarkerEditorKeyDown(e))
        {
            return;
        }

        if (TryHandleAnnotationKeyDown(e))
        {
            return;
        }

        if (TryHandleRulerKeyDown(e))
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;
        bool ctrlPressed = (modifiers & ModifierKeys.Control) != 0;
        bool shiftPressed = (modifiers & ModifierKeys.Shift) != 0;
        bool altPressed = (modifiers & ModifierKeys.Alt) != 0;

        switch (key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;

            case Key.E when !ctrlPressed && !altPressed && !shiftPressed:
                _ = EnterAnnotationEditMode();
                e.Handled = true;
                break;

            case Key.M when !ctrlPressed && !altPressed && !shiftPressed:
                _ = EnterRulerMode();
                e.Handled = true;
                break;

            case Key.D when !ctrlPressed && !altPressed && !shiftPressed:
                RequestCompareWithOtherPin();
                e.Handled = true;
                break;

            case Key.B when !ctrlPressed && !altPressed && !shiftPressed:
                RequestBeautify();
                e.Handled = true;
                break;

            case Key.K when !ctrlPressed && !altPressed && !shiftPressed:
                _ = OpenMarkerEditor(swallowOpeningKeyText: true);
                e.Handled = true;
                break;

            case Key.C when ctrlPressed && !altPressed:
                _ = CopyImage();
                e.Handled = true;
                break;

            case Key.S when ctrlPressed && shiftPressed && !altPressed:
                _ = QuickSaveImage();
                e.Handled = true;
                break;

            case Key.S when ctrlPressed && !shiftPressed && !altPressed:
                SaveImage();
                e.Handled = true;
                break;

            case Key.O when !ctrlPressed && !altPressed && !shiftPressed:
                StartExtractText();
                e.Handled = true;
                break;

            case Key.T when !ctrlPressed && !altPressed && !shiftPressed:
                ToggleClickThrough();
                e.Handled = true;
                break;

            case Key.R when !ctrlPressed && !altPressed && !shiftPressed:
                Rotate90Clockwise();
                e.Handled = true;
                break;

            case Key.H when !ctrlPressed && !altPressed && !shiftPressed:
                FlipHorizontal();
                e.Handled = true;
                break;

            case Key.Space when !ctrlPressed && !altPressed && !shiftPressed:
                _ = PushToQueue();
                e.Handled = true;
                break;

            case Key.D0 when ctrlPressed && !altPressed:
            case Key.NumPad0 when ctrlPressed && !altPressed:
                ResetToOriginalScale();
                e.Handled = true;
                break;
        }
    }

    private static bool IsDescendantOf(DependencyObject? source, DependencyObject ancestor)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private static unsafe WriteableBitmap CreateBitmap(CapturedImage image, double dpiX, double dpiY)
    {
        WriteableBitmap bitmap = new(
            image.Width,
            image.Height,
            dpiX,
            dpiY,
            PixelFormats.Bgra32,
            null);

        bitmap.Lock();
        try
        {
            ReadOnlySpan<byte> src = image.GetPixelBytes();
            int dstStride = bitmap.BackBufferStride;
            int srcStride = image.Stride;
            byte* dstBase = (byte*)bitmap.BackBuffer;

            fixed (byte* srcBase = src)
            {
                long totalBytes = (long)dstStride * image.Height;
                if (dstStride == srcStride)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
                }
                else
                {
                    int rowBytes = Math.Min(srcStride, dstStride);
                    for (int row = 0; row < image.Height; row++)
                    {
                        Buffer.MemoryCopy(
                            srcBase + ((long)row * srcStride),
                            dstBase + ((long)row * dstStride),
                            dstStride,
                            rowBytes);
                    }
                }
            }

            bitmap.AddDirtyRect(new Int32Rect(0, 0, image.Width, image.Height));
        }
        finally
        {
            bitmap.Unlock();
        }

        return bitmap;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
