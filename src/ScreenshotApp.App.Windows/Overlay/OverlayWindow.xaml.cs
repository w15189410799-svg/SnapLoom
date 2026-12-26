using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.App.Windows.Text;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 单块物理显示器对应的 Per-Monitor 1:1 冻结覆盖窗。
/// 使用 DpiScaleMath（Math.BitIncrement）修正逻辑尺寸，并由 Win32 SetWindowPos 以真实物理像素置顶覆盖任务栏。
/// </summary>
public sealed partial class OverlayWindow : Window
{
    private readonly OverlayCoordinator _coordinator;
    private readonly Button[] _colorSwatchButtons;
    private nint _hwnd;
    private bool _toolWindowStyleApplied;
    private bool _allowClose;
    private ICapturedFrame? _currentFrame;
    private bool _isSyncingInlineText;
    private bool _isInlineTextActive;
    private long _boundTextDraftGeneration = -1;
    private bool _suppressLostMouseCapture;

    public OverlayWindow(MonitorInfo monitor, OverlayCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(coordinator);

        Monitor = monitor;
        _coordinator = coordinator;

        InitializeComponent();
        _colorSwatchButtons =
        [
            SwatchRedButton,
            SwatchAmberButton,
            SwatchGreenButton,
            SwatchBlueButton,
            SwatchWhiteButton,
            SwatchBlackButton
        ];

        ApplyMonitorLogicalSizing(monitor);

        SourceInitialized += OnSourceInitialized;
        MouseMove += OnOverlayMouseMove;
        MouseLeftButtonDown += OnOverlayMouseLeftButtonDown;
        MouseLeftButtonUp += OnOverlayMouseLeftButtonUp;
        MouseRightButtonUp += OnOverlayMouseRightButtonUp;
        LostMouseCapture += OnOverlayLostMouseCapture;
        PreviewMouseWheel += OnOverlayPreviewMouseWheel;
        PreviewKeyDown += OnOverlayPreviewKeyDown;
        PreviewKeyUp += OnOverlayPreviewKeyUp;
        Deactivated += OnOverlayDeactivated;
    }

    public MonitorInfo Monitor { get; private set; }

    internal bool IsSizeBadgeVisible => OverlayCanvas.ShowSizeBadge;

    internal bool IsActionToolbarVisible => ActionToolbar.Visibility == Visibility.Visible;

    internal bool IsAnnotationStyleBarVisible => AnnotationStyleBar.Visibility == Visibility.Visible;

    internal bool IsInlineTextEditorVisible => InlineTextEditorBorder.Visibility == Visibility.Visible;

    internal bool IsInlineTextEditorFocused => InlineTextBox.IsKeyboardFocusWithin;

    internal OverlayCanvasElement CanvasElement => OverlayCanvas;

    internal TextBox InlineTextBoxControl => InlineTextBox;

    internal Button SelectToolButtonControl => SelectToolButton;

    internal Button ScrollingCaptureButtonControl => ScrollingCaptureButton;

    internal Button RecordingButtonControl => RecordingButton;

    internal Button BeautifyButtonControl => BeautifyButton;

    internal Button SaveButtonControl => SaveButton;

    internal Button QuickSaveButtonControl => QuickSaveButton;

    internal Border ActionToolbarControl => ActionToolbar;

    internal Border TransientFeedbackBadgeControl => TransientFeedbackBadge;

    internal Border EnqueueCountBadgeControl => EnqueueCountBadge;

    internal Func<ModifierKeys>? ModifiersResolverForTesting { get; set; }

    private ModifierKeys CurrentModifiers => ModifiersResolverForTesting?.Invoke() ?? Keyboard.Modifiers;

    internal IReadOnlyList<Button> ColorSwatchButtons => _colorSwatchButtons;

    internal IReadOnlyList<Button> PrimaryToolbarButtons =>
    [
        SelectToolButton,
        ShapeGroupButton,
        LineGroupButton,
        PenToolButton,
        HighlighterToolButton,
        MosaicToolButton,
        TextToolButton,
        EraserToolButton,
        StepCounterToolButton,
        SpotlightToolButton,
        LoupeToolButton,
        UndoButton,
        RedoButton,
        SmartRedactButton,
        ExtractTextButton,
        ScrollingCaptureButton,
        RecordingButton,
        PinButton,
        BeautifyButton,
        SaveButton,
        QuickSaveButton,
        EnqueueButton,
        CancelButton,
        CopyButton
    ];

    internal IReadOnlyList<Button> AnnotationGroupButtons =>
    [
        ShapeGroupButton,
        LineGroupButton,
        PenToolButton,
        HighlighterToolButton,
        MosaicToolButton,
        TextToolButton,
        EraserToolButton,
        StepCounterToolButton,
        SpotlightToolButton,
        LoupeToolButton
    ];

