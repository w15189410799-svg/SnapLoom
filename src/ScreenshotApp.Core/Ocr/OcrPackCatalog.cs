using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 数据驱动多语离线 OCR 目录（纯 net8.0）：
/// - 共享运行时底座（runtime\，全局仅存 1 份，所有官方与社区语言包复用）；
/// - 官方包 1：v6-tiny（默认 · 中英极速 · PP-OCRv6 Tiny · Apache-2.0）；
/// - 官方包 2：v5-mobile（多语 · 中/英/日/繁 · PP-OCRv5 Mobile · Apache-2.0）。
/// 全部来源均为经实证校验的 100% Apache-2.0 / MIT 合法官方上游与精确 SHA-256。
/// </summary>
public static class OcrPackCatalog
{
    public const string DefaultPackId = "v6-tiny";
    public const string V5MobilePackId = "v5-mobile";

    public const string V6TinyDisplayName = "PP-OCRv6 Tiny";
    public const string V5MobileDisplayName = "PP-OCRv5 Mobile";

    public const string V6TinyDetFileName = "PP-OCRv6_det_tiny.onnx";
    public const string V6TinyRecFileName = "PP-OCRv6_rec_tiny.onnx";
    public const string V6TinyDictFileName = "ppocrv6_tiny_dict.txt";

    public const string V5MobileDetFileName = "ch_PP-OCRv5_det_mobile.onnx";
    public const string V5MobileRecFileName = "ch_PP-OCRv5_rec_mobile.onnx";
    public const string V5MobileDictFileName = "ppocrv5_dict.txt";

    public const string ClsModelFileName = "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx";
    public const string OnnxRuntimeFileName = "onnxruntime.dll";
    public const string OnnxRuntimeNuGetEntryPath = "runtimes/win-x64/native/onnxruntime.dll";

    private const long EstimatedOnnxRuntimeCompressedBytes = 5_924_454L;

    public static OcrRuntimeDescriptor SharedRuntime { get; } = CreateSharedRuntime();

    public static OcrPackDescriptor V6TinyPack { get; } = CreateV6TinyPack();

    public static OcrPackDescriptor V5MobilePack { get; } = CreateV5MobilePack();

    public static IReadOnlyList<OcrPackDescriptor> OfficialPacks { get; } = [V6TinyPack, V5MobilePack];

    public static OcrPackCatalogDescriptor Default { get; } = CreateDefaultCatalog();

    public static OcrPackDescriptor? TryGetOfficialPack(string? packId)
    {
        return Default.TryGetOfficialPack(packId);
    }

    public static bool IsOfficialPackId(string? packId)
    {
        return TryGetOfficialPack(packId) is not null;
    }

    private static OcrPackCatalogDescriptor CreateDefaultCatalog()
    {
        OcrPackCatalogDescriptor catalog = new(SharedRuntime, OfficialPacks);
        catalog.Validate();
        return catalog;
    }

    private static OcrRuntimeDescriptor CreateSharedRuntime()
    {
        OcrRuntimeDescriptor runtime = new(
            Files:
            [
                new OcrPackFileEntry(
                    FileName: ClsModelFileName,
                    ExpectedSizeBytes: 1_018_508L,
                    ExpectedSha256: "54379AE5174D026780215FC748A7F31910DEE36818E63D49E17DC598ECC82DF7",
                    SourceUrls:
                    [
                        new Uri("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/cls/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx")
                    ]),
                new OcrPackFileEntry(
                    FileName: OnnxRuntimeFileName,
                    ExpectedSizeBytes: 16_149_344L,
                    ExpectedSha256: "69D8E6D3879A3B4001CDC74C8ED9CCC7E7F799A5B847059738323404519EC471",
                    SourceUrls:
                    [
                        new Uri("https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.29.0/microsoft.ml.onnxruntime.1.29.0.nupkg")
                    ],
                    ArchiveEntryPath: OnnxRuntimeNuGetEntryPath,
                    EstimatedDownloadBytes: EstimatedOnnxRuntimeCompressedBytes)
            ],
            OnnxRuntimeFileName: OnnxRuntimeFileName,
            ClsModelFileName: ClsModelFileName);

        runtime.Validate();
        return runtime;
    }

