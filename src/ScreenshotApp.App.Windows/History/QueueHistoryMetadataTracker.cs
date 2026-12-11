using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Queue;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 队列项附加来源窗口归属（用于双贴图对比窗等组合来源入队时的隐私重估）。
/// </summary>
public sealed record QueueHistorySourceAttribution(
    string SourceWindowTitle,
    string SourceProcessName);

/// <summary>
/// 单条连拍队列项的轻量纯内存历史元信息（随队列移除/清空立即清理，零持久化残留）。
/// </summary>
public sealed record QueueItemHistoryMetadata(
    string SourceWindowTitle,
    string SourceProcessName,
    bool IsExcludedFromHistory,
    int RedactionCount,
    IReadOnlyList<QueueHistorySourceAttribution>? AdditionalSources = null);

/// <summary>
/// 连拍智能拼图（一键美化或进美化预览）聚合后的历史隐私判定与脱敏计数。
/// </summary>
public sealed record CollageHistoryEvaluation(
    bool ShouldSkipHistory,
    int TotalRedactionCount,
    HistoryPinBinding? PreviewHistoryBinding);

/// <summary>
/// 按 StagingQueueItem.Id 维护轻量内存队列历史元信息：
/// - 覆盖截屏、滚动长截图、贴图单张/批量、美化预览、双图对比与历史画廊复现全部入队路径；
/// - 随 StagingQueueController.Changed 自动清理已移除/清空项，绝不残留敏感窗口标题；
/// - 在 QueueDockManager 交付作用域内临时承接 ClearQueueAfterDelivery 移除项，交付结束立即清空；
/// - 统一提供捕获瞬间排除态冻结与拼图聚合隐私重估，确保五重隐私护栏与已脱敏计数 100% 同构。
/// </summary>
public sealed class QueueHistoryMetadataTracker : IDisposable
{
    private readonly StagingQueueController _stagingQueue;
    private readonly object _syncRoot = new();
    private readonly Dictionary<Guid, QueueItemHistoryMetadata> _active = [];
    private readonly Dictionary<Guid, QueueItemHistoryMetadata> _removedDuringDelivery = [];
    private int _deliveryScopeDepth;
    private int _disposed;

    public QueueHistoryMetadataTracker(StagingQueueController stagingQueue)
    {
        ArgumentNullException.ThrowIfNull(stagingQueue);
        _stagingQueue = stagingQueue;
        _stagingQueue.Changed += OnStagingQueueChanged;
    }

    internal int TrackedCount
    {
        get
        {
            lock (_syncRoot)
            {
                return _active.Count;
            }
        }
    }

    internal int PendingDeliveryRemovedCount
    {
        get
        {
            lock (_syncRoot)
            {
                return _removedDuringDelivery.Count;
            }
        }
    }

    public static bool ShouldExcludeAtCaptureMoment(
        HistoryCoordinator? coordinator,
        HistoryPreferences? preferences,
        string? sourceWindowTitle,
        string? sourceProcessName,
        HistoryPinBinding? sourceBinding = null,
        bool bypassHistory = false)
    {
        if (bypassHistory || sourceBinding is { IsExcludedFromHistory: true })
        {
            return true;
        }

        HistoryPreferences normalized = (preferences ?? new HistoryPreferences()).Normalize();
        if (!normalized.Enabled || coordinator is null || !coordinator.IsEnabled || coordinator.IsPaused)
        {
            return true;
        }

        return HistoryPrivacyFilter.Evaluate(sourceWindowTitle, sourceProcessName, normalized).ShouldSkip;
    }

    public static HistoryPinBinding? CreateCaptureMomentHistoryBinding(
        HistoryCoordinator? coordinator,
        HistoryPreferences? preferences,
        string? sourceWindowTitle,
        string? sourceProcessName,
        bool bypassHistory = false)
    {
        if (!ShouldExcludeAtCaptureMoment(
            coordinator,
            preferences,
            sourceWindowTitle,
            sourceProcessName,
            sourceBinding: null,
            bypassHistory: bypassHistory))
        {
            return null;
        }

        HistoryPinBinding excluded = new();
        excluded.MarkExcludedFromHistory();
        return excluded;
    }

