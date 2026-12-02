using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Queue;

/// <summary>
/// 连拍队列中的单条不可变截图项元数据（持有落盘路径与轻量缩略图，不常驻大尺寸原始 BGRA 缓冲）。
/// </summary>
public sealed record StagingQueueItem(
    Guid Id,
    long SequenceNumber,
    DateTimeOffset CapturedAt,
    PixelRect SourceBounds,
    int Width,
    int Height,
    string FilePath,
    int PngByteLength,
    int ThumbnailWidth,
    int ThumbnailHeight,
    ReadOnlyMemory<byte> ThumbnailPngBytes)
{
    public bool HasThumbnail => !ThumbnailPngBytes.IsEmpty;
}

/// <summary>
/// 队列变更事件参数（携带单调递增版本号与只读快照，供 UI 层线程安全有序刷新）。
/// </summary>
public sealed class StagingQueueChangedEventArgs(
    QueueChangeKind kind,
    IReadOnlyList<StagingQueueItem> items,
    StagingQueueItem? affectedItem = null,
    int oldIndex = -1,
    int newIndex = -1,
    long version = 0) : EventArgs
{
    public QueueChangeKind Kind { get; } = kind;

    public IReadOnlyList<StagingQueueItem> Items { get; } = items;

    public StagingQueueItem? AffectedItem { get; } = affectedItem;

    public int OldIndex { get; } = oldIndex;

    public int NewIndex { get; } = newIndex;

    public long Version { get; } = version;
}

