using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Mcp;

/// <summary>
/// MCP request_user_capture 按需懒创建置顶二段确认胶囊：
/// - 附带 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST 与 WM_MOUSEACTIVATE => MA_NOACTIVATE，绝不抢占前台焦点；
/// - 绝不直接冻结桌面，仅在用户主动点击「开始框选截屏」后才交由主协调器进入截屏；
/// - 操作结束、超时或客户端取消后立即关闭销毁，零常驻窗口。
/// </summary>
public sealed partial class McpCaptureRequestWindow : Window
{
    private const string DefaultReasonFallback = "外部 AI 助手请求您手动框选一张截图（点击确认后才会开始框选）";

    private readonly TaskCompletionSource<McpCapturePromptDecision> _decisionTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _countdownTimer;

    private int _remainingSeconds;
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _noActivateStyleApplied;
    private int _isClosedFlag;

    public McpCaptureRequestWindow(McpCapturePromptRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        InitializeComponent();

        string safeClient = McpCaptureGuard.SanitizeClientName(request.ClientName);
        string safeReason = McpCaptureGuard.SanitizeReason(request.Reason);

        ClientHeaderText.Text = $"{safeClient} 请求截屏";
        ReasonBodyText.Text = string.IsNullOrEmpty(safeReason) ? DefaultReasonFallback : safeReason;
        _remainingSeconds = Math.Max(1, request.TimeoutSeconds);
        UpdateCountdownLabel();

        _countdownTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _countdownTimer.Tick += OnCountdownTick;
        SourceInitialized += OnSourceInitialized;
    }

    public Task<McpCapturePromptDecision> DecisionTask => _decisionTcs.Task;

    internal bool IsClosed => Volatile.Read(ref _isClosedFlag) != 0;

    internal nint WindowHandle => _hwnd;

    internal string DisplayedClientHeader => ClientHeaderText.Text;

    internal string DisplayedReason => ReasonBodyText.Text;

    internal string DisplayedCountdown => CountdownText.Text;

    public (double LogicalWidth, double LogicalHeight) MeasureDesiredLogicalSize()
    {
        CapsuleRootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = CapsuleRootBorder.DesiredSize.Width > 0 ? CapsuleRootBorder.DesiredSize.Width : 364.0;
        double height = CapsuleRootBorder.DesiredSize.Height > 0 ? CapsuleRootBorder.DesiredSize.Height : 124.0;
        return (width, height);
    }

    public void PresentNoActivate(
        PixelRect physicalBounds,
        Func<PixelRect, PixelRect>? alignActualBounds = null)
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

        _countdownTimer.Start();
    }

    public void CloseWithDecision(McpCapturePromptDecision decision)
    {
        _ = _decisionTcs.TrySetResult(decision);
        if (Interlocked.Exchange(ref _isClosedFlag, 1) == 0)
        {
            _countdownTimer.Stop();
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _ = Interlocked.Exchange(ref _isClosedFlag, 1);
        _countdownTimer.Stop();
        _countdownTimer.Tick -= OnCountdownTick;
        SourceInitialized -= OnSourceInitialized;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        _ = _decisionTcs.TrySetResult(McpCapturePromptDecision.Declined);
        base.OnClosed(e);
    }

    private void OnAcceptClick(object sender, RoutedEventArgs e) => CloseWithDecision(McpCapturePromptDecision.Accepted);

    private void OnDeclineClick(object sender, RoutedEventArgs e) => CloseWithDecision(McpCapturePromptDecision.Declined);

    private void OnSilenceClick(object sender, RoutedEventArgs e) => CloseWithDecision(McpCapturePromptDecision.SilencedFiveMinutes);

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (IsClosed)
        {
            _countdownTimer.Stop();
            return;
        }

        _remainingSeconds--;
        if (_remainingSeconds <= 0)
        {
            _remainingSeconds = 0;
            UpdateCountdownLabel();
            CloseWithDecision(McpCapturePromptDecision.TimedOut);
            return;
        }

        UpdateCountdownLabel();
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
}
