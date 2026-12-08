using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenshotApp.Core.History;

public sealed partial class DiskHistoryStore
{
    internal const int IndexSchemaVersion = 1;
    public const string IndexFileName = "index.json";
    public const string IndexBackupFileName = "index.json.bak";
    public const string ImagesFolderName = "images";
    public const string ThumbnailsFolderName = "thumbs";

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly JsonSerializerOptions CompactJsonOptions = CreateJsonOptions();

    private sealed class HistoryIndexDocument
    {
        public int SchemaVersion { get; set; } = IndexSchemaVersion;

        public List<HistoryEntry> Entries { get; set; } = [];
    }

    public bool IsSafeImageFileName(string? fileName)
    {
        return IsSafeMediaFileName(fileName, ".png", _imagesDirectory, _imagesDirectoryPrefix);
    }

    public bool IsSafeThumbnailFileName(string? fileName)
    {
        return IsSafeMediaFileName(fileName, ".jpg", _thumbsDirectory, _thumbsDirectoryPrefix);
    }

    public bool TryGetImagePath(HistoryEntry? entry, out string fullPath)
    {
        return TryResolveMediaPath(entry?.ImageFileName, ".png", _imagesDirectory, _imagesDirectoryPrefix, out fullPath);
    }

    public bool TryGetThumbnailPath(HistoryEntry? entry, out string fullPath)
    {
        return TryResolveMediaPath(entry?.ThumbnailFileName, ".jpg", _thumbsDirectory, _thumbsDirectoryPrefix, out fullPath);
    }

