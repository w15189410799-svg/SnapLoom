using System.Globalization;
using System.Security.Cryptography;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.Core.History;

/// <summary>
/// 零 SQLite 依赖的本地截屏历史原子存储引擎（纯 net8.0 + SkiaSharp）：
/// - 独立物理目录 %LOCALAPPDATA%\ScreenshotApp\history\，禁用或无写入前绝不预建目录；
/// - 严格顺序落盘：先原子写原图 PNG 与 320px JPEG 缩略图，再原子替换紧凑 UTF-8 index.json（同步维护 index.json.bak）；
/// - 支持 10 分钟 SHA-256 滑动窗口去重、原地覆写清 OCR、双上限 LRU 淘汰（收藏保护）、损坏自动回退与孤儿清扫。
/// </summary>
public sealed partial class DiskHistoryStore
{
    public static readonly TimeSpan DeduplicationWindow = TimeSpan.FromMinutes(10);

    private readonly string _historyDirectory;
    private readonly string _imagesDirectory;
    private readonly string _imagesDirectoryPrefix;
    private readonly string _thumbsDirectory;
    private readonly string _thumbsDirectoryPrefix;
    private readonly string _indexFilePath;
    private readonly string _indexBackupPath;
    private readonly TimeProvider _timeProvider;
    private HistoryRetentionLimits _defaultLimits;
    private readonly object _syncRoot = new();
    private readonly List<HistoryEntry> _entries = [];
    private bool _isLoaded;

    public DiskHistoryStore(
        string? historyDirectory = null,
        TimeProvider? timeProvider = null,
        HistoryRetentionLimits? defaultLimits = null)
    {
        string resolvedDir = string.IsNullOrWhiteSpace(historyDirectory)
            ? GetDefaultHistoryDirectory()
            : historyDirectory;

        _historyDirectory = Path.GetFullPath(resolvedDir);
        _imagesDirectory = Path.Combine(_historyDirectory, ImagesFolderName);
        _imagesDirectoryPrefix = EnsureTrailingSeparator(_imagesDirectory);
        _thumbsDirectory = Path.Combine(_historyDirectory, ThumbnailsFolderName);
        _thumbsDirectoryPrefix = EnsureTrailingSeparator(_thumbsDirectory);
        _indexFilePath = Path.Combine(_historyDirectory, IndexFileName);
        _indexBackupPath = Path.Combine(_historyDirectory, IndexBackupFileName);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _defaultLimits = defaultLimits ?? HistoryRetentionLimits.FromPreferences(null);
    }

    public string HistoryDirectory => _historyDirectory;

    public string IndexFilePath => _indexFilePath;

    public string IndexBackupPath => _indexBackupPath;

    public string ImagesDirectory => _imagesDirectory;

    public string ThumbnailsDirectory => _thumbsDirectory;

    public bool RecoveredFromBackup { get; private set; }

    public bool IsLoaded
    {
        get
        {
            lock (_syncRoot)
            {
                return _isLoaded;
            }
        }
    }

    public static string GetDefaultHistoryDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string baseRoot = string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData;
        return Path.Combine(baseRoot, "ScreenshotApp", "history");
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public HistoryStoreWriteResult RecordCapture(
        HistoryStoreWriteRequest request,
        HistoryRetentionLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PngBytes is null || request.PngBytes.Length == 0 || request.Width <= 0 || request.Height <= 0)
        {
            return new HistoryStoreWriteResult(false, false, null, 0, "Invalid capture image payload.");
        }

        string sha256Hex = ComputeSha256Hex(request.PngBytes);
        DateTimeOffset nowUtc = (request.CapturedAtUtc ?? _timeProvider.GetUtcNow()).ToUniversalTime();
        string sanitizedTitle = HistoryPrivacyFilter.SanitizeWindowTitle(request.SourceWindowTitle);
        string normalizedProcess = HistoryPreferences.NormalizeProcessFileName(request.SourceProcessName);
        int redactionCount = Math.Max(0, request.RedactionCount);
        bool isRedacted = request.IsRedacted || redactionCount > 0;

