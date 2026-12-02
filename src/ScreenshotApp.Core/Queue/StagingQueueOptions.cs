namespace ScreenshotApp.Core.Queue;

public enum StagingQueuePhase
{
    Empty,
    Staging,
    Full
}

public enum QueueOverflowPolicy
{
    Reject,
    EvictOldest
}

public enum QueueChangeKind
{
    ItemAdded,
    ItemRemoved,
    ItemsRemoved,
    ItemReordered,
    Cleared
}

/// <summary>
/// 连拍暂存队列行为配置。
/// </summary>
public sealed class StagingQueueOptions
{
    public const int DefaultMaxItems = 50;
    public const int DefaultThumbnailMaxEdge = 160;
    public static readonly TimeSpan DefaultDeliveryProtectionWindow = TimeSpan.FromMinutes(10);

    private int _maxItems = DefaultMaxItems;
    private int _thumbnailMaxEdge = DefaultThumbnailMaxEdge;
    private TimeSpan _deliveryProtectionWindow = DefaultDeliveryProtectionWindow;

    public int MaxItems
    {
        get => _maxItems;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxItems must be at least 1.");
            }

            _maxItems = value;
        }
    }

    /// <summary>
    /// 队列缩略图最长边（像素）；设为 0 表示跳过缩略图生成。
    /// </summary>
    public int ThumbnailMaxEdge
    {
        get => _thumbnailMaxEdge;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "ThumbnailMaxEdge must be non-negative.");
            }

            _thumbnailMaxEdge = value;
        }
    }

    public QueueOverflowPolicy OverflowPolicy { get; set; } = QueueOverflowPolicy.Reject;

    /// <summary>
    /// 交付后对落盘缓存文件的保护窗口：即使队列已清空，在窗口期内延迟清理也绝不删除刚交付的文件，
    /// 防止微信/Codex/浏览器异步读取 CF_HDROP 或 AI 路径时遇到文件已被移除。
    /// </summary>
    public TimeSpan DeliveryProtectionWindow
    {
        get => _deliveryProtectionWindow;
        set
        {
            if (value < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "DeliveryProtectionWindow must be non-negative.");
            }

            _deliveryProtectionWindow = value;
        }
    }
}

/// <summary>
/// 队列落盘缓存延迟清理策略（过期时间 + LRU 文件数/字节数上限）。
/// </summary>
public sealed class QueueCacheOptions
{
    public static readonly TimeSpan DefaultRetentionPeriod = TimeSpan.FromHours(24);
    public const int DefaultMaxCachedFiles = 200;
    public const long DefaultMaxTotalBytes = 512L * 1024 * 1024;

    private TimeSpan _retentionPeriod = DefaultRetentionPeriod;
    private int _maxCachedFiles = DefaultMaxCachedFiles;
    private long _maxTotalBytes = DefaultMaxTotalBytes;

    public TimeSpan RetentionPeriod
    {
        get => _retentionPeriod;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "RetentionPeriod must be positive.");
            }

            _retentionPeriod = value;
        }
    }

    public int MaxCachedFiles
    {
        get => _maxCachedFiles;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxCachedFiles must be at least 1.");
            }

            _maxCachedFiles = value;
        }
    }

    public long MaxTotalBytes
    {
        get => _maxTotalBytes;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxTotalBytes must be positive.");
            }

            _maxTotalBytes = value;
        }
    }
}
