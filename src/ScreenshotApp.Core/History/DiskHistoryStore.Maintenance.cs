namespace ScreenshotApp.Core.History;

public sealed partial class DiskHistoryStore
{
    /// <summary>
    /// 同步最新默认保留上限；当 pruneImmediately 为 true 且历史库已存在条目时，
    /// 立即执行一次带收藏保护（IsPinned 豁免）的 LRU 剪枝并原子写回索引。
    /// 若历史目录尚未创建则绝不预建目录。
    /// </summary>
    public int UpdateRetentionLimits(HistoryRetentionLimits limits, bool pruneImmediately = true)
    {
        lock (_syncRoot)
        {
            _defaultLimits = limits;
            if (!pruneImmediately)
            {
                return 0;
            }

            if (!_isLoaded && !Directory.Exists(_historyDirectory))
            {
                return 0;
            }

            if (!EnsureLoadedLocked() || _entries.Count == 0)
            {
                return 0;
            }

            List<HistoryEntry> backupSnapshot = [.. _entries];
            List<string> evictedFiles = [];
            try
            {
                int evictedCount = ApplyRetentionLimitsLocked(limits, protectedEntryId: null, evictedFiles);
                if (evictedCount <= 0)
                {
                    return 0;
                }

                PersistIndexLocked();
                DeleteFilesQuietly(evictedFiles);
                CleanupOrphanFilesLocked();
                return evictedCount;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                return 0;
            }
        }
    }

    private int ApplyRetentionLimitsLocked(
        HistoryRetentionLimits limits,
        string? protectedEntryId,
        List<string> evictedFilesToDelete)
    {
        int maxItems = Math.Max(1, limits.MaxItems);
        long maxTotalBytes = Math.Max(1024L, limits.MaxTotalBytes);

        SortEntriesNewestFirstLocked();
        long totalBytes = ComputeTotalBytesLocked();
        int evictedCount = 0;

        while (_entries.Count > maxItems || totalBytes > maxTotalBytes)
        {
            int victimIndex = FindOldestEvictableIndexLocked(protectedEntryId);
            if (victimIndex < 0)
            {
                break;
            }

            HistoryEntry victim = _entries[victimIndex];
            _entries.RemoveAt(victimIndex);
            totalBytes = Math.Max(0L, totalBytes - victim.TotalBytesLength);
            evictedCount++;

            if (TryGetImagePath(victim, out string imagePath))
            {
                evictedFilesToDelete.Add(imagePath);
            }

            if (TryGetThumbnailPath(victim, out string thumbPath))
            {
                evictedFilesToDelete.Add(thumbPath);
            }
        }

        return evictedCount;
    }

    private int FindOldestEvictableIndexLocked(string? protectedEntryId)
    {
        // 从最旧条目（尾部）开始淘汰，收藏条目（IsPinned）严格受保护，刚写入的当前条目不自残淘汰。
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            HistoryEntry candidate = _entries[i];
            if (candidate.IsPinned)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(protectedEntryId) &&
                string.Equals(candidate.Id, protectedEntryId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return i;
        }

        return -1;
    }

    private long ComputeTotalBytesLocked()
    {
        long total = 0;
        for (int i = 0; i < _entries.Count; i++)
        {
            total += _entries[i].TotalBytesLength;
        }

        return total;
    }

    private void SortEntriesNewestFirstLocked()
    {
        _entries.Sort(static (left, right) =>
        {
            int cmp = right.CapturedAtUtc.CompareTo(left.CapturedAtUtc);
            return cmp != 0 ? cmp : string.Compare(right.Id, left.Id, StringComparison.OrdinalIgnoreCase);
        });
    }

    private void CleanupOrphanFilesLocked()
    {
        if (!Directory.Exists(_historyDirectory))
        {
            return;
        }

        HashSet<string> referencedImages = new(PathComparer);
        HashSet<string> referencedThumbs = new(PathComparer);
        for (int i = 0; i < _entries.Count; i++)
        {
            HistoryEntry entry = _entries[i];
            if (!string.IsNullOrEmpty(entry.ImageFileName))
            {
                referencedImages.Add(entry.ImageFileName);
            }

            if (!string.IsNullOrEmpty(entry.ThumbnailFileName))
            {
                referencedThumbs.Add(entry.ThumbnailFileName);
            }
        }

        CleanupUnreferencedFilesInDirectory(_imagesDirectory, referencedImages);
        CleanupUnreferencedFilesInDirectory(_thumbsDirectory, referencedThumbs);
        DeleteMatchingFilesQuietly(_historyDirectory, "*.tmp");
    }

    private static void CleanupUnreferencedFilesInDirectory(string directory, HashSet<string> referencedFileNames)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            foreach (string filePath in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                string fileName = Path.GetFileName(filePath);
                if (!referencedFileNames.Contains(fileName))
                {
                    TryDeleteFileQuietly(filePath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void ClearDiskArtifactsLocked()
    {
        if (!Directory.Exists(_historyDirectory))
        {
            return;
        }

        bool deletedPrimary = TryDeleteFileQuietly(_indexFilePath);
        bool deletedBackup = TryDeleteFileQuietly(_indexBackupPath);
        DeleteMatchingFilesQuietly(_historyDirectory, "*.tmp");
        DeleteMatchingFilesQuietly(_historyDirectory, "*.corrupt.*.bak");
        DeleteMatchingFilesQuietly(_imagesDirectory, "*");
        DeleteMatchingFilesQuietly(_thumbsDirectory, "*");

        if (File.Exists(_indexFilePath) || File.Exists(_indexBackupPath) || !deletedPrimary || !deletedBackup)
        {
            TryWriteEmptyIndexOverwriteLocked();
        }
    }

    private static void DeleteFilesQuietly(List<string> paths)
    {
        for (int i = 0; i < paths.Count; i++)
        {
            TryDeleteFileQuietly(paths[i]);
        }
    }

    private static void DeleteMatchingFilesQuietly(string directory, string searchPattern)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            foreach (string filePath in Directory.EnumerateFiles(directory, searchPattern, SearchOption.TopDirectoryOnly))
            {
                TryDeleteFileQuietly(filePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool TryDeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