/// <summary>
/// 多图连拍暂存队列纯状态机（线程安全，无 UI / Win32 依赖）：
/// - 支持入队（含容量上限控制）、按索引/ID/批量 ID 删除、拖拽重排（Move / MoveById / Swap）、一键清空；
/// - 入队落盘与缓存清理通过互斥边界严格串行，避免活跃/在途文件被误删、Reject 遗留孤儿文件或 EvictOldest 倒序；
/// - Changed 事件按单调递增版本号在锁外有序派发，防止并发变更时旧快照覆盖新状态；
/// - 删除与清空绝不立即删除磁盘缓存文件，而是结合近期交付保护窗口执行安全延迟清理。
/// </summary>
public sealed class StagingQueueController
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IQueueImageStore _imageStore;
    private readonly StagingQueueOptions _options;
    private readonly TimeProvider _timeProvider;

    // 严格加锁顺序：_ioGate -> _syncRoot，绝不反向获取，且绝不在持锁时触发外部 Changed 订阅回调。
    private readonly object _ioGate = new();
    private readonly object _syncRoot = new();
    private readonly List<StagingQueueItem> _items = [];
    private readonly Dictionary<string, long> _deliveredFileTimestamps = new(PathComparer);
    private readonly Queue<StagingQueueChangedEventArgs> _pendingEvents = new();

    private long _nextSequenceNumber = 1;
    private long _version;
    private bool _isDispatchingEvents;

    public StagingQueueController(
        IQueueImageStore imageStore,
        StagingQueueOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(imageStore);

        _imageStore = imageStore;
        _options = options ?? new StagingQueueOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event EventHandler<StagingQueueChangedEventArgs>? Changed;

    public StagingQueueOptions Options => _options;

    public long Version
    {
        get
        {
            lock (_syncRoot)
            {
                return _version;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_syncRoot)
            {
                return _items.Count;
            }
        }
    }

    public bool IsEmpty => Count == 0;

    public bool IsFull
    {
        get
        {
            lock (_syncRoot)
            {
                return _items.Count >= _options.MaxItems;
            }
        }
    }

    public StagingQueuePhase Phase
    {
        get
        {
            lock (_syncRoot)
            {
                if (_items.Count == 0)
                {
                    return StagingQueuePhase.Empty;
                }

                return _items.Count >= _options.MaxItems
                    ? StagingQueuePhase.Full
                    : StagingQueuePhase.Staging;
            }
        }
    }

    public IReadOnlyList<StagingQueueItem> GetItemsSnapshot()
    {
        lock (_syncRoot)
        {
            return _items.Count == 0 ? [] : _items.ToArray();
        }
    }

    public IReadOnlyList<string> GetFilePathsSnapshot()
    {
        lock (_syncRoot)
        {
            if (_items.Count == 0)
            {
                return [];
            }

            string[] paths = new string[_items.Count];
            for (int i = 0; i < _items.Count; i++)
            {
                paths[i] = _items[i].FilePath;
            }

            return paths;
        }
    }

    public bool TryGetById(Guid id, out StagingQueueItem? item)
    {
        lock (_syncRoot)
        {
            foreach (StagingQueueItem current in _items)
            {
                if (current.Id == id)
                {
                    item = current;
                    return true;
                }
            }

            item = null;
            return false;
        }
    }

    public int IndexOf(Guid id)
    {
        lock (_syncRoot)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Id == id)
                {
                    return i;
                }
            }

            return -1;
        }
    }

    public StagingQueueItem Enqueue(CapturedImage image, ReadOnlySpan<byte> preEncodedPng = default)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (!TryEnqueue(image, out StagingQueueItem? item, preEncodedPng) || item is null)
        {
            throw new InvalidOperationException(
                $"Staging queue has reached its maximum capacity of {_options.MaxItems} items.");
        }

        return item;
    }

    public bool TryEnqueue(CapturedImage image, out StagingQueueItem? item, ReadOnlySpan<byte> preEncodedPng = default)
    {
        ArgumentNullException.ThrowIfNull(image);

        // 快速路径：Reject 模式下若队列已满，避免无谓的 PNG / 缩略图编码开销。
        lock (_syncRoot)
        {
            if (_items.Count >= _options.MaxItems && _options.OverflowPolicy == QueueOverflowPolicy.Reject)
            {
                item = null;
                return false;
            }
        }

        // 纯内存 CPU 编码在锁外执行，不涉及磁盘落盘或序号分配。
        byte[] pngBytes = preEncodedPng.IsEmpty
            ? ImageCodec.EncodePng(image)
            : preEncodedPng.ToArray();

        int thumbnailMaxEdge = _options.ThumbnailMaxEdge;
        ThumbnailData? thumbnail = thumbnailMaxEdge > 0
            ? ImageThumbnailGenerator.GeneratePng(image, thumbnailMaxEdge)
            : null;

        StagingQueueItem newItem;

        // 持 _ioGate 严格串行化「容量确认 -> 落盘 -> 登记队列」与 PruneCache，
        // 彻底杜绝：活跃/在途文件被 Prune 误删、Reject 模式下落盘孤儿文件、EvictOldest 序号倒置。
        lock (_ioGate)
        {
            long candidateSequence;
            lock (_syncRoot)
            {
                if (_items.Count >= _options.MaxItems && _options.OverflowPolicy == QueueOverflowPolicy.Reject)
                {
                    item = null;
                    return false;
                }

                candidateSequence = _nextSequenceNumber;
            }

            Guid itemId = Guid.NewGuid();
            DateTimeOffset capturedAt = _timeProvider.GetUtcNow();
            string filePath = _imageStore.SavePng(pngBytes, capturedAt, candidateSequence, itemId);

            newItem = new StagingQueueItem(
                Id: itemId,
                SequenceNumber: candidateSequence,
                CapturedAt: capturedAt,
                SourceBounds: image.SourceBounds,
                Width: image.Width,
                Height: image.Height,
                FilePath: filePath,
                PngByteLength: pngBytes.Length,
                ThumbnailWidth: thumbnail?.Width ?? 0,
                ThumbnailHeight: thumbnail?.Height ?? 0,
                ThumbnailPngBytes: thumbnail?.PngBytes ?? ReadOnlyMemory<byte>.Empty);

            lock (_syncRoot)
            {
                _nextSequenceNumber = candidateSequence + 1;

                while (_items.Count >= _options.MaxItems)
                {
                    StagingQueueItem evicted = _items[0];
                    _items.RemoveAt(0);
                    EnqueueEventLocked(
                        QueueChangeKind.ItemRemoved,
                        evicted,
                        oldIndex: 0,
                        newIndex: -1);
                }

                int insertIndex = _items.Count;
                _items.Add(newItem);
                EnqueueEventLocked(
                    QueueChangeKind.ItemAdded,
                    newItem,
                    oldIndex: -1,
                    newIndex: insertIndex);
            }
        }

        DrainPendingEvents();
        item = newItem;
        return true;
    }

    public StagingQueueItem RemoveAt(int index)
    {
        StagingQueueItem removed;

        lock (_syncRoot)
        {
            if (index < 0 || index >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index), index, "Index is out of range.");
            }

            removed = _items[index];
            _items.RemoveAt(index);
            EnqueueEventLocked(
                QueueChangeKind.ItemRemoved,
                removed,
                oldIndex: index,
                newIndex: -1);
        }

        DrainPendingEvents();
        return removed;
    }

    public bool RemoveById(Guid id)
    {
        lock (_syncRoot)
        {
            int index = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Id == id)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return false;
            }

            StagingQueueItem removed = _items[index];
            _items.RemoveAt(index);
            EnqueueEventLocked(
                QueueChangeKind.ItemRemoved,
                removed,
                oldIndex: index,
                newIndex: -1);
        }

        DrainPendingEvents();
        return true;
    }

    /// <summary>
    /// 按 ID 集合原子批量移除指定项（不删除磁盘文件，且保留交付期间并发新入队的截图）。
    /// </summary>
    public int RemoveByIds(IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        HashSet<Guid> targetIds = [.. ids];
        if (targetIds.Count == 0)
        {
            return 0;
        }

        int removedCount = 0;

        lock (_syncRoot)
        {
            if (_items.Count == 0)
            {
                return 0;
            }

            StagingQueueItem? singleRemoved = null;
            int singleRemovedIndex = -1;

            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (targetIds.Contains(_items[i].Id))
                {
                    singleRemoved = _items[i];
                    singleRemovedIndex = i;
                    _items.RemoveAt(i);
                    removedCount++;
                }
            }

            if (removedCount == 0)
            {
                return 0;
            }

            if (removedCount == 1)
            {
                EnqueueEventLocked(
                    QueueChangeKind.ItemRemoved,
                    singleRemoved,
                    oldIndex: singleRemovedIndex,
                    newIndex: -1);
            }
            else if (_items.Count == 0)
            {
                EnqueueEventLocked(QueueChangeKind.Cleared);
            }
            else
            {
                EnqueueEventLocked(QueueChangeKind.ItemsRemoved);
            }
        }

        DrainPendingEvents();
        return removedCount;
    }

    public bool Move(int fromIndex, int toIndex)
    {
        lock (_syncRoot)
        {
            if (fromIndex < 0 || fromIndex >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(fromIndex), fromIndex, "Source index is out of range.");
            }

            if (toIndex < 0 || toIndex >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(toIndex), toIndex, "Target index is out of range.");
            }

            if (fromIndex == toIndex)
            {
                return false;
            }

            StagingQueueItem moved = _items[fromIndex];
            _items.RemoveAt(fromIndex);
            _items.Insert(toIndex, moved);
            EnqueueEventLocked(
                QueueChangeKind.ItemReordered,
                moved,
                oldIndex: fromIndex,
                newIndex: toIndex);
        }

        DrainPendingEvents();
        return true;
    }

    public bool MoveById(Guid id, int toIndex)
    {
        lock (_syncRoot)
        {
            int fromIndex = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Id == id)
                {
                    fromIndex = i;
                    break;
                }
            }

            if (fromIndex < 0)
            {
                return false;
            }

            if (toIndex < 0 || toIndex >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(toIndex), toIndex, "Target index is out of range.");
            }

            if (fromIndex == toIndex)
            {
                return false;
            }

            StagingQueueItem moved = _items[fromIndex];
            _items.RemoveAt(fromIndex);
            _items.Insert(toIndex, moved);
            EnqueueEventLocked(
                QueueChangeKind.ItemReordered,
                moved,
                oldIndex: fromIndex,
                newIndex: toIndex);
        }

        DrainPendingEvents();
        return true;
    }

    public bool Swap(int firstIndex, int secondIndex)
    {
        lock (_syncRoot)
        {
            if (firstIndex < 0 || firstIndex >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(firstIndex), firstIndex, "First index is out of range.");
            }

            if (secondIndex < 0 || secondIndex >= _items.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(secondIndex), secondIndex, "Second index is out of range.");
            }

            if (firstIndex == secondIndex)
            {
                return false;
            }

            (_items[firstIndex], _items[secondIndex]) = (_items[secondIndex], _items[firstIndex]);
            EnqueueEventLocked(
                QueueChangeKind.ItemReordered,
                _items[secondIndex],
                oldIndex: firstIndex,
                newIndex: secondIndex);
        }

        DrainPendingEvents();
        return true;
    }

    /// <summary>
    /// 清空当前活跃队列（不立即删除磁盘文件，保留给目标软件异步读取并在后续安全延迟清理）。
    /// </summary>
    public int Clear()
    {
        int removedCount;

        lock (_syncRoot)
        {
            removedCount = _items.Count;
            if (removedCount == 0)
            {
                return 0;
            }

            _items.Clear();
            EnqueueEventLocked(QueueChangeKind.Cleared);
        }

        DrainPendingEvents();
        return removedCount;
    }

    /// <summary>
    /// 标记一批文件刚刚通过 CF_HDROP 或 AI 路径交付到剪贴板，在保护窗口期内免疫缓存清理。
    /// </summary>
    public void MarkFilesDelivered(IEnumerable<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        long nowTimestamp = _timeProvider.GetTimestamp();
        lock (_syncRoot)
        {
            foreach (string path in filePaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    _deliveredFileTimestamps[path] = nowTimestamp;
                }
            }
        }
    }

    /// <summary>
    /// 触发一次安全延迟清理：在 _ioGate 互斥边界内快照保护集合并执行清理，
    /// 保证与并发 TryEnqueue 落盘不交错，绝不误删在途或活跃文件。
    /// </summary>
    public QueueCachePruneResult PruneCache()
    {
        lock (_ioGate)
        {
            List<string> protectedPaths = [];

            lock (_syncRoot)
            {
                foreach (StagingQueueItem item in _items)
                {
                    protectedPaths.Add(item.FilePath);
                }

                if (_deliveredFileTimestamps.Count > 0)
                {
                    List<string>? expiredDelivered = null;
                    foreach (KeyValuePair<string, long> kvp in _deliveredFileTimestamps)
                    {
                        TimeSpan elapsed = _timeProvider.GetElapsedTime(kvp.Value);
                        if (elapsed < TimeSpan.Zero)
                        {
                            elapsed = TimeSpan.Zero;
                        }

                        if (elapsed < _options.DeliveryProtectionWindow)
                        {
                            protectedPaths.Add(kvp.Key);
                        }
                        else
                        {
                            expiredDelivered ??= [];
                            expiredDelivered.Add(kvp.Key);
                        }
                    }

                    if (expiredDelivered is not null)
                    {
                        foreach (string expiredPath in expiredDelivered)
                        {
                            _deliveredFileTimestamps.Remove(expiredPath);
                        }
                    }
                }
            }

            return _imageStore.Prune(protectedPaths);
        }
    }

    private void EnqueueEventLocked(
        QueueChangeKind kind,
        StagingQueueItem? affectedItem = null,
        int oldIndex = -1,
        int newIndex = -1)
    {
        long version = ++_version;
        IReadOnlyList<StagingQueueItem> snapshot = _items.Count == 0 ? [] : _items.ToArray();
        _pendingEvents.Enqueue(new StagingQueueChangedEventArgs(
            kind,
            snapshot,
            affectedItem,
            oldIndex,
            newIndex,
            version));
    }

    private void DrainPendingEvents()
    {
        lock (_syncRoot)
        {
            if (_isDispatchingEvents)
            {
                return;
            }

            _isDispatchingEvents = true;
        }

        try
        {
            while (true)
            {
                StagingQueueChangedEventArgs? next;
                lock (_syncRoot)
                {
                    if (!_pendingEvents.TryDequeue(out next))
                    {
                        _isDispatchingEvents = false;
                        return;
                    }
                }

                Changed?.Invoke(this, next);
            }
        }
        catch
        {
            lock (_syncRoot)
            {
                _isDispatchingEvents = false;
            }

            throw;
        }
    }
}
