using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 高精度离线 OCR 模型包完整性快照。
/// </summary>
public sealed record OcrPackStatus(
    bool IsReady,
    string PackDirectory,
    string OnnxRuntimePath,
    string DetModelPath,
    string RecModelPath,
    string DictPath,
    string ClsModelPath,
    bool HasClsModel,
    IReadOnlyList<string> MissingFiles,
    string? DiagnosticMessage = null,
    string PackId = OcrPackLocator.DefaultPackId,
    string DisplayName = "PP-OCRv6 Tiny",
    string? RuntimeDirectory = null,
    OcrModelPreset ModelPreset = OcrModelPreset.PPOCRv6Tiny,
    string Languages = "zh-Hans,en",
    bool IsCustomPack = false,
    bool IsLegacyLayout = false);

/// <summary>
/// 共享 ONNX 运行时底座（runtime\）完整性快照。
/// </summary>
public sealed record OcrRuntimeStatus(
    bool IsReady,
    string RuntimeDirectory,
    string OnnxRuntimePath,
    string ClsModelPath,
    bool HasOnnxRuntime,
    bool HasClsModel,
    IReadOnlyList<string> MissingFiles);

/// <summary>
/// 已发现的语言包（官方包或社区 pack.json 自定义包）及其实时就绪状态。
/// </summary>
public sealed record OcrDiscoveredPack(
    OcrPackDescriptor Descriptor,
    OcrPackStatus Status,
    string ConfiguredPackDirectory);

/// <summary>
/// 高精度按需离线 OCR 多语模型包定位器：
/// - 统一根目录：%LOCALAPPDATA%\ScreenshotApp\ocr-packs\；
/// - 共享运行时：ocr-packs\runtime\（onnxruntime.dll + cls.onnx，所有包复用）；
/// - 语言包目录：ocr-packs\packs\&lt;packId&gt;\（含官方包与社区 pack.json 插件热发现）；
/// - 平滑兼容旧路径：ocr-packs\v6-tiny\。
/// </summary>
public sealed partial class OcrPackLocator
{
    public const string DefaultPackId = "v6-tiny";
    public const string V5MobilePackId = "v5-mobile";
    public const string RuntimeFolderName = "runtime";
    public const string PacksFolderName = "packs";
    public const string CustomPackManifestFileName = "pack.json";

    public const string OnnxRuntimeFileName = "onnxruntime.dll";
    public const string DetModelFileName = "PP-OCRv6_det_tiny.onnx";
    public const string RecModelFileName = "PP-OCRv6_rec_tiny.onnx";
    public const string DictFileName = "ppocrv6_tiny_dict.txt";
    public const string ClsModelFileName = "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx";

    private static readonly IReadOnlyList<OcrPackDescriptor> BuiltInOfficialMetadata =
    [
        new OcrPackDescriptor(
            PackId: DefaultPackId,
            DisplayName: "PP-OCRv6 Tiny",
            Files: [],
            ModelPreset: OcrModelPreset.PPOCRv6Tiny,
            Languages: "zh-Hans,en",
            DetModelFileName: DetModelFileName,
            RecModelFileName: RecModelFileName,
            DictFileName: DictFileName,
            IsCustomPack: false,
            ShortLabel: "中英极速",
            ClsModelFileName: ClsModelFileName),
        new OcrPackDescriptor(
            PackId: V5MobilePackId,
            DisplayName: "PP-OCRv5 Mobile",
            Files: [],
            ModelPreset: OcrModelPreset.PPOCRv5,
            Languages: "zh-Hans,zh-Hant,ja,en",
            DetModelFileName: "ch_PP-OCRv5_det_mobile.onnx",
            RecModelFileName: "ch_PP-OCRv5_rec_mobile.onnx",
            DictFileName: "ppocrv5_dict.txt",
            IsCustomPack: false,
            ShortLabel: "中日英繁",
            ClsModelFileName: ClsModelFileName)
    ];