    internal IReadOnlyList<Button> SizePresetButtons =>
    [
        SizeSmallButton,
        SizeMediumButton,
        SizeLargeButton
    ];

    internal bool IsSizePresetHostVisible => SizePresetHost.Visibility == Visibility.Visible;

    internal bool IsColorPaletteVisible => ColorPaletteHost.Visibility == Visibility.Visible;

    internal string AnnotationHintTextContent => AnnotationHintText.Text;

    internal bool IsEnqueueCountBadgeVisible => EnqueueCountBadge.Visibility == Visibility.Visible;

    internal string EnqueueCountBadgeText => EnqueueCountText.Text;

    internal LogicalRect ActionToolbarPlacement { get; private set; } = LogicalRect.Empty;

    internal Func<bool>? IsMouseCapturedOverrideForTesting { get; set; }

    internal Func<bool>? CaptureMouseOverrideForTesting { get; set; }

    internal Action? ReleaseMouseCaptureOverrideForTesting { get; set; }

    internal Func<MouseEventArgs, (int PhysicalX, int PhysicalY)>? PhysicalCursorResolverForTesting { get; set; }

    internal Func<bool>? IsShiftPressedOverrideForTesting { get; set; }

    internal Func<bool>? IsAltPressedOverrideForTesting { get; set; }

    internal void FocusInlineTextEditor()
    {
        if (InlineTextEditorBorder.Visibility != Visibility.Visible || !IsVisible)
        {
            return;
        }

        if (!IsActive)
        {
            _ = Activate();
        }

        _ = InlineTextBox.Focus();
    }

