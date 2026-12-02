using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;

namespace ScreenshotApp.App.Windows.Scrolling;

public sealed partial class ScrollingCaptureCoordinator
{
    public void CycleAutoScrollSpeedPreset()
    {
        AutoScrollSpeedPreset next = AutoScrollSpeedProfiles.CycleNext(_speedPreset);
        SetAutoScrollSpeedPreset(next);
    }

    public void SetAutoScrollSpeedPreset(AutoScrollSpeedPreset preset)
    {
        AutoScrollSpeedPreset normalized = Enum.IsDefined(preset) ? preset : AutoScrollSpeedPreset.Normal;
        AutoScrollSpeedProfile profile = AutoScrollSpeedProfiles.Resolve(normalized);
        bool changed = _speedPreset != normalized;

        _speedPreset = normalized;
        _activeAutoScrollStepInterval = profile.StepInterval;
        _activeAutoScrollPostWheelWait = profile.PostWheelWait;
        _activeAutoScrollWheelDelta = profile.WheelDelta;
        _activeSkipNoticeStatus = null;

        if (_state == ScrollingCaptureState.AutoScrolling && _pollTimer.Interval != _activeAutoScrollStepInterval)
        {
            _pollTimer.Interval = _activeAutoScrollStepInterval;
        }

        if (IsSessionActive)
        {
            RefreshUi();
        }

        if (changed)
        {
            PreferencesChanged?.Invoke(new ScrollingPreferences { SpeedPreset = _speedPreset });
        }
    }

    public void ApplyPreferences(ScrollingPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        AutoScrollSpeedPreset normalized = preferences.Normalize().SpeedPreset;
        AutoScrollSpeedProfile profile = AutoScrollSpeedProfiles.Resolve(normalized);

        _speedPreset = normalized;
        _activeAutoScrollStepInterval = profile.StepInterval;
        _activeAutoScrollPostWheelWait = profile.PostWheelWait;
        _activeAutoScrollWheelDelta = profile.WheelDelta;
        _activeSkipNoticeStatus = null;

        if (_state == ScrollingCaptureState.AutoScrolling && _pollTimer.Interval != _activeAutoScrollStepInterval)
        {
            _pollTimer.Interval = _activeAutoScrollStepInterval;
        }

        if (IsSessionActive)
        {
            RefreshUi();
        }
    }

    public void ToggleAutoScroll()
    {
        if (!IsSessionActive)
        {
            return;
        }

        if (IsAutoScrolling)
        {
            PauseAutoScroll(ScrollingCaptureState.ManualReady);
        }
        else
        {
            _ = StartAutoScroll();
        }
    }

    public bool StartAutoScroll()
    {
        if (!IsSessionActive || _stitchSession is null)
        {
            return false;
        }

        if (_stitchSession.IsLimitReached)
        {
            _state = ScrollingCaptureState.LimitReached;
            _pollTimer.Stop();
            RefreshUi();
            return false;
        }

        if (_state == ScrollingCaptureState.AutoScrolling)
        {
            return true;
        }

        // 从手动停顿或异常暂停切换进入自动滚动时清零历史静态与失败计数，避免误判触底或沿用旧退避周期。
        _stitchSession.ResetConsecutiveNoChange();
        _consecutiveCaptureFailures = 0;
        _captureFailureNotified = false;
        _activeSkipNoticeStatus = null;

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        (int targetX, int targetY) = ScrollOverlayPlacementMath.ComputeSafeAutoScrollCursorPoint(_selectionRect, monitors);
        _ = _scrollInputService.TrySetPhysicalCursorPosition(targetX, targetY);

        if (_scrollInputService.TryGetPhysicalCursorPosition(out int actualX, out int actualY))
        {
            _expectedAutoCursor = (actualX, actualY);
        }
        else
        {
            _expectedAutoCursor = (targetX, targetY);
        }

        _hasExpectedAutoCursor = true;
        _state = ScrollingCaptureState.AutoScrolling;

        CancelAndDisposeAutoScrollCts();
        _autoScrollCts = _sessionCts is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token)
            : new CancellationTokenSource();

