using System.Security.Cryptography;

namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 高精度离线 OCR 模型推理预设（严格区分不同模型家族的图像归一化与输入尺寸参数）。
/// </summary>
public enum OcrModelPreset
{
    PPOCRv6Tiny = 0,
    PPOCRv5 = 1
}

/// <summary>
/// 离线包 ID 与模型文件名安全校验规则（纯 net8.0，防路径穿越与非法配置注入）。
/// </summary>
public static class OcrPackIdRules
{
    public const int MaxPackIdLength = 48;

    public static bool IsValidPackId(string? packId)
    {
        if (string.IsNullOrEmpty(packId) || packId.Length > MaxPackIdLength)
        {
            return false;
        }

        for (int i = 0; i < packId.Length; i++)
        {
            char c = packId[i];
            bool allowed = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '_' or '-';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsSafeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (!string.Equals(fileName, fileName.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        if (fileName.IndexOfAny(['\\', '/', ':']) >= 0 ||
            fileName.Contains("..", StringComparison.Ordinal) ||
            fileName is ".")
        {
            return false;
        }

        return true;
    }
}

/// <summary>
/// 高精度离线 OCR 模型包中的单个文件清单条目（纯 net8.0 零平台依赖）。
/// </summary>
public sealed record OcrPackFileEntry(
    string FileName,
    long ExpectedSizeBytes,
    string ExpectedSha256,
    IReadOnlyList<Uri> SourceUrls,
    string? ArchiveEntryPath = null,
    long? EstimatedDownloadBytes = null)
{
    public bool IsArchiveEntry => !string.IsNullOrWhiteSpace(ArchiveEntryPath);

    public long EffectiveEstimatedDownloadBytes =>
        EstimatedDownloadBytes is > 0 ? EstimatedDownloadBytes.Value : ExpectedSizeBytes;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(FileName) ||
            FileName.IndexOfAny(['\\', '/', ':']) >= 0 ||
            FileName is "." or "..")
        {
            throw new ArgumentException($"Invalid OCR pack file name: '{FileName}'.", nameof(FileName));
        }

        if (ExpectedSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ExpectedSizeBytes),
                ExpectedSizeBytes,
                $"ExpectedSizeBytes for '{FileName}' must be positive.");
        }

        if (!OcrPackHashHelper.IsValidSha256Hex(ExpectedSha256))
        {
            throw new ArgumentException(
                $"Invalid SHA-256 hex digest for '{FileName}': '{ExpectedSha256}'.",
                nameof(ExpectedSha256));
        }

        if (SourceUrls is null || SourceUrls.Count == 0)
        {
            throw new ArgumentException($"SourceUrls for '{FileName}' must contain at least one URI.", nameof(SourceUrls));
        }

        for (int i = 0; i < SourceUrls.Count; i++)
        {
            Uri? uri = SourceUrls[i];
            if (uri is null ||
                !uri.IsAbsoluteUri ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException(
                    $"Source URL #{i} for '{FileName}' must be an absolute http/https URI.",
                    nameof(SourceUrls));
            }
        }
    }
}

