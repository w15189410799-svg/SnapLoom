using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 轻量贴图工作台快照原子持久化存储（纯 Core + SkiaSharp PNG 编解码）：
/// 1. 严格执行数量上限（默认 24 张）、总容量上限（默认 64 MB）与文件名防路径穿越校验；
/// 2. 原子落盘：先写带批次令牌的新 PNG 与 workspace.json.tmp，原子替换 workspace.json 后再清理淘汰旧 PNG，杜绝僵尸文件；
/// 3. 容错加载：目录/文件不存在返回空结果，单条 PNG 缺失或损坏时安全跳过绝不崩溃。
/// </summary>
public sealed class PinWorkspaceSnapshotStore
{
    public const int MaxPinCount = 24;
    public const long MaxTotalBytes = 64L * 1024L * 1024L;
    public const string ManifestFileName = "workspace.json";

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    private readonly string _snapshotDirectory;
    private readonly string _snapshotDirectoryPrefix;
    private readonly string _manifestFilePath;
    private readonly TimeProvider _timeProvider;
    private readonly int _maxPinCount;
    private readonly long _maxTotalBytes;
    private readonly object _syncRoot = new();
    private bool _hasCachedItemCount;
    private bool _cachedManifestExists;
    private long _cachedManifestLastWriteUtcTicks;
    private long _cachedManifestLength;
    private int _cachedItemCount;

