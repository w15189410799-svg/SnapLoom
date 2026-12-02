namespace ScreenshotApp.Core.Queue;

/// <summary>
/// 缓存延迟清理结果统计。
/// </summary>
public sealed record QueueCachePruneResult(
    int DeletedCount,
    long FreedBytes,
    int RemainingCount,
    int SkippedLockedCount);

/// <summary>
/// 连拍队列 PNG 落盘缓存存储契约（支持 CF_HDROP 多图粘贴、AI 路径交付与安全延迟清理）。
/// </summary>
public interface IQueueImageStore
{
    string SavePng(ReadOnlySpan<byte> pngBytes, DateTimeOffset capturedAt, long sequenceNumber, Guid itemId);

    bool Exists(string filePath);

    byte[]? TryReadPngBytes(string filePath);

    QueueCachePruneResult Prune(IReadOnlyCollection<string> protectedFilePaths);
}
