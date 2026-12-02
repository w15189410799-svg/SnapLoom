using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Scrolling;

public sealed partial class ScrollingCaptureCoordinator
{
    internal void AlignPanelAfterInitialLayout(PixelRect actualPhysicalBounds)
    {
        if (!IsSessionActive ||
            _isAligningPanel ||
            actualPhysicalBounds.IsEmpty ||
            _controlPanelWindow is not { IsVisible: true } ||
            _controlPanelWindow.WindowHandle == nint.Zero)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            return;
        }

        _isAligningPanel = true;
        try
        {
            // 防截入警示生效期间，以触发警示时的包络高度参与停靠与相交评估，
            // 打破“警示文案变矮 -> 判定不重叠 -> 还原 2 行文案 -> 再次撑高重叠”的 WPF 异步重排振荡闭环。
            int effectiveHeight = IsCaptureOverlapWarningActive
                ? Math.Max(actualPhysicalBounds.Height, _overlapWarningMinPhysicalHeight)
                : actualPhysicalBounds.Height;

            if (_hasUserDraggedPanel)
            {
                PixelRect clamped = ScrollOverlayPlacementMath.ClampPanelToMonitors(actualPhysicalBounds, monitors);
                _userDraggedPanelBounds = clamped;
                PixelRect overlapCheckBounds = effectiveHeight > clamped.Height
                    ? new PixelRect(clamped.X, clamped.Y, clamped.Width, effectiveHeight)
                    : clamped;
                UpdatePanelOverlapState(
                    ScrollOverlayPlacementMath.Intersects(overlapCheckBounds, _selectionRect),
                    effectiveHeight);

                if (clamped.X != actualPhysicalBounds.X || clamped.Y != actualPhysicalBounds.Y)
                {
                    _ = Win32WindowHelper.MoveTopmostWindowNoActivate(
                        _controlPanelWindow.WindowHandle,
                        clamped.X,
                        clamped.Y);
                }

                return;
            }

            ScrollPanelPlacementResult placement = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
                _selectionRect,
                actualPhysicalBounds.Width,
                effectiveHeight,
                monitors,
                _options.FrameBorderPhysicalPixels);
            _lastPanelPlacement = placement;
            UpdatePanelOverlapState(placement.OverlapsSelection, effectiveHeight);

