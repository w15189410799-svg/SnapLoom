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

    private void LoadEntriesFromDiskLocked()
    {
        _entries.Clear();
        _isLoaded = true;

        if (!Directory.Exists(_historyDirectory))
        {
            return;
        }

        bool loadedFromPrimary = false;
        if (File.Exists(_indexFilePath))
        {
            if (TryReadIndexFile(_indexFilePath, out List<HistoryEntry>? primaryEntries))
            {
                AddSanitizedEntriesLocked(primaryEntries!);
                loadedFromPrimary = true;
            }
            else
            {
                TryQuarantineCorruptIndexLocked();
            }
        }

        if (!loadedFromPrimary && File.Exists(_indexBackupPath))
        {
            if (TryReadIndexFile(_indexBackupPath, out List<HistoryEntry>? backupEntries))
            {
                AddSanitizedEntriesLocked(backupEntries!);
                RecoveredFromBackup = true;
            }
        }

        SortEntriesNewestFirstLocked();
        CleanupOrphanFilesLocked();
    }

    private static bool TryReadIndexFile(string path, out List<HistoryEntry>? entries)
    {
        entries = null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            HistoryIndexDocument? doc = JsonSerializer.Deserialize<HistoryIndexDocument>(json, CompactJsonOptions);
            if (doc is null || doc.SchemaVersion != IndexSchemaVersion || doc.Entries is null)
            {
                return false;
            }

            entries = doc.Entries;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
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

    private static string WriteOrRotateMediaFileAtomically(
        string directory,
        string preferredFileName,
        string id,
        string extension,
        byte[] bytes,
        List<string> staleFilesToClean)
    {
        Directory.CreateDirectory(directory);
        string preferredPath = Path.Combine(directory, preferredFileName);
        string tempPath = Path.Combine(directory, $"{preferredFileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            WriteBytesWithFlush(tempPath, bytes);
            try
            {
                File.Move(tempPath, preferredPath, overwrite: true);
                return preferredFileName;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 旧媒体文件正被外部占锁时自动换用版本化安全文件名，保障二次脱敏覆写必达。
                string rotatedName = $"{id}_{Guid.NewGuid():N}"[..Math.Min(id.Length + 9, 48)] + extension;
                string rotatedPath = Path.Combine(directory, rotatedName);
                File.Move(tempPath, rotatedPath, overwrite: true);
                staleFilesToClean.Add(preferredPath);
                return rotatedName;
            }
        }
        catch
        {
            TryDeleteFileQuietly(tempPath);
            throw;
        }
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
