using System.Windows.Threading;
using Microsoft.Win32;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Scrolling;

/// <summary>
/// 协调滚动长截图全生命周期：
/// - 挂起外部悬浮组件并 DwmFlush() 后抓取首帧，驱动纯 Core ScrollStitchSession；
/// - 托管镂空穿透框窗与非激活控制/预览面板；
/// - 支持手动滚动实时串行拼接 + 一键自动滚动（SendInput）与三类安全刹车（移鼠 > 阈值 / 触底 / 达上限）；
/// - 保证每帧 ICapturedFrame 在拷贝后于 finally 立即释放，退出或异常时彻底销毁窗口且 LiveDIBs=0。
/// </summary>
public sealed partial class ScrollingCaptureCoordinator : IDisposable
{
    private readonly IMonitorService _monitorService;
    private readonly IScreenCaptureService _captureService;
    private readonly IScrollInputService _scrollInputService;
    private readonly Dispatcher _dispatcher;
    private readonly ScrollingCaptureOptions _options;
    private readonly Action _flushDwmAction;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly DispatcherTimer _pollTimer;

    private ScrollStitchSession? _stitchSession;
    private ScrollRegionFrameWindow? _frameWindow;
    private ScrollControlPanelWindow? _controlPanelWindow;
    private PixelRect _selectionRect = PixelRect.Empty;
    private MonitorInfo? _ownerMonitor;
    private ScrollPanelPlacementResult? _lastPanelPlacement;
    private bool _hasUserDraggedPanel;
    private PixelRect _userDraggedPanelBounds = PixelRect.Empty;
    private bool _isPanelOverlappingSelection;
    private bool _isAligningPanel;
    private int _overlapWarningMinPhysicalHeight;
    private string? _overlapWarningTriggerHint;

    private ScrollingCaptureState _state = ScrollingCaptureState.Idle;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _autoScrollCts;
    private (int X, int Y) _expectedAutoCursor;
    private bool _hasExpectedAutoCursor;
    private bool _isStepInFlight;
    private long _stepSequence;
    private long _activeStepId;
    private int _consecutiveCaptureFailures;
    private bool _captureFailureNotified;
    private bool _beforeCaptureNotified;
    private int _lastPreviewAcceptedFrames = -1;
    private int _lastPreviewTotalHeight = -1;
    private ThumbnailData? _lastPreviewThumbnail;
    private AutoScrollSpeedPreset _speedPreset;
    private TimeSpan _activeAutoScrollStepInterval;
    private TimeSpan _activeAutoScrollPostWheelWait;
    private int _activeAutoScrollWheelDelta;
    private ScrollStitchFrameStatus? _activeSkipNoticeStatus;
    private string _capturedSourceWindowTitle = string.Empty;
    private string _capturedSourceProcessName = string.Empty;
    private int _disposed;

    public ScrollingCaptureCoordinator(
        IMonitorService monitorService,
        IScreenCaptureService captureService,
        IScrollInputService scrollInputService,
        ScrollingCaptureOptions? options = null,
        Dispatcher? dispatcher = null,
        Action? flushDwmAction = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        ScrollingPreferences? initialPreferences = null)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        ArgumentNullException.ThrowIfNull(captureService);
        ArgumentNullException.ThrowIfNull(scrollInputService);

        _monitorService = monitorService;
        _captureService = captureService;
        _scrollInputService = scrollInputService;
        _options = options ?? ScrollingCaptureOptions.Default;
        _options.Validate();

