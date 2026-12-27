using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 录屏完成交付悬浮胶囊（按需懒创建、关闭即彻底销毁）：
/// - 停靠目标显示器工作区右下角，带 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW 不抢焦点；
/// - 支持鼠标按住文件胶囊区直接拖放 .mp4 / .gif 文件到微信/飞书/网页/桌面；
/// - 仅当存在已启用且满足 CanRunOnRecording()（支持录屏且不依赖 OCR）的动作时显示「运行管道」按钮；
/// - 默认 10 秒自动倒计时关闭，鼠标悬停暂停、移出恢复。
/// </summary>
public sealed partial class RecordingCompletionToastWindow : Window
{
    public const int DefaultAutoCloseSeconds = 10;
    public const int MinFeedbackCountdownSeconds = 4;

    private static readonly SolidColorBrush Mp4BadgeBrush = CreateFrozenBrush(Color.FromRgb(59, 110, 240));
    private static readonly SolidColorBrush GifBadgeBrush = CreateFrozenBrush(Color.FromRgb(15, 118, 110));
    private static readonly SolidColorBrush M4aBadgeBrush = CreateFrozenBrush(Color.FromRgb(14, 116, 144));
    private static readonly SolidColorBrush WavBadgeBrush = CreateFrozenBrush(Color.FromRgb(67, 56, 202));

    private readonly RecordingCompletedInfo _completedInfo;
    private readonly Func<string, bool> _copyFileAction;
    private readonly Action<string> _openLocationAction;
    private readonly Func<string, bool>? _copyPathAction;
    private readonly Action<CustomActionConfig, RecordingCompletedInfo>? _runPipelineAction;
    private readonly IReadOnlyList<CustomActionConfig> _compatibleActions;
    private readonly DispatcherTimer _autoCloseTimer;

    private nint _hwnd;
    private HwndSource? _hwndSource;
    private ContextMenu? _pipelineMenu;
    private bool _noActivateStyleApplied;
    private bool _isHoverPaused;
    private bool _isMenuOpen;
    private bool _isDragArmed;
    private bool _isDraggingFile;
    private Point _dragStartPoint;
    private int _remainingSeconds;
    private int _isClosedFlag;

    public RecordingCompletionToastWindow(
        RecordingCompletedInfo completedInfo,
        Func<string, bool> copyFileAction,
        Action<string> openLocationAction,
        IReadOnlyList<CustomActionConfig>? compatiblePipelineActions = null,
        Action<CustomActionConfig, RecordingCompletedInfo>? runPipelineAction = null,
        int autoCloseSeconds = DefaultAutoCloseSeconds,
        Func<string, bool>? copyPathAction = null)
    {
        ArgumentNullException.ThrowIfNull(completedInfo);
        ArgumentNullException.ThrowIfNull(copyFileAction);
        ArgumentNullException.ThrowIfNull(openLocationAction);

        _completedInfo = completedInfo;
        _copyFileAction = copyFileAction;
        _openLocationAction = openLocationAction;
        _copyPathAction = copyPathAction;
        _runPipelineAction = runPipelineAction;
        _compatibleActions = FilterCompatibleRecordingActions(compatiblePipelineActions);
        _remainingSeconds = Math.Max(1, autoCloseSeconds);

        InitializeComponent();
        BindInitialContent();

        _autoCloseTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _autoCloseTimer.Tick += OnAutoCloseTick;

        SourceInitialized += OnSourceInitialized;
        MouseEnter += OnToastMouseEnter;
        MouseLeave += OnToastMouseLeave;
    }

    public string OutputFilePath => _completedInfo.OutputFilePath;

    internal nint WindowHandle => _hwnd;

    internal bool IsClosed => Volatile.Read(ref _isClosedFlag) != 0;

    internal bool HasNoActivateToolWindowStyle => Win32WindowHelper.HasNoActivateToolWindowStyle(_hwnd);

    internal bool IsAutoCloseTimerEnabled => _autoCloseTimer.IsEnabled;

    internal int RemainingSeconds => _remainingSeconds;

    internal bool IsRunPipelineButtonVisible => RunPipelineButton.Visibility == Visibility.Visible;

    internal IReadOnlyList<CustomActionConfig> CompatiblePipelineActions => _compatibleActions;

    internal string DisplayedFormatBadge => FormatBadgeText.Text;

    internal string DisplayedTitle => HeaderTitleText.Text;

    internal string DisplayedMetrics => MetricsSummaryText.Text;

    internal string DisplayedStatus => StatusMessageText.Text;

    internal Button CopyFileButtonControl => CopyFileButton;

    internal Button CopyPathButtonControl => CopyPathButton;

    internal Button OpenLocationButtonControl => OpenLocationButton;