    private static OcrPackDescriptor CreateV6TinyPack()
    {
        OcrPackDescriptor pack = new(
            PackId: DefaultPackId,
            DisplayName: V6TinyDisplayName,
            Files:
            [
                new OcrPackFileEntry(
                    FileName: V6TinyDetFileName,
                    ExpectedSizeBytes: 1_829_618L,
                    ExpectedSha256: "F42C0FBD294D95EAC1A550E131B277DAC97462C8025FA4B6C3CEC1B7894BD3D5",
                    SourceUrls:
                    [
                        new Uri("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv6/det/PP-OCRv6_det_tiny.onnx")
                    ]),
                new OcrPackFileEntry(
                    FileName: V6TinyRecFileName,
                    ExpectedSizeBytes: 4_489_813L,
                    ExpectedSha256: "E16E242DE5937AD92609223F19BC2AFF3727EE40B095F996907C24749BAD251B",
                    SourceUrls:
                    [
                        new Uri("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv6/rec/PP-OCRv6_rec_tiny.onnx")
                    ]),
                new OcrPackFileEntry(
                    FileName: V6TinyDictFileName,
                    ExpectedSizeBytes: 27_156L,
                    ExpectedSha256: "C5CBE34EF40C29C4DF07ED012BF96569CB69A2D2A01A07027E9F13CB832BD9CD",
                    SourceUrls:
                    [
                        new Uri("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/paddle/PP-OCRv6/rec/PP-OCRv6_rec_tiny/ppocrv6_tiny_dict.txt")
                    ])
            ],
            ModelPreset: OcrModelPreset.PPOCRv6Tiny,
            Languages: "zh-Hans,en",
            DetModelFileName: V6TinyDetFileName,
            RecModelFileName: V6TinyRecFileName,
            DictFileName: V6TinyDictFileName,
            IsCustomPack: false,
            ShortLabel: "中英极速",
            ClsModelFileName: ClsModelFileName);

        pack.Validate();
        return pack;
    }

    private static OcrPackDescriptor CreateV5MobilePack()
    {
        OcrPackDescriptor pack = new(
            PackId: V5MobilePackId,
            DisplayName: V5MobileDisplayName,
            Files:
            [
                new OcrPackFileEntry(
                    FileName: V5MobileDetFileName,
                    ExpectedSizeBytes: 4_819_576L,
                    ExpectedSha256: "4D97C44A20D30A81AAD087D6A396B08F786C4635742AFC391F6621F5C6AE78AE",
                    SourceUrls:
                    [
                        new Uri("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/det/ch_PP-OCRv5_det_mobile.onnx")
                    ]),
                new OcrPackFileEntry(
                    FileName: V5MobileRecFileName,
                    ExpectedSizeBytes: 16_631_306L,
                    ExpectedSha256: "5825FC7EBF84AE7A412BE049820B4D86D77620F204A041697B0494669B1742C5",
                    SourceUrls:
                    [
                        new Uri("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx")
                    ]),
                new OcrPackFileEntry(
                    FileName: V5MobileDictFileName,
                    ExpectedSizeBytes: 74_012L,
                    ExpectedSha256: "D1979E9F794C464C0D2E0B70A7FE14DD978E9DC644C0E71F14158CDF8342AF1B",
                    SourceUrls:
                    [
                        new Uri("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/paddle/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile/ppocrv5_dict.txt")
                    ])
            ],
            ModelPreset: OcrModelPreset.PPOCRv5,
            Languages: "zh-Hans,zh-Hant,ja,en",
            DetModelFileName: V5MobileDetFileName,
            RecModelFileName: V5MobileRecFileName,
            DictFileName: V5MobileDictFileName,
            IsCustomPack: false,
            ShortLabel: "中日英繁",
            ClsModelFileName: ClsModelFileName);

        pack.Validate();
        return pack;
    }
}
