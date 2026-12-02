using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图管理器屏幕外侧物理边磁吸收纳编排：单张贴边/展开、多张同侧防重叠槽位排布与一键全收/全展（partial class）。
/// </summary>
public sealed partial class PinWindowManager
{
    public int DockedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _activeWindows.Count; i++)
            {
                if (_activeWindows[i].IsDocked)
                {
                    count++;
                }
            }

            return count;
        }
    }

    public bool CanDockWindowToEdge(PinWindow window, PinDockEdge edge)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (edge is not (PinDockEdge.Left or PinDockEdge.Right) || !_activeWindows.Contains(window))
        {
            return false;
        }

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        PixelRect referenceBounds = window.IsDocked && !window.PreDockBounds.IsEmpty
            ? window.PreDockBounds
            : window.CurrentPhysicalBounds;
        MonitorInfo targetMonitor = PinEdgeDockingMath.ResolveTargetMonitor(referenceBounds, monitors);
        return PinEdgeDockingMath.IsOuterEdgeDockable(targetMonitor, edge, monitors);
    }

    public bool DockWindowToEdge(PinWindow window, PinDockEdge edge)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(window);

        if (edge is not (PinDockEdge.Left or PinDockEdge.Right) || !_activeWindows.Contains(window))
        {
            return false;
        }

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        PixelRect referenceBounds = window.IsDocked && !window.PreDockBounds.IsEmpty
            ? window.PreDockBounds
            : window.CurrentPhysicalBounds;
        MonitorInfo targetMonitor = PinEdgeDockingMath.ResolveTargetMonitor(referenceBounds, monitors);

        if (!PinEdgeDockingMath.IsOuterEdgeDockable(targetMonitor, edge, monitors))
        {
            return false;
        }

        int preferredCenterY = referenceBounds.Top + (referenceBounds.Height / 2);
        return DockWindowToEdgeOnMonitor(window, targetMonitor, edge, preferredCenterY, monitors);
    }

    public bool UndockWindow(PinWindow window, PixelRect? releaseOverride = null)
    {
        return UndockWindow(window, releaseOverride, activate: true);
    }

    internal bool UndockWindow(PinWindow window, PixelRect? releaseOverride, bool activate)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(window);

        if (!UndockWindowInternal(window, releaseOverride, activate))
        {
            return false;
        }

        NotifyLiveStateChanged();
        return true;
    }

    private bool UndockWindowInternal(PinWindow window, PixelRect? releaseOverride, bool activate)
    {
        if (!window.IsDocked || !_activeWindows.Contains(window))
        {
            return false;
        }

        PinDockEdge dockedEdge = window.DockEdge;
        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        PixelRect monitorProbeBounds = releaseOverride is { IsEmpty: false } rel
            ? rel
            : (!window.PreDockBounds.IsEmpty ? window.PreDockBounds : window.CurrentPhysicalBounds);
        MonitorInfo targetMonitor = PinEdgeDockingMath.ResolveTargetMonitor(monitorProbeBounds, monitors);

        PixelRect restoredBounds = PinEdgeDockingMath.ComputeUndockedBounds(
            dockedEdge,
            window.PreDockBounds,
            releaseOverride,
            targetMonitor);

        DetachPinFromEdgeShelf(window);
        window.ApplyEdgeUndock(restoredBounds, activate);
        return true;
    }

    public int DockAllToNearestOuterEdge()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_activeWindows.Count == 0)
        {
            return 0;
        }

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        int dockedCount = 0;
        PinWindow[] snapshot = _activeWindows.ToArray();

        for (int i = 0; i < snapshot.Length; i++)
        {
            PinWindow window = snapshot[i];
            if (window.IsDocked)
            {
                continue;
            }

            PixelRect bounds = window.CurrentPhysicalBounds;
            PinOuterDockTarget target = PinEdgeDockingMath.ResolveNearestOuterDockTarget(bounds, monitors);
            int preferredCenterY = bounds.Top + (bounds.Height / 2);
            if (DockWindowToEdgeOnMonitor(window, target.Monitor, target.Edge, preferredCenterY, monitors, notifyLiveState: false))
            {
                dockedCount++;
            }
        }

        if (dockedCount > 0)
        {
            NotifyLiveStateChanged();
        }

        return dockedCount;
    }

    public int UndockAll()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        int undockedCount = 0;
        PinWindow[] snapshot = _activeWindows.ToArray();

        for (int i = 0; i < snapshot.Length; i++)
        {
            PinWindow window = snapshot[i];
            if (!window.IsDocked)
            {
                continue;
            }

            if (UndockWindowInternal(window, releaseOverride: null, activate: false))
            {
                undockedCount++;
            }
        }

        if (undockedCount > 0)
        {
            NotifyLiveStateChanged();
        }

        return undockedCount;
    }

    private bool DockWindowToEdgeOnMonitor(
        PinWindow window,
        MonitorInfo targetMonitor,
        PinDockEdge edge,
        int preferredCenterY,
        IReadOnlyList<MonitorInfo> allMonitors,
        bool notifyLiveState = true)
    {
        _ = allMonitors;
        _ = RegisterPinInEdgeShelf(window, targetMonitor, edge, preferredCenterY);
        ClearComparePromptsReferencing(window);
        if (notifyLiveState)
        {
            NotifyLiveStateChanged();
        }

        return true;
    }

    private void OnPinWindowDragReleased(PinWindow window, PixelRect releasedBounds)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_activeWindows.Contains(window) || window.IsDocked)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        MonitorInfo targetMonitor = PinEdgeDockingMath.ResolveTargetMonitor(releasedBounds, monitors);
        PinDockEdge snapEdge = PinEdgeDockingMath.DetectSnapEdge(releasedBounds, targetMonitor, monitors);
        if (snapEdge == PinDockEdge.None)
        {
            EvaluateOverlapComparePromptAfterDrag(window, releasedBounds);
            return;
        }

        window.DismissComparePrompt();
        int preferredCenterY = releasedBounds.Top + (releasedBounds.Height / 2);
        _ = DockWindowToEdgeOnMonitor(window, targetMonitor, snapEdge, preferredCenterY, monitors);
    }

    private void OnDockedPinWindowRealignRequested(PinWindow window, PixelRect currentTabBounds)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_activeWindows.Contains(window) || !window.IsDocked)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        MonitorInfo targetMonitor = PinEdgeDockingMath.ResolveTargetMonitor(currentTabBounds, monitors);
        PinDockEdge resolvedEdge = window.DockEdge;
        if (!PinEdgeDockingMath.IsOuterEdgeDockable(targetMonitor, resolvedEdge, monitors))
        {
            PinOuterDockTarget fallback = PinEdgeDockingMath.ResolveNearestOuterDockTarget(currentTabBounds, monitors);
            targetMonitor = fallback.Monitor;
            resolvedEdge = fallback.Edge;
        }

        List<PinEdgeVerticalSpan> occupiedSpans = CollectOccupiedEdgeSpans(targetMonitor, resolvedEdge, window, monitors);
        int preferredCenterY = currentTabBounds.Top + (currentTabBounds.Height / 2);
        PixelRect alignedBounds = PinEdgeDockingMath.ComputeEdgeTabBounds(resolvedEdge, preferredCenterY, targetMonitor, occupiedSpans);
        if (resolvedEdge != window.DockEdge)
        {
            window.ApplyEdgeDock(resolvedEdge, alignedBounds);
            NotifyLiveStateChanged();
        }
        else
        {
            window.UpdateDockedTabBounds(alignedBounds);
        }
    }

    private List<PinEdgeVerticalSpan> CollectOccupiedEdgeSpans(
        MonitorInfo targetMonitor,
        PinDockEdge edge,
        PinWindow? excludeWindow,
        IReadOnlyList<MonitorInfo> allMonitors)
    {
        List<PinEdgeVerticalSpan> spans = [];
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            PinWindow other = _activeWindows[i];
            if (ReferenceEquals(other, excludeWindow) || !other.IsDocked || other.DockEdge != edge)
            {
                continue;
            }

            MonitorInfo otherMonitor = PinEdgeDockingMath.ResolveTargetMonitor(other.CurrentPhysicalBounds, allMonitors);
            if (!AreSameMonitor(targetMonitor, otherMonitor))
            {
                continue;
            }

            spans.Add(new PinEdgeVerticalSpan(other.CurrentPhysicalBounds.Top, other.CurrentPhysicalBounds.Bottom));
        }

        return spans;
    }

    private IReadOnlyList<MonitorInfo> GetEffectiveMonitors()
    {
        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        return monitors.Count > 0 ? monitors : [CreateFallbackMonitor()];
    }

    private static bool AreSameMonitor(MonitorInfo a, MonitorInfo b)
    {
        return ReferenceEquals(a, b) ||
            (a.PhysicalBounds == b.PhysicalBounds &&
             string.Equals(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase));
    }
}