        _speedPreset = (initialPreferences ?? new ScrollingPreferences()).Normalize().SpeedPreset;
        if (initialPreferences is not null || !_options.HasCustomAutoScrollTiming)
        {
            AutoScrollSpeedProfile profile = AutoScrollSpeedProfiles.Resolve(_speedPreset);
            _activeAutoScrollStepInterval = profile.StepInterval;
            _activeAutoScrollPostWheelWait = profile.PostWheelWait;
            _activeAutoScrollWheelDelta = profile.WheelDelta;
        }
        else
        {
            _activeAutoScrollStepInterval = _options.AutoScrollStepInterval;
            _activeAutoScrollPostWheelWait = _options.AutoScrollPostWheelWait;
            _activeAutoScrollWheelDelta = _options.AutoScrollWheelDelta;
        }

        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _flushDwmAction = flushDwmAction ?? Win32WindowHelper.FlushDwmComposition;
        _delayAsync = delayAsync ?? DefaultDelayAsync;

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = _options.ManualPollInterval
        };
        _pollTimer.Tick += OnPollTimerTick;

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public event Action? BeforeScrollingCapture;

    public event Action? ScrollingSessionEnded;

    public event Action<ScrollingCaptureCompletedInfo>? ScrollingCompleted;

    public event Action? SessionCancelled;

    public event Action<Exception>? OperationFailed;

    public event Action<ScrollingPreferences>? PreferencesChanged;

    /// <summary>外部会话互斥守卫（返回 false 时阻止启动滚动长截图）。</summary>
    public Func<bool>? CanStartSessionGuard { get; set; }

    public bool IsSessionActive => _stitchSession is not null;

    public ScrollingCaptureState State => _state;

    public bool IsAutoScrolling => _state == ScrollingCaptureState.AutoScrolling;

    public PixelRect SelectionRect => _selectionRect;

    public int TotalWidth => _stitchSession?.TotalWidth ?? 0;

    public int TotalHeight => _stitchSession?.TotalHeight ?? 0;

    public int AcceptedFramesCount => _stitchSession?.AcceptedFramesCount ?? 0;

    public bool IsBottomReached => _stitchSession?.IsBottomReached ?? false;

    public bool IsLimitReached => _stitchSession?.IsLimitReached ?? false;

    public AutoScrollSpeedPreset SpeedPreset => _speedPreset;

    internal ScrollRegionFrameWindow? FrameWindow => _frameWindow;

    internal ScrollControlPanelWindow? ControlPanelWindow => _controlPanelWindow;

    internal ScrollPanelPlacementResult? LastPanelPlacement => _lastPanelPlacement;

    internal bool IsPollingActive => _pollTimer.IsEnabled;

    internal TimeSpan CurrentPollInterval => _pollTimer.Interval;

    internal TimeSpan ActiveAutoScrollStepInterval => _activeAutoScrollStepInterval;

    internal TimeSpan ActiveAutoScrollPostWheelWait => _activeAutoScrollPostWheelWait;

    internal int ActiveAutoScrollWheelDelta => _activeAutoScrollWheelDelta;

    internal ScrollStitchFrameStatus? ActiveSkipNoticeStatus => _activeSkipNoticeStatus;

    internal int ConsecutiveCaptureFailures => _consecutiveCaptureFailures;

    internal bool IsCaptureOverlapWarningActive =>
        _isPanelOverlappingSelection && _controlPanelWindow is { IsExcludedFromCapture: false };

    internal Func<ScrollStitchSession, ScrollStitchResult>? CompleteSessionOverrideForTesting { get; set; }

    internal Func<nint, bool>? TryExcludeFromCaptureOverrideForTesting { get; set; }

    internal string? BaseStatusHintOverrideForTesting { get; set; }

    internal Func<nint>? ForegroundWindowHandleProviderForTesting { get; set; }

    internal Func<nint, bool>? IsCurrentProcessWindowForTesting { get; set; }

    internal Func<nint, string?>? WindowTitleResolverForTesting { get; set; }

    internal Func<nint, string?>? WindowProcessNameResolverForTesting { get; set; }

    internal string CapturedSourceWindowTitle => _capturedSourceWindowTitle;

    internal string CapturedSourceProcessName => _capturedSourceProcessName;

    public bool StartSession(
        PixelRect selectionRect,
        string? fallbackSourceWindowTitle = null,
        string? fallbackSourceProcessName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (IsSessionActive || selectionRect.IsEmpty)
        {
            return false;
        }

        if (CanStartSessionGuard is not null && !CanStartSessionGuard())
        {
            return false;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            return false;
        }

        CaptureSourceWindowContextOnce(fallbackSourceWindowTitle, fallbackSourceProcessName);

        _beforeCaptureNotified = true;
        BeforeScrollingCapture?.Invoke();

        try
        {
            // 等待 DWM 完成合成，确保冻结覆盖层与悬浮队列胶囊已彻底退场后再抓首帧。
            _flushDwmAction();

            ScrollStitchSession session = new(_options.StitchOptions);
            CapturedImage firstImage = CaptureSelectionAsImage(selectionRect);
            _ = session.AppendFrame(firstImage);

            MonitorInfo ownerMonitor = ScrollOverlayPlacementMath.ResolveOwnerMonitor(selectionRect, monitors);

            _stitchSession = session;
            _selectionRect = selectionRect;
            _ownerMonitor = ownerMonitor;
            _hasUserDraggedPanel = false;
            _userDraggedPanelBounds = PixelRect.Empty;
            _isPanelOverlappingSelection = false;
            _overlapWarningMinPhysicalHeight = 0;
            _overlapWarningTriggerHint = null;
            _consecutiveCaptureFailures = 0;
            _captureFailureNotified = false;
            _hasExpectedAutoCursor = false;
            _activeSkipNoticeStatus = null;
            _sessionCts = new CancellationTokenSource();
            _state = session.IsLimitReached ? ScrollingCaptureState.LimitReached : ScrollingCaptureState.ManualReady;

            RefreshPreviewThumbnailIfChanged(force: true);

            ScrollRegionFrameWindow frameWindow = new(
                selectionRect,
                ownerMonitor,
                _options.FrameBorderPhysicalPixels,
                TryExcludeFromCaptureOverrideForTesting);
            frameWindow.UpdateStateVisual(_state);
            _frameWindow = frameWindow;
            frameWindow.PresentNonActivating();

            ScrollControlPanelWindow panelWindow = new(this, TryExcludeFromCaptureOverrideForTesting);
            _controlPanelWindow = panelWindow;
            panelWindow.UpdateSnapshot(BuildStatusSnapshot());
            PixelRect panelBounds = ComputeControlPanelBounds(panelWindow, monitors, ownerMonitor);
            panelWindow.PresentNoActivate(panelBounds);
            if (IsCaptureOverlapWarningActive)
            {
                panelWindow.UpdateSnapshot(BuildStatusSnapshot());
            }

            if (!session.IsLimitReached)
            {
                _pollTimer.Interval = _options.ManualPollInterval;
                _pollTimer.Start();
            }

            return true;
        }
        catch
        {
            CleanupSessionInternal(notifyEnded: true);
            throw;
        }
    }

    public bool CompleteAndExport(ScrollingCaptureExportKind exportKind)
    {
        if (!IsSessionActive || _stitchSession is null)
        {
            return false;
        }

        PixelRect selection = _selectionRect;
        ScrollStitchSession session = _stitchSession;
        string sourceWindowTitle = _capturedSourceWindowTitle;
        string sourceProcessName = _capturedSourceProcessName;

        try
        {
            ScrollStitchResult result;
            try
            {
                result = CompleteSessionOverrideForTesting is not null
                    ? CompleteSessionOverrideForTesting(session)
                    : session.Complete();
            }
            finally
            {
                CleanupSessionInternal(notifyEnded: false);
            }

            ScrollingCompleted?.Invoke(new ScrollingCaptureCompletedInfo(
                selection,
                exportKind,
                result,
                sourceWindowTitle,
                sourceProcessName));
            return true;
        }
        finally
        {
            NotifySessionEndedIfNeeded();
        }
    }

    internal void NotifyUiOperationFailed(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        OperationFailed?.Invoke(exception);
    }

    internal void HandleControlPanelClosedExternally(ScrollControlPanelWindow closedPanel)
    {
        if (ReferenceEquals(_controlPanelWindow, closedPanel))
        {
            _controlPanelWindow = null;
        }

        if (IsSessionActive)
        {
            CancelSession();
        }
    }

    public void CancelSession()
    {
        if (!IsSessionActive)
        {
            return;
        }

        CleanupSessionInternal(notifyEnded: false);
        try
        {
            SessionCancelled?.Invoke();
        }
        finally
        {
            NotifySessionEndedIfNeeded();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _pollTimer.Stop();
        _pollTimer.Tick -= OnPollTimerTick;

        CleanupSessionInternal(notifyEnded: true);
    }

    private void CleanupSessionInternal(bool notifyEnded)
    {
        _pollTimer.Stop();
        CancelAndDisposeAutoScrollCts();

        CancellationTokenSource? sessionCts = _sessionCts;
        _sessionCts = null;
        if (sessionCts is not null)
        {
            try
            {
                sessionCts.Cancel();
            }
            catch
            {
                // 忽略已释放取消令牌异常。
            }

            sessionCts.Dispose();
        }

        _stitchSession = null;
        _selectionRect = PixelRect.Empty;
        _ownerMonitor = null;
        _lastPanelPlacement = null;
        _hasUserDraggedPanel = false;
        _userDraggedPanelBounds = PixelRect.Empty;
        _isPanelOverlappingSelection = false;
        _isAligningPanel = false;
        _overlapWarningMinPhysicalHeight = 0;
        _overlapWarningTriggerHint = null;
        _consecutiveCaptureFailures = 0;
        _captureFailureNotified = false;
        _hasExpectedAutoCursor = false;
        _activeSkipNoticeStatus = null;
        _isStepInFlight = false;
        _state = ScrollingCaptureState.Idle;
        _lastPreviewAcceptedFrames = -1;
        _lastPreviewTotalHeight = -1;
        _lastPreviewThumbnail = null;
        _capturedSourceWindowTitle = string.Empty;
        _capturedSourceProcessName = string.Empty;

        CloseWindowSafe(ref _controlPanelWindow);
        CloseWindowSafe(ref _frameWindow);

        if (notifyEnded)
        {
            NotifySessionEndedIfNeeded();
        }
    }

    private void CaptureSourceWindowContextOnce(string? fallbackTitle, string? fallbackProcessName)
    {
        nint foregroundHwnd = ForegroundWindowHandleProviderForTesting is not null
            ? ForegroundWindowHandleProviderForTesting()
            : Win32WindowHelper.GetForegroundWindowHandle();

        bool isSelfProcessWindow = IsCurrentProcessWindowForTesting is not null
            ? IsCurrentProcessWindowForTesting(foregroundHwnd)
            : (ForegroundWindowHandleProviderForTesting is null &&
               Win32WindowHelper.IsWindowOwnedByCurrentProcess(foregroundHwnd));

        if (foregroundHwnd == nint.Zero || isSelfProcessWindow)
        {
            _capturedSourceWindowTitle = HistoryPrivacyFilter.SanitizeWindowTitle(fallbackTitle);
            _capturedSourceProcessName = HistoryPreferences.NormalizeProcessFileName(fallbackProcessName);
            return;
        }

        string? rawTitle;
        if (WindowTitleResolverForTesting is not null)
        {
            rawTitle = WindowTitleResolverForTesting(foregroundHwnd);
        }
        else
        {
            rawTitle = Win32WindowHelper.TryGetWindowTitle(foregroundHwnd, out string title)
                ? title
                : string.Empty;
        }

        string? rawProcessName = WindowProcessNameResolverForTesting is not null
            ? WindowProcessNameResolverForTesting(foregroundHwnd)
            : Win32WindowHelper.TryGetWindowProcessName(foregroundHwnd);

        string sanitizedTitle = HistoryPrivacyFilter.SanitizeWindowTitle(rawTitle);
        string normalizedProcess = HistoryPreferences.NormalizeProcessFileName(rawProcessName);

        // 将 (标题, 进程名) 视为同一窗口的原子二元组，严禁跨窗口拆拼导致高权限窗口隐私拦截被击穿。
        if (string.IsNullOrEmpty(sanitizedTitle) && string.IsNullOrEmpty(normalizedProcess))
        {
            _capturedSourceWindowTitle = HistoryPrivacyFilter.SanitizeWindowTitle(fallbackTitle);
            _capturedSourceProcessName = HistoryPreferences.NormalizeProcessFileName(fallbackProcessName);
            return;
        }

        _capturedSourceWindowTitle = sanitizedTitle;
        _capturedSourceProcessName = normalizedProcess;
    }
}