    internal Button RunPipelineButtonControl => RunPipelineButton;

    internal Button CloseButtonControl => CloseButton;

    internal Func<string, DragDropEffects>? DoDragDropOverrideForTesting { get; set; }

    internal Func<bool>? IsMouseOverOverrideForTesting { get; set; }

    internal bool IsDragArmedForTesting => _isDragArmed;

    internal bool IsHoverPausedForTesting => _isHoverPaused;

    internal void SimulateHoverEnterForTesting()
    {
        _isHoverPaused = true;
        _autoCloseTimer.Stop();
    }

    internal void SimulateHoverLeaveForTesting()
    {
        _isDragArmed = false;
        _isHoverPaused = false;
        ResumeAutoCloseTimerIfEligible();
    }

    internal void SimulateDragArmForTesting(Point startPoint)
    {
        _dragStartPoint = startPoint;
        _isDragArmed = true;
    }

    internal void SimulateDragAreaMoveForTesting(Point currentPoint, bool isLeftButtonPressed)
    {
        HandleDragAreaMoveCore(currentPoint, isLeftButtonPressed);
    }

    public (double LogicalWidth, double LogicalHeight) MeasureDesiredLogicalSize()
    {
        ToastRootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = ToastRootBorder.DesiredSize.Width > 0 ? ToastRootBorder.DesiredSize.Width : 354.0;
        double height = ToastRootBorder.DesiredSize.Height > 0 ? ToastRootBorder.DesiredSize.Height : 140.0;
        return (width, height);
    }

    public void PresentNoActivate(PixelRect physicalBounds, Func<PixelRect, PixelRect>? alignActualBounds = null)
    {
        if (IsClosed)
        {
            return;
        }

        EnsureNoActivateHandle();
        _ = Win32WindowHelper.PositionWindowHidden(_hwnd, physicalBounds);
        Show();
        _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, physicalBounds.X, physicalBounds.Y, showWindow: true);

