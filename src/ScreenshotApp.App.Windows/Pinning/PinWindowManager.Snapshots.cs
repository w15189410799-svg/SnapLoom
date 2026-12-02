using System.Globalization;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图管理器工作台快照导出与跨显示器拓扑安全恢复（partial class）。
/// </summary>
public sealed partial class PinWindowManager
{
    public PinWorkspaceSnapshot ExportWorkspaceSnapshot(DateTimeOffset? savedAtUtc = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        List<PinWorkspaceSnapshotItem> items = new(_activeWindows.Count);
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            string defaultFileName = string.Format(CultureInfo.InvariantCulture, "pin_{0:D2}.png", i);
            items.Add(_activeWindows[i].ExportSnapshotItem(defaultFileName));
        }

        return new PinWorkspaceSnapshot
        {
            SchemaVersion = PinWorkspaceSnapshot.CurrentSchemaVersion,
            SavedAtUtc = savedAtUtc ?? DateTimeOffset.UtcNow,
            Items = items
        };
    }

    public int RestoreFromWorkspaceSnapshot(PinWorkspaceSnapshot snapshot)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(snapshot);

        IReadOnlyList<PinWorkspaceSnapshotItem> sourceItems = snapshot.Items ?? [];
        List<PinWorkspaceSnapshotItem> validItems = [];
        for (int i = 0; i < sourceItems.Count && validItems.Count < PinWorkspaceSnapshotStore.MaxPinCount; i++)
        {
            PinWorkspaceSnapshotItem? item = sourceItems[i];
            if (item?.Image is not null)
            {
                validItems.Add(item);
            }
        }

        if (validItems.Count == 0)
        {
            return 0;
        }

        if (_areAllHidden || _activeWindows.Count > 0)
        {
            CloseAll();
        }

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        int restoredCount = 0;

        for (int i = 0; i < validItems.Count; i++)
        {
            PinWorkspaceSnapshotItem item = validItems[i];
            CapturedImage image = item.Image!;
            double safeScale = SanitizeRestoreScale(item.Scale);
            PixelRect fallbackBounds = ComputeFallbackRestoredBounds(image, safeScale, monitors);

            PixelRect? clampedPreCollapseBounds = null;
            if (item.IsThumbnailCollapsed)
            {
                PixelRect rawPreCollapse = item.PreCollapseBounds is { IsEmpty: false } pcb
                    ? pcb
                    : ComputeFallbackRestoredBounds(image, SanitizeRestoreScale(item.PreCollapseScale ?? safeScale), monitors);
                clampedPreCollapseBounds = PinEdgeDockingMath.ClampBoundsToAvailableMonitors(rawPreCollapse, monitors, out _);
            }

            MonitorInfo targetMonitor;
            PixelRect resolvedCurrentBounds;
            PixelRect? resolvedPreDockBounds = null;
            PinDockEdge resolvedDockEdge = Enum.IsDefined(item.DockEdge) ? item.DockEdge : PinDockEdge.None;
            int resolvedPreferredCenterY = 0;

            if (resolvedDockEdge is PinDockEdge.Left or PinDockEdge.Right)
            {
                PixelRect rawPreDock = item.PreDockBounds is { IsEmpty: false } pdb
                    ? pdb
                    : (!item.PhysicalBounds.IsEmpty ? item.PhysicalBounds : fallbackBounds);
                PixelRect clampedPreDock = PinEdgeDockingMath.ClampBoundsToAvailableMonitors(rawPreDock, monitors, out MonitorInfo preDockMonitor);
                resolvedPreDockBounds = clampedPreDock;

                MonitorInfo dockMonitor = preDockMonitor;
                if (!PinEdgeDockingMath.IsOuterEdgeDockable(dockMonitor, resolvedDockEdge, monitors))
                {
                    PinOuterDockTarget fallbackTarget = PinEdgeDockingMath.ResolveNearestOuterDockTarget(clampedPreDock, monitors);
                    dockMonitor = fallbackTarget.Monitor;
                    resolvedDockEdge = fallbackTarget.Edge;
                }

                resolvedPreferredCenterY = !item.PhysicalBounds.IsEmpty &&
                    AreSameMonitor(PinEdgeDockingMath.ResolveTargetMonitor(item.PhysicalBounds, monitors), dockMonitor)
                    ? item.PhysicalBounds.Top + (item.PhysicalBounds.Height / 2)
                    : clampedPreDock.Top + (clampedPreDock.Height / 2);

                resolvedCurrentBounds = PinEdgeShelfMath.ComputeShelfHandleBounds(resolvedDockEdge, resolvedPreferredCenterY, dockMonitor);
                targetMonitor = dockMonitor;
            }
            else
            {
                resolvedDockEdge = PinDockEdge.None;
                PixelRect rawCurrent = !item.PhysicalBounds.IsEmpty ? item.PhysicalBounds : fallbackBounds;
                resolvedCurrentBounds = PinEdgeDockingMath.ClampBoundsToAvailableMonitors(rawCurrent, monitors, out targetMonitor);
            }

            PinPlacementResult placement = new(resolvedCurrentBounds, safeScale);
            PinWindow window = new(image, placement, targetMonitor.ScaleX, targetMonitor.ScaleY, _windowCallbacks);
            window.RestoreLiveStateFromSnapshot(
                item,
                resolvedCurrentBounds,
                clampedPreCollapseBounds,
                resolvedPreDockBounds,
                resolvedDockEdge);
            window.Closed += OnPinWindowClosed;
            _activeWindows.Add(window);
            if (resolvedDockEdge is PinDockEdge.Left or PinDockEdge.Right)
            {
                RegisterRestoredPinInEdgeShelf(window, targetMonitor, resolvedDockEdge, resolvedPreferredCenterY);
            }
            else
            {
                window.Present(activate: false);
            }

            restoredCount++;
        }

        if (restoredCount > 0)
        {
            NotifyLiveStateChanged();
        }

        return restoredCount;
    }

    private static PixelRect ComputeFallbackRestoredBounds(
        CapturedImage image,
        double scale,
        IReadOnlyList<MonitorInfo> monitors)
    {
        MonitorInfo primary = PinEdgeDockingMath.ResolveTargetMonitor(PixelRect.Empty, monitors);
        PixelRect workArea = PinEdgeDockingMath.GetEffectiveWorkArea(primary);

        int contentW = Math.Max(PinWindowMath.MinContentPixels, (int)Math.Round(image.Width * scale, MidpointRounding.AwayFromZero));
        int contentH = Math.Max(PinWindowMath.MinContentPixels, (int)Math.Round(image.Height * scale, MidpointRounding.AwayFromZero));
        int windowW = contentW + (PinWindow.BorderPhysicalPixels * 2);
        int windowH = contentH + (PinWindow.BorderPhysicalPixels * 2);

        int rawLeft = workArea.Left + ((workArea.Width - windowW) / 2);
        int rawTop = workArea.Top + ((workArea.Height - windowH) / 2);
        return PinEdgeDockingMath.ClampBoundsToAvailableMonitors(
            new PixelRect(rawLeft, rawTop, windowW, windowH),
            monitors,
            out _);
    }

    private static double SanitizeRestoreScale(double scale)
    {
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0d)
        {
            return 1.0;
        }

        return Math.Clamp(scale, PinWindowMath.AbsoluteMinScale, PinWindowMath.MaxScale);
    }
}
