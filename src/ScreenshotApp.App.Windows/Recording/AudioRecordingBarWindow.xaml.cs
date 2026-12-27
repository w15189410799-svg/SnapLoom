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
/// 独立纯系统内录极简炭黑悬浮胶囊：
/// - 严格 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW + WM_MOUSEACTIVATE => MA_NOACTIVATE，绝不抢占前台窗口焦点；
/// - 施加 WDA_EXCLUDEFROMCAPTURE 防录屏/共享画面穿帮，原生 Win32 物理拖拽（绝不用 WPF DragMove）；
/// - 主按钮（● 开始内录 / ■ 停止内录）锁定在最左相同槽位与固定 96px 宽度，状态切换原地锚定零位移；
/// - 20Hz 实时电平可视化零堆分配、带温和下落平滑、关闭即归零。
/// </summary>
public sealed partial class AudioRecordingBarWindow : Window
{
    internal const double IdleLevelBarScale = 0.14;
    private const float AttackBlend = 0.68f;
    private const float ReleaseDecay = 0.72f;

    private static readonly float[] BarEnvelopeWeights = [0.58f, 0.76f, 0.92f, 1.00f, 0.96f, 0.84f, 0.68f, 0.52f];

    private static readonly SolidColorBrush NoticeNormalBrush = CreateFrozenBrush(Color.FromRgb(203, 213, 225));
    private static readonly SolidColorBrush NoticeWarningBrush = CreateFrozenBrush(Color.FromRgb(251, 191, 36));
    private static readonly SolidColorBrush LevelIdleBrush = CreateFrozenBrush(Color.FromRgb(82, 82, 91));
    private static readonly SolidColorBrush LevelActiveBrush = CreateFrozenBrush(Color.FromRgb(45, 212, 191));
    private static readonly SolidColorBrush LevelHighBrush = CreateFrozenBrush(Color.FromRgb(94, 234, 212));

    private readonly IAudioRecordingBarCallbacks _callbacks;
    private readonly Func<nint, bool, bool> _tryExcludeFromCapture;
    private readonly Border[] _levelBars;
    private readonly ScaleTransform[] _levelBarScales;
    private readonly float[] _smoothedBarLevels;

    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _noActivateStyleApplied;
    private bool _allowClose;
    private bool _closedExternally;
    private bool _isPresenting;
    private RecordingSessionState _lastState = RecordingSessionState.Idle;

    public AudioRecordingBarWindow(
        IAudioRecordingBarCallbacks callbacks,
        Func<nint, bool, bool>? tryExcludeFromCapture = null)
    {
        ArgumentNullException.ThrowIfNull(callbacks);

        _callbacks = callbacks;
        _tryExcludeFromCapture = tryExcludeFromCapture ?? Win32WindowHelper.TrySetExcludeFromCapture;
        InitializeComponent();

        _levelBars =
        [
            LevelBar0, LevelBar1, LevelBar2, LevelBar3,
            LevelBar4, LevelBar5, LevelBar6, LevelBar7
        ];
        _levelBarScales =
        [
            LevelBarScale0, LevelBarScale1, LevelBarScale2, LevelBarScale3,
            LevelBarScale4, LevelBarScale5, LevelBarScale6, LevelBarScale7
        ];
        _smoothedBarLevels = new float[_levelBarScales.Length];
        ResetAudioLevels();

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

    internal bool IsSwitchToWavNoticeVisible => SwitchToWavNoticeButton.Visibility == Visibility.Visible;

    internal string DisplayedTimer => TimerText.Text;

    internal string DisplayedRecordingFormat => RecordingFormatBadgeText.Text;

    internal string DisplayedEncodingStatus => EncodingStatusText.Text;

    internal string DisplayedNotice => NoticeText.Text;

    internal Button StartAudioRecordButtonControl => StartAudioRecordButton;

    internal Button StopAudioRecordButtonControl => StopAudioRecordButton;

    internal Button FormatM4aButtonControl => FormatM4aButton;

    internal Button FormatWavButtonControl => FormatWavButton;

    internal Button SwitchToWavNoticeButtonControl => SwitchToWavNoticeButton;

    internal Border ControlBarRootBorderControl => ControlBarRootBorder;

    internal StackPanel ReadyControlsPanelControl => ReadyControlsPanel;

    internal StackPanel RecordingControlsPanelControl => RecordingControlsPanel;

    internal int LevelBarCount => _levelBarScales.Length;

    internal double GetLevelBarScaleY(int index) => _levelBarScales[index].ScaleY;

    public (double LogicalWidth, double LogicalHeight) MeasureDesiredLogicalSize()
    {
        ControlBarRootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = ControlBarRootBorder.DesiredSize.Width > 0 ? ControlBarRootBorder.DesiredSize.Width : 280.0;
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
            _callbacks.AlignBarAfterLayout(actualRect);
        }
    }

