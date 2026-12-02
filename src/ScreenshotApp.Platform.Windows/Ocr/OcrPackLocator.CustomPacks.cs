using System.Text.Json;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

public sealed partial class OcrPackLocator
{
    private const long MaxCustomManifestBytes = 64 * 1024;
    private const int MaxDisplayTextLength = 80;

    public IReadOnlyList<OcrDiscoveredPack> DiscoverCustomPacks()
    {
        string packsDir = PacksCollectionDirectory;
        if (!Directory.Exists(packsDir))
        {
            return [];
        }

        string[] subDirs;
        try
        {
            subDirs = Directory.GetDirectories(packsDir);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }

        Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);

        List<OcrDiscoveredPack> discovered = [];
        HashSet<string> seenIds = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < subDirs.Length; i++)
        {
            string subDir = subDirs[i];
            string dirName = Path.GetFileName(Path.TrimEndingDirectorySeparator(subDir));
            if (string.IsNullOrEmpty(dirName) || dirName.StartsWith('.'))
            {
                continue;
            }

            OcrPackDescriptor? customDescriptor = TryLoadCustomPackManifest(subDir);
            if (customDescriptor is null || !seenIds.Add(customDescriptor.PackId))
            {
                continue;
            }

            OcrPackStatus status = InspectPackInDirectory(customDescriptor, subDir, isLegacyLayout: false);
            discovered.Add(new OcrDiscoveredPack(customDescriptor, status, subDir));
        }

        discovered.Sort((a, b) => string.Compare(a.Descriptor.PackId, b.Descriptor.PackId, StringComparison.OrdinalIgnoreCase));
        return discovered;
    }

    internal string? TryFindCustomPackDirectory(string packId)
    {
        IReadOnlyList<OcrDiscoveredPack> custom = DiscoverCustomPacks();
        for (int i = 0; i < custom.Count; i++)
        {
            if (string.Equals(custom[i].Descriptor.PackId, packId, StringComparison.OrdinalIgnoreCase))
            {
                return custom[i].ConfiguredPackDirectory;
            }
        }

        return null;
    }

    private OcrPackDescriptor? FindOfficialPack(string packId)
    {
        for (int i = 0; i < _officialPacks.Count; i++)
        {
            if (string.Equals(_officialPacks[i].PackId, packId, StringComparison.OrdinalIgnoreCase))
            {
                return _officialPacks[i];
            }
        }

        return null;
    }

    private bool IsReservedPackId(string packId)
    {
        if (string.Equals(packId, RuntimeFolderName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(packId, PacksFolderName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(packId, DefaultPackId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(packId, V5MobilePackId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return FindOfficialPack(packId) is not null;
    }

    private OcrPackStatus InspectOfficialPack(OcrPackDescriptor descriptor)
    {
        string newPackDir = GetPackDirectory(descriptor.PackId);
        OcrPackStatus newLayoutStatus = InspectPackInDirectory(descriptor, newPackDir, isLegacyLayout: false);
        if (newLayoutStatus.IsReady)
        {
            return newLayoutStatus;
        }

        // 平滑兼容 Task 25~26 旧目录 ocr-packs\v6-tiny\（以及单目录构造传入的自定义路径）。
        if (string.Equals(descriptor.PackId, DefaultPackId, StringComparison.OrdinalIgnoreCase))
        {
            OcrPackStatus legacyStatus = InspectPackInDirectory(descriptor, LegacyV6TinyDirectory, isLegacyLayout: true);
            if (legacyStatus.IsReady)
            {
                return legacyStatus;
            }

            if (_explicitLegacyPackDirectory is not null && !Directory.Exists(newPackDir))
            {
                return legacyStatus;
            }
        }

        return newLayoutStatus;
    }

    private OcrPackStatus InspectPackInDirectory(
        OcrPackDescriptor descriptor,
        string packDirectory,
        bool isLegacyLayout)
    {
        string clsFileName = descriptor.ClsModelFileName ?? ClsModelFileName;
        string effectiveRuntimeDir = ResolveEffectiveRuntimeDirectory(packDirectory, clsFileName, isLegacyLayout);

        string onnxPath = Path.Combine(effectiveRuntimeDir, OnnxRuntimeFileName);
        string clsPath = ResolveClsModelPath(effectiveRuntimeDir, packDirectory, clsFileName);
        string detPath = Path.Combine(packDirectory, descriptor.DetModelFileName);
        string recPath = Path.Combine(packDirectory, descriptor.RecModelFileName);
        string dictPath = Path.Combine(packDirectory, descriptor.DictFileName);

        bool hasOnnx = IsValidNonEmptyFile(onnxPath);
        bool hasDet = IsValidNonEmptyFile(detPath);
        bool hasRec = IsValidNonEmptyFile(recPath);
        bool hasDict = IsValidNonEmptyFile(dictPath);
        bool hasCls = IsValidNonEmptyFile(clsPath);

        List<string> missing = [];
        if (!hasOnnx)
        {
            missing.Add(OnnxRuntimeFileName);
        }

        if (!hasDet)
        {
            missing.Add(descriptor.DetModelFileName);
        }

        if (!hasRec)
        {
            missing.Add(descriptor.RecModelFileName);
        }

        if (!hasDict)
        {
            missing.Add(descriptor.DictFileName);
        }

        if (_requireClsModel && !hasCls)
        {
            missing.Add(clsFileName);
        }

        bool isReady = Directory.Exists(packDirectory) && missing.Count == 0;
        string? message = isReady
            ? null
            : $"High-accuracy OCR pack '{descriptor.PackId}' is incomplete in '{packDirectory}'. Missing: {string.Join(", ", missing)}.";

        return new OcrPackStatus(
            IsReady: isReady,
            PackDirectory: packDirectory,
            OnnxRuntimePath: onnxPath,
            DetModelPath: detPath,
            RecModelPath: recPath,
            DictPath: dictPath,
            ClsModelPath: clsPath,
            HasClsModel: hasCls,
            MissingFiles: missing,
            DiagnosticMessage: message,
            PackId: descriptor.PackId,
            DisplayName: descriptor.DisplayName,
            RuntimeDirectory: effectiveRuntimeDir,
            ModelPreset: descriptor.ModelPreset,
            Languages: descriptor.Languages,
            IsCustomPack: descriptor.IsCustomPack,
            IsLegacyLayout: isLegacyLayout);
    }

    private string ResolveEffectiveRuntimeDirectory(string packDirectory, string clsFileName, bool isLegacyLayout)
    {
        if (HasRuntimeFilesInDirectory(RuntimeDirectory, clsFileName))
        {
            return RuntimeDirectory;
        }

        if (isLegacyLayout && HasRuntimeFilesInDirectory(packDirectory, clsFileName))
        {
            return packDirectory;
        }

        // 若旧版 v6-tiny 目录已有完整共享运行时，也允许新包只读复用。
        if (HasRuntimeFilesInDirectory(LegacyV6TinyDirectory, clsFileName))
        {
            return LegacyV6TinyDirectory;
        }

        return isLegacyLayout ? packDirectory : RuntimeDirectory;
    }

    private static string ResolveClsModelPath(string runtimeDirectory, string packDirectory, string clsFileName)
    {
        string inRuntime = Path.Combine(runtimeDirectory, clsFileName);
        if (IsValidNonEmptyFile(inRuntime))
        {
            return inRuntime;
        }

        string inPack = Path.Combine(packDirectory, clsFileName);
        if (IsValidNonEmptyFile(inPack))
        {
            return inPack;
        }

        return inRuntime;
    }

    private bool HasRuntimeFilesInDirectory(string directory, string clsFileName)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        if (!IsValidNonEmptyFile(Path.Combine(directory, OnnxRuntimeFileName)))
        {
            return false;
        }

        if (_requireClsModel && !IsValidNonEmptyFile(Path.Combine(directory, clsFileName)))
        {
            return false;
        }

        return true;
    }

    private static bool HasCompleteModelFiles(string packDirectory, OcrPackDescriptor descriptor)
    {
        return Directory.Exists(packDirectory) &&
               IsValidNonEmptyFile(Path.Combine(packDirectory, descriptor.DetModelFileName)) &&
               IsValidNonEmptyFile(Path.Combine(packDirectory, descriptor.RecModelFileName)) &&
               IsValidNonEmptyFile(Path.Combine(packDirectory, descriptor.DictFileName));
    }

    private OcrPackDescriptor? TryLoadCustomPackManifest(string packDirectory)
    {
        string manifestPath = Path.Combine(packDirectory, CustomPackManifestFileName);
        try
        {
            FileInfo info = new(manifestPath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxCustomManifestBytes)
            {
                return null;
            }

            using FileStream stream = new(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryGetRequiredString(root, "id", out string id) ||
                !OcrPackIdRules.IsValidPackId(id) ||
                IsReservedPackId(id))
            {
                return null;
            }

            if (!TryGetRequiredString(root, "displayName", out string displayName) ||
                displayName.Length > MaxDisplayTextLength)
            {
                return null;
            }

            if (!TryGetRequiredString(root, "preset", out string presetRaw) ||
                !TryParseStrictPreset(presetRaw, out OcrModelPreset preset))
            {
                return null;
            }

            if (!TryGetSafeModelFile(root, "detFile", packDirectory, out string detFile) ||
                !TryGetSafeModelFile(root, "recFile", packDirectory, out string recFile) ||
                !TryGetSafeModelFile(root, "dictFile", packDirectory, out string dictFile))
            {
                return null;
            }

            string languages = "custom";
            if (TryGetPropertyCaseInsensitive(root, "languages", out JsonElement langElem))
            {
                if (langElem.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                string? rawLang = langElem.GetString()?.Trim();
                if (!string.IsNullOrEmpty(rawLang))
                {
                    languages = rawLang.Length > MaxDisplayTextLength
                        ? rawLang[..MaxDisplayTextLength]
                        : rawLang;
                }
            }

            string? clsFile = null;
            if (TryGetPropertyCaseInsensitive(root, "clsFile", out JsonElement clsElem) &&
                clsElem.ValueKind != JsonValueKind.Null)
            {
                if (clsElem.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                string rawCls = clsElem.GetString() ?? string.Empty;
                if (!OcrPackIdRules.IsSafeFileName(rawCls) || !IsPathInsideDirectory(packDirectory, Path.Combine(packDirectory, rawCls)))
                {
                    return null;
                }

                clsFile = rawCls;
            }

            return new OcrPackDescriptor(
                PackId: id,
                DisplayName: displayName,
                Files: [],
                ModelPreset: preset,
                Languages: languages,
                DetModelFileName: detFile,
                RecModelFileName: recFile,
                DictFileName: dictFile,
                IsCustomPack: true,
                ShortLabel: languages,
                ClsModelFileName: clsFile);
        }
        catch (Exception)
        {
            // 无效或损坏的社区 pack.json 静默跳过，绝不抛出未处理异常。
            return null;
        }
    }

    private static bool TryParseStrictPreset(string raw, out OcrModelPreset preset)
    {
        if (string.Equals(raw, nameof(OcrModelPreset.PPOCRv6Tiny), StringComparison.OrdinalIgnoreCase))
        {
            preset = OcrModelPreset.PPOCRv6Tiny;
            return true;
        }

        if (string.Equals(raw, nameof(OcrModelPreset.PPOCRv5), StringComparison.OrdinalIgnoreCase))
        {
            preset = OcrModelPreset.PPOCRv5;
            return true;
        }

        preset = default;
        return false;
    }

    private static bool TryGetRequiredString(JsonElement obj, string propertyName, out string value)
    {
        value = string.Empty;
        if (!TryGetPropertyCaseInsensitive(obj, propertyName, out JsonElement elem) ||
            elem.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? raw = elem.GetString()?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        value = raw;
        return true;
    }

    private static bool TryGetSafeModelFile(JsonElement obj, string propertyName, string packDirectory, out string fileName)
    {
        fileName = string.Empty;
        if (!TryGetPropertyCaseInsensitive(obj, propertyName, out JsonElement elem) ||
            elem.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? raw = elem.GetString();
        if (!OcrPackIdRules.IsSafeFileName(raw))
        {
            return false;
        }

        string combined = Path.Combine(packDirectory, raw!);
        if (!IsPathInsideDirectory(packDirectory, combined))
        {
            return false;
        }

        fileName = raw!;
        return true;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string propertyName, out JsonElement value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool IsPathInsideDirectory(string baseDirectory, string candidatePath)
    {
        string normalizedBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)) + Path.DirectorySeparatorChar;
        string normalizedCandidate = Path.GetFullPath(candidatePath);
        return normalizedCandidate.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidNonEmptyFile(string path)
    {
        try
        {
            FileInfo info = new(path);
            return info.Exists && info.Length > 0;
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
}