            if (placement.PanelPhysicalBounds.X != actualPhysicalBounds.X ||
                placement.PanelPhysicalBounds.Y != actualPhysicalBounds.Y)
            {
                _ = Win32WindowHelper.MoveTopmostWindowNoActivate(
                    _controlPanelWindow.WindowHandle,
                    placement.PanelPhysicalBounds.X,
                    placement.PanelPhysicalBounds.Y);
            }
        }
        finally
        {
            _isAligningPanel = false;
        }
    }

    internal void CommitUserDraggedPanelBounds(PixelRect draggedBounds)
    {
        if (!IsSessionActive || draggedBounds.IsEmpty || _controlPanelWindow is null)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        PixelRect clamped = ScrollOverlayPlacementMath.ClampPanelToMonitors(draggedBounds, monitors);
        _hasUserDraggedPanel = true;
        _userDraggedPanelBounds = clamped;
        _overlapWarningMinPhysicalHeight = 0;
        _overlapWarningTriggerHint = null;
        UpdatePanelOverlapState(ScrollOverlayPlacementMath.Intersects(clamped, _selectionRect), clamped.Height);

        if (_controlPanelWindow.IsVisible && _controlPanelWindow.WindowHandle != nint.Zero)
        {
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_controlPanelWindow.WindowHandle, clamped.X, clamped.Y);
        }
    }

    private PixelRect ComputeControlPanelBounds(
        ScrollControlPanelWindow panelWindow,
        IReadOnlyList<MonitorInfo> monitors,
        MonitorInfo ownerMonitor)
    {
        (double logicalW, double logicalH) = panelWindow.MeasureDesiredLogicalSize();
        int physW = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalW, ownerMonitor.ScaleX));
        int physH = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalH, ownerMonitor.ScaleY));

        if (_hasUserDraggedPanel && !_userDraggedPanelBounds.IsEmpty)
        {
            PixelRect clamped = ScrollOverlayPlacementMath.ClampPanelToMonitors(
                new PixelRect(_userDraggedPanelBounds.X, _userDraggedPanelBounds.Y, physW, physH),
                monitors);
            _isPanelOverlappingSelection = ScrollOverlayPlacementMath.Intersects(clamped, _selectionRect);
            return clamped;
        }

        ScrollPanelPlacementResult placement = ScrollOverlayPlacementMath.ComputeControlPanelPlacement(
            _selectionRect,
            physW,
            physH,
            monitors,
            _options.FrameBorderPhysicalPixels);
        _lastPanelPlacement = placement;
        _isPanelOverlappingSelection = placement.OverlapsSelection;
        return placement.PanelPhysicalBounds;
    }

    private void UpdatePanelOverlapState(bool overlapsSelection, int triggerPhysicalHeight = 0)
    {
        bool previousWarning = IsCaptureOverlapWarningActive;
        _isPanelOverlappingSelection = overlapsSelection;
        bool currentWarning = IsCaptureOverlapWarningActive;

        if (currentWarning)
        {
            if (triggerPhysicalHeight > _overlapWarningMinPhysicalHeight)
            {
                _overlapWarningMinPhysicalHeight = triggerPhysicalHeight;
            }

            if (!previousWarning || _overlapWarningTriggerHint is null)
            {
                _overlapWarningTriggerHint = ResolveBaseStatus().Hint;
            }
        }
        else
        {
            _overlapWarningMinPhysicalHeight = 0;
            _overlapWarningTriggerHint = null;
        }

        if (previousWarning != currentWarning && _controlPanelWindow is not null)
        {
            _controlPanelWindow.UpdateSnapshot(BuildStatusSnapshot());
        }
    }

    private void RefreshPreviewThumbnailIfChanged(bool force)
    {
        if (_stitchSession is null)
        {
            return;
        }

        if (!force &&
            _stitchSession.AcceptedFramesCount == _lastPreviewAcceptedFrames &&
            _stitchSession.TotalHeight == _lastPreviewTotalHeight)
        {
            return;
        }

        _lastPreviewAcceptedFrames = _stitchSession.AcceptedFramesCount;
        _lastPreviewTotalHeight = _stitchSession.TotalHeight;
        _lastPreviewThumbnail = _stitchSession.RenderPreviewThumbnail(_options.PreviewMaxWidth, _options.PreviewMaxHeight);
    }

    private void RefreshUi()
    {
        bool baseHintChangedWhileWarning =
            IsCaptureOverlapWarningActive &&
            _overlapWarningMinPhysicalHeight > 0 &&
            !string.Equals(_overlapWarningTriggerHint, ResolveBaseStatus().Hint, StringComparison.Ordinal);

        if (baseHintChangedWhileWarning)
        {
            _overlapWarningMinPhysicalHeight = 0;
            _overlapWarningTriggerHint = null;
        }

        _frameWindow?.UpdateStateVisual(_state);
        _controlPanelWindow?.UpdateSnapshot(BuildStatusSnapshot());

        if (baseHintChangedWhileWarning &&
            _controlPanelWindow is { IsVisible: true } panel &&
            panel.WindowHandle != nint.Zero &&
            Win32WindowHelper.TryGetWindowPhysicalRect(panel.WindowHandle, out PixelRect actualRect))
        {
            AlignPanelAfterInitialLayout(actualRect);
        }
    }

    private (string Title, string Hint, bool SkipNoticeActive) ResolveBaseStatus()
    {
        (string title, string hint) = _state switch
        {
            ScrollingCaptureState.AutoScrolling => ("自动滚动中", "移动鼠标或点暂停即可交还控制权"),
            ScrollingCaptureState.PausedByUserMouseMove => ("已暂停", "检测到鼠标移动已刹车，可继续手动滚动"),
            ScrollingCaptureState.PausedByCaptureError => ("采集暂停", "连续抓帧失败（锁屏/UAC），恢复后可重试或导出"),
            ScrollingCaptureState.BottomReached => ("已触底", "已触底暂停，可导出或继续手动补滚"),
            ScrollingCaptureState.LimitReached => ("已达上限", "已达安全高度/像素上限，请导出"),
            _ => ("手动滚动中", "直接滚轮 / 拖滚动条，或点下方自动滚动")
        };

        bool skipNoticeActive = false;
        if (_activeSkipNoticeStatus is { } skipStatus &&
            _state is not (ScrollingCaptureState.LimitReached or ScrollingCaptureState.PausedByCaptureError))
        {
            hint = skipStatus switch
            {
                ScrollStitchFrameStatus.LowTextureSkipped => "画面纹理偏少，请放慢滚动或切慢速",
                ScrollStitchFrameStatus.UnmatchedSkipped => "画面变化过快或回滚，请放慢滚动或切慢速",
                _ => hint
            };
            skipNoticeActive = true;
        }

        if (BaseStatusHintOverrideForTesting is { } overrideHint)
        {
            hint = overrideHint;
        }

        return (title, hint, skipNoticeActive);
    }

    private ScrollingStatusSnapshot BuildStatusSnapshot()
    {
        (string title, string hint, bool skipNoticeActive) = ResolveBaseStatus();

        bool overlapWarning = IsCaptureOverlapWarningActive;
        if (overlapWarning)
        {
            hint = "系统不支持防截入，请将控制条拖出选区";
            skipNoticeActive = false;
        }

        bool limitReached = _stitchSession?.IsLimitReached ?? false;
        return new ScrollingStatusSnapshot(
            State: _state,
            StatusTitle: title,
            StatusHint: hint,
            TotalWidth: TotalWidth,
            TotalHeight: TotalHeight,
            AcceptedFramesCount: AcceptedFramesCount,
            IsAutoScrolling: IsAutoScrolling,
            CanStartAutoScroll: !limitReached,
            PreviewThumbnail: _lastPreviewThumbnail,
            IsCaptureOverlapWarningActive: overlapWarning,
            SpeedPreset: _speedPreset,
            IsSkipNoticeActive: skipNoticeActive);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || !IsSessionActive || _controlPanelWindow is null)
            {
                return;
            }

            if (_controlPanelWindow.WindowHandle != nint.Zero &&
                Win32WindowHelper.TryGetWindowPhysicalRect(_controlPanelWindow.WindowHandle, out PixelRect rect))
            {
                CommitUserDraggedPanelBounds(rect);
            }
        });
    }

    private static void CloseWindowSafe(ref ScrollRegionFrameWindow? window)
    {
        ScrollRegionFrameWindow? target = window;
        window = null;
        if (target is null)
        {
            return;
        }

        try
        {
            target.CloseForDisposal();
        }
        catch
        {
            // 忽略窗口关闭异常，确保剩余资源释放完成。
        }
    }

    private static void CloseWindowSafe(ref ScrollControlPanelWindow? window)
    {
        ScrollControlPanelWindow? target = window;
        window = null;
        if (target is null)
        {
            return;
        }

        try
        {
            target.CloseForDisposal();
        }
        catch
        {
            // 忽略窗口关闭异常，确保剩余资源释放完成。
        }
    }

    private static Task DefaultDelayAsync(TimeSpan delay, CancellationToken token)
    {
        return delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, token);
    }
}