    public void UpdateSnapshot(AudioRecordingBarSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        bool leftRecording = _lastState == RecordingSessionState.Recording && snapshot.State != RecordingSessionState.Recording;
        _lastState = snapshot.State;
        if (leftRecording)
        {
            ResetAudioLevels();
        }

        ReadyControlsPanel.Visibility = snapshot.State == RecordingSessionState.Ready
            ? Visibility.Visible
            : Visibility.Collapsed;
        RecordingControlsPanel.Visibility = snapshot.State == RecordingSessionState.Recording
            ? Visibility.Visible
            : Visibility.Collapsed;
        EncodingControlsPanel.Visibility = snapshot.State == RecordingSessionState.Encoding
            ? Visibility.Visible
            : Visibility.Collapsed;

        Style activeSegmentStyle = (Style)FindResource("AudioSegmentActiveStyle");
        Style inactiveSegmentStyle = (Style)FindResource("AudioSegmentInactiveStyle");
        bool isWav = snapshot.Format == RecordingFormat.Wav;
        FormatM4aButton.Style = !isWav ? activeSegmentStyle : inactiveSegmentStyle;
        FormatWavButton.Style = isWav ? activeSegmentStyle : inactiveSegmentStyle;

        StartAudioRecordButton.IsEnabled = snapshot.CanStartRecording;
        StartAudioRecordButton.ToolTip = snapshot.CanStartRecording
            ? "开始录制电脑系统声音（不访问麦克风）"
            : !isWav && (snapshot.MissingMediaFeaturePack || !snapshot.IsAacAvailable)
                ? "当前系统缺少 AAC 编码环境，请点击「改用 WAV」直接无损内录"
                : "正在启动系统内录进程...";

        TimerText.Text = RecordingControlBarWindow.FormatElapsedTimer(snapshot.ElapsedMs);
        RecordingFormatBadgeText.Text = isWav ? "WAV" : "M4A";

        int pct = Math.Clamp(snapshot.EncodingPercent, 0, 100);
        EncodingProgressBar.Value = pct;
        EncodingStatusText.Text = isWav
            ? string.Create(CultureInfo.InvariantCulture, $"正在保存 WAV {pct}%...")
            : string.Create(CultureInfo.InvariantCulture, $"正在封装 M4A {pct}%...");

        bool showNotice = !string.IsNullOrWhiteSpace(snapshot.NoticeText);
        NoticeStripBorder.Visibility = showNotice ? Visibility.Visible : Visibility.Collapsed;
        NoticeText.Text = snapshot.NoticeText ?? string.Empty;
        NoticeText.Foreground = snapshot.IsNoticeWarning ? NoticeWarningBrush : NoticeNormalBrush;
        SwitchToWavNoticeButton.Visibility =
            showNotice && snapshot.State == RecordingSessionState.Ready && snapshot.ShowSwitchToWavAction
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    /// <summary>
    /// 20Hz 实时电平更新入口：严格零堆分配，使用预声明 ScaleTransform 与静态冻结画刷并带温和下落平滑。
    /// </summary>
    public void UpdateAudioLevel(float rms, float peak)
    {
        float clampedRms = float.IsFinite(rms) ? Math.Clamp(rms, 0f, 1f) : 0f;
        float clampedPeak = float.IsFinite(peak) ? Math.Clamp(peak, 0f, 1f) : 0f;

        // 对常规语音/媒体音量采用根号感知映射，避免低音量完全贴底、峰值过早顶满。
        float perceivedRms = MathF.Sqrt(clampedRms);
        float perceivedPeak = MathF.Sqrt(clampedPeak);
        float composite = Math.Clamp((perceivedRms * 0.72f) + (perceivedPeak * 0.28f), 0f, 1f);

        for (int i = 0; i < _levelBarScales.Length; i++)
        {
            float target = composite * BarEnvelopeWeights[i];
            if (target < 0.015f)
            {
                target = 0f;
            }

            float prev = _smoothedBarLevels[i];
            float next = target >= prev
                ? prev + ((target - prev) * AttackBlend)
                : prev * ReleaseDecay;
            if (next < 0.01f)
            {
                next = 0f;
            }

            _smoothedBarLevels[i] = next;
            double scaleY = IdleLevelBarScale + ((1.0 - IdleLevelBarScale) * next);
            _levelBarScales[i].ScaleY = scaleY;

            SolidColorBrush brush = next <= 0.04f
                ? LevelIdleBrush
                : next >= 0.78f
                    ? LevelHighBrush
                    : LevelActiveBrush;
            if (!ReferenceEquals(_levelBars[i].Background, brush))
            {
                _levelBars[i].Background = brush;
            }
        }
    }

    public void ResetAudioLevels()
    {
        for (int i = 0; i < _levelBarScales.Length; i++)
        {
            _smoothedBarLevels[i] = 0f;
            _levelBarScales[i].ScaleY = IdleLevelBarScale;
            if (!ReferenceEquals(_levelBars[i].Background, LevelIdleBrush))
            {
                _levelBars[i].Background = LevelIdleBrush;
            }
        }
    }

    internal void CloseForDisposal()
    {
        _allowClose = true;
        CancelWindowDrag();
        ResetAudioLevels();
        Close();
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
            _callbacks.AlignBarAfterLayout(new PixelRect(currentRect.X, currentRect.Y, targetWidth, targetHeight));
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
        ResetAudioLevels();
        SourceInitialized -= OnSourceInitialized;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);

        if (_closedExternally)
        {
            _callbacks.HandleBarClosedExternally(this);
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

    private void OnSourceInitialized(object? sender, EventArgs e) => EnsureNoActivateHandle();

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

    private void OnSelectM4aClick(object sender, RoutedEventArgs e) => _callbacks.RequestSwitchFormat(RecordingFormat.M4a);

    private void OnSelectWavClick(object sender, RoutedEventArgs e) => _callbacks.RequestSwitchFormat(RecordingFormat.Wav);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