    public static QueueItemHistoryMetadata CreateItemMetadata(
        HistoryCoordinator? coordinator,
        HistoryPreferences? preferences,
        string? sourceWindowTitle,
        string? sourceProcessName,
        int redactionCount = 0,
        HistoryPinBinding? sourceBinding = null,
        bool bypassHistory = false,
        IReadOnlyList<QueueHistorySourceAttribution>? additionalSources = null)
    {
        HistoryPreferences normalized = (preferences ?? new HistoryPreferences()).Normalize();
        bool excluded = ShouldExcludeAtCaptureMoment(
            coordinator,
            normalized,
            sourceWindowTitle,
            sourceProcessName,
            sourceBinding,
            bypassHistory);

        if (!excluded && additionalSources is { Count: > 0 })
        {
            for (int i = 0; i < additionalSources.Count; i++)
            {
                QueueHistorySourceAttribution extra = additionalSources[i];
                if (HistoryPrivacyFilter.Evaluate(extra.SourceWindowTitle, extra.SourceProcessName, normalized).ShouldSkip)
                {
                    excluded = true;
                    break;
                }
            }
        }

        QueueHistorySourceAttribution[]? sourcesCopy = additionalSources is { Count: > 0 }
            ? [.. additionalSources]
            : null;

        return new QueueItemHistoryMetadata(
            SourceWindowTitle: sourceWindowTitle ?? string.Empty,
            SourceProcessName: sourceProcessName ?? string.Empty,
            IsExcludedFromHistory: excluded,
            RedactionCount: Math.Max(0, redactionCount),
            AdditionalSources: sourcesCopy);
    }

