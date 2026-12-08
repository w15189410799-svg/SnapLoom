using System.IO;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 历史快搜浮窗私有有界缩略图 LRU 缓存与零占锁安全离线解码器：
/// - 最多驻留 40 张冻结 BitmapSource，按 entryId + thumbnailFileName 键控，支持单条剔除与全量 Clear()；
/// - 严禁使用 BitmapImage.UriSource 绑定磁盘路径，始终通过后台 byte[] -> MemoryStream(writable: false) + OnLoad + Freeze 解码；
/// - 内置 SemaphoreSlim(maxCount: 2) 并发限流，防止快速滚动触发磁盘 I/O 与解码风暴。
/// </summary>
public sealed class HistoryThumbnailCache : IDisposable
{
    public const int DefaultMaxCapacity = 40;
    public const int ThumbnailDecodePixelWidth = 320;
    public const int PreviewDecodePixelWidth = 1000;
    public const int DefaultMaxConcurrentDecodes = 2;

    private readonly int _maxCapacity;
    private readonly SemaphoreSlim _decodeGate;
    private readonly object _syncRoot = new();
    private readonly Dictionary<string, LinkedListNode<CacheItem>> _lookup;
    private readonly LinkedList<CacheItem> _lruList = new();
    private int _disposed;

    public HistoryThumbnailCache(
        int maxCapacity = DefaultMaxCapacity,
        int maxConcurrentDecodes = DefaultMaxConcurrentDecodes)
    {
        _maxCapacity = Math.Max(1, maxCapacity);
        _decodeGate = new SemaphoreSlim(Math.Max(1, maxConcurrentDecodes), Math.Max(1, maxConcurrentDecodes));
        _lookup = new Dictionary<string, LinkedListNode<CacheItem>>(_maxCapacity, StringComparer.OrdinalIgnoreCase);
    }

    public int MaxCapacity => _maxCapacity;

    public int Count
    {
        get
        {
            lock (_syncRoot)
            {
                return _lookup.Count;
            }
        }
    }

    public static string BuildCacheKey(string? entryId, string? thumbnailFileName)
    {
        return $"{entryId ?? string.Empty}|{thumbnailFileName ?? string.Empty}";
    }

    public bool TryGet(string entryId, string thumbnailFileName, out BitmapSource? bitmap)
    {
        string key = BuildCacheKey(entryId, thumbnailFileName);
        lock (_syncRoot)
        {
            if (Volatile.Read(ref _disposed) != 0 || !_lookup.TryGetValue(key, out LinkedListNode<CacheItem>? node))
            {
                bitmap = null;
                return false;
            }

            if (!ReferenceEquals(_lruList.First, node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
            }

            bitmap = node.Value.Bitmap;
            return true;
        }
    }

    public void Set(string entryId, string thumbnailFileName, BitmapSource bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        string key = BuildCacheKey(entryId, thumbnailFileName);
        lock (_syncRoot)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (_lookup.TryGetValue(key, out LinkedListNode<CacheItem>? existing))
            {
                existing.Value = new CacheItem(key, entryId, bitmap);
                if (!ReferenceEquals(_lruList.First, existing))
                {
                    _lruList.Remove(existing);
                    _lruList.AddFirst(existing);
                }

                return;
            }

            LinkedListNode<CacheItem> node = new(new CacheItem(key, entryId, bitmap));
            _lruList.AddFirst(node);
            _lookup[key] = node;

            while (_lookup.Count > _maxCapacity && _lruList.Last is { } tail)
            {
                _lruList.RemoveLast();
                _ = _lookup.Remove(tail.Value.Key);
            }
        }
    }

    public int RemoveByEntryId(string? entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return 0;
        }

        int removed = 0;
        lock (_syncRoot)
        {
            LinkedListNode<CacheItem>? current = _lruList.First;
            while (current is not null)
            {
                LinkedListNode<CacheItem>? next = current.Next;
                if (string.Equals(current.Value.EntryId, entryId, StringComparison.OrdinalIgnoreCase))
                {
                    _lruList.Remove(current);
                    _ = _lookup.Remove(current.Value.Key);
                    removed++;
                }

                current = next;
            }
        }

        return removed;
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            _lookup.Clear();
            _lruList.Clear();
        }
    }

    public async Task<BitmapSource?> GetOrDecodeThumbnailAsync(
        HistoryEntry entry,
        Func<HistoryEntry, byte[]?> readThumbnailBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(readThumbnailBytes);

        if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (TryGet(entry.Id, entry.ThumbnailFileName, out BitmapSource? cached) && cached is not null)
        {
            return cached;
        }

        BitmapSource? decoded = await DecodeWithGateAsync(
            entry,
            readThumbnailBytes,
            ThumbnailDecodePixelWidth,
            entry.Width,
            cancellationToken).ConfigureAwait(false);

        if (decoded is not null && Volatile.Read(ref _disposed) == 0 && !cancellationToken.IsCancellationRequested)
        {
            Set(entry.Id, entry.ThumbnailFileName, decoded);
        }

        return decoded;
    }

    public Task<BitmapSource?> DecodePreviewAsync(
        HistoryEntry entry,
        Func<HistoryEntry, byte[]?> readImageBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(readImageBytes);

        return DecodeWithGateAsync(
            entry,
            readImageBytes,
            PreviewDecodePixelWidth,
            entry.Width,
            cancellationToken);
    }

    /// <summary>
    /// 零文件占锁安全离线解码：只接受内存字节流并启用 CacheOption.OnLoad + IgnoreColorProfile + Freeze。
    /// </summary>
    public static BitmapSource? DecodeImageBytes(
        byte[]? imageBytes,
        int maxDecodePixelWidth,
        int sourcePixelWidth = 0)
    {
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using MemoryStream stream = new(imageBytes, writable: false);
            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (maxDecodePixelWidth > 0 && (sourcePixelWidth <= 0 || sourcePixelWidth > maxDecodePixelWidth))
            {
                bitmap.DecodePixelWidth = maxDecodePixelWidth;
            }

            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Clear();
        _decodeGate.Dispose();
    }

    private async Task<BitmapSource?> DecodeWithGateAsync(
        HistoryEntry entry,
        Func<HistoryEntry, byte[]?> readBytes,
        int maxDecodePixelWidth,
        int sourcePixelWidth,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        bool acquired = false;
        try
        {
            await _decodeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            return await Task.Run(
                () =>
                {
                    if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
                    {
                        return null;
                    }

                    byte[]? bytes = readBytes(entry);
                    if (bytes is null || bytes.Length == 0 ||
                        Volatile.Read(ref _disposed) != 0 ||
                        cancellationToken.IsCancellationRequested)
                    {
                        return null;
                    }

                    return DecodeImageBytes(bytes, maxDecodePixelWidth, sourcePixelWidth);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (acquired)
            {
                try
                {
                    _ = _decodeGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // 窗口关闭并发释放信号量时静默忽略。
                }
            }
        }
    }

    private readonly record struct CacheItem(string Key, string EntryId, BitmapSource Bitmap);
}