        _pollTimer.Interval = _activeAutoScrollStepInterval;
        if (!_pollTimer.IsEnabled)
        {
            _pollTimer.Start();
        }

        RefreshUi();
        return true;
    }

    public void PauseAutoScroll(ScrollingCaptureState nextState = ScrollingCaptureState.ManualReady)
    {
        CancelAndDisposeAutoScrollCts();
        _hasExpectedAutoCursor = false;
        _activeSkipNoticeStatus = null;

        if (!IsSessionActive || _stitchSession is null)
        {
            return;
        }

        _state = _stitchSession.IsLimitReached ? ScrollingCaptureState.LimitReached : nextState;
        if (_state == ScrollingCaptureState.LimitReached)
        {
            _pollTimer.Stop();
        }
        else
        {
            _pollTimer.Interval = _options.ManualPollInterval;
            if (!_pollTimer.IsEnabled)
            {
                _pollTimer.Start();
            }
        }

        RefreshUi();
    }

    internal Task<bool> RunCaptureStepForTestingAsync()
    {
        return ExecuteCaptureStepAsync();
    }

    private async void OnPollTimerTick(object? sender, EventArgs e)
    {
        _ = await ExecuteCaptureStepAsync();
    }

    private async Task<bool> ExecuteCaptureStepAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || !IsSessionActive || _stitchSession is null || _isStepInFlight)
        {
            return false;
        }

        _isStepInFlight = true;
        long stepId = ++_stepSequence;
        _activeStepId = stepId;
        try
        {
            return _state == ScrollingCaptureState.AutoScrolling
                ? await ExecuteAutoScrollStepCoreAsync()
                : ExecuteManualPollStepCore();
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _consecutiveCaptureFailures++;
            if (IsAutoScrolling)
            {
                PauseAutoScroll(ScrollingCaptureState.ManualReady);
            }

            if (!_captureFailureNotified)
            {
                _captureFailureNotified = true;
                OperationFailed?.Invoke(ex);
            }

            if (IsSessionActive && _stitchSession is not null)
            {
                if (_consecutiveCaptureFailures >= _options.MaxConsecutiveCaptureFailures)
                {
                    _pollTimer.Stop();
                    _state = ScrollingCaptureState.PausedByCaptureError;
                    RefreshUi();
                }
                else
                {
                    int backoffMultiplier = 1 << Math.Min(_consecutiveCaptureFailures, 4);
                    double nextMs = Math.Min(_options.ManualPollInterval.TotalMilliseconds * backoffMultiplier, 5000.0);
                    _pollTimer.Interval = TimeSpan.FromMilliseconds(nextMs);
                }
            }

            return false;
        }
        finally
        {
            if (_activeStepId == stepId)
            {
                _isStepInFlight = false;
            }
        }
    }

    private async Task<bool> ExecuteAutoScrollStepCoreAsync()
    {
        ScrollStitchSession? session = _stitchSession;
        CancellationTokenSource? autoCts = _autoScrollCts;
        if (session is null || autoCts is null || autoCts.IsCancellationRequested)
        {
            return false;
        }

        // 自动刹车 ①：发脉冲前若检测到用户主动移动鼠标超过阈值，立即交还鼠标控制权，不再发送滚轮。
        if (IsUserMouseMovedBeyondThreshold())
        {
            PauseAutoScroll(ScrollingCaptureState.PausedByUserMouseMove);
            return false;
        }

        CancellationToken token = autoCts.Token;
        _ = _scrollInputService.SendVerticalWheel(_activeAutoScrollWheelDelta);

        await _delayAsync(_activeAutoScrollPostWheelWait, token);

        if (Volatile.Read(ref _disposed) != 0 ||
            token.IsCancellationRequested ||
            !ReferenceEquals(_stitchSession, session) ||
            _state != ScrollingCaptureState.AutoScrolling)
        {
            return false;
        }

        _flushDwmAction();

        CapturedImage frameImage = CaptureSelectionAsImage(_selectionRect);
        ScrollStitchAppendResult appendResult = session.AppendFrame(frameImage);
        UpdateSkipNoticeFromAppendResult(appendResult.Status);
        RefreshPreviewThumbnailIfChanged(force: false);

        // 自动刹车 ③ / ② / ①：达上限 > 连续触底 > 期间移鼠，均自动暂停并保留会话由用户确认导出或手动补滚。
        if (session.IsLimitReached || appendResult.IsLimitReached)
        {
            PauseAutoScroll(ScrollingCaptureState.LimitReached);
            return true;
        }

        if (session.IsBottomReached || appendResult.IsBottomReached)
        {
            PauseAutoScroll(ScrollingCaptureState.BottomReached);
            return true;
        }

        if (IsUserMouseMovedBeyondThreshold())
        {
            PauseAutoScroll(ScrollingCaptureState.PausedByUserMouseMove);
            return true;
        }

        RefreshUi();
        return true;
    }

    private bool ExecuteManualPollStepCore()
    {
        ScrollStitchSession? session = _stitchSession;
        if (session is null)
        {
            return false;
        }

        if (session.IsLimitReached)
        {
            _state = ScrollingCaptureState.LimitReached;
            _pollTimer.Stop();
            RefreshUi();
            return false;
        }

        CapturedImage frameImage = CaptureSelectionAsImage(_selectionRect);
        ScrollStitchAppendResult appendResult = session.AppendFrame(frameImage);
        bool skipNoticeChanged = UpdateSkipNoticeFromAppendResult(appendResult.Status);

        if (appendResult.Status == ScrollStitchFrameStatus.LimitReached || session.IsLimitReached)
        {
            _state = ScrollingCaptureState.LimitReached;
            _activeSkipNoticeStatus = null;
            _pollTimer.Stop();
            RefreshPreviewThumbnailIfChanged(force: false);
            RefreshUi();
            return true;
        }

        if (appendResult.Status == ScrollStitchFrameStatus.Appended)
        {
            if (_state is ScrollingCaptureState.PausedByUserMouseMove or ScrollingCaptureState.BottomReached or ScrollingCaptureState.PausedByCaptureError)
            {
                _state = ScrollingCaptureState.ManualReady;
            }

            RefreshPreviewThumbnailIfChanged(force: false);
            RefreshUi();
            return true;
        }

        // 遇到低纹理或画面跳变/回滚跳过时，在控制条副文案温和引导用户放慢滚动或切慢速，不弹窗、不关闭会话。
        if (skipNoticeChanged)
        {
            RefreshUi();
        }

        // 手动停顿产生的 NoChange / 跳过帧绝不可自动结束或关闭会话。
        return false;
    }

    private bool UpdateSkipNoticeFromAppendResult(ScrollStitchFrameStatus status)
    {
        ScrollStitchFrameStatus? nextNotice = status switch
        {
            ScrollStitchFrameStatus.LowTextureSkipped or ScrollStitchFrameStatus.UnmatchedSkipped => status,
            ScrollStitchFrameStatus.Appended or ScrollStitchFrameStatus.LimitReached => null,
            _ => _activeSkipNoticeStatus
        };

        if (nextNotice == _activeSkipNoticeStatus)
        {
            return false;
        }

        _activeSkipNoticeStatus = nextNotice;
        return true;
    }

    private bool IsUserMouseMovedBeyondThreshold()
    {
        if (!_hasExpectedAutoCursor)
        {
            return false;
        }

        if (!_scrollInputService.TryGetPhysicalCursorPosition(out int curX, out int curY))
        {
            return false;
        }

        long dx = (long)curX - _expectedAutoCursor.X;
        long dy = (long)curY - _expectedAutoCursor.Y;
        long threshold = _options.UserMouseMoveBrakeThresholdPixels;
        return ((dx * dx) + (dy * dy)) > (threshold * threshold);
    }

    private void CancelAndDisposeAutoScrollCts()
    {
        CancellationTokenSource? autoCts = _autoScrollCts;
        _autoScrollCts = null;
        if (autoCts is null)
        {
            return;
        }

        try
        {
            autoCts.Cancel();
        }
        catch
        {
            // 忽略已释放取消令牌异常。
        }

        autoCts.Dispose();
    }
}