/// <summary>
/// 高精度离线 OCR 模型包清单契约（供 Core 固化默认清单、Platform.Windows 管理器消费与离线测试构造）。
/// </summary>
public sealed record OcrPackDescriptor(
    string PackId,
    string DisplayName,
    IReadOnlyList<OcrPackFileEntry> Files,
    OcrModelPreset ModelPreset = OcrModelPreset.PPOCRv6Tiny,
    string Languages = "zh-Hans,en",
    string DetModelFileName = "PP-OCRv6_det_tiny.onnx",
    string RecModelFileName = "PP-OCRv6_rec_tiny.onnx",
    string DictFileName = "ppocrv6_tiny_dict.txt",
    bool IsCustomPack = false,
    string? ShortLabel = null,
    string? ClsModelFileName = null)
{
    public long TotalExpectedSizeBytes
    {
        get
        {
            long sum = 0;
            for (int i = 0; i < Files.Count; i++)
            {
                sum += Files[i].ExpectedSizeBytes;
            }

            return sum;
        }
    }

    public long TotalEstimatedDownloadBytes
    {
        get
        {
            long sum = 0;
            for (int i = 0; i < Files.Count; i++)
            {
                sum += Files[i].EffectiveEstimatedDownloadBytes;
            }

            return sum;
        }
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(PackId))
        {
            throw new ArgumentException("PackId cannot be empty.", nameof(PackId));
        }

        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            throw new ArgumentException("DisplayName cannot be empty.", nameof(DisplayName));
        }

        if (!Enum.IsDefined(ModelPreset))
        {
            throw new ArgumentOutOfRangeException(nameof(ModelPreset), ModelPreset, "Unknown OcrModelPreset value.");
        }

        if (!OcrPackIdRules.IsSafeFileName(DetModelFileName))
        {
            throw new ArgumentException($"Invalid DetModelFileName: '{DetModelFileName}'.", nameof(DetModelFileName));
        }

        if (!OcrPackIdRules.IsSafeFileName(RecModelFileName))
        {
            throw new ArgumentException($"Invalid RecModelFileName: '{RecModelFileName}'.", nameof(RecModelFileName));
        }

        if (!OcrPackIdRules.IsSafeFileName(DictFileName))
        {
            throw new ArgumentException($"Invalid DictFileName: '{DictFileName}'.", nameof(DictFileName));
        }

        if (ClsModelFileName is not null && !OcrPackIdRules.IsSafeFileName(ClsModelFileName))
        {
            throw new ArgumentException($"Invalid ClsModelFileName: '{ClsModelFileName}'.", nameof(ClsModelFileName));
        }

        if (Files is null || (!IsCustomPack && Files.Count == 0))
        {
            throw new ArgumentException("OCR pack manifest must contain at least one file entry.", nameof(Files));
        }

        HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Files.Count; i++)
        {
            OcrPackFileEntry entry = Files[i]
                ?? throw new ArgumentException($"Manifest file entry at index {i} is null.", nameof(Files));
            entry.Validate();
            if (!seenNames.Add(entry.FileName))
            {
                throw new ArgumentException($"Duplicate manifest file name: '{entry.FileName}'.", nameof(Files));
            }
        }
    }
}

/// <summary>
/// 共享 ONNX OCR 运行时底座清单（全局仅存一份于 runtime\，所有官方与社区语言包复用）。
/// </summary>
public sealed record OcrRuntimeDescriptor(
    IReadOnlyList<OcrPackFileEntry> Files,
    string OnnxRuntimeFileName = "onnxruntime.dll",
    string ClsModelFileName = "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx")
{
    public long TotalExpectedSizeBytes
    {
        get
        {
            long sum = 0;
            for (int i = 0; i < Files.Count; i++)
            {
                sum += Files[i].ExpectedSizeBytes;
            }

            return sum;
        }
    }

    public long TotalEstimatedDownloadBytes
    {
        get
        {
            long sum = 0;
            for (int i = 0; i < Files.Count; i++)
            {
                sum += Files[i].EffectiveEstimatedDownloadBytes;
            }

            return sum;
        }
    }

    public void Validate()
    {
        if (!OcrPackIdRules.IsSafeFileName(OnnxRuntimeFileName))
        {
            throw new ArgumentException($"Invalid OnnxRuntimeFileName: '{OnnxRuntimeFileName}'.", nameof(OnnxRuntimeFileName));
        }

        if (!OcrPackIdRules.IsSafeFileName(ClsModelFileName))
        {
            throw new ArgumentException($"Invalid ClsModelFileName: '{ClsModelFileName}'.", nameof(ClsModelFileName));
        }

        if (Files is null || Files.Count == 0)
        {
            throw new ArgumentException("OCR runtime manifest must contain at least one file entry.", nameof(Files));
        }

        HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Files.Count; i++)
        {
            OcrPackFileEntry entry = Files[i]
                ?? throw new ArgumentException($"Runtime file entry at index {i} is null.", nameof(Files));
            entry.Validate();
            if (!seenNames.Add(entry.FileName))
            {
                throw new ArgumentException($"Duplicate runtime file name: '{entry.FileName}'.", nameof(Files));
            }
        }
    }
}