    private static bool IsSafeMediaFileName(
        string? fileName,
        string expectedExtension,
        string directory,
        string directoryPrefix)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 128)
        {
            return false;
        }

        if (!fileName.EndsWith(expectedExtension, StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("..", StringComparison.Ordinal) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.Contains(':') ||
            fileName.IndexOfAny(InvalidFileNameChars) >= 0)
        {
            return false;
        }

        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(Path.Combine(directory, fileName));
        return fullPath.StartsWith(directoryPrefix, PathComparison);
    }

    private static bool TryResolveMediaPath(
        string? fileName,
        string expectedExtension,
        string directory,
        string directoryPrefix,
        out string fullPath)
    {
        fullPath = string.Empty;
        if (!IsSafeMediaFileName(fileName, expectedExtension, directory, directoryPrefix))
        {
            return false;
        }

        fullPath = Path.GetFullPath(Path.Combine(directory, fileName!));
        return true;
    }

    private enum IndexReadStatus
    {
        Loaded,
        Missing,
        Corrupt,
        IoUnavailable
    }

    private bool LoadEntriesFromDiskLocked()
    {
        if (!Directory.Exists(_historyDirectory))
        {
            _entries.Clear();
            _isLoaded = true;
            return true;
        }

        IndexReadStatus primaryStatus = ReadIndexFile(_indexFilePath, out List<HistoryEntry>? primaryEntries);
        if (primaryStatus == IndexReadStatus.Loaded)
        {
            _entries.Clear();
            AddSanitizedEntriesLocked(primaryEntries!);
            SortEntriesNewestFirstLocked();
            _isLoaded = true;
            CleanupOrphanFilesLocked();
            return true;
        }

        if (primaryStatus == IndexReadStatus.IoUnavailable)
        {
            // 瞬态 IO 占锁绝不可误判为损坏：禁止隔离主索引、禁止孤儿清扫、禁止永久锁死空加载态。
            return false;
        }

        if (primaryStatus == IndexReadStatus.Corrupt)
        {
            TryQuarantineCorruptIndexLocked();
        }

        IndexReadStatus backupStatus = ReadIndexFile(_indexBackupPath, out List<HistoryEntry>? backupEntries);
        if (backupStatus == IndexReadStatus.Loaded)
        {
            _entries.Clear();
            AddSanitizedEntriesLocked(backupEntries!);
            SortEntriesNewestFirstLocked();
            RecoveredFromBackup = true;
            _isLoaded = true;
            CleanupOrphanFilesLocked();
            return true;
        }

        if (backupStatus == IndexReadStatus.IoUnavailable)
        {
            return false;
        }

        _entries.Clear();
        _isLoaded = true;
        CleanupOrphanFilesLocked();
        return true;
    }

    private static IndexReadStatus ReadIndexFile(string path, out List<HistoryEntry>? entries)
    {
        entries = null;
        if (!File.Exists(path))
        {
            return IndexReadStatus.Missing;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return IndexReadStatus.Corrupt;
            }

            HistoryIndexDocument? doc = JsonSerializer.Deserialize<HistoryIndexDocument>(json, CompactJsonOptions);
            if (doc is null || doc.SchemaVersion != IndexSchemaVersion || doc.Entries is null)
            {
                return IndexReadStatus.Corrupt;
            }

            entries = doc.Entries;
            return IndexReadStatus.Loaded;
        }
        catch (JsonException)
        {
            return IndexReadStatus.Corrupt;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return IndexReadStatus.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return IndexReadStatus.IoUnavailable;
        }
    }

    private void AddSanitizedEntriesLocked(List<HistoryEntry> rawEntries)
    {
        HashSet<string> seenIds = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < rawEntries.Count; i++)
        {
            HistoryEntry? raw = rawEntries[i];
            if (raw is null ||
                string.IsNullOrWhiteSpace(raw.Id) ||
                !IsSafeImageFileName(raw.ImageFileName) ||
                !IsSafeThumbnailFileName(raw.ThumbnailFileName) ||
                raw.Width <= 0 ||
                raw.Height <= 0)
            {
                continue;
            }

            string id = raw.Id.Trim();
            if (!seenIds.Add(id))
            {
                continue;
            }

            string sanitizedOcr = HistoryPrivacyFilter.SanitizeOcrText(raw.OcrText);
            _entries.Add(raw with
            {
                Id = id,
                ImageBytesLength = Math.Max(0L, raw.ImageBytesLength),
                ThumbnailBytesLength = Math.Max(0L, raw.ThumbnailBytesLength),
                Sha256Hex = (raw.Sha256Hex ?? string.Empty).Trim().ToLowerInvariant(),
                SourceWindowTitle = HistoryPrivacyFilter.SanitizeWindowTitle(raw.SourceWindowTitle),
                SourceProcessName = Configuration.HistoryPreferences.NormalizeProcessFileName(raw.SourceProcessName),
                RedactionCount = Math.Max(0, raw.RedactionCount),
                IsRedacted = raw.IsRedacted || raw.RedactionCount > 0,
                OcrText = string.IsNullOrEmpty(sanitizedOcr) ? null : sanitizedOcr,
                OcrUpdatedAtUtc = string.IsNullOrEmpty(sanitizedOcr) ? null : raw.OcrUpdatedAtUtc
            });
        }
    }

    private void PersistIndexLocked()
    {
        Directory.CreateDirectory(_historyDirectory);

        HistoryIndexDocument document = new()
        {
            SchemaVersion = IndexSchemaVersion,
            Entries = _entries
        };

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(document, CompactJsonOptions);
        string tempPath = Path.Combine(_historyDirectory, $"{IndexFileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            WriteBytesWithFlush(tempPath, payload);

            if (File.Exists(_indexFilePath))
            {
                File.Replace(tempPath, _indexFilePath, _indexBackupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, _indexFilePath, overwrite: true);
            }
        }
        catch
        {
            TryDeleteFileQuietly(tempPath);
            throw;
        }
    }

    private void TryQuarantineCorruptIndexLocked()
    {
        try
        {
            if (!File.Exists(_indexFilePath))
            {
                return;
            }

            string timestamp = _timeProvider.GetUtcNow().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string quarantinePath = Path.Combine(_historyDirectory, $"{IndexFileName}.corrupt.{timestamp}.bak");
            if (File.Exists(quarantinePath))
            {
                quarantinePath = Path.Combine(
                    _historyDirectory,
                    $"{IndexFileName}.corrupt.{timestamp}_{Guid.NewGuid():N}"[..48] + ".bak");
            }

            File.Move(_indexFilePath, quarantinePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void WriteMediaFileAtomically(string directory, string fileName, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        string targetPath = Path.Combine(directory, fileName);
        string tempPath = Path.Combine(directory, $"{fileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            WriteBytesWithFlush(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteFileQuietly(tempPath);
            throw;
        }
    }

    private void TryWriteEmptyIndexOverwriteLocked()
    {
        string tempPath = Path.Combine(_historyDirectory, $"{IndexFileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(_historyDirectory);
            HistoryIndexDocument emptyDoc = new()
            {
                SchemaVersion = IndexSchemaVersion,
                Entries = []
            };

            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(emptyDoc, CompactJsonOptions);
            WriteBytesWithFlush(tempPath, payload);
            // 直接覆盖主索引而不触碰可能被占锁的 index.json.bak，彻底阻断重启从 .bak 复活已焚毁元数据。
            File.Move(tempPath, _indexFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteFileQuietly(tempPath);
        }
    }

    private static string CreateRotatedMediaFileName(string id, string extension)
    {
        string token = Guid.NewGuid().ToString("N")[..8];
        const int maxPrefixLength = 39;
        string safePrefix = SanitizeIdPrefix(id, maxPrefixLength);
        return $"{safePrefix}_{token}{extension}";
    }

    private static string SanitizeIdPrefix(string? id, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return "entry";
        }

        Span<char> buffer = stackalloc char[Math.Min(id.Length, maxLength)];
        int count = 0;
        for (int i = 0; i < id.Length && count < buffer.Length; i++)
        {
            char c = id[i];
            if (char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-')
            {
                buffer[count++] = c;
            }
        }

        return count > 0 ? new string(buffer[..count]) : "entry";
    }

    private static void WriteBytesWithFlush(string path, byte[] bytes)
    {
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new()
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
