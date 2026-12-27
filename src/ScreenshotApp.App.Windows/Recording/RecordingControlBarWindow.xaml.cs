using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 区域录屏非激活隐身悬浮控制条：
/// - 严格 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW + WM_MOUSEACTIVATE => MA_NOACTIVATE，绝不抢占被录制窗口焦点；
/// - 强制调用 Win32WindowHelper.TrySetExcludeFromCapture(hwnd, true)，在 WGC 录制画面中彻底隐身；
/// - 使用原生 Win32 物理拖拽移动（严禁调用 WPF DragMove 防止激活抢焦点）。
/// </summary>
public sealed partial class RecordingControlBarWindow : Window
{
    private static readonly SolidColorBrush NoticeNormalBrush = CreateFrozenBrush(Color.FromRgb(203, 213, 225));
    private static readonly SolidColorBrush NoticeWarningBrush = CreateFrozenBrush(Color.FromRgb(251, 191, 36));
    private static readonly SolidColorBrush CursorOnForeground = CreateFrozenBrush(Color.FromRgb(125, 211, 252));
    private static readonly SolidColorBrush CursorOffForeground = CreateFrozenBrush(Color.FromRgb(148, 163, 184));
    private static readonly SolidColorBrush AudioOnBackground = CreateFrozenBrush(Color.FromArgb(0x36, 0x00, 0xA8, 0xFF));
    private static readonly SolidColorBrush AudioOnBorderBrush = CreateFrozenBrush(Color.FromArgb(0x99, 0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush AudioOffBackground = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private static readonly Thickness AudioOnBorderThickness = new(1);
    private static readonly Thickness AudioOffBorderThickness = new(0);

    private readonly IRecordingControlBarCallbacks _callbacks;
    private readonly Func<nint, bool, bool> _tryExcludeFromCapture;

    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _noActivateStyleApplied;
    private bool _allowClose;
    private bool _closedExternally;
    private bool _isPresenting;

    public RecordingControlBarWindow(
        IRecordingControlBarCallbacks callbacks,
        Func<nint, bool, bool>? tryExcludeFromCapture = null)
    {
        ArgumentNullException.ThrowIfNull(callbacks);

        _callbacks = callbacks;
        _tryExcludeFromCapture = tryExcludeFromCapture ?? Win32WindowHelper.TrySetExcludeFromCapture;
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
    }

    internal nint WindowHandle => _hwnd;

    internal bool HasNoActivateToolWindowStyle => Win32WindowHelper.HasNoActivateToolWindowStyle(_hwnd);

    internal bool IsExcludedFromCapture { get; private set; }

    internal int ExcludeFromCaptureCallCount { get; private set; }

    internal bool IsReadyPanelVisible => ReadyControlsPanel.Visibility == Visibility.Visible;

    internal bool IsRecordingPanelVisible => RecordingControlsPanel.Visibility == Visibility.Visible;

    internal bool IsEncodingPanelVisible => EncodingControlsPanel.Visibility == Visibility.Visible;

    internal bool IsNoticeVisible => NoticeStripBorder.Visibility == Visibility.Visible;

    internal bool IsSwitchToGifNoticeVisible => SwitchToGifNoticeButton.Visibility == Visibility.Visible;

    internal string DisplayedSummary => ReadySummaryText.Text;

    internal string DisplayedTimer => TimerText.Text;

    internal string DisplayedRecordingMeta => RecordingMetaText.Text;

    internal string DisplayedEncodingStatus => EncodingStatusText.Text;

    internal string DisplayedNotice => NoticeText.Text;

    internal Button StartRecordButtonControl => StartRecordButton;

    internal Button FormatMp4ButtonControl => FormatMp4Button;

    internal Button FormatGifButtonControl => FormatGifButton;

    internal Button CursorToggleButtonControl => CursorToggleButton;

    internal Button SystemAudioToggleButtonControl => SystemAudioToggleButton;

    internal System.Windows.Shapes.Path SystemAudioIconPathControl => SystemAudioIconPath;

    internal TextBlock SystemAudioToggleTextControl => SystemAudioToggleText;

    internal Button StopRecordButtonControl => StopRecordButton;

    internal Button SwitchToGifNoticeButtonControl => SwitchToGifNoticeButton;

    internal Border ControlBarRootBorderControl => ControlBarRootBorder;

    internal StackPanel ReadyControlsPanelControl => ReadyControlsPanel;

    internal StackPanel RecordingControlsPanelControl => RecordingControlsPanel;

    public (double LogicalWidth, double LogicalHeight) MeasureDesiredLogicalSize()
    {
        ControlBarRootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = ControlBarRootBorder.DesiredSize.Width > 0 ? ControlBarRootBorder.DesiredSize.Width : 380.0;
        double height = ControlBarRootBorder.DesiredSize.Height > 0 ? ControlBarRootBorder.DesiredSize.Height : 44.0;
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
                ExcludeFromCaptureCallCount++;
                IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd, true);
            }

            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, physicalBounds.X, physicalBounds.Y, showWindow: true);
        }
        finally
        {
            _isPresenting = false;
        }

        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actualRect))
        {
            _callbacks.AlignControlBarAfterLayout(actualRect);
        }
    }

    public void UpdateSnapshot(RecordingControlBarSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        ReadyControlsPanel.Visibility = snapshot.State == RecordingSessionState.Ready
            ? Visibility.Visible
            : Visibility.Collapsed;
        RecordingControlsPanel.Visibility = snapshot.State == RecordingSessionState.Recording
            ? Visibility.Visible
            : Visibility.Collapsed;
        EncodingControlsPanel.Visibility = snapshot.State == RecordingSessionState.Encoding
            ? Visibility.Visible
            : Visibility.Collapsed;

        Style activeSegmentStyle = (Style)FindResource("RecSegmentActiveStyle");
        Style inactiveSegmentStyle = (Style)FindResource("RecSegmentInactiveStyle");
        FormatMp4Button.Style = snapshot.Format == RecordingFormat.Mp4 ? activeSegmentStyle : inactiveSegmentStyle;
        FormatGifButton.Style = snapshot.Format == RecordingFormat.Gif ? activeSegmentStyle : inactiveSegmentStyle;

        CursorToggleButton.Content = snapshot.CaptureCursor ? "光标 开" : "光标 关";
        CursorToggleButton.Foreground = snapshot.CaptureCursor ? CursorOnForeground : CursorOffForeground;

        bool isMp4 = snapshot.Format == RecordingFormat.Mp4;
        bool isAacAvailable = snapshot.IsAacAvailable && !snapshot.MissingMediaFeaturePack;
        bool systemAudioActive = isMp4 && isAacAvailable && snapshot.CaptureSystemAudio;
        SystemAudioToggleButton.Visibility = isMp4 ? Visibility.Visible : Visibility.Collapsed;
        SystemAudioToggleButton.IsEnabled = isAacAvailable;
        SystemAudioToggleButton.Foreground = systemAudioActive ? CursorOnForeground : CursorOffForeground;
        SystemAudioToggleButton.Background = systemAudioActive ? AudioOnBackground : AudioOffBackground;
        SystemAudioToggleButton.BorderBrush = systemAudioActive ? AudioOnBorderBrush : Brushes.Transparent;
        SystemAudioToggleButton.BorderThickness = systemAudioActive ? AudioOnBorderThickness : AudioOffBorderThickness;
        SystemAudioIconPath.Data = (Geometry)FindResource(systemAudioActive ? "IconVolumeOnGeometry" : "IconVolumeOffGeometry");
        SystemAudioToggleText.Text = "系统声";
        SystemAudioToggleButton.ToolTip = !isAacAvailable
            ? "当前系统缺少 Media Foundation AAC 音频编码器，暂无法开启 MP4 系统内录"
            : systemAudioActive
                ? "系统声音：已开启（录制电脑播放的声音，不访问麦克风）"
                : "系统声音：已关闭（点击开启电脑系统内录，不访问麦克风）";

        StartRecordButton.IsEnabled = snapshot.CanStartRecording;
        StartRecordButton.ToolTip = snapshot.CanStartRecording
            ? "开始录制当前选区"
            : snapshot.MissingMediaFeaturePack && snapshot.Format == RecordingFormat.Mp4
                ? "当前系统缺少 Windows 媒体功能包，请先切换为 GIF 格式"
                : "正在启动录屏进程...";

        string formatTag = snapshot.Format == RecordingFormat.Gif ? "GIF" : "MP4";
        ReadySummaryText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{snapshot.Width}×{snapshot.Height} · {snapshot.Fps}fps");
        TimerText.Text = FormatElapsedTimer(snapshot.ElapsedMs);
        bool showAudioMetaTag = isMp4 && snapshot.HasAudioTrack;
        RecordingMetaText.Text = showAudioMetaTag
            ? string.Create(CultureInfo.InvariantCulture, $"{formatTag} · {snapshot.Fps}fps · 内录")
            : string.Create(CultureInfo.InvariantCulture, $"{formatTag} · {snapshot.Fps}fps");

        int pct = Math.Clamp(snapshot.EncodingPercent, 0, 100);
        EncodingProgressBar.Value = pct;
        EncodingStatusText.Text = snapshot.Format == RecordingFormat.Gif
            ? string.Create(CultureInfo.InvariantCulture, $"正在编码 GIF {pct}%...")
            : string.Create(CultureInfo.InvariantCulture, $"正在封装 MP4 {pct}%...");

        bool showNotice = !string.IsNullOrWhiteSpace(snapshot.NoticeText);
        NoticeStripBorder.Visibility = showNotice ? Visibility.Visible : Visibility.Collapsed;
        NoticeText.Text = snapshot.NoticeText ?? string.Empty;
        NoticeText.Foreground = snapshot.IsNoticeWarning ? NoticeWarningBrush : NoticeNormalBrush;
        SwitchToGifNoticeButton.Visibility =
            showNotice && snapshot.State == RecordingSessionState.Ready && snapshot.MissingMediaFeaturePack && snapshot.Format == RecordingFormat.Mp4
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    internal void CloseForDisposal()
    {
        _allowClose = true;
        CancelWindowDrag();
        Close();
    }

    internal static string FormatElapsedTimer(long elapsedMs)
    {
        long totalSeconds = Math.Max(0L, elapsedMs / 1000L);
        long minutes = totalSeconds / 60L;
        long seconds = totalSeconds % 60L;
        return string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{seconds:00}");
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if ((!sizeInfo.HeightChanged && !sizeInfo.WidthChanged) ||
            _isPresenting || _isDraggingWindow || _allowClose || _closedExternally || !IsVisible || _hwnd == nint.Zero)
        {
            return;
        }

        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect currentRect))
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            int targetWidth = sizeInfo.NewSize.Width > 0.0
                ? Math.Max(1, DpiScaleMath.ToPhysicalPixel(sizeInfo.NewSize.Width, dpi.DpiScaleX))
                : currentRect.Width;
            int targetHeight = sizeInfo.NewSize.Height > 0.0
                ? Math.Max(1, DpiScaleMath.ToPhysicalPixel(sizeInfo.NewSize.Height, dpi.DpiScaleY))
                : currentRect.Height;
            _callbacks.AlignControlBarAfterLayout(new PixelRect(currentRect.X, currentRect.Y, targetWidth, targetHeight));
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            _closedExternally = true;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelWindowDrag();
        SourceInitialized -= OnSourceInitialized;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);

        if (_closedExternally)
        {
            _callbacks.HandleControlBarClosedExternally(this);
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
            ExcludeFromCaptureCallCount++;
            IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd, true);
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

    private void OnStartRecordClick(object sender, RoutedEventArgs e) => _callbacks.RequestStartRecording();

    private void OnStopRecordClick(object sender, RoutedEventArgs e) => _callbacks.RequestStopRecording();

    private void OnCancelClick(object sender, RoutedEventArgs e) => _callbacks.RequestCancelSession();

    private void OnSelectMp4Click(object sender, RoutedEventArgs e) => _callbacks.RequestSwitchFormat(RecordingFormat.Mp4);

    private void OnSelectGifClick(object sender, RoutedEventArgs e) => _callbacks.RequestSwitchFormat(RecordingFormat.Gif);

    private void OnToggleCursorClick(object sender, RoutedEventArgs e) => _callbacks.RequestToggleCaptureCursor();

    private void OnToggleSystemAudioClick(object sender, RoutedEventArgs e) => _callbacks.RequestToggleCaptureSystemAudio();

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