    internal void ExecuteUiActionSafely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _coordinator.NotifyUiOperationFailed(ex);
        }
    }

    public bool TrySamplePixelColor(int physicalX, int physicalY, out byte r, out byte g, out byte b)
    {
        r = 0;
        g = 0;
        b = 0;

        if (_currentFrame is null)
        {
            return false;
        }

        PixelRect bounds = _currentFrame.Bounds;
        int localX = physicalX - bounds.Left;
        int localY = physicalY - bounds.Top;
        if (localX < 0 || localX >= _currentFrame.Width || localY < 0 || localY >= _currentFrame.Height)
        {
            return false;
        }

        ReadOnlySpan<byte> pixels = _currentFrame.GetPixelBytes();
        int index = (localY * _currentFrame.Stride) + (localX * 4);
        b = pixels[index];
        g = pixels[index + 1];
        r = pixels[index + 2];
        return true;
    }

    public unsafe void PresentFrame(
        ICapturedFrame frame,
        SelectionSessionState session,
        AnnotationSessionState annotations,
        Func<PixelRect, AnnotationColor> mosaicColorSampler,
        bool activate,
        bool showSizeBadge,
        bool showActionToolbar,
        bool showEntryShortcutHint = false)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(annotations);
        ArgumentNullException.ThrowIfNull(mosaicColorSampler);

        _currentFrame = frame;
        ApplyMonitorLogicalSizing(Monitor);

        WriteableBitmap bitmap = new(
            frame.Width,
            frame.Height,
            Monitor.DpiX,
            Monitor.DpiY,
            PixelFormats.Bgra32,
            null);

        bitmap.Lock();
        try
        {
            ReadOnlySpan<byte> src = frame.GetPixelBytes();
            int dstStride = bitmap.BackBufferStride;
            int srcStride = frame.Stride;
            byte* dstBase = (byte*)bitmap.BackBuffer;

            fixed (byte* srcBase = src)
            {
                long totalBytes = (long)dstStride * frame.Height;
                if (dstStride == srcStride)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, totalBytes, Math.Min(totalBytes, src.Length));
                }
                else
                {
                    int rowBytes = Math.Min(srcStride, dstStride);
                    for (int row = 0; row < frame.Height; row++)
                    {
                        Buffer.MemoryCopy(
                            srcBase + ((long)row * srcStride),
                            dstBase + ((long)row * dstStride),
                            dstStride,
                            rowBytes);
                    }
                }
            }

            bitmap.AddDirtyRect(new Int32Rect(0, 0, frame.Width, frame.Height));
        }
        finally
        {
            bitmap.Unlock();
        }

        FrozenBackgroundImage.Source = bitmap;
        OverlayCanvas.SetAutoRedactionUxState(_coordinator.HoveredAutoRedactedIndex, _coordinator.IsAutoRedactionPeekActive);
        OverlayCanvas.BindState(Monitor, session, annotations, mosaicColorSampler, frame, showSizeBadge, bitmap, showEntryShortcutHint);
        UpdateActionToolbar(session, annotations, showActionToolbar);
        SyncInlineTextEditor(session, annotations);

        EnsureHandle();
        if (!IsVisible)
        {
            _ = Win32WindowHelper.PositionWindowHidden(_hwnd, Monitor.PhysicalBounds);
            ApplyMonitorLogicalSizing(Monitor);
            Show();
        }

        _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, Monitor.PhysicalBounds, activate);

        if (activate)
        {
            Activate();
            _ = Focus();
        }

        UpdateCursorForState(session, annotations);
    }

    public void RefreshOverlay(
        SelectionSessionState session,
        AnnotationSessionState annotations,
        bool showSizeBadge,
        bool showActionToolbar,
        bool showEntryShortcutHint = false)
    {
        OverlayCanvas.SetAutoRedactionUxState(_coordinator.HoveredAutoRedactedIndex, _coordinator.IsAutoRedactionPeekActive);
        OverlayCanvas.SetShowSizeBadge(showSizeBadge, showEntryShortcutHint);
        UpdateActionToolbar(session, annotations, showActionToolbar);
        SyncInlineTextEditor(session, annotations);
        UpdateCursorForState(session, annotations);
    }

    /// <summary>
    /// 退出当前截图会话进入热隐藏态：立即释放位图源与帧引用（保障 LiveDIBs=0 且热态低内存），仅保留窗口外壳供下次热唤起。
    /// </summary>
    public void HideAndReleaseFrame()
    {
        ReleaseOverlayMouseCaptureSilently();

        _currentFrame = null;
        _isInlineTextActive = false;
        _boundTextDraftGeneration = -1;
        _isSyncingInlineText = true;
        InlineTextBox.Text = string.Empty;
        _isSyncingInlineText = false;
        InlineTextEditorBorder.Visibility = Visibility.Collapsed;

        OverlayCanvas.ClearState();
        CloseTextStylePopups();
        CloseCustomActionsPopupMenu();
        HideTransientFeedback();
        AnnotationStyleBar.Visibility = Visibility.Collapsed;
        ActionToolbar.Visibility = Visibility.Collapsed;
        ActionToolbarPlacement = LogicalRect.Empty;
        FrozenBackgroundImage.Source = null;

        if (IsVisible)
        {
            Hide();
        }
    }

    /// <summary>
    /// 仅由协调器在空闲回收、拓扑变更或应用退出时主动销毁窗口。
    /// </summary>
    internal void CloseForDisposal()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // 拦截 Alt+F4 / WM_CLOSE 等外部关闭请求，转为安全取消会话，防止卡死截屏与泄漏 LiveDIBs。
            e.Cancel = true;
            if (_coordinator.IsSessionActive)
            {
                _coordinator.CancelSession();
            }

            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        DisposeTransientFeedbackTimer();
        HideAndReleaseFrame();
        if (!_allowClose)
        {
            _coordinator.HandleUnexpectedWindowClosed(this);
        }

        base.OnClosed(e);
    }

    private void ApplyMonitorLogicalSizing(MonitorInfo monitor)
    {
        Monitor = monitor;

        // 严格采用 Math.BitIncrement 修正逻辑尺寸，消除 150% DPI 少 1px 漏边。
        double logicalWidth = DpiScaleMath.ToLogicalLength(monitor.PhysicalBounds.Width, monitor.ScaleX);
        double logicalHeight = DpiScaleMath.ToLogicalLength(monitor.PhysicalBounds.Height, monitor.ScaleY);

        Width = logicalWidth;
        Height = logicalHeight;
        RootGrid.Width = logicalWidth;
        RootGrid.Height = logicalHeight;
        FrozenBackgroundImage.Width = logicalWidth;
        FrozenBackgroundImage.Height = logicalHeight;
        OverlayCanvas.Width = logicalWidth;
        OverlayCanvas.Height = logicalHeight;
        ToolbarLayer.Width = logicalWidth;
        ToolbarLayer.Height = logicalHeight;
    }

    private void UpdateActionToolbar(
        SelectionSessionState session,
        AnnotationSessionState annotations,
        bool showActionToolbar)
    {
        if (!showActionToolbar || session.Phase != SelectionPhase.Selected || session.Selection.IsEmpty)
        {
            CloseTextStylePopups();
            ActionToolbar.Visibility = Visibility.Collapsed;
            AnnotationStyleBar.Visibility = Visibility.Collapsed;
            ActionToolbarPlacement = LogicalRect.Empty;
            HideTransientFeedback();
            return;
        }

        SyncAnnotationToolbarState(annotations);

        ActionToolbar.Visibility = Visibility.Visible;
        ActionToolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = ActionToolbar.DesiredSize.Width > 0 ? ActionToolbar.DesiredSize.Width : 548.0;
        double height = ActionToolbar.DesiredSize.Height > 0 ? ActionToolbar.DesiredSize.Height : 36.0;

        LogicalRect placement = ToolbarPlacementMath.ComputePlacement(
            session.Selection,
            Monitor,
            width,
            height);

        if (placement.IsEmpty)
        {
            ActionToolbar.Visibility = Visibility.Collapsed;
            ActionToolbarPlacement = LogicalRect.Empty;
            HideTransientFeedback();
            return;
        }

        Canvas.SetLeft(ActionToolbar, placement.X);
        Canvas.SetTop(ActionToolbar, placement.Y);
        ActionToolbarPlacement = placement;
        SyncTransientFeedbackPlacement(session.Selection);
    }

    private void SyncInlineTextEditor(SelectionSessionState session, AnnotationSessionState annotations)
    {
        if (annotations.ActiveTextDraft is { } draft &&
            session.Phase == SelectionPhase.Selected &&
            ContainsPoint(Monitor.PhysicalBounds, draft.Anchor.X, draft.Anchor.Y))
        {
            double localX = (draft.Anchor.X - Monitor.PhysicalBounds.Left) / Monitor.ScaleX;
            double localY = (draft.Anchor.Y - Monitor.PhysicalBounds.Top) / Monitor.ScaleY;
            int maxPhysicalRight = Math.Min(Monitor.PhysicalBounds.Right, session.Selection.Right);
            double maxLogicalWidth = Math.Max(48.0, (maxPhysicalRight - draft.Anchor.X - 6) / Monitor.ScaleX);

            InlineTextBox.FontFamily = SystemFontCatalog.ResolveWpfFontFamily(draft.FontFamily);
            InlineTextBox.FontSize = Math.Max(10.0, draft.FontSize) / Monitor.ScaleY;
            TextBlock.SetLineHeight(InlineTextBox, AnnotationStyleMetrics.GetLineHeight(draft.FontSize) / Monitor.ScaleY);
            InlineTextBox.Foreground = new SolidColorBrush(Color.FromArgb(draft.Color.A, draft.Color.R, draft.Color.G, draft.Color.B));
            InlineTextBox.MaxWidth = maxLogicalWidth;

            Canvas.SetLeft(InlineTextEditorBorder, Math.Max(0, localX - 2.0));
            Canvas.SetTop(InlineTextEditorBorder, Math.Max(0, localY - 1.0));

            bool isNewDraft = !_isInlineTextActive || _boundTextDraftGeneration != annotations.TextDraftGeneration;
            if (isNewDraft)
            {
                _isInlineTextActive = true;
                _boundTextDraftGeneration = annotations.TextDraftGeneration;
                _isSyncingInlineText = true;
                InlineTextBox.Text = draft.Text;
                _isSyncingInlineText = false;
                InlineTextEditorBorder.Visibility = Visibility.Visible;

                if (IsVisible)
                {
                    _ = InlineTextBox.Focus();
                    InlineTextBox.CaretIndex = InlineTextBox.Text.Length;
                }
            }
            else
            {
                InlineTextEditorBorder.Visibility = Visibility.Visible;
            }

            return;
        }

        if (_isInlineTextActive)
        {
            bool hadFocus = InlineTextBox.IsKeyboardFocusWithin;
            _isInlineTextActive = false;
            _boundTextDraftGeneration = -1;
            _isSyncingInlineText = true;
            InlineTextBox.Text = string.Empty;
            _isSyncingInlineText = false;
            InlineTextEditorBorder.Visibility = Visibility.Collapsed;

            if (hadFocus && IsVisible)
            {
                _ = Focus();
            }
        }
        else
        {
            InlineTextEditorBorder.Visibility = Visibility.Collapsed;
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
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureHandle();
    }

    private (int PhysicalX, int PhysicalY) ReadPhysicalCursor(MouseEventArgs e)
    {
        if (PhysicalCursorResolverForTesting is not null)
        {
            return PhysicalCursorResolverForTesting(e);
        }

        if (Win32WindowHelper.TryGetPhysicalCursorPosition(out int px, out int py))
        {
            return (px, py);
        }

        Point local = e.GetPosition(RootGrid);
        int fallbackX = Monitor.PhysicalBounds.Left + DpiScaleMath.ToPhysicalPixel(local.X, Monitor.ScaleX);
        int fallbackY = Monitor.PhysicalBounds.Top + DpiScaleMath.ToPhysicalPixel(local.Y, Monitor.ScaleY);
        return (fallbackX, fallbackY);
    }

    private bool IsOverlayMouseCaptured()
    {
        return IsMouseCapturedOverrideForTesting is not null
            ? IsMouseCapturedOverrideForTesting()
            : IsMouseCaptured;
    }

    private bool TryCaptureOverlayMouse()
    {
        return CaptureMouseOverrideForTesting is not null
            ? CaptureMouseOverrideForTesting()
            : CaptureMouse();
    }

    private void ReleaseOverlayMouseCaptureSilently()
    {
        if (!IsOverlayMouseCaptured())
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

    private bool IsPointerOverVisibleToolbar()
    {
        return ActionToolbar.Visibility == Visibility.Visible && ActionToolbar.IsMouseOver;
    }

    private bool IsPointerOverInlineTextEditor()
    {
        return InlineTextEditorBorder.Visibility == Visibility.Visible && InlineTextEditorBorder.IsMouseOver;
    }

    private void OnToolbarMouseEnter(object sender, MouseEventArgs e)
    {
        if (!IsOverlayMouseCaptured())
        {
            _coordinator.HandlePointerEnteredOverlayChrome();
        }
    }

    private void OnToolbarMouseMoveEvent(object sender, MouseEventArgs e)
    {
        // 阻止工具栏及字体/字号弹层内部鼠标移动冒泡触发覆盖层 HandlePointerMove 与整窗 RefreshAllOverlays。
        if (!IsOverlayMouseCaptured())
        {
            e.Handled = true;
        }
    }

    private void OnToolbarMouseButtonEvent(object sender, MouseButtonEventArgs e)
    {
        // 阻止点击工具栏非按钮区域或空白缝隙时冒泡触发底层选区拖拽或右键取消。
        e.Handled = true;
    }

    private void OnInlineTextBorderMouseEvent(object sender, MouseButtonEventArgs e)
    {
        // 允许在文字输入框内部正常点选光标，不冒泡触发覆盖层绘制。
        e.Handled = true;
    }

    private void OnInlineTextBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingInlineText)
        {
            return;
        }

        _coordinator.HandleUpdateTextDraft(InlineTextBox.Text);
    }

    private void OnInlineTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed)
        {
            // 中文输入法选词期间禁止抢占 Enter / Esc。
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_coordinator.TryCloseOpenTextStylePopupsOnOverlays())
            {
                return;
            }

            _coordinator.HandleCancelTextEdit();
            _ = Focus();
            return;
        }

        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _coordinator.HandleCommitTextEdit();
            _ = Focus();
        }
    }

    private void OnUndoButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleUndoAnnotation();
    }

    private void OnRedoButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleRedoAnnotation();
    }

    private void OnSizeSmallButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);
    }

    private void OnSizeMediumButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Medium);
    }

    private void OnSizeLargeButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
    }

    private void OnColorSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tagText } &&
            int.TryParse(tagText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
            index >= 0 &&
            index < AnnotationColor.DefaultPalette.Count)
        {
            _coordinator.HandleSetAnnotationColor(AnnotationColor.DefaultPalette[index]);
        }
    }

    private void OnScrollingCaptureButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleScrollingCaptureSelection);
    }

    private void OnRecordingButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleStartRecordingSelection);
    }

    private void OnEnqueueButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleEnqueueSelection);
    }

    private void OnPinButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandlePinSelection);
    }

    private void OnBeautifyButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleBeautifySelection);
    }

    private void OnSaveButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleSaveSelection);
    }

    private void OnQuickSaveButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleQuickSaveSelection);
    }

    private void OnCancelButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.CancelSession);
    }

    private void OnCopyButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleCopySelection);
    }

    private bool IsShiftPressed()
    {
        return IsShiftPressedOverrideForTesting is not null
            ? IsShiftPressedOverrideForTesting()
            : (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
    }

    private void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        if (!IsOverlayMouseCaptured() && (FontFamilyPopup.IsOpen || FontSizePopup.IsOpen))
        {
            return;
        }

        (int px, int py) = ReadPhysicalCursor(e);
        bool allowAutoRedactionHover = IsOverlayMouseCaptured() || !IsPointerOverInlineTextEditor();
        _coordinator.HandlePointerMove(px, py, IsShiftPressed(), allowAutoRedactionHover);
    }

    private void OnOverlayDeactivated(object? sender, EventArgs e)
    {
        _coordinator.HandleOverlayWindowDeactivated();
    }

    private void OnOverlayMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsPointerOverVisibleToolbar() || IsPointerOverInlineTextEditor())
        {
            return;
        }

        (int px, int py) = ReadPhysicalCursor(e);

        if (e.ClickCount == 2)
        {
            if (!_coordinator.ActiveAnnotations.IsAnnotationModeActive)
            {
                ExecuteUiActionSafely(() => _coordinator.HandleLeftDoubleClick(px, py));
                e.Handled = true;
                return;
            }

            if (_coordinator.TryHandleAnnotationDoubleClick(px, py, IsShiftPressed()))
            {
                e.Handled = true;
                return;
            }
        }

        bool capturedMouse = false;
        if (_coordinator.ShouldCaptureMouseOnLeftButtonDown(px, py))
        {
            if (!TryCaptureOverlayMouse())
            {
                return;
            }

            capturedMouse = true;
        }

        try
        {
            _coordinator.HandleLeftButtonDown(px, py, IsShiftPressed());
        }
        catch
        {
            if (capturedMouse)
            {
                ReleaseOverlayMouseCaptureSilently();
            }

            throw;
        }

        e.Handled = true;
    }

    private void OnOverlayLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_suppressLostMouseCapture)
        {
            return;
        }

        _coordinator.HandleMouseCaptureLost();
    }

    private void OnOverlayMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool wasCaptured = IsOverlayMouseCaptured();
        if (!wasCaptured && (IsPointerOverVisibleToolbar() || IsPointerOverInlineTextEditor()))
        {
            return;
        }

        (int px, int py) = ReadPhysicalCursor(e);
        bool shiftPressed = IsShiftPressed();
        ReleaseOverlayMouseCaptureSilently();
        _coordinator.HandleLeftButtonUp(px, py, shiftPressed);
        e.Handled = true;
    }

    private void OnOverlayMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool wasCaptured = IsOverlayMouseCaptured();
        if (!wasCaptured && (IsPointerOverVisibleToolbar() || IsPointerOverInlineTextEditor()))
        {
            return;
        }

        ReleaseOverlayMouseCaptureSilently();
        ExecuteUiActionSafely(_coordinator.HandleRightButtonClick);
        e.Handled = true;
    }

    private void OnOverlayPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0)
        {
            return;
        }

        if (_coordinator.IsHoverDetectPhase)
        {
            _coordinator.HandleStepSnapHierarchy(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
            return;
        }

        if ((CurrentModifiers & ModifierKeys.Control) != 0 && _coordinator.CanAdjustTextFontSizeByWheel())
        {
            int steps = e.Delta / Mouse.MouseWheelDeltaForOneLine;
            if (steps == 0)
            {
                steps = Math.Sign(e.Delta);
            }

            _coordinator.HandleStepTextFontSize(steps, stepPixels: 1f);
            e.Handled = true;
        }
    }

    private void OnOverlayPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;
        bool ctrlPressed = (modifiers & ModifierKeys.Control) != 0;
        bool shiftPressed = (modifiers & ModifierKeys.Shift) != 0;
        bool altPressed = (modifiers & ModifierKeys.Alt) != 0;
        int step = ctrlPressed ? 10 : 1;

        if (key == Key.F4 && altPressed)
        {
            ExecuteUiActionSafely(_coordinator.CancelSession);
            e.Handled = true;
            return;
        }

        if (IsTextStylePopupInputFocused())
        {
            if (key == Key.Escape)
            {
                _ = _coordinator.TryCloseOpenTextStylePopupsOnOverlays();
                e.Handled = true;
            }

            return;
        }

        if (key == Key.Escape && _coordinator.TryCloseOpenTextStylePopupsOnOverlays())
        {
            e.Handled = true;
            return;
        }

        // 本屏内联文字输入框拥有焦点时，放行除 Alt+F4 外全部按键（Space / C / Ctrl+Z / 方向键等均作用于文字本身）。
        if (InlineTextEditorBorder.Visibility == Visibility.Visible && InlineTextBox.IsKeyboardFocusWithin)
        {
            return;
        }

        // 跨屏防护：只要会话处于文字编辑态（如文字框在另一块屏），禁止当前屏误消费任何截屏快捷键。
        if (_coordinator.ActiveAnnotations.IsEditingText)
        {
            if (key == Key.Escape)
            {
                _coordinator.HandleCancelTextEdit();
                e.Handled = true;
                return;
            }

            if (key == Key.Enter && !shiftPressed)
            {
                _coordinator.HandleCommitTextEdit();
                e.Handled = true;
                return;
            }

            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
            return;
        }

        switch (key)
        {
            case Key.Escape:
                ExecuteUiActionSafely(_coordinator.HandleEscape);
                e.Handled = true;
                break;

            case Key.Tab when !ctrlPressed && !altPressed && _coordinator.IsHoverDetectPhase:
                _coordinator.HandleStepSnapHierarchy(shiftPressed ? -1 : 1);
                e.Handled = true;
                break;

            case Key.Space when !ctrlPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandleEnqueueSelection);
                e.Handled = true;
                break;

            case Key.Enter:
                ExecuteUiActionSafely(_coordinator.HandleConfirmKey);
                e.Handled = true;
                break;

            case Key.F3:
                ExecuteUiActionSafely(_coordinator.HandlePinSelection);
                e.Handled = true;
                break;

            case Key.L when !ctrlPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandleScrollingCaptureSelection);
                e.Handled = true;
                break;

            case Key.R when !ctrlPressed && !altPressed && !shiftPressed:
                ExecuteUiActionSafely(_coordinator.HandleStartRecordingSelection);
                e.Handled = true;
                break;

            case Key.B when !ctrlPressed && !altPressed && !shiftPressed:
                ExecuteUiActionSafely(_coordinator.HandleBeautifySelection);
                e.Handled = true;
                break;

            case Key.M when !ctrlPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandleSmartRedactSelection);
                e.Handled = true;
                break;

            case Key.O when !ctrlPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandleExtractTextFromSelection);
                e.Handled = true;
                break;

            case Key.Z when ctrlPressed && !altPressed:
                if (shiftPressed)
                {
                    _coordinator.HandleRedoAnnotation();
                }
                else
                {
                    _coordinator.HandleUndoAnnotation(isShiftPressed: false);
                }

                e.Handled = true;
                break;

            case Key.Y when ctrlPressed && !altPressed:
                _coordinator.HandleRedoAnnotation();
                e.Handled = true;
                break;

            case Key.Delete when !ctrlPressed && !altPressed:
                _coordinator.HandleDeleteActiveAnnotation();
                e.Handled = true;
                break;

            case Key.Back when !ctrlPressed && !altPressed:
                _coordinator.HandleBackspaceAnnotation(shiftPressed);
                e.Handled = true;
                break;

            case Key.V when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
                e.Handled = true;
                break;

            case Key.D1 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
                e.Handled = true;
                break;

            case Key.D2 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
                e.Handled = true;
                break;

            case Key.D3 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Pen);
                e.Handled = true;
                break;

            case Key.D4 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
                e.Handled = true;
                break;

            case Key.D5 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
                e.Handled = true;
                break;

            case Key.D6 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
                e.Handled = true;
                break;

            case Key.D7 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
                e.Handled = true;
                break;

            case Key.D8 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.StepCounter);
                e.Handled = true;
                break;

            case Key.D9 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Spotlight);
                e.Handled = true;
                break;

            case Key.D0 when !ctrlPressed && !altPressed:
                _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Loupe);
                e.Handled = true;
                break;

            case Key.S when ctrlPressed && shiftPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandleQuickSaveSelection);
                e.Handled = true;
                break;

            case Key.S when ctrlPressed && !shiftPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandleSaveSelection);
                e.Handled = true;
                break;

            case Key.C when ctrlPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandleCopySelection);
                e.Handled = true;
                break;

            case Key.C when !ctrlPressed && !altPressed:
                ExecuteUiActionSafely(_coordinator.HandlePickColor);
                e.Handled = true;
                break;

            case Key.LeftShift:
            case Key.RightShift:
                if (_coordinator.ActiveAnnotations.IsAnnotationModeActive)
                {
                    _coordinator.HandleShiftStateChanged(isShiftPressed: true);
                }
                else
                {
                    _coordinator.HandleToggleColorFormat();
                }

                e.Handled = true;
                break;

            case Key.LeftAlt:
            case Key.RightAlt:
                if (!ctrlPressed)
                {
                    _coordinator.SetAutoRedactionPeekActive(true);
                }

                // 拦截单纯 Alt 防止触发 WPF 系统菜单/访问键模式导致焦点异常。
                e.Handled = true;
                break;

            case Key.Left:
                _coordinator.HandleNudge(-step, 0);
                e.Handled = true;
                break;

            case Key.Right:
                _coordinator.HandleNudge(step, 0);
                e.Handled = true;
                break;

            case Key.Up:
                _coordinator.HandleNudge(0, -step);
                e.Handled = true;
                break;

            case Key.Down:
                _coordinator.HandleNudge(0, step);
                e.Handled = true;
                break;
        }
    }

    private void OnOverlayPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (InlineTextEditorBorder.Visibility == Visibility.Visible && InlineTextBox.IsKeyboardFocusWithin)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt)
        {
            bool stillPressed = IsAltPressedOverrideForTesting is not null
                ? IsAltPressedOverrideForTesting()
                : Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt);
            _coordinator.SetAutoRedactionPeekActive(stillPressed);
            e.Handled = true;
            return;
        }

        if (key is Key.LeftShift or Key.RightShift &&
            (_coordinator.ActiveAnnotations.IsDrawing || _coordinator.ActiveAnnotations.IsDraggingActiveHandle))
        {
            bool stillPressed = IsShiftPressedOverrideForTesting is not null
                ? IsShiftPressedOverrideForTesting()
                : Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
            _coordinator.HandleShiftStateChanged(stillPressed);
            e.Handled = true;
        }
    }

    private void UpdateCursorForState(SelectionSessionState session, AnnotationSessionState annotations)
    {
        if (IsPointerOverVisibleToolbar())
        {
            Cursor = Cursors.Arrow;
            return;
        }

        if (IsPointerOverInlineTextEditor())
        {
            Cursor = Cursors.IBeam;
            return;
        }

        if (session.Phase == SelectionPhase.Selected && annotations.IsAnnotationModeActive)
        {
            if (annotations.IsDraggingActiveHandle)
            {
                Cursor = MapEditHandleCursor(annotations.ActiveEditHandle);
                return;
            }

            if (annotations.ActiveTool == AnnotationTool.Select)
            {
                if (!annotations.IsEditingText && session.HasCursorPosition)
                {
                    AnnotationSelectionHit selectHit = annotations.HitTestForSelectTool(
                        session.CursorX,
                        session.CursorY,
                        session.Selection,
                        Monitor.ScaleX);
                    if (selectHit.IsHit)
                    {
                        Cursor = MapEditHandleCursor(selectHit.Handle);
                        return;
                    }

                    if (_coordinator.IsHoveringRemovableAutoRedaction &&
                        ContainsPoint(Monitor.PhysicalBounds, session.CursorX, session.CursorY))
                    {
                        Cursor = Cursors.Hand;
                        return;
                    }
                }

                Cursor = Cursors.Arrow;
                return;
            }

            if (!annotations.IsDrawing &&
                !annotations.IsEditingText &&
                annotations.HasActiveAnnotation &&
                session.HasCursorPosition)
            {
                AnnotationEditHandle activeHit = annotations.HitTestActiveAnnotation(
                    session.CursorX,
                    session.CursorY,
                    Monitor.ScaleX);
                if (activeHit != AnnotationEditHandle.None)
                {
                    Cursor = MapEditHandleCursor(activeHit);
                    return;
                }
            }

            bool inside = session.HasCursorPosition && ContainsPoint(session.Selection, session.CursorX, session.CursorY);
            if (!inside)
            {
                Cursor = Cursors.Arrow;
                return;
            }

            if (annotations is { ActiveTool: AnnotationTool.Eraser, EraserMode: AnnotationEraserMode.Object })
            {
                Cursor = annotations.IsObjectErasing ||
                         annotations.HitTestObjectEraserCandidate(session.CursorX, session.CursorY, Monitor.ScaleX) >= 0
                    ? Cursors.Hand
                    : Cursors.Cross;
                return;
            }

            Cursor = annotations.ActiveTool == AnnotationTool.Text ? Cursors.IBeam : Cursors.Cross;
            return;
        }

        if (session.Phase is SelectionPhase.HoverDetect or SelectionPhase.DraggingNew)
        {
            Cursor = Cursors.Cross;
            return;
        }

        if (session.Phase == SelectionPhase.MovingSelection)
        {
            Cursor = Cursors.SizeAll;
            return;
        }

        if (!session.HasCursorPosition)
        {
            Cursor = Cursors.Cross;
            return;
        }

        SelectionHandle handle = session.HitTestHandle(session.CursorX, session.CursorY);
        if (handle == SelectionHandle.Move &&
            _coordinator.IsHoveringRemovableAutoRedaction &&
            ContainsPoint(Monitor.PhysicalBounds, session.CursorX, session.CursorY))
        {
            Cursor = Cursors.Hand;
            return;
        }

        Cursor = handle switch
        {
            SelectionHandle.TopLeft or SelectionHandle.BottomRight => Cursors.SizeNWSE,
            SelectionHandle.TopRight or SelectionHandle.BottomLeft => Cursors.SizeNESW,
            SelectionHandle.Top or SelectionHandle.Bottom => Cursors.SizeNS,
            SelectionHandle.Left or SelectionHandle.Right => Cursors.SizeWE,
            SelectionHandle.Move => Cursors.SizeAll,
            _ => Cursors.Cross
        };
    }

    private static Cursor MapEditHandleCursor(AnnotationEditHandle handle)
    {
        return handle switch
        {
            AnnotationEditHandle.Body => Cursors.SizeAll,
            AnnotationEditHandle.LineStart or AnnotationEditHandle.LineEnd or AnnotationEditHandle.PolylineVertex or AnnotationEditHandle.LoupeSource => Cursors.Hand,
            AnnotationEditHandle.TopLeft or AnnotationEditHandle.BottomRight => Cursors.SizeNWSE,
            AnnotationEditHandle.TopRight or AnnotationEditHandle.BottomLeft => Cursors.SizeNESW,
            AnnotationEditHandle.Top or AnnotationEditHandle.Bottom => Cursors.SizeNS,
            AnnotationEditHandle.Left or AnnotationEditHandle.Right => Cursors.SizeWE,
            _ => Cursors.Cross
        };
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }
}
