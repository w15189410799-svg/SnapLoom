using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Scrolling;

/// <summary>
/// 滚动长截图非激活浮动控制条 + 实时尾部缩略图预览窗：
/// - 复用 QueueDockWindow 成熟的 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW 与 WM_MOUSEACTIVATE => MA_NOACTIVATE 模式，
///   点击「自动滚动 / 暂停」或拖动标题栏绝不抢走目标滚动窗口焦点；
/// - 展示实时状态、累计尺寸与帧数、尾部缩略预览，以及入队/贴图/保存/复制/取消紧凑图标出口。
/// </summary>
public sealed partial class ScrollControlPanelWindow : Window
{
    private static readonly SolidColorBrush ManualDotBrush = CreateFrozenBrush(Color.FromRgb(0, 168, 255));
    private static readonly SolidColorBrush AutoDotBrush = CreateFrozenBrush(Color.FromRgb(20, 184, 166));
    private static readonly SolidColorBrush NoticeDotBrush = CreateFrozenBrush(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush PausedDotBrush = CreateFrozenBrush(Color.FromRgb(148, 163, 184));
    private static readonly SolidColorBrush HintNormalBrush = CreateFrozenBrush(Color.FromRgb(148, 163, 184));
    private static readonly SolidColorBrush HintWarningBrush = CreateFrozenBrush(Color.FromRgb(251, 191, 36));
    private static readonly SolidColorBrush SpeedSlowBrush = CreateFrozenBrush(Color.FromRgb(147, 197, 253));
    private static readonly SolidColorBrush SpeedNormalBrush = CreateFrozenBrush(Color.FromRgb(241, 245, 249));
    private static readonly SolidColorBrush SpeedFastBrush = CreateFrozenBrush(Color.FromRgb(94, 234, 212));

    private readonly ScrollingCaptureCoordinator _coordinator;
    private readonly Func<nint, bool> _tryExcludeFromCapture;

    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _noActivateStyleApplied;
    private bool _allowClose;
    private bool _closedExternally;
    private bool _isPresenting;

    private bool _isDraggingWindow;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private PixelRect _dragStartRect;
    private ThumbnailData? _lastRenderedThumbnail;

    public ScrollControlPanelWindow(
        ScrollingCaptureCoordinator coordinator,
        Func<nint, bool>? tryExcludeFromCapture = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        _coordinator = coordinator;
        _tryExcludeFromCapture = tryExcludeFromCapture ?? Win32WindowHelper.TrySetExcludeFromCapture;
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        PreviewKeyDown += OnPanelPreviewKeyDown;
    }

    internal Func<ModifierKeys>? ModifiersResolverForTesting { get; set; }

    private ModifierKeys CurrentModifiers => ModifiersResolverForTesting?.Invoke() ?? Keyboard.Modifiers;

    internal nint WindowHandle => _hwnd;

    internal bool IsExcludedFromCapture { get; private set; }

    internal int SnapshotUpdateCountForTesting { get; private set; }

    internal Button CopyButtonControl => CopyButton;

    internal Button EnqueueButtonControl => EnqueueButton;

    internal Button SpeedPresetButtonControl => SpeedPresetButton;

    internal string SpeedPresetLabel => SpeedPresetButton.Content as string ?? string.Empty;

    internal double PanelInnerAvailableWidth =>
        PanelRootBorder.Width
        - PanelRootBorder.BorderThickness.Left
        - PanelRootBorder.BorderThickness.Right
        - PanelRootBorder.Padding.Left
        - PanelRootBorder.Padding.Right;

    internal double MeasureActionButtonsRowDesiredWidth()
    {
        ActionButtonsRow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return ActionButtonsRow.DesiredSize.Width;
    }

    internal string StatusTitle => StatusTitleText.Text;

    internal string StatusHint => StatusHintText.Text;

    internal TextBlock StatusHintTextControl => StatusHintText;

    internal Border PanelRootBorderControl => PanelRootBorder;

    internal StackPanel ActionButtonsRowControl => ActionButtonsRow;

    internal string MetricsLabel => MetricsText.Text;

    internal bool HasPreviewImage => PreviewImage.Source is not null;

    internal bool IsAutoScrollButtonEnabled => AutoScrollToggleButton.IsEnabled;

    internal IReadOnlyList<Button> ActionButtons =>
    [
        AutoScrollToggleButton,
        EnqueueButton,
        PinButton,
        SaveButton,
        CopyButton,
        CancelButton
    ];

    public (double LogicalWidth, double LogicalHeight) MeasureDesiredLogicalSize()
    {
        PanelRootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = PanelRootBorder.DesiredSize.Width > 0 ? PanelRootBorder.DesiredSize.Width : 284.0;
        double height = PanelRootBorder.DesiredSize.Height > 0 ? PanelRootBorder.DesiredSize.Height : 284.0;
        return (width, height);
    }

    public void PresentNoActivate(PixelRect physicalBounds)
    {
        EnsureNoActivateHandle();

        _isPresenting = true;
        try
        {
            if (!IsVisible)
            {
                _ = Win32WindowHelper.PositionWindowHidden(_hwnd, physicalBounds);
                Show();
            }

            if (!IsExcludedFromCapture && _hwnd != nint.Zero)
            {
                IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd);
            }

            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, physicalBounds.X, physicalBounds.Y, showWindow: true);
        }
        finally
        {
            _isPresenting = false;
        }

        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actualRect))
        {
            _coordinator.AlignPanelAfterInitialLayout(actualRect);
        }
    }

    internal bool HideForFallbackCapture()
    {
        if (!IsVisible)
        {
            return false;
        }

        Hide();
        return true;
    }

    internal void RestoreAfterFallbackCapture(PixelRect bounds)
    {
        if (_allowClose || _closedExternally)
        {
            return;
        }

        EnsureNoActivateHandle();
        if (!IsVisible)
        {
            if (!bounds.IsEmpty)
            {
                _ = Win32WindowHelper.PositionWindowHidden(_hwnd, bounds);
            }

            Show();
        }

        if (!bounds.IsEmpty)
        {
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, bounds.X, bounds.Y, showWindow: true);
        }
    }

    public void UpdateSnapshot(ScrollingStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SnapshotUpdateCountForTesting++;

        StatusTitleText.Text = snapshot.StatusTitle;
        StatusHintText.Text = snapshot.StatusHint;
        StatusHintText.Foreground = (snapshot.IsCaptureOverlapWarningActive || snapshot.IsSkipNoticeActive)
            ? HintWarningBrush
            : HintNormalBrush;
        MetricsText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{snapshot.TotalWidth} × {snapshot.TotalHeight} · {snapshot.AcceptedFramesCount} 帧");

        AutoScrollSpeedProfile speedProfile = AutoScrollSpeedProfiles.Resolve(snapshot.SpeedPreset);
        SpeedPresetButton.Content = speedProfile.ShortLabel;
        SpeedPresetButton.ToolTip = speedProfile.Tooltip;
        SpeedPresetButton.Foreground = speedProfile.Preset switch
        {
            AutoScrollSpeedPreset.Slow => SpeedSlowBrush,
            AutoScrollSpeedPreset.Fast => SpeedFastBrush,
            _ => SpeedNormalBrush
        };

        StatusIndicatorDot.Background = snapshot.State switch
        {
            ScrollingCaptureState.AutoScrolling => AutoDotBrush,
            ScrollingCaptureState.BottomReached or ScrollingCaptureState.LimitReached or ScrollingCaptureState.PausedByCaptureError => NoticeDotBrush,
            ScrollingCaptureState.PausedByUserMouseMove => PausedDotBrush,
            _ => ManualDotBrush
        };

        Style normalStyle = (Style)FindResource("ScrollIconActionButtonStyle");
        Style activeStyle = (Style)FindResource("ScrollAutoActiveButtonStyle");
        AutoScrollToggleButton.Style = snapshot.IsAutoScrolling ? activeStyle : normalStyle;
        AutoScrollToggleButton.IsEnabled = snapshot.IsAutoScrolling || snapshot.CanStartAutoScroll;
        AutoScrollToggleButton.ToolTip = snapshot.IsAutoScrolling
            ? "暂停自动滚动（移动鼠标也可立即暂停）"
            : snapshot.CanStartAutoScroll
                ? "开始自动滚动"
                : "已达安全上限，无法继续自动滚动";
        AutoScrollIconPath.Data = (Geometry)FindResource(
            snapshot.IsAutoScrolling ? "IconScrollPauseGeometry" : "IconScrollAutoPlayGeometry");

        if (!ReferenceEquals(snapshot.PreviewThumbnail, _lastRenderedThumbnail))
        {
            _lastRenderedThumbnail = snapshot.PreviewThumbnail;
            PreviewImage.Source = snapshot.PreviewThumbnail is { } thumb
                ? TryDecodeThumbnail(thumb.PngBytes)
                : null;
        }
    }

    internal void CloseForDisposal()
    {
        _allowClose = true;
        CancelWindowDrag();
        PreviewImage.Source = null;
        _lastRenderedThumbnail = null;
        Close();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);

        if (!sizeInfo.HeightChanged && !sizeInfo.WidthChanged)
        {
            return;
        }

        if (_isPresenting || _isDraggingWindow || _allowClose || _closedExternally || !IsVisible || _hwnd == nint.Zero)
        {
            return;
        }

        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect currentRect))
        {
            // OnRenderSizeChanged 触发时尚早于 HwndSource.OnLayoutUpdated 同步新 HWND 尺寸：
            // 用当前 DPI 与 sizeInfo.NewSize 计算目标物理尺寸并提前重对齐位置，随后的 HwndSource 仅 SWP_NOMOVE 原地扩缩。
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            int targetWidth = sizeInfo.NewSize.Width > 0.0
                ? Math.Max(1, DpiScaleMath.ToPhysicalPixel(sizeInfo.NewSize.Width, dpi.DpiScaleX))
                : currentRect.Width;
            int targetHeight = sizeInfo.NewSize.Height > 0.0
                ? Math.Max(1, DpiScaleMath.ToPhysicalPixel(sizeInfo.NewSize.Height, dpi.DpiScaleY))
                : currentRect.Height;
            _coordinator.AlignPanelAfterInitialLayout(new PixelRect(currentRect.X, currentRect.Y, targetWidth, targetHeight));
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // 不在 OnClosing 内同步重入 Close()（WPF 会拒绝重入并遗留顶置僵尸窗）；
            // 允许本次外部关闭直接完成，并在 OnClosed 回调协调器取消会话并销毁框窗。
            _closedExternally = true;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        PreviewKeyDown -= OnPanelPreviewKeyDown;
        CancelWindowDrag();
        PreviewImage.Source = null;
        _lastRenderedThumbnail = null;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);

        if (_closedExternally)
        {
            _coordinator.HandleControlPanelClosedExternally(this);
        }
    }

    private void EnsureNoActivateHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_noActivateStyleApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyNoActivateToolWindowStyle(_hwnd);
            IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd);
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
            _noActivateStyleApplied = true;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureNoActivateHandle();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (Win32WindowHelper.TryHandleNoActivateMessage(msg, out nint result))
        {
            handled = true;
            return result;
        }

        return nint.Zero;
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

    private void OnAutoScrollToggleClick(object sender, RoutedEventArgs e) => ExecuteUiActionSafely(_coordinator.ToggleAutoScroll);

    private void OnSpeedPresetClick(object sender, RoutedEventArgs e) => ExecuteUiActionSafely(_coordinator.CycleAutoScrollSpeedPreset);

    private void OnEnqueueClick(object sender, RoutedEventArgs e) => ExecuteUiActionSafely(() => _ = _coordinator.CompleteAndExport(ScrollingCaptureExportKind.EnqueueToStaging));

    private void OnPinClick(object sender, RoutedEventArgs e) => ExecuteUiActionSafely(() => _ = _coordinator.CompleteAndExport(ScrollingCaptureExportKind.PinToScreen));

    private void OnPanelPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_allowClose || _closedExternally)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        if (key == Key.S && ctrl && shift && !alt)
        {
            ExecuteUiActionSafely(() => _ = _coordinator.CompleteAndExport(ScrollingCaptureExportKind.QuickSave));
            e.Handled = true;
            return;
        }

        if (key == Key.S && ctrl && !shift && !alt)
        {
            ExecuteUiActionSafely(() => _ = _coordinator.CompleteAndExport(ScrollingCaptureExportKind.SaveAsPng));
            e.Handled = true;
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        bool shiftPressed = (CurrentModifiers & ModifierKeys.Shift) != 0;
        ScrollingCaptureExportKind kind = shiftPressed
            ? ScrollingCaptureExportKind.QuickSave
            : ScrollingCaptureExportKind.SaveAsPng;
        ExecuteUiActionSafely(() => _ = _coordinator.CompleteAndExport(kind));
    }

    private void OnCopyClick(object sender, RoutedEventArgs e) => ExecuteUiActionSafely(() => _ = _coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));

    private void OnCancelClick(object sender, RoutedEventArgs e) => ExecuteUiActionSafely(_coordinator.CancelSession);

    private static BitmapImage? TryDecodeThumbnail(ReadOnlyMemory<byte> pngBytes)
    {
        if (pngBytes.IsEmpty)
        {
            return null;
        }

        try
        {
            using MemoryStream ms = new(pngBytes.ToArray(), writable: false);
            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