        // 先快速加锁尝试命中 10 分钟 SHA-256 滑动去重窗口，命中时免去缩略图编解码开销。
        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return new HistoryStoreWriteResult(false, false, null, 0, "History index is temporarily unavailable.");
            }

            DeduplicateOutcome firstDedupe = TryDeduplicateLocked(
                sha256Hex,
                nowUtc,
                request.DeliveryKinds,
                sanitizedTitle,
                normalizedProcess,
                isRedacted,
                redactionCount,
                out HistoryEntry? deduped,
                out string? dedupeError);
            if (firstDedupe == DeduplicateOutcome.Matched)
            {
                return new HistoryStoreWriteResult(true, true, deduped, 0);
            }

            if (firstDedupe == DeduplicateOutcome.PersistFailed)
            {
                return new HistoryStoreWriteResult(false, false, null, 0, dedupeError);
            }
        }

        byte[] thumbBytes;
        try
        {
            thumbBytes = request.PrecomputedThumbnailJpegBytes is { Length: > 0 } precomputed
                ? precomputed
                : HistoryThumbnailBuilder.BuildFromPngBytes(request.PngBytes).JpegBytes;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return new HistoryStoreWriteResult(false, false, null, 0, ex.Message);
        }

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return new HistoryStoreWriteResult(false, false, null, 0, "History index is temporarily unavailable.");
            }

            DeduplicateOutcome secondDedupe = TryDeduplicateLocked(
                sha256Hex,
                nowUtc,
                request.DeliveryKinds,
                sanitizedTitle,
                normalizedProcess,
                isRedacted,
                redactionCount,
                out HistoryEntry? deduped,
                out string? dedupeError);
            if (secondDedupe == DeduplicateOutcome.Matched)
            {
                return new HistoryStoreWriteResult(true, true, deduped, 0);
            }

            if (secondDedupe == DeduplicateOutcome.PersistFailed)
            {
                return new HistoryStoreWriteResult(false, false, null, 0, dedupeError);
            }

            string id = CreateEntryId(nowUtc);
            string imageFileName = $"{id}.png";
            string thumbFileName = $"{id}.jpg";
            string imageFullPath = Path.Combine(_imagesDirectory, imageFileName);
            string thumbFullPath = Path.Combine(_thumbsDirectory, thumbFileName);
            List<string> evictedFiles = [];
            List<HistoryEntry> backupSnapshot = [.. _entries];

            try
            {
                WriteMediaFileAtomically(_imagesDirectory, imageFileName, request.PngBytes);
                WriteMediaFileAtomically(_thumbsDirectory, thumbFileName, thumbBytes);

                HistoryEntry entry = new()
                {
                    Id = id,
                    CapturedAtUtc = nowUtc,
                    Width = request.Width,
                    Height = request.Height,
                    ImageFileName = imageFileName,
                    ThumbnailFileName = thumbFileName,
                    ImageBytesLength = request.PngBytes.Length,
                    ThumbnailBytesLength = thumbBytes.Length,
                    Sha256Hex = sha256Hex,
                    SourceWindowTitle = sanitizedTitle,
                    SourceProcessName = normalizedProcess,
                    DeliveryKinds = request.DeliveryKinds,
                    IsRedacted = isRedacted,
                    RedactionCount = redactionCount,
                    IsPinned = false,
                    OcrText = null,
                    OcrUpdatedAtUtc = null
                };

                _entries.Insert(0, entry);
                int evictedCount = ApplyRetentionLimitsLocked(limits ?? _defaultLimits, entry.Id, evictedFiles);
                PersistIndexLocked();

                DeleteFilesQuietly(evictedFiles);
                CleanupOrphanFilesLocked();
                return new HistoryStoreWriteResult(true, false, entry, evictedCount);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                TryDeleteFileQuietly(imageFullPath);
                TryDeleteFileQuietly(thumbFullPath);
                return new HistoryStoreWriteResult(false, false, null, 0, ex.Message);
            }
        }
    }

    public bool TouchEntryDelivery(
        string entryId,
        HistoryDeliveryKind additionalDeliveryKinds,
        DateTimeOffset? updatedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return false;
        }

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return false;
            }

            int index = FindEntryIndexLocked(entryId);
            if (index < 0)
            {
                return false;
            }

            List<HistoryEntry> backupSnapshot = [.. _entries];
            try
            {
                HistoryEntry existing = _entries[index];
                DateTimeOffset nextTime = (updatedAtUtc ?? _timeProvider.GetUtcNow()).ToUniversalTime();
                HistoryEntry updated = existing with
                {
                    CapturedAtUtc = nextTime >= existing.CapturedAtUtc ? nextTime : existing.CapturedAtUtc,
                    DeliveryKinds = existing.DeliveryKinds | additionalDeliveryKinds
                };

                _entries[index] = updated;
                SortEntriesNewestFirstLocked();
                PersistIndexLocked();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                return false;
            }
        }
    }

    public HistoryReplaceImageResult ReplaceEntryImage(
        string entryId,
        byte[] pngBytes,
        int width,
        int height,
        HistoryDeliveryKind additionalDeliveryKinds = HistoryDeliveryKind.None,
        bool? isRedacted = null,
        int? redactionCount = null,
        DateTimeOffset? updatedAtUtc = null,
        HistoryRetentionLimits? limits = null)
    {
        if (string.IsNullOrWhiteSpace(entryId) || pngBytes is null || pngBytes.Length == 0 || width <= 0 || height <= 0)
        {
            return new HistoryReplaceImageResult(false, null, 0, "Invalid replace image arguments.");
        }

        string newSha256 = ComputeSha256Hex(pngBytes);
        byte[] newThumbBytes;
        try
        {
            newThumbBytes = HistoryThumbnailBuilder.BuildFromPngBytes(pngBytes).JpegBytes;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return new HistoryReplaceImageResult(false, null, 0, ex.Message);
        }

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return new HistoryReplaceImageResult(false, null, 0, "History index is temporarily unavailable.");
            }

            int index = FindEntryIndexLocked(entryId);
            if (index < 0)
            {
                return new HistoryReplaceImageResult(false, null, 0, "History entry not found.");
            }

            HistoryEntry existing = _entries[index];
            List<string> staleOrEvictedFiles = [];
            List<HistoryEntry> backupSnapshot = [.. _entries];

            // 始终先落盘全新轮换版本文件，待 index.json 原子提交成功后再删除旧媒体文件，确保异常时 100% 原子回滚。
            string nextImageName = CreateRotatedMediaFileName(existing.Id, ".png");
            string nextThumbName = CreateRotatedMediaFileName(existing.Id, ".jpg");
            string nextImagePath = Path.Combine(_imagesDirectory, nextImageName);
            string nextThumbPath = Path.Combine(_thumbsDirectory, nextThumbName);

            try
            {
                WriteMediaFileAtomically(_imagesDirectory, nextImageName, pngBytes);
                WriteMediaFileAtomically(_thumbsDirectory, nextThumbName, newThumbBytes);

                if (TryGetImagePath(existing, out string oldImagePath) &&
                    !string.Equals(oldImagePath, nextImagePath, PathComparison))
                {
                    staleOrEvictedFiles.Add(oldImagePath);
                }

                if (TryGetThumbnailPath(existing, out string oldThumbPath) &&
                    !string.Equals(oldThumbPath, nextThumbPath, PathComparison))
                {
                    staleOrEvictedFiles.Add(oldThumbPath);
                }

                int nextRedactionCount = redactionCount.HasValue ? Math.Max(0, redactionCount.Value) : existing.RedactionCount;
                bool nextIsRedacted = (isRedacted ?? existing.IsRedacted) || nextRedactionCount > 0;
                DateTimeOffset nowUtc = (updatedAtUtc ?? _timeProvider.GetUtcNow()).ToUniversalTime();

                HistoryEntry replaced = existing with
                {
                    CapturedAtUtc = nowUtc >= existing.CapturedAtUtc ? nowUtc : existing.CapturedAtUtc,
                    Width = width,
                    Height = height,
                    ImageFileName = nextImageName,
                    ThumbnailFileName = nextThumbName,
                    ImageBytesLength = pngBytes.Length,
                    ThumbnailBytesLength = newThumbBytes.Length,
                    Sha256Hex = newSha256,
                    DeliveryKinds = existing.DeliveryKinds | additionalDeliveryKinds,
                    IsRedacted = nextIsRedacted,
                    RedactionCount = nextRedactionCount,
                    OcrText = null,
                    OcrUpdatedAtUtc = null
                };

                _entries[index] = replaced;
                int evictedCount = ApplyRetentionLimitsLocked(limits ?? _defaultLimits, replaced.Id, staleOrEvictedFiles);
                PersistIndexLocked();

                DeleteFilesQuietly(staleOrEvictedFiles);
                CleanupOrphanFilesLocked();
                return new HistoryReplaceImageResult(true, replaced, evictedCount);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                TryDeleteFileQuietly(nextImagePath);
                TryDeleteFileQuietly(nextThumbPath);
                return new HistoryReplaceImageResult(false, null, 0, ex.Message);
            }
        }
    }

    public HistoryEntry? UpdateOcrText(string entryId, string? ocrText)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return null;
        }

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return null;
            }

            int index = FindEntryIndexLocked(entryId);
            if (index < 0)
            {
                return null;
            }

            List<HistoryEntry> backupSnapshot = [.. _entries];
            try
            {
                string sanitized = HistoryPrivacyFilter.SanitizeOcrText(ocrText, HistoryPrivacyFilter.MaxOcrTextLength);
                HistoryEntry existing = _entries[index];
                HistoryEntry updated = existing with
                {
                    OcrText = string.IsNullOrEmpty(sanitized) ? null : sanitized,
                    OcrUpdatedAtUtc = string.IsNullOrEmpty(sanitized) ? null : _timeProvider.GetUtcNow()
                };

                _entries[index] = updated;
                PersistIndexLocked();
                return updated;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                return null;
            }
        }
    }

    public HistoryEntry? SetPinned(string entryId, bool isPinned)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return null;
        }

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return null;
            }

            int index = FindEntryIndexLocked(entryId);
            if (index < 0)
            {
                return null;
            }

            HistoryEntry existing = _entries[index];
            if (existing.IsPinned == isPinned)
            {
                return existing;
            }

            List<HistoryEntry> backupSnapshot = [.. _entries];
            try
            {
                HistoryEntry updated = existing with { IsPinned = isPinned };
                _entries[index] = updated;
                PersistIndexLocked();
                return updated;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                return null;
            }
        }
    }

    public bool DeleteEntry(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return false;
        }

        lock (_syncRoot)
        {
            if (!EnsureLoadedLocked())
            {
                return false;
            }

            int index = FindEntryIndexLocked(entryId);
            if (index < 0)
            {
                return false;
            }

            HistoryEntry removed = _entries[index];
            List<HistoryEntry> backupSnapshot = [.. _entries];
            try
            {
                _entries.RemoveAt(index);
                PersistIndexLocked();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                return false;
            }

            if (TryGetImagePath(removed, out string imagePath))
            {
                TryDeleteFileQuietly(imagePath);
            }

            if (TryGetThumbnailPath(removed, out string thumbPath))
            {
                TryDeleteFileQuietly(thumbPath);
            }

            return true;
        }
    }

    public void ClearAll()
    {
        lock (_syncRoot)
        {
            _entries.Clear();
            _isLoaded = true;
            RecoveredFromBackup = false;
            ClearDiskArtifactsLocked();
        }
    }

    private enum DeduplicateOutcome
    {
        NotMatched,
        Matched,
        PersistFailed
    }

    private DeduplicateOutcome TryDeduplicateLocked(
        string sha256Hex,
        DateTimeOffset nowUtc,
        HistoryDeliveryKind deliveryKinds,
        string sanitizedTitle,
        string normalizedProcess,
        bool isRedacted,
        int redactionCount,
        out HistoryEntry? updatedEntry,
        out string? errorMessage)
    {
        updatedEntry = null;
        errorMessage = null;

        for (int i = 0; i < _entries.Count; i++)
        {
            HistoryEntry candidate = _entries[i];
            if (!string.Equals(candidate.Sha256Hex, sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            TimeSpan delta = (nowUtc - candidate.CapturedAtUtc).Duration();
            if (delta > DeduplicationWindow)
            {
                continue;
            }

            if (!TryGetImagePath(candidate, out string imagePath) || !File.Exists(imagePath))
            {
                continue;
            }

            List<HistoryEntry> backupSnapshot = [.. _entries];
            try
            {
                HistoryEntry merged = candidate with
                {
                    CapturedAtUtc = nowUtc >= candidate.CapturedAtUtc ? nowUtc : candidate.CapturedAtUtc,
                    DeliveryKinds = candidate.DeliveryKinds | deliveryKinds,
                    SourceWindowTitle = string.IsNullOrEmpty(candidate.SourceWindowTitle) ? sanitizedTitle : candidate.SourceWindowTitle,
                    SourceProcessName = string.IsNullOrEmpty(candidate.SourceProcessName) ? normalizedProcess : candidate.SourceProcessName,
                    IsRedacted = candidate.IsRedacted || isRedacted,
                    RedactionCount = Math.Max(candidate.RedactionCount, redactionCount)
                };

                _entries[i] = merged;
                SortEntriesNewestFirstLocked();
                PersistIndexLocked();
                updatedEntry = merged;
                return DeduplicateOutcome.Matched;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _entries.Clear();
                _entries.AddRange(backupSnapshot);
                errorMessage = ex.Message;
                return DeduplicateOutcome.PersistFailed;
            }
        }

        return DeduplicateOutcome.NotMatched;
    }

    private bool EnsureLoadedLocked()
    {
        return _isLoaded || LoadEntriesFromDiskLocked();
    }

    private int FindEntryIndexLocked(string entryId)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].Id, entryId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string CreateEntryId(DateTimeOffset utcTime)
    {
        string token = Guid.NewGuid().ToString("N")[..8];
        return string.Create(CultureInfo.InvariantCulture, $"{utcTime:yyyyMMdd_HHmmssfff}_{token}");
    }

    private static string EnsureTrailingSeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }
}