    public PinWorkspaceSnapshotStore(
        string? snapshotDirectory = null,
        TimeProvider? timeProvider = null,
        int maxPinCount = MaxPinCount,
        long maxTotalBytes = MaxTotalBytes)
    {
        if (maxPinCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPinCount), maxPinCount, "Max pin count must be >= 1.");
        }

        if (maxTotalBytes < 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalBytes), maxTotalBytes, "Max total bytes must be >= 1024.");
        }

        string resolvedDir = string.IsNullOrWhiteSpace(snapshotDirectory)
            ? GetDefaultSnapshotDirectory()
            : snapshotDirectory;

        _snapshotDirectory = Path.GetFullPath(resolvedDir);
        _snapshotDirectoryPrefix = _snapshotDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? _snapshotDirectory
            : _snapshotDirectory + Path.DirectorySeparatorChar;
        _manifestFilePath = Path.Combine(_snapshotDirectory, ManifestFileName);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxPinCount = maxPinCount;
        _maxTotalBytes = maxTotalBytes;
    }

    public string SnapshotDirectory => _snapshotDirectory;

    public string ManifestFilePath => _manifestFilePath;

    internal int ManifestReadCountForTesting { get; private set; }

    public static string GetDefaultSnapshotDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string baseRoot = string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData;
        return Path.Combine(baseRoot, "ScreenshotApp", "pin-snapshots");
    }

    public bool IsSafeImageFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 128)
        {
            return false;
        }

        if (!fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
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

        string fullPath = Path.GetFullPath(Path.Combine(_snapshotDirectory, fileName));
        return fullPath.StartsWith(_snapshotDirectoryPrefix, PathComparison);
    }

    public PinWorkspaceSnapshotSaveResult Save(PinWorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_syncRoot)
        {
            IReadOnlyList<PinWorkspaceSnapshotItem> sourceItems = snapshot.Items ?? [];
            if (sourceItems.Count == 0)
            {
                ClearSnapshotLocked();
                return new PinWorkspaceSnapshotSaveResult(true, 0, 0, 0);
            }

            Directory.CreateDirectory(_snapshotDirectory);
            string batchToken = Guid.NewGuid().ToString("N")[..10];
            List<PinWorkspaceSnapshotItem> committedItems = [];
            List<(string FileName, string FullPath, long ByteLength)> writtenFiles = [];
            long pngBytesTotal = 0;
            int skippedCount = 0;
            string tempManifestPath = Path.Combine(_snapshotDirectory, $"{ManifestFileName}.{batchToken}.tmp");

            try
            {
                for (int i = 0; i < sourceItems.Count; i++)
                {
                    PinWorkspaceSnapshotItem? item = sourceItems[i];
                    if (item is null || item.Image is null || committedItems.Count >= _maxPinCount)
                    {
                        skippedCount++;
                        continue;
                    }

                    byte[] pngBytes = ImageCodec.EncodePng(item.Image);
                    if (pngBytes.Length == 0 || pngBytesTotal + pngBytes.Length > _maxTotalBytes)
                    {
                        skippedCount++;
                        continue;
                    }

                    string safeId = SanitizeItemId(item.Id);
                    string shortId = safeId.Length > 8 ? safeId[..8] : safeId;
                    string fileName = string.Format(
                        CultureInfo.InvariantCulture,
                        "pin_{0:D2}_{1}_{2}.png",
                        committedItems.Count,
                        shortId,
                        batchToken);
                    string fullPath = Path.Combine(_snapshotDirectory, fileName);

                    WriteBytesAtomically(fullPath, pngBytes);
                    writtenFiles.Add((fileName, fullPath, pngBytes.Length));
                    pngBytesTotal += pngBytes.Length;
                    committedItems.Add(SanitizeItemForSave(item, safeId, fileName));
                }

                if (committedItems.Count == 0)
                {
                    CleanupFilesQuietly(writtenFiles.Select(static f => f.FullPath));
                    return new PinWorkspaceSnapshotSaveResult(
                        false,
                        0,
                        skippedCount,
                        0,
                        "当前贴图均无效或超出 64 MB 容量上限，未保存快照。");
                }

                DateTimeOffset savedAtUtc = snapshot.SavedAtUtc == default
                    ? _timeProvider.GetUtcNow()
                    : snapshot.SavedAtUtc.ToUniversalTime();

                byte[] manifestBytes = SerializeManifestWithCapacityTrim(
                    savedAtUtc,
                    committedItems,
                    writtenFiles,
                    ref pngBytesTotal,
                    ref skippedCount);

                if (committedItems.Count == 0)
                {
                    CleanupFilesQuietly(writtenFiles.Select(static f => f.FullPath));
                    return new PinWorkspaceSnapshotSaveResult(
                        false,
                        0,
                        skippedCount,
                        0,
                        "贴图快照超出容量上限，未能保存。");
                }

                WriteBytesAtomically(tempManifestPath, manifestBytes);
                File.Move(tempManifestPath, _manifestFilePath, overwrite: true);
                InvalidateItemCountCacheLocked();

                HashSet<string> keepNames = new(PathComparer);
                for (int i = 0; i < writtenFiles.Count; i++)
                {
                    keepNames.Add(writtenFiles[i].FileName);
                }

                CleanupObsoleteFilesLocked(keepNames);

                string? warning = skippedCount > 0
                    ? $"已保存 {committedItems.Count} 张贴图，另有 {skippedCount} 张因超出上限或无效被跳过。"
                    : null;

                return new PinWorkspaceSnapshotSaveResult(
                    true,
                    committedItems.Count,
                    skippedCount,
                    pngBytesTotal + manifestBytes.Length,
                    warning);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                TryDeleteQuietly(tempManifestPath);
                CleanupFilesQuietly(writtenFiles.Select(static f => f.FullPath));
                return new PinWorkspaceSnapshotSaveResult(false, 0, sourceItems.Count, 0, ex.Message);
            }
        }
    }

    public PinWorkspaceSnapshotLoadResult Load()
    {
        lock (_syncRoot)
        {
            if (!TryReadManifestLocked(out PinWorkspaceSnapshot? parsed, out string? manifestWarning, out _))
            {
                return PinWorkspaceSnapshotLoadResult.Empty(manifestWarning);
            }

            IReadOnlyList<PinWorkspaceSnapshotItem> rawItems = parsed!.Items ?? [];
            List<PinWorkspaceSnapshotItem> loadedItems = [];
            int skippedCount = 0;
            long bytesReadTotal = 0;

            for (int i = 0; i < rawItems.Count; i++)
            {
                if (loadedItems.Count >= _maxPinCount)
                {
                    skippedCount++;
                    continue;
                }

                PinWorkspaceSnapshotItem? item = rawItems[i];
                if (item is null ||
                    !TryResolveExistingImagePath(item.ImageFileName, out string fullPath, out long fileLength, out _) ||
                    fileLength <= 0 ||
                    bytesReadTotal + fileLength > _maxTotalBytes)
                {
                    skippedCount++;
                    continue;
                }

                CapturedImage? decoded = TryDecodePngFile(fullPath);
                if (decoded is null)
                {
                    skippedCount++;
                    continue;
                }

                bytesReadTotal += fileLength;
                loadedItems.Add(SanitizeItemForLoad(item, decoded));
            }

            if (loadedItems.Count == 0)
            {
                string? warning = skippedCount > 0 ? "快照中的贴图文件已缺失或损坏。" : manifestWarning;
                return PinWorkspaceSnapshotLoadResult.Empty(warning, skippedCount);
            }

            PinWorkspaceSnapshot loadedSnapshot = new()
            {
                SchemaVersion = PinWorkspaceSnapshot.CurrentSchemaVersion,
                SavedAtUtc = parsed.SavedAtUtc,
                Items = loadedItems
            };

            string? partialWarning = skippedCount > 0
                ? $"已跳过 {skippedCount} 张缺失或损坏的快照条目。"
                : null;
            return new PinWorkspaceSnapshotLoadResult(loadedSnapshot, skippedCount, partialWarning);
        }
    }

    public bool HasValidSnapshot() => GetSnapshotItemCount() > 0;

    public int GetSnapshotItemCount()
    {
        lock (_syncRoot)
        {
            if (!TryReadManifestSignature(out bool exists, out long lastWriteUtcTicks, out long length))
            {
                return 0;
            }

            if (_hasCachedItemCount &&
                _cachedManifestExists == exists &&
                _cachedManifestLastWriteUtcTicks == lastWriteUtcTicks &&
                _cachedManifestLength == length)
            {
                return _cachedItemCount;
            }

            if (!exists)
            {
                UpdateItemCountCacheLocked(exists: false, lastWriteUtcTicks: 0, length: 0, itemCount: 0);
                return 0;
            }

            int validCount = 0;
            bool transientIoError = false;
            if (TryReadManifestLocked(out PinWorkspaceSnapshot? parsed, out _, out bool manifestTransientIoError))
            {
                IReadOnlyList<PinWorkspaceSnapshotItem> items = parsed!.Items ?? [];
                for (int i = 0; i < items.Count && validCount < _maxPinCount; i++)
                {
                    PinWorkspaceSnapshotItem? item = items[i];
                    if (item is null)
                    {
                        continue;
                    }

                    bool resolved = TryResolveExistingImagePath(
                        item.ImageFileName,
                        out _,
                        out long fileLength,
                        out bool imageTransientIoError);
                    if (imageTransientIoError)
                    {
                        transientIoError = true;
                        continue;
                    }

                    if (resolved && fileLength > 0)
                    {
                        validCount++;
                    }
                }
            }
            else
            {
                transientIoError = manifestTransientIoError;
            }

            if (!transientIoError)
            {
                UpdateItemCountCacheLocked(exists: true, lastWriteUtcTicks, length, validCount);
            }

            return validCount;
        }
    }

    public void ClearSnapshot()
    {
        lock (_syncRoot)
        {
            ClearSnapshotLocked();
        }
    }

    private void ClearSnapshotLocked()
    {
        InvalidateItemCountCacheLocked();
        if (!Directory.Exists(_snapshotDirectory))
        {
            return;
        }

        TryDeleteQuietly(_manifestFilePath);
        CleanupObsoleteFilesLocked(keepPngFileNames: null);
    }

    private void InvalidateItemCountCacheLocked()
    {
        _hasCachedItemCount = false;
        _cachedManifestExists = false;
        _cachedManifestLastWriteUtcTicks = 0;
        _cachedManifestLength = 0;
        _cachedItemCount = 0;
    }

    private void UpdateItemCountCacheLocked(bool exists, long lastWriteUtcTicks, long length, int itemCount)
    {
        _hasCachedItemCount = true;
        _cachedManifestExists = exists;
        _cachedManifestLastWriteUtcTicks = lastWriteUtcTicks;
        _cachedManifestLength = length;
        _cachedItemCount = itemCount;
    }

    private bool TryReadManifestSignature(out bool exists, out long lastWriteUtcTicks, out long length)
    {
        exists = false;
        lastWriteUtcTicks = 0;
        length = 0;

        try
        {
            FileInfo info = new(_manifestFilePath);
            if (!info.Exists)
            {
                return true;
            }

            exists = true;
            lastWriteUtcTicks = info.LastWriteTimeUtc.Ticks;
            length = info.Length;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private byte[] SerializeManifestWithCapacityTrim(
        DateTimeOffset savedAtUtc,
        List<PinWorkspaceSnapshotItem> committedItems,
        List<(string FileName, string FullPath, long ByteLength)> writtenFiles,
        ref long pngBytesTotal,
        ref int skippedCount)
    {
        while (committedItems.Count > 0)
        {
            PinWorkspaceSnapshot manifest = new()
            {
                SchemaVersion = PinWorkspaceSnapshot.CurrentSchemaVersion,
                SavedAtUtc = savedAtUtc,
                Items = committedItems
            };

            byte[] manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, SerializerOptions) + Environment.NewLine);
            if (pngBytesTotal + manifestBytes.Length <= _maxTotalBytes)
            {
                return manifestBytes;
            }

            int lastIndex = committedItems.Count - 1;
            committedItems.RemoveAt(lastIndex);
            (string _, string fullPath, long length) = writtenFiles[lastIndex];
            writtenFiles.RemoveAt(lastIndex);
            TryDeleteQuietly(fullPath);
            pngBytesTotal -= length;
            skippedCount++;
        }

        return [];
    }

    private bool TryReadManifestLocked(
        out PinWorkspaceSnapshot? snapshot,
        out string? warning,
        out bool transientIoError)
    {
        snapshot = null;
        warning = null;
        transientIoError = false;

        if (!Directory.Exists(_snapshotDirectory) || !File.Exists(_manifestFilePath))
        {
            transientIoError = true;
            return false;
        }

        try
        {
            ManifestReadCountForTesting++;
            string json = File.ReadAllText(_manifestFilePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                warning = "贴图工作台快照清单为空。";
                return false;
            }

            PinWorkspaceSnapshot? parsed = JsonSerializer.Deserialize<PinWorkspaceSnapshot>(json, SerializerOptions);
            if (parsed is null || parsed.SchemaVersion != PinWorkspaceSnapshot.CurrentSchemaVersion)
            {
                warning = "贴图工作台快照版本不受支持或已损坏。";
                return false;
            }

            snapshot = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            warning = $"读取贴图工作台快照失败：{ex.Message}";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warning = $"读取贴图工作台快照失败：{ex.Message}";
            transientIoError = true;
            return false;
        }
    }

    private bool TryResolveExistingImagePath(
        string? fileName,
        out string fullPath,
        out long fileLength,
        out bool transientIoError)
    {
        fullPath = string.Empty;
        fileLength = 0;
        transientIoError = false;

        if (!IsSafeImageFileName(fileName))
        {
            return false;
        }

        string candidate = Path.GetFullPath(Path.Combine(_snapshotDirectory, fileName!));
        try
        {
            FileInfo info = new(candidate);
            if (!info.Exists)
            {
                return false;
            }

            fullPath = candidate;
            fileLength = info.Length;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            transientIoError = true;
            return false;
        }
    }

    private static CapturedImage? TryDecodePngFile(string fullPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(fullPath);
            return ImageCodec.DecodePng(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void CleanupObsoleteFilesLocked(HashSet<string>? keepPngFileNames)
    {
        if (!Directory.Exists(_snapshotDirectory))
        {
            return;
        }

        try
        {
            foreach (string pngPath in Directory.EnumerateFiles(_snapshotDirectory, "*.png", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(pngPath);
                if (keepPngFileNames is null || !keepPngFileNames.Contains(name))
                {
                    TryDeleteQuietly(pngPath);
                }
            }

            foreach (string tmpPath in Directory.EnumerateFiles(_snapshotDirectory, "*.tmp", SearchOption.TopDirectoryOnly))
            {
                TryDeleteQuietly(tmpPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static PinWorkspaceSnapshotItem SanitizeItemForSave(PinWorkspaceSnapshotItem item, string safeId, string fileName)
    {
        return new PinWorkspaceSnapshotItem
        {
            Id = safeId,
            ImageFileName = fileName,
            PhysicalBounds = item.PhysicalBounds,
            Scale = SanitizeScale(item.Scale),
            Opacity = SanitizeOpacity(item.Opacity),
            IsClickThrough = item.IsClickThrough,
            IsThumbnailCollapsed = item.IsThumbnailCollapsed,
            PreCollapseBounds = item.PreCollapseBounds is { IsEmpty: false } pcb ? pcb : null,
            PreCollapseScale = item.PreCollapseScale is { } pcs ? SanitizeScale(pcs) : null,
            DockEdge = Enum.IsDefined(item.DockEdge) ? item.DockEdge : PinDockEdge.None,
            PreDockBounds = item.PreDockBounds is { IsEmpty: false } pdb ? pdb : null,
            PreDockScale = item.PreDockScale is { } pds ? SanitizeScale(pds) : null,
            PreDockThumbnailCollapsed = item.PreDockThumbnailCollapsed,
            AnnotationsPayload = item.AnnotationsPayload,
            Marker = SanitizeMarkerForSave(item.Marker),
            Image = null
        };
    }

    private static PinWorkspaceSnapshotItem SanitizeItemForLoad(PinWorkspaceSnapshotItem item, CapturedImage image)
    {
        return new PinWorkspaceSnapshotItem
        {
            Id = SanitizeItemId(item.Id),
            ImageFileName = item.ImageFileName,
            PhysicalBounds = item.PhysicalBounds,
            Scale = SanitizeScale(item.Scale),
            Opacity = SanitizeOpacity(item.Opacity),
            IsClickThrough = item.IsClickThrough,
            IsThumbnailCollapsed = item.IsThumbnailCollapsed,
            PreCollapseBounds = item.PreCollapseBounds is { IsEmpty: false } pcb ? pcb : null,
            PreCollapseScale = item.PreCollapseScale is { } pcs ? SanitizeScale(pcs) : null,
            DockEdge = Enum.IsDefined(item.DockEdge) ? item.DockEdge : PinDockEdge.None,
            PreDockBounds = item.PreDockBounds is { IsEmpty: false } pdb ? pdb : null,
            PreDockScale = item.PreDockScale is { } pds ? SanitizeScale(pds) : null,
            PreDockThumbnailCollapsed = item.PreDockThumbnailCollapsed,
            AnnotationsPayload = item.AnnotationsPayload,
            Marker = SanitizeMarkerForLoad(item.Marker),
            Image = image
        };
    }

    private static PinMarker? SanitizeMarkerForSave(PinMarker? marker)
    {
        if (marker is null)
        {
            return null;
        }

        PinMarker normalized = marker.Normalize();
        return normalized.IsEmpty ? null : normalized;
    }

    private static PinMarker SanitizeMarkerForLoad(PinMarker? marker)
    {
        return marker is null ? PinMarker.Empty : marker.Normalize();
    }

    private static string SanitizeItemId(string? rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return Guid.NewGuid().ToString("N");
        }

        Span<char> buffer = stackalloc char[Math.Min(rawId.Length, 32)];
        int count = 0;
        for (int i = 0; i < rawId.Length && count < buffer.Length; i++)
        {
            char c = rawId[i];
            if (char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')
            {
                buffer[count++] = c;
            }
        }

        return count > 0 ? new string(buffer[..count]) : Guid.NewGuid().ToString("N");
    }

    private static double SanitizeScale(double scale)
    {
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0d)
        {
            return 1.0;
        }

        return Math.Clamp(scale, PinWindowMath.AbsoluteMinScale, PinWindowMath.MaxScale);
    }

    private static double SanitizeOpacity(double opacity)
    {
        if (double.IsNaN(opacity) || double.IsInfinity(opacity))
        {
            return PinWindowMath.MaxOpacity;
        }

        return PinWindowMath.ClampOpacity(opacity);
    }

    private static void WriteBytesAtomically(string path, byte[] bytes)
    {
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    private static void CleanupFilesQuietly(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            TryDeleteQuietly(path);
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