    public void BeginDeliveryScope()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        lock (_syncRoot)
        {
            _deliveryScopeDepth++;
        }
    }

    public void EndDeliveryScope()
    {
        lock (_syncRoot)
        {
            if (_deliveryScopeDepth > 0)
            {
                _deliveryScopeDepth--;
            }

            if (_deliveryScopeDepth == 0)
            {
                _removedDuringDelivery.Clear();
            }
        }
    }

    public void RecordItem(Guid itemId, QueueItemHistoryMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        if (itemId == Guid.Empty || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!_stagingQueue.TryGetById(itemId, out _))
        {
            return;
        }

        QueueItemHistoryMetadata normalized = metadata with
        {
            SourceWindowTitle = metadata.SourceWindowTitle ?? string.Empty,
            SourceProcessName = metadata.SourceProcessName ?? string.Empty,
            RedactionCount = Math.Max(0, metadata.RedactionCount)
        };

        lock (_syncRoot)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _active[itemId] = normalized;
            }
        }
    }

    public CollageHistoryEvaluation EvaluateCollageHistory(
        IReadOnlyList<Guid> itemIds,
        HistoryCoordinator? coordinator,
        HistoryPreferences? currentPreferences,
        bool freezePreviewBinding = false)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        HistoryPreferences normalized = (currentPreferences ?? new HistoryPreferences()).Normalize();
        bool shouldSkip = !normalized.Enabled || coordinator is null || !coordinator.IsEnabled || coordinator.IsPaused;

        List<QueueItemHistoryMetadata>? matched = null;
        if (itemIds.Count > 0)
        {
            lock (_syncRoot)
            {
                for (int i = 0; i < itemIds.Count; i++)
                {
                    Guid id = itemIds[i];
                    if (_active.TryGetValue(id, out QueueItemHistoryMetadata? found) ||
                        _removedDuringDelivery.TryGetValue(id, out found))
                    {
                        matched ??= new List<QueueItemHistoryMetadata>(itemIds.Count);
                        matched.Add(found);
                    }
                }
            }
        }

        long redactionSum = 0;
        if (matched is not null)
        {
            for (int i = 0; i < matched.Count; i++)
            {
                QueueItemHistoryMetadata item = matched[i];
                redactionSum += Math.Max(0, item.RedactionCount);

                if (shouldSkip)
                {
                    continue;
                }

                if (item.IsExcludedFromHistory ||
                    HistoryPrivacyFilter.Evaluate(item.SourceWindowTitle, item.SourceProcessName, normalized).ShouldSkip)
                {
                    shouldSkip = true;
                    continue;
                }

                if (item.AdditionalSources is { Count: > 0 } extras)
                {
                    for (int j = 0; j < extras.Count; j++)
                    {
                        if (HistoryPrivacyFilter.Evaluate(extras[j].SourceWindowTitle, extras[j].SourceProcessName, normalized).ShouldSkip)
                        {
                            shouldSkip = true;
                            break;
                        }
                    }
                }
            }
        }

        int clampedRedactions = (int)Math.Min(int.MaxValue, redactionSum);
        HistoryPinBinding? previewBinding = null;
        if (freezePreviewBinding && shouldSkip)
        {
            previewBinding = new HistoryPinBinding();
            previewBinding.MarkExcludedFromHistory();
        }

        return new CollageHistoryEvaluation(shouldSkip, clampedRedactions, previewBinding);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stagingQueue.Changed -= OnStagingQueueChanged;
        lock (_syncRoot)
        {
            _active.Clear();
            _removedDuringDelivery.Clear();
            _deliveryScopeDepth = 0;
        }
    }

    private void OnStagingQueueChanged(object? sender, StagingQueueChangedEventArgs e)
    {
        lock (_syncRoot)
        {
            if (_active.Count == 0)
            {
                return;
            }

            switch (e.Kind)
            {
                case QueueChangeKind.Cleared:
                    if (_deliveryScopeDepth > 0)
                    {
                        foreach (KeyValuePair<Guid, QueueItemHistoryMetadata> pair in _active)
                        {
                            _removedDuringDelivery[pair.Key] = pair.Value;
                        }
                    }

                    _active.Clear();
                    break;

                case QueueChangeKind.ItemRemoved when e.AffectedItem is not null:
                    if (_active.Remove(e.AffectedItem.Id, out QueueItemHistoryMetadata? removed) &&
                        _deliveryScopeDepth > 0)
                    {
                        _removedDuringDelivery[e.AffectedItem.Id] = removed;
                    }

                    break;

                case QueueChangeKind.ItemsRemoved:
                case QueueChangeKind.ItemAdded:
                    PruneStaleActiveItemsLocked(e.Items);
                    break;
            }
        }
    }

    private void PruneStaleActiveItemsLocked(IReadOnlyList<StagingQueueItem> activeSnapshot)
    {
        if (activeSnapshot.Count == 0)
        {
            if (_deliveryScopeDepth > 0)
            {
                foreach (KeyValuePair<Guid, QueueItemHistoryMetadata> pair in _active)
                {
                    _removedDuringDelivery[pair.Key] = pair.Value;
                }
            }

            _active.Clear();
            return;
        }

        HashSet<Guid> activeIds = new(activeSnapshot.Count);
        for (int i = 0; i < activeSnapshot.Count; i++)
        {
            _ = activeIds.Add(activeSnapshot[i].Id);
        }

        List<Guid>? staleIds = null;
        foreach (Guid key in _active.Keys)
        {
            if (!activeIds.Contains(key))
            {
                staleIds ??= [];
                staleIds.Add(key);
            }
        }

        if (staleIds is null)
        {
            return;
        }

        for (int i = 0; i < staleIds.Count; i++)
        {
            Guid id = staleIds[i];
            if (_active.Remove(id, out QueueItemHistoryMetadata? removed) && _deliveryScopeDepth > 0)
            {
                _removedDuringDelivery[id] = removed;
            }
        }
    }
}
