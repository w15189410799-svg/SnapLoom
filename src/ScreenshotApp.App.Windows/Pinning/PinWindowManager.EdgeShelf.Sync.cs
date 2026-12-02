using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳窗的多屏拓扑迁徙、贴图坐标同步与安全销毁辅助（partial class）。
/// </summary>
public sealed partial class PinWindowManager
{
    private void HandleShelfBoundsUpdated(PinEdgeShelfWindow shelf, PixelRect handleBounds)
    {
        if (Volatile.Read(ref _disposed) != 0 || shelf.IsClosed || shelf.ItemCount == 0)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        MonitorInfo currentMonitor = ResolveMonitorForShelf(shelf);
        PinDockEdge currentEdge = shelf.DockEdge;

        // 若多屏拓扑变化导致原外侧边变为双屏共享接缝，自动将整个把手及收纳贴图迁移至最近外侧物理边。
        if (!PinEdgeDockingMath.IsOuterEdgeDockable(currentMonitor, currentEdge, monitors))
        {
            PinOuterDockTarget fallback = PinEdgeDockingMath.ResolveNearestOuterDockTarget(handleBounds, monitors);
            MigrateShelfToOuterTarget(shelf, fallback.Monitor, fallback.Edge, shelf.PreferredCenterY);
            return;
        }

        SyncShelfPinsBounds(shelf, currentEdge, handleBounds);
    }

    private void MigrateShelfToOuterTarget(
        PinEdgeShelfWindow sourceShelf,
        MonitorInfo targetMonitor,
        PinDockEdge targetEdge,
        int preferredCenterY)
    {
        PinWindow[] pins = sourceShelf.Items.ToArray();
        if (pins.Length == 0)
        {
            return;
        }

        PinEdgeShelfKey nextKey = CreateShelfKey(targetMonitor, targetEdge);
        if (TryFindShelfKey(sourceShelf, out PinEdgeShelfKey oldKey))
        {
            if (oldKey == nextKey)
            {
                PixelRect sameHandle = PinEdgeShelfMath.ComputeShelfHandleBounds(targetEdge, sourceShelf.PreferredCenterY, targetMonitor);
                SyncShelfPinsBounds(sourceShelf, targetEdge, sameHandle);
                return;
            }

            _ = _edgeShelves.Remove(oldKey);
        }

        if (_edgeShelves.TryGetValue(nextKey, out PinEdgeShelfWindow? existingTarget) &&
            !ReferenceEquals(existingTarget, sourceShelf) &&
            !existingTarget.IsClosed)
        {
            DisposeShelfQuietly(sourceShelf);
            for (int i = 0; i < pins.Length; i++)
            {
                _dockedWindowShelfMap[pins[i]] = nextKey;
                existingTarget.AddPin(pins[i], insertFirst: false);
            }

            PixelRect targetHandle = PinEdgeShelfMath.ComputeShelfHandleBounds(targetEdge, existingTarget.PreferredCenterY, targetMonitor);
            SyncShelfPinsBounds(existingTarget, targetEdge, targetHandle);
            NotifyLiveStateChanged();
            return;
        }

        _edgeShelves[nextKey] = sourceShelf;
        for (int i = 0; i < pins.Length; i++)
        {
            _dockedWindowShelfMap[pins[i]] = nextKey;
        }

        sourceShelf.UpdateDockPlacement(targetEdge, targetMonitor, preferredCenterY);
        PixelRect updatedHandle = PinEdgeShelfMath.ComputeShelfHandleBounds(targetEdge, sourceShelf.PreferredCenterY, targetMonitor);
        SyncShelfPinsBounds(sourceShelf, targetEdge, updatedHandle);
        NotifyLiveStateChanged();
    }

    private bool TryFindShelfKey(PinEdgeShelfWindow shelf, out PinEdgeShelfKey key)
    {
        foreach (KeyValuePair<PinEdgeShelfKey, PinEdgeShelfWindow> pair in _edgeShelves)
        {
            if (ReferenceEquals(pair.Value, shelf))
            {
                key = pair.Key;
                return true;
            }
        }

        key = default;
        return false;
    }

    private static void SyncShelfPinsBounds(PinEdgeShelfWindow shelf, PinDockEdge edge, PixelRect handleBounds)
    {
        IReadOnlyList<PinWindow> pins = shelf.Items;
        for (int i = 0; i < pins.Count; i++)
        {
            pins[i].SyncDockedShelfBounds(edge, handleBounds);
        }
    }

    private static PinEdgeShelfKey CreateShelfKey(MonitorInfo monitor, PinDockEdge edge)
    {
        return new PinEdgeShelfKey(PinEdgeShelfMath.BuildMonitorIdentityKey(monitor), edge);
    }

    private static void DisposeShelfQuietly(PinEdgeShelfWindow shelf)
    {
        try
        {
            shelf.CloseForDisposal();
        }
        catch
        {
            // 忽略已关闭聚合把手窗的异常。
        }
    }
}