    private readonly IReadOnlyList<OcrPackDescriptor> _officialPacks;
    private readonly string? _explicitLegacyPackDirectory;
    private readonly bool _requireClsModel;

    public OcrPackLocator(string? packDirectory = null, bool requireClsModel = true)
        : this(
            packsRootDirectory: ResolveRootFromLegacyArgument(packDirectory, out string? explicitLegacyDir),
            explicitLegacyPackDirectory: explicitLegacyDir,
            officialPacks: null,
            requireClsModel: requireClsModel)
    {
    }

    private OcrPackLocator(
        string packsRootDirectory,
        string? explicitLegacyPackDirectory,
        IReadOnlyList<OcrPackDescriptor>? officialPacks,
        bool requireClsModel)
    {
        PacksRootDirectory = Path.GetFullPath(packsRootDirectory);
        _explicitLegacyPackDirectory = explicitLegacyPackDirectory is null
            ? null
            : Path.GetFullPath(explicitLegacyPackDirectory);
        _officialPacks = officialPacks is { Count: > 0 } ? officialPacks : BuiltInOfficialMetadata;
        _requireClsModel = requireClsModel;
    }

    public static OcrPackLocator CreateForRoot(
        string? packsRootDirectory = null,
        IReadOnlyList<OcrPackDescriptor>? officialPacks = null,
        bool requireClsModel = true)
    {
        string root = string.IsNullOrWhiteSpace(packsRootDirectory)
            ? GetDefaultPacksRootDirectory()
            : Path.GetFullPath(packsRootDirectory.Trim());
        return new OcrPackLocator(root, explicitLegacyPackDirectory: null, officialPacks, requireClsModel);
    }

    public string PacksRootDirectory { get; }

    public string RuntimeDirectory => Path.Combine(PacksRootDirectory, RuntimeFolderName);

    public string PacksCollectionDirectory => Path.Combine(PacksRootDirectory, PacksFolderName);

    public string LegacyV6TinyDirectory =>
        _explicitLegacyPackDirectory ?? Path.Combine(PacksRootDirectory, DefaultPackId);

    /// <summary>
    /// 向后兼容属性：返回默认旧目录（或单目录构造传入的目录）。
    /// </summary>
    public string PackDirectory => LegacyV6TinyDirectory;

    public IReadOnlyList<OcrPackDescriptor> OfficialPacks => _officialPacks;

    public string GetPackDirectory(string packId)
    {
        if (!OcrPackIdRules.IsValidPackId(packId))
        {
            throw new ArgumentException($"Invalid OCR pack ID: '{packId}'.", nameof(packId));
        }

        return Path.Combine(PacksCollectionDirectory, packId);
    }