        if (alignActualBounds is not null && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actual))
        {
            PixelRect aligned = alignActualBounds(actual);
            if (aligned.X != actual.X || aligned.Y != actual.Y)
            {
                _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, aligned.X, aligned.Y);
            }
        }

        if (!_isHoverPaused && !_isMenuOpen && !_isDraggingFile)
        {
            _autoCloseTimer.Start();
        }
    }

    public void CloseToast()
    {
        if (Interlocked.Exchange(ref _isClosedFlag, 1) == 0)
        {
            _autoCloseTimer.Stop();
            ClosePipelineMenu();
            Close();
        }
    }

    internal void SimulateAutoCloseTickForTesting() => OnAutoCloseTick(_autoCloseTimer, EventArgs.Empty);

    internal DragDropEffects TriggerFileDragDropForTesting() => ExecuteFileDragDrop();

    internal static string FormatDurationAndSize(long elapsedMs, long fileSizeBytes)
    {
        double totalSeconds = Math.Max(0.0, elapsedMs / 1000.0);
        string durationText = totalSeconds >= 60.0
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)(totalSeconds / 60)}m {(int)(totalSeconds % 60):00}s")
            : string.Create(CultureInfo.InvariantCulture, $"{totalSeconds:0.0}s");
        return $"{durationText} · {FormatFileSize(fileSizeBytes)}";
    }

    internal static string FormatAudioDurationAndSize(long elapsedMs, long fileSizeBytes)
    {
        long totalSeconds = Math.Max(0L, elapsedMs / 1000L);
        long minutes = totalSeconds / 60L;
        long seconds = totalSeconds % 60L;
        string durationText = string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{seconds:00}");
        return $"{durationText} · {FormatFileSize(fileSizeBytes)}";
    }

    internal static string FormatFileSize(long bytes)
    {
        long safe = Math.Max(0L, bytes);
        if (safe < 1024L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{safe} B");
        }

        if (safe < 1024L * 1024L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{safe / 1024.0:0.#} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{safe / (1024.0 * 1024.0):0.00} MB");
    }

    protected override void OnClosed(EventArgs e)
    {
        _ = Interlocked.Exchange(ref _isClosedFlag, 1);
        _autoCloseTimer.Stop();
        _autoCloseTimer.Tick -= OnAutoCloseTick;
        SourceInitialized -= OnSourceInitialized;
        MouseEnter -= OnToastMouseEnter;
        MouseLeave -= OnToastMouseLeave;
        ClosePipelineMenu();

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);
    }

    private void BindInitialContent()
    {
        bool isAudioOnly = _completedInfo.Format.IsAudioOnly();
        (string badgeText, SolidColorBrush badgeBrush) = _completedInfo.Format switch
        {
            RecordingFormat.Gif => ("GIF", GifBadgeBrush),
            RecordingFormat.M4a => ("M4A", M4aBadgeBrush),
            RecordingFormat.Wav => ("WAV", WavBadgeBrush),
            _ => ("MP4", Mp4BadgeBrush)
        };

        FormatBadgeText.Text = badgeText;
        FormatBadgeBorder.Background = badgeBrush;
        string titleText = isAudioOnly ? "系统内录已完成" : "录屏已完成";
        HeaderTitleText.Text = titleText;
        Title = titleText;

        MetricsSummaryText.Text = isAudioOnly
            ? FormatAudioDurationAndSize(_completedInfo.ElapsedMs, _completedInfo.FileSizeBytes)
            : FormatDurationAndSize(_completedInfo.ElapsedMs, _completedInfo.FileSizeBytes);
        FileNameText.Text = Path.GetFileName(_completedInfo.OutputFilePath);
        StatusMessageText.Text = _completedInfo.CopiedToClipboard
            ? "已复制到剪贴板，按 Ctrl+V 粘贴 · 可直接拖拽发送"
            : isAudioOnly
                ? "系统内录已保存（剪贴板被占用，可点下方复制）"
                : "录屏已保存（剪贴板被占用，可点下方复制）";
        if (isAudioOnly)
        {
            DragFileArea.ToolTip = "按住拖动即可将系统内录音频文件拖入网页、微信/飞书或桌面";
            OpenLocationButton.ToolTip = "在资源管理器中选中此系统内录音频文件";
            CopyPathButton.ToolTip = "复制音频文件完整绝对路径，可直接粘贴给 AI 或终端";
        }

        CopyPathButton.IsEnabled = _copyPathAction is not null;
        UpdateCountdownLabel();

        if (_compatibleActions.Count > 0 && _runPipelineAction is not null)
        {
            RunPipelineButton.Visibility = Visibility.Visible;
            RunPipelineButton.ToolTip = _compatibleActions.Count == 1
                ? $"运行管道：{_compatibleActions[0].Name}"
                : $"运行兼容录屏管道（{_compatibleActions.Count} 个动作）";
        }
        else
        {
            RunPipelineButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OnDragAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
        _isDragArmed = true;
    }

    private void OnDragAreaMouseMove(object sender, MouseEventArgs e)
    {
        HandleDragAreaMoveCore(e.GetPosition(this), e.LeftButton == MouseButtonState.Pressed);
    }

    private void HandleDragAreaMoveCore(Point current, bool isLeftButtonPressed)
    {
        if (!isLeftButtonPressed)
        {
            _isDragArmed = false;
            return;
        }

        if (!_isDragArmed || _isDraggingFile)
        {
            return;
        }

        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _isDragArmed = false;
        _ = ExecuteFileDragDrop();
    }

    private void OnDragAreaMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isDragArmed = false;
    }

    private DragDropEffects ExecuteFileDragDrop()
    {
        if (string.IsNullOrWhiteSpace(OutputFilePath) || !File.Exists(OutputFilePath))
        {
            StatusMessageText.Text = "文件不存在或已被移动，无法拖拽。";
            return DragDropEffects.None;
        }

        _isDraggingFile = true;
        _autoCloseTimer.Stop();
        try
        {
            if (DoDragDropOverrideForTesting is not null)
            {
                return DoDragDropOverrideForTesting(OutputFilePath);
            }

            DataObject dataObject = new(DataFormats.FileDrop, new[] { OutputFilePath });
            return DragDrop.DoDragDrop(this, dataObject, DragDropEffects.Copy);
        }
        catch (Exception)
        {
            StatusMessageText.Text = "拖拽发送中断（目标拒绝或权限受限），可点下方「复制文件」粘贴。";
            return DragDropEffects.None;
        }
        finally
        {
            _isDraggingFile = false;
            _isDragArmed = false;
            // OLE 模态拖放循环在窗外松手时可能吞掉 MouseLeave，必须按当前真实悬停态复位再恢复倒计时。
            _isHoverPaused = IsMouseOverOverrideForTesting?.Invoke() ?? IsMouseOver;
            ResumeAutoCloseTimerIfEligible();
        }
    }

    private void OnCopyFileClick(object sender, RoutedEventArgs e)
    {
        bool copied = _copyFileAction(OutputFilePath);
        StatusMessageText.Text = copied
            ? "已重新复制到剪贴板，按 Ctrl+V 粘贴"
            : "剪贴板当前被占用，请稍后重试";
    }

    private void OnCopyPathClick(object sender, RoutedEventArgs e)
    {
        if (_copyPathAction is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(OutputFilePath))
        {
            StatusMessageText.Text = "复制路径失败：录屏文件路径为空";
            RefreshCountdownAtLeast(MinFeedbackCountdownSeconds);
            return;
        }

        bool copied = false;
        string? errorDetail = null;
        try
        {
            copied = _copyPathAction(OutputFilePath);
        }
        catch (Exception ex)
        {
            errorDetail = ex.Message;
        }

        StatusMessageText.Text = copied
            ? "已复制文件路径，按 Ctrl+V 粘贴"
            : string.IsNullOrWhiteSpace(errorDetail)
                ? "复制路径失败：剪贴板当前被占用，请稍后重试"
                : $"复制路径失败：{errorDetail}";
        RefreshCountdownAtLeast(MinFeedbackCountdownSeconds);
    }

    private void RefreshCountdownAtLeast(int minSeconds)
    {
        if (_remainingSeconds < minSeconds)
        {
            _remainingSeconds = minSeconds;
            UpdateCountdownLabel();
        }
    }

    private void OnOpenLocationClick(object sender, RoutedEventArgs e)
    {
        _openLocationAction(OutputFilePath);
    }

    private void OnRunPipelineClick(object sender, RoutedEventArgs e)
    {
        if (_runPipelineAction is null || _compatibleActions.Count == 0)
        {
            return;
        }

        if (_compatibleActions.Count == 1)
        {
            _runPipelineAction(_compatibleActions[0], _completedInfo);
            StatusMessageText.Text = $"已触发管道「{_compatibleActions[0].Name}」";
            return;
        }

        OpenPipelineContextMenu();
    }

    private void OpenPipelineContextMenu()
    {
        ClosePipelineMenu();

        ContextMenu menu = new()
        {
            Style = (Style)FindResource("ToastDarkContextMenuStyle"),
            PlacementTarget = RunPipelineButton,
            Placement = PlacementMode.Top
        };

        Style itemStyle = (Style)FindResource("ToastDarkMenuItemStyle");
        for (int i = 0; i < _compatibleActions.Count; i++)
        {
            CustomActionConfig action = _compatibleActions[i];
            MenuItem item = new()
            {
                Header = string.IsNullOrWhiteSpace(action.Name) ? action.Executable : action.Name,
                Style = itemStyle
            };
            item.Click += (_, _) =>
            {
                _runPipelineAction?.Invoke(action, _completedInfo);
                StatusMessageText.Text = $"已触发管道「{action.Name}」";
            };
            _ = menu.Items.Add(item);
        }

        menu.Closed += OnPipelineMenuClosed;
        _pipelineMenu = menu;
        _isMenuOpen = true;
        _autoCloseTimer.Stop();
        menu.IsOpen = true;
    }

    private void OnPipelineMenuClosed(object sender, RoutedEventArgs e)
    {
        _isMenuOpen = false;
        ResumeAutoCloseTimerIfEligible();
    }

    private void ClosePipelineMenu()
    {
        if (_pipelineMenu is null)
        {
            return;
        }

        _pipelineMenu.Closed -= OnPipelineMenuClosed;
        _pipelineMenu.IsOpen = false;
        _pipelineMenu = null;
        _isMenuOpen = false;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseToast();

    private void OnToastMouseEnter(object sender, MouseEventArgs e)
    {
        _isHoverPaused = true;
        _autoCloseTimer.Stop();
    }

    private void OnToastMouseLeave(object sender, MouseEventArgs e)
    {
        _isDragArmed = false;
        _isHoverPaused = false;
        ResumeAutoCloseTimerIfEligible();
    }

    private void OnAutoCloseTick(object? sender, EventArgs e)
    {
        if (IsClosed || _isHoverPaused || _isMenuOpen || _isDraggingFile)
        {
            return;
        }

        _remainingSeconds--;
        if (_remainingSeconds <= 0)
        {
            _remainingSeconds = 0;
            UpdateCountdownLabel();
            CloseToast();
            return;
        }

        UpdateCountdownLabel();
    }

    private void ResumeAutoCloseTimerIfEligible()
    {
        if (!IsClosed && !_isHoverPaused && !_isMenuOpen && !_isDraggingFile && _remainingSeconds > 0)
        {
            _autoCloseTimer.Start();
        }
    }

    private void UpdateCountdownLabel()
    {
        CountdownText.Text = string.Create(CultureInfo.InvariantCulture, $"{_remainingSeconds}s");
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

    private static List<CustomActionConfig> FilterCompatibleRecordingActions(
        IReadOnlyList<CustomActionConfig>? actions)
    {
        if (actions is null || actions.Count == 0)
        {
            return [];
        }

        List<CustomActionConfig> matched = [];
        for (int i = 0; i < actions.Count; i++)
        {
            CustomActionConfig? action = actions[i];
            if (action is not null && action.Enabled && action.CanRunOnRecording())
            {
                matched.Add(action);
            }
        }

        return matched;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