/// <summary>
/// 多语离线包官方目录契约：聚合共享运行时底座与全部官方语言包清单。
/// </summary>
public sealed record OcrPackCatalogDescriptor(
    OcrRuntimeDescriptor SharedRuntime,
    IReadOnlyList<OcrPackDescriptor> OfficialPacks)
{
    public OcrPackDescriptor? TryGetOfficialPack(string? packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            return null;
        }

        string trimmed = packId.Trim();
        for (int i = 0; i < OfficialPacks.Count; i++)
        {
            if (string.Equals(OfficialPacks[i].PackId, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return OfficialPacks[i];
            }
        }

        return null;
    }

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(SharedRuntime);
        SharedRuntime.Validate();

        if (OfficialPacks is null || OfficialPacks.Count == 0)
        {
            throw new ArgumentException("OCR pack catalog must contain at least one official pack.", nameof(OfficialPacks));
        }

        HashSet<string> seenPackIds = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < OfficialPacks.Count; i++)
        {
            OcrPackDescriptor pack = OfficialPacks[i]
                ?? throw new ArgumentException($"Official pack at index {i} is null.", nameof(OfficialPacks));
            pack.Validate();
            if (!OcrPackIdRules.IsValidPackId(pack.PackId))
            {
                throw new ArgumentException($"Official pack ID '{pack.PackId}' does not match [a-z0-9_-]{{1,48}}.", nameof(OfficialPacks));
            }

            if (!seenPackIds.Add(pack.PackId))
            {
                throw new ArgumentException($"Duplicate official pack ID: '{pack.PackId}'.", nameof(OfficialPacks));
            }
        }
    }
}

/// <summary>
/// 高精度离线包下载/导入实时进度快照。
/// </summary>
public sealed record OcrPackTransferProgress(
    int CompletedFiles,
    int TotalFiles,
    long BytesReceived,
    long TotalBytes,
    string CurrentFileName,
    string Stage = "Downloading")
{
    public int PercentComplete
    {
        get
        {
            if (TotalBytes > 0)
            {
                double ratio = (double)Math.Clamp(BytesReceived, 0, TotalBytes) / TotalBytes;
                return (int)Math.Clamp(Math.Round(ratio * 100.0, MidpointRounding.AwayFromZero), 0, 100);
            }

            if (TotalFiles > 0)
            {
                double ratio = (double)Math.Clamp(CompletedFiles, 0, TotalFiles) / TotalFiles;
                return (int)Math.Clamp(Math.Round(ratio * 100.0, MidpointRounding.AwayFromZero), 0, 100);
            }

            return 0;
        }
    }
}

/// <summary>
/// 高精度离线包安装、修复、本地导入或卸载操作结果。
/// </summary>
public sealed record OcrPackOperationResult(
    bool Succeeded,
    bool Cancelled = false,
    string? PackDirectory = null,
    string? ErrorMessage = null,
    int ReusedFileCount = 0,
    int DownloadedFileCount = 0,
    string? PackId = null,
    bool RuntimeRemoved = false);

/// <summary>
/// 纯托管 SHA-256 格式与文件完整性校验辅助方法。
/// </summary>
public static class OcrPackHashHelper
{
    public static bool IsValidSha256Hex(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length != 64)
        {
            return false;
        }

        for (int i = 0; i < hex.Length; i++)
        {
            char c = hex[i];
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        _ = SHA256.HashData(data, hash);
        return Convert.ToHexString(hash);
    }

    public static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = new(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 65536,
            useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    public static async Task<(bool IsValid, string? ErrorMessage)> VerifyFileAsync(
        string filePath,
        long expectedSizeBytes,
        string expectedSha256,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return (false, $"文件不存在：{Path.GetFileName(filePath)}");
        }

        FileInfo info = new(filePath);
        if (info.Length != expectedSizeBytes)
        {
            return (false, $"文件大小不匹配（{Path.GetFileName(filePath)}：期望 {expectedSizeBytes} 字节，实际 {info.Length} 字节）。");
        }

        string actualHash = await ComputeSha256HexAsync(filePath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"文件 SHA-256 校验失败（{Path.GetFileName(filePath)}）。");
        }

        return (true, null);
    }
}
