using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 高精度离线 OCR 模型包官方清单与校验契约（纯 net8.0）：
/// 固化经实测验证的 PP-OCRv6 Tiny（Apache-2.0，ModelScope RapidOCR v3.10.0）
/// 与 Microsoft.ML.OnnxRuntime 1.29.0 win-x64 原生库（MIT，NuGet 官方源按需 Range 提取）。
/// </summary>
public static class OcrPackManifest
{
    public const string DefaultPackId = OcrPackCatalog.DefaultPackId;
    public const string DefaultPackDisplayName = OcrPackCatalog.V6TinyDisplayName;

    public const string DetModelFileName = OcrPackCatalog.V6TinyDetFileName;
    public const string RecModelFileName = OcrPackCatalog.V6TinyRecFileName;
    public const string DictFileName = OcrPackCatalog.V6TinyDictFileName;
    public const string ClsModelFileName = OcrPackCatalog.ClsModelFileName;
    public const string OnnxRuntimeFileName = OcrPackCatalog.OnnxRuntimeFileName;
    public const string OnnxRuntimeNuGetEntryPath = OcrPackCatalog.OnnxRuntimeNuGetEntryPath;

    public static OcrPackDescriptor DefaultV6Tiny { get; } = CreateDefaultV6Tiny();

    private static OcrPackDescriptor CreateDefaultV6Tiny()
    {
        List<OcrPackFileEntry> combinedFiles = [.. OcrPackCatalog.V6TinyPack.Files, .. OcrPackCatalog.SharedRuntime.Files];
        OcrPackDescriptor descriptor = OcrPackCatalog.V6TinyPack with
        {
            Files = combinedFiles
        };

        descriptor.Validate();
        return descriptor;
    }
}
