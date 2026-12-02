using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 同显示器同侧外缘聚合贴边收纳窗（PinEdgeShelfWindow）按需生命周期编排（partial class）：
/// - 0 → 1 按需懒创建，1 → 0 立即销毁置空（静默态 0 窗口、0 内存占用）；
/// - 完整协同批量显隐（Shift+F3）、外部关闭摘除、全部关闭销毁与多屏拓扑变化防接缝迁移。
/// </summary>
public sealed partial class PinWindowManager
{
    private readonly record struct PinEdgeShelfKey(string MonitorKey, PinDockEdge Edge);

    private readonly Dictionary<PinEdgeShelfKey, PinEdgeShelfWindow> _edgeShelves = [];
    private readonly Dictionary<PinWindow, PinEdgeShelfKey> _dockedWindowShelfMap = [];

    internal int ActiveEdgeShelfCount => _edgeShelves.Count;

    internal IReadOnlyList<PinEdgeShelfWindow> ActiveEdgeShelves => _edgeShelves.Values.ToArray();

    internal PinEdgeShelfWindow? FindEdgeShelfForPin(PinWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_dockedWindowShelfMap.TryGetValue(window, out PinEdgeShelfKey key) &&
            _edgeShelves.TryGetValue(key, out PinEdgeShelfWindow? shelf))
        {
            return shelf;
        }

        return null;
    }

    private PixelRect RegisterPinInEdgeShelf(
        PinWindow window,
        MonitorInfo targetMonitor,
        PinDockEdge edge,
        int preferredCenterY,
        bool insertFirst = true)
    {
        DetachPinFromEdgeShelf(window);

        PinEdgeShelfKey key = CreateShelfKey(targetMonitor, edge);
        if (!_edgeShelves.TryGetValue(key, out PinEdgeShelfWindow? shelf) || shelf.IsClosed)
        {
            shelf = new PinEdgeShelfWindow(edge, targetMonitor, preferredCenterY, CreateShelfCallbacks());
            if (_areAllHidden)
            {
                shelf.HideForBatchVisibility();
            }

            _edgeShelves[key] = shelf;
        }

        PixelRect handleBounds = PinEdgeShelfMath.ComputeShelfHandleBounds(edge, shelf.PreferredCenterY, targetMonitor);
        window.HideForEdgeShelf(edge, handleBounds);
        _dockedWindowShelfMap[window] = key;
        shelf.AddPin(window, insertFirst);

        PixelRect latestHandleBounds = shelf.IsDrawerExpanded
            ? PinEdgeShelfMath.ComputeShelfHandleBounds(edge, shelf.PreferredCenterY, targetMonitor)
            : shelf.CurrentPhysicalBounds;
        window.SyncDockedShelfBounds(edge, latestHandleBounds);
        return latestHandleBounds;
    }

    private void RegisterRestoredPinInEdgeShelf(
        PinWindow window,
        MonitorInfo targetMonitor,
        PinDockEdge edge,
        int preferredCenterY)
    {
        PinEdgeShelfKey key = CreateShelfKey(targetMonitor, edge);
        if (!_edgeShelves.TryGetValue(key, out PinEdgeShelfWindow? shelf) || shelf.IsClosed)
        {
            shelf = new PinEdgeShelfWindow(edge, targetMonitor, preferredCenterY, CreateShelfCallbacks());
            _edgeShelves[key] = shelf;
        }

        window.PrepareHiddenForEdgeShelf();
        _dockedWindowShelfMap[window] = key;
        shelf.AddPin(window, insertFirst: false);

        PixelRect latestHandleBounds = PinEdgeShelfMath.ComputeShelfHandleBounds(edge, shelf.PreferredCenterY, targetMonitor);
        window.SyncDockedShelfBounds(edge, latestHandleBounds);
    }

    private void DetachPinFromEdgeShelf(PinWindow window)
    {
        if (!_dockedWindowShelfMap.TryGetValue(window, out PinEdgeShelfKey key))
        {
            return;
        }

        _ = _dockedWindowShelfMap.Remove(window);

        if (!_edgeShelves.TryGetValue(key, out PinEdgeShelfWindow? shelf))
        {
            return;
        }

        _ = shelf.RemovePin(window);
        if (shelf.ItemCount == 0)
        {
            _ = _edgeShelves.Remove(key);
            DisposeShelfQuietly(shelf);
        }
    }

    private void CloseAllEdgeShelves()
    {
        PinEdgeShelfWindow[] snapshot = _edgeShelves.Values.ToArray();
        _edgeShelves.Clear();
        _dockedWindowShelfMap.Clear();

        for (int i = 0; i < snapshot.Length; i++)
        {
            DisposeShelfQuietly(snapshot[i]);
        }
    }

    private void SetAllEdgeShelvesHidden(bool hidden)
    {
        PinEdgeShelfWindow[] snapshot = _edgeShelves.Values.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (hidden)
            {
                snapshot[i].HideForBatchVisibility();
            }
            else
            {
                snapshot[i].RestoreFromBatchVisibility();
            }
        }
    }

    private void RefreshAllEdgeShelfDisplays()
    {
        PinEdgeShelfWindow[] snapshot = _edgeShelves.Values.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].RefreshDisplay();
        }
    }

    private PinEdgeShelfCallbacks CreateShelfCallbacks()
    {
        return new PinEdgeShelfCallbacks
        {
            ResolveTargetMonitor = ResolveMonitorForShelf,
            RequestUndockPin = HandleShelfUndockSingleRequested,
            RequestUndockAll = HandleShelfUndockAllRequested,
            RequestClosePin = HandleShelfCloseSingleRequested,
            RequestCloseAll = HandleShelfCloseAllRequested,
            HandleBoundsUpdated = HandleShelfBoundsUpdated
        };
    }

    private MonitorInfo ResolveMonitorForShelf(PinEdgeShelfWindow shelf)
    {
        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        if (TryFindShelfKey(shelf, out PinEdgeShelfKey key))
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                if (string.Equals(PinEdgeShelfMath.BuildMonitorIdentityKey(monitors[i]), key.MonitorKey, StringComparison.Ordinal))
                {
                    return monitors[i];
                }
            }
        }

        return PinEdgeDockingMath.ResolveTargetMonitor(shelf.CurrentPhysicalBounds, monitors);
    }

    private void HandleShelfUndockSingleRequested(PinEdgeShelfWindow shelf, PinWindow pin)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = UndockWindow(pin, releaseOverride: null, activate: true);
    }

    private void HandleShelfUndockAllRequested(PinEdgeShelfWindow shelf)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        PinWindow[] pins = shelf.Items.ToArray();
        int undocked = 0;
        for (int i = 0; i < pins.Length; i++)
        {
            if (UndockWindowInternal(pins[i], releaseOverride: null, activate: i == 0))
            {
                undocked++;
            }
        }

        if (undocked > 0)
        {
            NotifyLiveStateChanged();
        }
    }

    private void HandleShelfCloseSingleRequested(PinEdgeShelfWindow shelf, PinWindow pin)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            pin.Close();
        }
        catch
        {
            DetachPinFromEdgeShelf(pin);
        }
    }

    private void HandleShelfCloseAllRequested(PinEdgeShelfWindow shelf)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        PinWindow[] pins = shelf.Items.ToArray();
        for (int i = 0; i < pins.Length; i++)
        {
            try
            {
                pins[i].Close();
            }
            catch
            {
                DetachPinFromEdgeShelf(pins[i]);
            }
        }
    }
}
