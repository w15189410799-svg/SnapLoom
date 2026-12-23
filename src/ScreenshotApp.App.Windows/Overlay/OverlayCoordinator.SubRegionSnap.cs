using System.Windows.Threading;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层协调器的非阻塞子区域智能吸附扩展（partial class）：
/// - 截屏唤起前仅采集低开销 HWND/可见区域快照（绝不调用 UIA）；
/// - 覆盖窗显示后在后台 MTA 会话按需探测，通过会话代数守卫防止跨会话串位；
/// - 退出截屏或释放协调器时同步销毁探测会话，确保静默 0 线程与 0 COM 泄漏。
/// </summary>
public sealed partial class OverlayCoordinator
{
    private readonly ISubRegionDetector? _subRegionDetector;
    private ISubRegionProbeSession? _subRegionProbeSession;
    private long _subRegionSessionGeneration;

    public bool EnableSmartSubRegionSnap { get; set; } = true;

    internal bool IsHoverDetectPhase => _activeSession is { Phase: SelectionPhase.HoverDetect };

    internal bool HasActiveSubRegionProbeSession => _subRegionProbeSession is not null;

    internal PixelRect CurrentHoveredWindowForTesting => _activeSession?.HoveredWindow ?? PixelRect.Empty;

    internal int CurrentSnapHierarchyCountForTesting => _activeSession?.SnapHierarchyCount ?? 0;

    internal int CurrentSnapHierarchyIndexForTesting => _activeSession?.SnapHierarchyIndex ?? 0;

    internal void HandleStepSnapHierarchy(int delta)
    {
        if (_activeSession is null || _activeSession.Phase != SelectionPhase.HoverDetect)
        {
            return;
        }

        if (_activeSession.StepSnapHierarchy(delta))
        {
            RefreshAllOverlays();
        }
    }

    private IReadOnlyList<WindowProbeTarget> CaptureSubRegionProbeTargetsBeforeShow()
    {
        if (!EnableSmartSubRegionSnap || _subRegionDetector is null)
        {
            return [];
        }

        try
        {
            return _subRegionDetector.CaptureProbeTargets();
        }
        catch
        {
            // 子区域目标快照失败时静默降级为顶层窗口吸附，绝不阻断截屏唤起。
            return [];
        }
    }

    private void BeginSubRegionProbeSession(
        IReadOnlyList<WindowProbeTarget> targets,
        int initialX,
        int initialY)
    {
        DisposeSubRegionProbeSession();

        if (!EnableSmartSubRegionSnap || _subRegionDetector is null || targets.Count == 0)
        {
            return;
        }

        long generation = Interlocked.Increment(ref _subRegionSessionGeneration);
        try
        {
            _subRegionProbeSession = _subRegionDetector.CreateSession(targets);
            RequestSubRegionProbeInternal(initialX, initialY, generation);
        }
        catch
        {
            DisposeSubRegionProbeSession();
        }
    }

    private void RequestSubRegionProbeIfActive(int physicalX, int physicalY)
    {
        if (_subRegionProbeSession is null || _activeSession is not { Phase: SelectionPhase.HoverDetect })
        {
            return;
        }

        long generation = Volatile.Read(ref _subRegionSessionGeneration);
        RequestSubRegionProbeInternal(physicalX, physicalY, generation);
    }

    private void RequestSubRegionProbeInternal(int physicalX, int physicalY, long generation)
    {
        _subRegionProbeSession?.RequestProbe(
            physicalX,
            physicalY,
            result => OnSubRegionProbeCompleted(generation, result));
    }

    private void OnSubRegionProbeCompleted(long generation, SubRegionProbeResult result)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            Volatile.Read(ref _subRegionSessionGeneration) != generation)
        {
            return;
        }

        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () => ApplySubRegionProbeResultOnUiThread(generation, result));
    }

    private void ApplySubRegionProbeResultOnUiThread(long generation, SubRegionProbeResult result)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            Volatile.Read(ref _subRegionSessionGeneration) != generation ||
            _activeSession is null ||
            _activeSession.Phase != SelectionPhase.HoverDetect)
        {
            return;
        }

        if (_activeSession.ApplySubRegionHierarchy(result))
        {
            RefreshAllOverlays();
        }
    }

    private void InvalidateSubRegionProbeSessionGeneration()
    {
        _ = Interlocked.Increment(ref _subRegionSessionGeneration);
    }

    private void DisposeSubRegionProbeSession()
    {
        InvalidateSubRegionProbeSessionGeneration();
        ISubRegionProbeSession? session = _subRegionProbeSession;
        _subRegionProbeSession = null;
        if (session is null)
        {
            return;
        }

        try
        {
            session.Dispose();
        }
        catch
        {
            // 释放探测会话异常不得阻断退出路径与 GDI 帧回收。
        }
    }
}
