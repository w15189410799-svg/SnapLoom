using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图批量导出入队快照条目（携带原始来源窗口/进程、历史排除绑定与已脱敏计数）。
/// </summary>
public sealed record PinQueueSnapshotItem(
    CapturedImage Image,
    PinQueueEnqueueContext Context);

/// <summary>
/// 贴图管理器批量编排能力：全局显隐、一键解除全部穿透、实时穿透计数与批量打包导出入队（partial class）。
/// </summary>
public sealed partial class PinWindowManager
{
    private bool _areAllHidden;

    public event Action? LiveStateChanged;

    public bool AreAllHidden => _areAllHidden && _activeWindows.Count > 0;

    public int ClickThroughCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _activeWindows.Count; i++)
            {
                if (_activeWindows[i].IsClickThrough)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>
    /// 统一隐藏或恢复显示所有存活贴图（不销毁窗口，完整保留位置、倍率、透明度、穿透态与缩略态）。
    /// </summary>
    public void SetAllHidden(bool hidden)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_activeWindows.Count == 0)
        {
            _areAllHidden = false;
            return;
        }

        _areAllHidden = hidden;
        PinWindow[] snapshot = _activeWindows.ToArray();

        if (hidden)
        {
            SetAllEdgeShelvesHidden(true);
            foreach (PinWindow window in snapshot)
            {
                window.HideForBatchVisibility();
            }
        }
        else
        {
            foreach (PinWindow window in snapshot)
            {
                window.RestoreFromBatchVisibility();
            }

            SetAllEdgeShelvesHidden(false);
        }

        NotifyLiveStateChanged();
    }

    /// <summary>
    /// 一键切换全部存活贴图的可见状态；无存活贴图时安全返回 false。
    /// </summary>
    public bool ToggleAllVisibility()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_activeWindows.Count == 0)
        {
            _areAllHidden = false;
            return false;
        }

        bool nextHidden = !_areAllHidden;
        SetAllHidden(nextHidden);
        return nextHidden;
    }

    /// <summary>
    /// 一键解除所有存活贴图的鼠标穿透状态，对可见且被解除的贴图弹出短暂提示“已解除穿透”，返回本次解除数量。
    /// </summary>
    public int DisableAllClickThrough()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        int disabledCount = 0;
        bool showBadge = !AreAllHidden;
        PinWindow[] snapshot = _activeWindows.ToArray();

        foreach (PinWindow window in snapshot)
        {
            if (window.IsClickThrough)
            {
                window.SetClickThrough(false, showBadge: showBadge, customBadgeText: "已解除穿透");
                disabledCount++;
            }
        }

        if (disabledCount > 0)
        {
            RefreshAllEdgeShelfDisplays();
            NotifyLiveStateChanged();
        }

        return disabledCount;
    }

    /// <summary>
    /// 按当前存活顺序导出所有贴图的最新图像快照（包含旋转/翻转后的结果）供一键打包入队。
    /// </summary>
    public IReadOnlyList<CapturedImage> GetSnapshotImagesForQueue()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_activeWindows.Count == 0)
        {
            return [];
        }

        List<CapturedImage> snapshots = new(_activeWindows.Count);
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            snapshots.Add(_activeWindows[i].CurrentImage);
        }

        return snapshots;
    }

    /// <summary>
    /// 按当前存活顺序导出所有贴图的最新图像快照及历史来源元信息供一键打包入队。
    /// </summary>
    public IReadOnlyList<PinQueueSnapshotItem> GetSnapshotItemsForQueue()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_activeWindows.Count == 0)
        {
            return [];
        }

        List<PinQueueSnapshotItem> snapshots = new(_activeWindows.Count);
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            PinWindow pin = _activeWindows[i];
            snapshots.Add(new PinQueueSnapshotItem(
                pin.CurrentImage,
                new PinQueueEnqueueContext(
                    pin.SourceWindowTitle,
                    pin.SourceProcessName,
                    pin.HistoryBinding,
                    pin.CountCurrentRedactions())));
        }

        return snapshots;
    }

    private MonitorInfo? ResolveMonitorForBounds(PixelRect bounds)
    {
        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        return monitors.Count == 0 ? null : ResolveMonitorByIntersection(bounds, monitors);
    }

    private void OnPinWindowClickThroughStateChanged(PinWindow window, bool enabled)
    {
        NotifyLiveStateChanged();
    }

    private void OnPinWindowMarkerChanged(PinWindow window)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        PinEdgeShelfWindow? shelf = FindEdgeShelfForPin(window);
        shelf?.RefreshDisplay();
        NotifyLiveStateChanged();
    }

    private int AllocateNextMarkerNumber()
    {
        PinMarker[] existing = new PinMarker[_activeWindows.Count];
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            existing[i] = _activeWindows[i].Marker;
        }

        return Core.Pinning.PinMarkerHelper.AllocateNextNumber(existing);
    }

    private void NotifyLiveStateChanged()
    {
        LiveStateChanged?.Invoke();
    }
}