    public static string GetDefaultPacksRootDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = AppContext.BaseDirectory;
        }

        return Path.Combine(localAppData, "ScreenshotApp", "ocr-packs");
    }

    public static string GetDefaultPackDirectory()
    {
        return Path.Combine(GetDefaultPacksRootDirectory(), DefaultPackId);
    }

    public OcrRuntimeStatus InspectRuntime()
    {
        string runtimeDir = RuntimeDirectory;
        string onnxPath = Path.Combine(runtimeDir, OnnxRuntimeFileName);
        string clsPath = Path.Combine(runtimeDir, ClsModelFileName);

        bool hasOnnx = IsValidNonEmptyFile(onnxPath);
        bool hasCls = IsValidNonEmptyFile(clsPath);

        List<string> missing = [];
        if (!hasOnnx)
        {
            missing.Add(OnnxRuntimeFileName);
        }

        if (_requireClsModel && !hasCls)
        {
            missing.Add(ClsModelFileName);
        }

        bool ready = Directory.Exists(runtimeDir) && missing.Count == 0;
        return new OcrRuntimeStatus(ready, runtimeDir, onnxPath, clsPath, hasOnnx, hasCls, missing);
    }

    public OcrPackStatus Inspect() => InspectPack(DefaultPackId);

    public OcrPackStatus InspectPack(string? packId)
    {
        string effectiveId = string.IsNullOrWhiteSpace(packId) ? DefaultPackId : packId.Trim();
        OcrPackDescriptor? official = FindOfficialPack(effectiveId);
        if (official is not null)
        {
            return InspectOfficialPack(official);
        }

        IReadOnlyList<OcrDiscoveredPack> customPacks = DiscoverCustomPacks();
        for (int i = 0; i < customPacks.Count; i++)
        {
            if (string.Equals(customPacks[i].Descriptor.PackId, effectiveId, StringComparison.OrdinalIgnoreCase))
            {
                return customPacks[i].Status;
            }
        }

        string fallbackDir = OcrPackIdRules.IsValidPackId(effectiveId)
            ? GetPackDirectory(effectiveId)
            : PacksCollectionDirectory;
        return new OcrPackStatus(
            IsReady: false,
            PackDirectory: fallbackDir,
            OnnxRuntimePath: Path.Combine(RuntimeDirectory, OnnxRuntimeFileName),
            DetModelPath: string.Empty,
            RecModelPath: string.Empty,
            DictPath: string.Empty,
            ClsModelPath: Path.Combine(RuntimeDirectory, ClsModelFileName),
            HasClsModel: false,
            MissingFiles: [CustomPackManifestFileName],
            DiagnosticMessage: $"OCR language pack '{effectiveId}' was not found.",
            PackId: effectiveId,
            DisplayName: effectiveId,
            RuntimeDirectory: RuntimeDirectory);
    }

    public IReadOnlyList<OcrDiscoveredPack> DiscoverAllPacks()
    {
        List<OcrDiscoveredPack> results = new(_officialPacks.Count + 4);
        for (int i = 0; i < _officialPacks.Count; i++)
        {
            OcrPackDescriptor descriptor = _officialPacks[i];
            OcrPackStatus status = InspectOfficialPack(descriptor);
            results.Add(new OcrDiscoveredPack(descriptor, status, GetPackDirectory(descriptor.PackId)));
        }

        IReadOnlyList<OcrDiscoveredPack> custom = DiscoverCustomPacks();
        for (int i = 0; i < custom.Count; i++)
        {
            results.Add(custom[i]);
        }

        return results;
    }

    public bool HasAnyInstalledLanguagePack(string? excludePackId = null)
    {
        string? normalizedExclude = string.IsNullOrWhiteSpace(excludePackId) ? null : excludePackId.Trim();

        for (int i = 0; i < _officialPacks.Count; i++)
        {
            OcrPackDescriptor official = _officialPacks[i];
            if (normalizedExclude is not null &&
                string.Equals(official.PackId, normalizedExclude, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (HasCompleteModelFiles(GetPackDirectory(official.PackId), official))
            {
                return true;
            }

            if (string.Equals(official.PackId, DefaultPackId, StringComparison.OrdinalIgnoreCase) &&
                HasCompleteModelFiles(LegacyV6TinyDirectory, official))
            {
                return true;
            }
        }

        IReadOnlyList<OcrDiscoveredPack> custom = DiscoverCustomPacks();
        for (int i = 0; i < custom.Count; i++)
        {
            if (normalizedExclude is not null &&
                string.Equals(custom[i].Descriptor.PackId, normalizedExclude, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (HasCompleteModelFiles(custom[i].ConfiguredPackDirectory, custom[i].Descriptor))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveRootFromLegacyArgument(string? packDirectory, out string? explicitLegacyDir)
    {
        if (string.IsNullOrWhiteSpace(packDirectory))
        {
            explicitLegacyDir = null;
            return GetDefaultPacksRootDirectory();
        }

        string fullPath = Path.GetFullPath(packDirectory.Trim());
        string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        explicitLegacyDir = fullPath;

        if (string.Equals(Path.GetFileName(trimmed), DefaultPackId, StringComparison.OrdinalIgnoreCase))
        {
            string? parent = Path.GetDirectoryName(trimmed);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                return parent;
            }
        }

        return fullPath;
    }
}
