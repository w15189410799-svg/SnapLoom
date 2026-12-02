using System.Globalization;

namespace ScreenshotApp.Core.Queue;

/// <summary>
/// 基于本地目录的连拍队列 PNG 落盘缓存存储：
/// 1. 写入采用同目录临时文件 + 原子替换，防止外部软件读取半成品 PNG；
/// 2. 队列移除/清空绝不立刻删除文件，仅通过 Prune 执行过期 + LRU 延迟清理；
/// 3. 活跃队列文件与近期交付保护窗口内的文件绝对免疫清理；
/// 4. 被外部进程（微信/Codex/浏览器）占锁的文件安全跳过不抛异常。
/// </summary>
public sealed class DiskQueueImageStore : IQueueImageStore
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly string _cacheDirectory;
    private readonly QueueCacheOptions _options;
    private readonly TimeProvider _timeProvider;

    public DiskQueueImageStore(
        string cacheDirectory,
        QueueCacheOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory))
        {
            throw new ArgumentException("Cache directory must not be null or whitespace.", nameof(cacheDirectory));
        }

        _cacheDirectory = Path.GetFullPath(cacheDirectory);
        _options = options ?? new QueueCacheOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string CacheDirectory => _cacheDirectory;

    public QueueCacheOptions Options => _options;

    public static string GetDefaultCacheDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string baseRoot = string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData;
        return Path.Combine(baseRoot, "ScreenshotApp", "cache", "queue");
    }

    public string SavePng(ReadOnlySpan<byte> pngBytes, DateTimeOffset capturedAt, long sequenceNumber, Guid itemId)
    {
        if (pngBytes.IsEmpty)
        {
            throw new ArgumentException("PNG payload must not be empty.", nameof(pngBytes));
        }

        if (sequenceNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sequenceNumber), sequenceNumber, "Sequence number must be >= 1.");
        }

        Directory.CreateDirectory(_cacheDirectory);

        string shortId = itemId.ToString("N", CultureInfo.InvariantCulture)[..8];
        string fileName = string.Format(
            CultureInfo.InvariantCulture,
            "shot_{0:yyyyMMdd_HHmmss}_{1:D3}_{2}.png",
            capturedAt,
            sequenceNumber,
            shortId);

        string finalPath = Path.Combine(_cacheDirectory, fileName);
        string tempPath = Path.Combine(_cacheDirectory, $"{fileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(pngBytes);
                stream.Flush();
            }

            File.SetLastWriteTimeUtc(tempPath, capturedAt.UtcDateTime);
            File.Move(tempPath, finalPath, overwrite: true);
            return Path.GetFullPath(finalPath);
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
    }

    public bool Exists(string filePath)
    {
        return !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath);
    }

    public byte[]? TryReadPngBytes(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            return File.ReadAllBytes(filePath);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public QueueCachePruneResult Prune(IReadOnlyCollection<string> protectedFilePaths)
    {
        ArgumentNullException.ThrowIfNull(protectedFilePaths);

        if (!Directory.Exists(_cacheDirectory))
        {
            return new QueueCachePruneResult(0, 0, 0, 0);
        }

        HashSet<string> protectedSet = new(PathComparer);
        foreach (string path in protectedFilePaths)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                protectedSet.Add(Path.GetFullPath(path));
            }
        }

        DateTime utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        DateTime expirationCutoff = utcNow - _options.RetentionPeriod;

        CleanupStaleTempFiles(utcNow - TimeSpan.FromMinutes(5));

        List<CachedFileEntry> remaining = [];
        int deletedCount = 0;
        long freedBytes = 0;
        int skippedLockedCount = 0;

        foreach (string filePath in Directory.EnumerateFiles(_cacheDirectory, "*.png", SearchOption.TopDirectoryOnly))
        {
            string fullPath = Path.GetFullPath(filePath);
            FileInfo info;
            try
            {
                info = new FileInfo(fullPath);
                if (!info.Exists)
                {
                    continue;
                }
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            bool isProtected = protectedSet.Contains(fullPath);
            long length = info.Length;
            DateTime lastWriteUtc = info.LastWriteTimeUtc;

            // 阶段 1：超过保留期的非受保护文件优先清理
            if (!isProtected && lastWriteUtc < expirationCutoff)
            {
                if (TryDeleteFile(fullPath))
                {
                    deletedCount++;
                    freedBytes += length;
                }
                else
                {
                    skippedLockedCount++;
                    remaining.Add(new CachedFileEntry(fullPath, length, lastWriteUtc, isProtected, LockedDuringPrune: true));
                }

                continue;
            }

            remaining.Add(new CachedFileEntry(fullPath, length, lastWriteUtc, isProtected, LockedDuringPrune: false));
        }

        // 阶段 2：按最新写入时间倒序排列，超出文件数或总字节上限时从最旧的非受保护文件开始 LRU 淘汰
        remaining.Sort(static (left, right) =>
        {
            int timeComparison = right.LastWriteUtc.CompareTo(left.LastWriteUtc);
            return timeComparison != 0
                ? timeComparison
                : string.CompareOrdinal(right.FullPath, left.FullPath);
        });

        long totalBytes = 0;
        foreach (CachedFileEntry entry in remaining)
        {
            totalBytes += entry.Length;
        }

        int survivingCount = remaining.Count;
        for (int i = remaining.Count - 1; i >= 0; i--)
        {
            if (survivingCount <= _options.MaxCachedFiles && totalBytes <= _options.MaxTotalBytes)
            {
                break;
            }

            CachedFileEntry candidate = remaining[i];
            if (candidate.IsProtected || candidate.LockedDuringPrune)
            {
                continue;
            }

            if (TryDeleteFile(candidate.FullPath))
            {
                deletedCount++;
                freedBytes += candidate.Length;
                totalBytes -= candidate.Length;
                survivingCount--;
            }
            else
            {
                skippedLockedCount++;
            }
        }

        return new QueueCachePruneResult(deletedCount, freedBytes, survivingCount, skippedLockedCount);
    }

    private void CleanupStaleTempFiles(DateTime staleCutoffUtc)
    {
        foreach (string tempPath in Directory.EnumerateFiles(_cacheDirectory, "*.tmp", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(tempPath) < staleCutoffUtc)
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool TryDeleteFile(string fullPath)
    {
        try
        {
            File.Delete(fullPath);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private readonly record struct CachedFileEntry(
        string FullPath,
        long Length,
        DateTime LastWriteUtc,
        bool IsProtected,
        bool LockedDuringPrune);
}
