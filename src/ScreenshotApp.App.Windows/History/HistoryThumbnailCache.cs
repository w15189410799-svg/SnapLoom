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
    public const int ThumbnailDecodePixelHeight = 320;
    public const int PreviewDecodePixelWidth = 1000;
    public const int PreviewDecodePixelHeight = 2000;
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
            ThumbnailDecodePixelHeight,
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
            PreviewDecodePixelHeight,
            cancellationToken);
    }

    /// <summary>
    /// 零文件占锁全分辨率异步解码（供窗口内灯箱放大预览无缝替换降采样图，绝不使用 BitmapImage.UriSource）。
    /// </summary>
    public Task<BitmapSource?> DecodeFullImageAsync(
        HistoryEntry entry,
        Func<HistoryEntry, byte[]?> readImageBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(readImageBytes);

        return DecodeWithGateAsync(
            entry,
            readImageBytes,
            maxDecodePixelWidth: 0,
            maxDecodePixelHeight: 0,
            cancellationToken);
    }

    /// <summary>
    /// 按编码帧真实像素宽高计算安全的目标解码尺寸：仅在超限时等比缩减，绝不对小图/竖屏缩略图反向放大，
    /// 并对超长滚动图按 maxPixelHeight 限高避免解码爆内存。
    /// </summary>
    internal static (int? DecodePixelWidth, int? DecodePixelHeight) ComputeSafeDecodeTarget(
        int actualWidth,
        int actualHeight,
        int maxPixelWidth,
        int maxPixelHeight)
    {
        if (actualWidth <= 0 || actualHeight <= 0)
        {
            return maxPixelWidth > 0 ? (maxPixelWidth, null) : (null, null);
        }

        double scaleW = maxPixelWidth > 0 && actualWidth > maxPixelWidth
            ? (double)maxPixelWidth / actualWidth
            : 1.0;
        double scaleH = maxPixelHeight > 0 && actualHeight > maxPixelHeight
            ? (double)maxPixelHeight / actualHeight
            : 1.0;

        if (scaleW >= 1.0 && scaleH >= 1.0)
        {
            return (null, null);
        }

        return scaleW <= scaleH
            ? (maxPixelWidth, null)
            : (null, maxPixelHeight);
    }

    /// <summary>
    /// 零文件占锁安全离线解码：仅读取内存字节流，先探查编码帧真实宽高防反向放大，
    /// 再以 CacheOption.OnLoad + IgnoreColorProfile + Freeze 解码。
    /// </summary>
    public static BitmapSource? DecodeImageBytes(
        byte[]? imageBytes,
        int maxDecodePixelWidth,
        int maxDecodePixelHeight = 0)
    {
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return null;
        }

        try
        {
            (int actualWidth, int actualHeight) = TryProbeEncodedDimensions(imageBytes);
            (int? targetWidth, int? targetHeight) = ComputeSafeDecodeTarget(
                actualWidth,
                actualHeight,
                maxDecodePixelWidth,
                maxDecodePixelHeight);

            using MemoryStream stream = new(imageBytes, writable: false);
            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (targetWidth.HasValue)
            {
                bitmap.DecodePixelWidth = targetWidth.Value;
            }
            else if (targetHeight.HasValue)
            {
                bitmap.DecodePixelHeight = targetHeight.Value;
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

    private static (int Width, int Height) TryProbeEncodedDimensions(byte[] imageBytes)
    {
        try
        {
            using MemoryStream probeStream = new(imageBytes, writable: false);
            BitmapDecoder decoder = BitmapDecoder.Create(
                probeStream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);
            if (decoder.Frames.Count > 0)
            {
                BitmapFrame frame = decoder.Frames[0];
                return (frame.PixelWidth, frame.PixelHeight);
            }
        }
        catch
        {
        }

        return (0, 0);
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
        int maxDecodePixelHeight,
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

                    return DecodeImageBytes(bytes, maxDecodePixelWidth, maxDecodePixelHeight);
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
