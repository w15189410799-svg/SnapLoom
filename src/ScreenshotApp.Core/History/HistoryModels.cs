using System.Text.Json.Serialization;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.Core.History;

/// <summary>
/// 历史记录交付路径标志位（支持同一图像在 10 分钟去重窗口内叠加多种交付方式）。
/// </summary>
[Flags]
public enum HistoryDeliveryKind
{
    None = 0,
    Clipboard = 1 << 0,
    FileSave = 1 << 1,
    Pin = 1 << 2,
    Queue = 1 << 3,
    Scrolling = 1 << 4,
    Beautify = 1 << 5,
    CustomAction = 1 << 6,
    McpInteractive = 1 << 7
}

/// <summary>
/// 历史库筛选芯片类型。
/// </summary>
public enum HistoryFilterKind
{
    All,
    Pinned,
    Redacted,
    HasText
}

/// <summary>
/// 单条本地截屏历史索引条目（不可变记录，随 index.json 紧凑持久化）。
/// </summary>
public sealed record HistoryEntry
{
    public string Id { get; init; } = string.Empty;

    public DateTimeOffset CapturedAtUtc { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public string ImageFileName { get; init; } = string.Empty;

    public string ThumbnailFileName { get; init; } = string.Empty;

    public long ImageBytesLength { get; init; }

    public long ThumbnailBytesLength { get; init; }

    public string Sha256Hex { get; init; } = string.Empty;

    public string SourceWindowTitle { get; init; } = string.Empty;

    public string SourceProcessName { get; init; } = string.Empty;

    public HistoryDeliveryKind DeliveryKinds { get; init; } = HistoryDeliveryKind.None;

    public bool IsRedacted { get; init; }

    public int RedactionCount { get; init; }

    public bool IsPinned { get; init; }

    public string? OcrText { get; init; }

    public DateTimeOffset? OcrUpdatedAtUtc { get; init; }

    [JsonIgnore]
    public bool HasOcrText => !string.IsNullOrWhiteSpace(OcrText);

    [JsonIgnore]
    public long TotalBytesLength => Math.Max(0L, ImageBytesLength) + Math.Max(0L, ThumbnailBytesLength);
}

/// <summary>
/// 纯内存多词检索与筛选查询条件。
/// </summary>
public sealed record HistoryQuery(
    string? SearchText = null,
    HistoryFilterKind Filter = HistoryFilterKind.All);

/// <summary>
/// 本地截屏历史库统计快照。
/// </summary>
public sealed record HistoryStats(
    int TotalCount,
    int PinnedCount,
    long TotalBytes);

/// <summary>
/// 双上限 LRU 保留策略（条数上限与总字节上限）。
/// </summary>
public readonly record struct HistoryRetentionLimits(int MaxItems, long MaxTotalBytes)
{
    public static HistoryRetentionLimits FromPreferences(HistoryPreferences? preferences)
    {
        HistoryPreferences normalized = (preferences ?? new HistoryPreferences()).Normalize();
        return new HistoryRetentionLimits(normalized.MaxItems, normalized.GetMaxTotalBytes());
    }
}

/// <summary>
/// 写入新历史条目的请求载荷（调用方须确保已烘焙所有脱敏与标注，严禁传入未打码裸图）。
/// </summary>
public sealed record HistoryStoreWriteRequest(
    byte[] PngBytes,
    int Width,
    int Height,
    HistoryDeliveryKind DeliveryKinds,
    string? SourceWindowTitle = null,
    string? SourceProcessName = null,
    bool IsRedacted = false,
    int RedactionCount = 0,
    DateTimeOffset? CapturedAtUtc = null,
    byte[]? PrecomputedThumbnailJpegBytes = null);

/// <summary>
/// 写入历史条目的结构化返回结果。
/// </summary>
public sealed record HistoryStoreWriteResult(
    bool Succeeded,
    bool Deduplicated,
    HistoryEntry? Entry,
    int EvictedCount,
    string? ErrorMessage = null);

/// <summary>
/// 原地覆写历史条目图像（如贴图二次脱敏导出）的结构化返回结果。
/// </summary>
public sealed record HistoryReplaceImageResult(
    bool Succeeded,
    HistoryEntry? Entry,
    int EvictedCount,
    string? ErrorMessage = null);
