using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class OcrPackManifestTests
{
    [Fact]
    public void DefaultV6Tiny_ContainsExactVerifiedFiveEntriesAndLegalUpstreamUrls()
    {
        OcrPackDescriptor manifest = OcrPackManifest.DefaultV6Tiny;
        manifest.Validate();

        Assert.Equal("v6-tiny", manifest.PackId);
        Assert.Equal(5, manifest.Files.Count);

        Dictionary<string, OcrPackFileEntry> byName = manifest.Files.ToDictionary(f => f.FileName, StringComparer.Ordinal);

        AssertEntry(
            byName[OcrPackManifest.DetModelFileName],
            1_829_618L,
            "F42C0FBD294D95EAC1A550E131B277DAC97462C8025FA4B6C3CEC1B7894BD3D5",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv6/det/PP-OCRv6_det_tiny.onnx",
            expectedArchiveEntryPath: null);

        AssertEntry(
            byName[OcrPackManifest.RecModelFileName],
            4_489_813L,
            "E16E242DE5937AD92609223F19BC2AFF3727EE40B095F996907C24749BAD251B",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv6/rec/PP-OCRv6_rec_tiny.onnx",
            expectedArchiveEntryPath: null);

        AssertEntry(
            byName[OcrPackManifest.DictFileName],
            27_156L,
            "C5CBE34EF40C29C4DF07ED012BF96569CB69A2D2A01A07027E9F13CB832BD9CD",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/paddle/PP-OCRv6/rec/PP-OCRv6_rec_tiny/ppocrv6_tiny_dict.txt",
            expectedArchiveEntryPath: null);

        AssertEntry(
            byName[OcrPackManifest.ClsModelFileName],
            1_018_508L,
            "54379AE5174D026780215FC748A7F31910DEE36818E63D49E17DC598ECC82DF7",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/cls/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx",
            expectedArchiveEntryPath: null);

        AssertEntry(
            byName[OcrPackManifest.OnnxRuntimeFileName],
            16_149_344L,
            "69D8E6D3879A3B4001CDC74C8ED9CCC7E7F799A5B847059738323404519EC471",
            "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.29.0/microsoft.ml.onnxruntime.1.29.0.nupkg",
            expectedArchiveEntryPath: "runtimes/win-x64/native/onnxruntime.dll");

        // 严禁硬编码已确认 404 的 GitHub Release v1.29.0 链接。
        foreach (OcrPackFileEntry entry in manifest.Files)
        {
            foreach (Uri uri in entry.SourceUrls)
            {
                Assert.DoesNotContain("github.com/microsoft/onnxruntime/releases/download/v1.29.0", uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Equal(23_514_439L, manifest.TotalExpectedSizeBytes);
        Assert.InRange(manifest.TotalEstimatedDownloadBytes, 12_500_000L, 14_500_000L);
    }

    [Fact]
    public void OcrPackCatalog_DefinesSharedRuntimeAndVerifiedV6TinyAndV5MobilePacks()
    {
        OcrPackCatalogDescriptor catalog = OcrPackCatalog.Default;
        catalog.Validate();

        Assert.Equal(2, catalog.SharedRuntime.Files.Count);
        Dictionary<string, OcrPackFileEntry> runtimeByName = catalog.SharedRuntime.Files.ToDictionary(f => f.FileName, StringComparer.Ordinal);
        AssertEntry(
            runtimeByName[OcrPackCatalog.OnnxRuntimeFileName],
            16_149_344L,
            "69D8E6D3879A3B4001CDC74C8ED9CCC7E7F799A5B847059738323404519EC471",
            "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.29.0/microsoft.ml.onnxruntime.1.29.0.nupkg",
            expectedArchiveEntryPath: "runtimes/win-x64/native/onnxruntime.dll");
        AssertEntry(
            runtimeByName[OcrPackCatalog.ClsModelFileName],
            1_018_508L,
            "54379AE5174D026780215FC748A7F31910DEE36818E63D49E17DC598ECC82DF7",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/cls/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx",
            expectedArchiveEntryPath: null);

        Assert.Equal(2, catalog.OfficialPacks.Count);
        Assert.True(OcrPackCatalog.IsOfficialPackId("v6-tiny"));
        Assert.True(OcrPackCatalog.IsOfficialPackId("v5-mobile"));
        Assert.False(OcrPackCatalog.IsOfficialPackId("ko-custom"));

        OcrPackDescriptor v6 = Assert.IsType<OcrPackDescriptor>(OcrPackCatalog.TryGetOfficialPack("v6-tiny"));
        Assert.Equal(OcrModelPreset.PPOCRv6Tiny, v6.ModelPreset);
        Assert.Equal("zh-Hans,en", v6.Languages);
        Assert.Equal(3, v6.Files.Count);
        Assert.False(v6.IsCustomPack);

        OcrPackDescriptor v5 = Assert.IsType<OcrPackDescriptor>(OcrPackCatalog.TryGetOfficialPack("v5-mobile"));
        Assert.Equal(OcrModelPreset.PPOCRv5, v5.ModelPreset);
        Assert.Equal("zh-Hans,zh-Hant,ja,en", v5.Languages);
        Assert.Equal(3, v5.Files.Count);
        Assert.False(v5.IsCustomPack);

        Dictionary<string, OcrPackFileEntry> v5ByName = v5.Files.ToDictionary(f => f.FileName, StringComparer.Ordinal);
        AssertEntry(
            v5ByName[OcrPackCatalog.V5MobileDetFileName],
            4_819_576L,
            "4D97C44A20D30A81AAD087D6A396B08F786C4635742AFC391F6621F5C6AE78AE",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/det/ch_PP-OCRv5_det_mobile.onnx",
            expectedArchiveEntryPath: null);
        AssertEntry(
            v5ByName[OcrPackCatalog.V5MobileRecFileName],
            16_631_306L,
            "5825FC7EBF84AE7A412BE049820B4D86D77620F204A041697B0494669B1742C5",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx",
            expectedArchiveEntryPath: null);
        AssertEntry(
            v5ByName[OcrPackCatalog.V5MobileDictFileName],
            74_012L,
            "D1979E9F794C464C0D2E0B70A7FE14DD978E9DC644C0E71F14158CDF8342AF1B",
            "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/paddle/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile/ppocrv5_dict.txt",
            expectedArchiveEntryPath: null);

        Assert.Equal(21_524_894L, v5.TotalExpectedSizeBytes);
        Assert.True(OcrPackIdRules.IsValidPackId("v5-mobile"));
        Assert.True(OcrPackIdRules.IsValidPackId("ko_v5_01"));
        Assert.False(OcrPackIdRules.IsValidPackId("V5-Mobile"));
        Assert.False(OcrPackIdRules.IsValidPackId("../evil"));
        Assert.False(OcrPackIdRules.IsValidPackId(new string('a', 49)));
        Assert.True(OcrPackIdRules.IsSafeFileName("model_v5.onnx"));
        Assert.False(OcrPackIdRules.IsSafeFileName("../evil.onnx"));
        Assert.False(OcrPackIdRules.IsSafeFileName("sub\\evil.onnx"));
        Assert.False(OcrPackIdRules.IsSafeFileName("C:evil.onnx"));
    }

    [Fact]
    public async Task HashAndManifestValidation_RejectInvalidEntriesAndVerifyDiskFiles()
    {
        Assert.True(OcrPackHashHelper.IsValidSha256Hex("69D8E6D3879A3B4001CDC74C8ED9CCC7E7F799A5B847059738323404519EC471"));
        Assert.False(OcrPackHashHelper.IsValidSha256Hex("1234"));
        Assert.False(OcrPackHashHelper.IsValidSha256Hex(new string('G', 64)));

        Uri validUri = new("https://example.test/file.bin");
        string validHash = OcrPackHashHelper.ComputeSha256Hex("hello"u8);

        Assert.Throws<ArgumentException>(() =>
            new OcrPackFileEntry("../evil.dll", 5, validHash, [validUri]).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OcrPackFileEntry("a.bin", 0, validHash, [validUri]).Validate());
        Assert.Throws<ArgumentException>(() =>
            new OcrPackFileEntry("a.bin", 5, "not-a-hash", [validUri]).Validate());
        Assert.Throws<ArgumentException>(() =>
            new OcrPackFileEntry("a.bin", 5, validHash, []).Validate());
        Assert.Throws<ArgumentException>(() =>
            new OcrPackDescriptor("p", "P", [
                new OcrPackFileEntry("dup.bin", 5, validHash, [validUri]),
                new OcrPackFileEntry("DUP.BIN", 5, validHash, [validUri])
            ]).Validate());

        string tempFile = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_HashTest_{Guid.NewGuid():N}.bin");
        try
        {
            await File.WriteAllBytesAsync(tempFile, "hello"u8.ToArray());

            (bool ok, string? okErr) = await OcrPackHashHelper.VerifyFileAsync(tempFile, 5, validHash);
            Assert.True(ok);
            Assert.Null(okErr);

            (bool wrongSize, string? sizeErr) = await OcrPackHashHelper.VerifyFileAsync(tempFile, 6, validHash);
            Assert.False(wrongSize);
            Assert.NotNull(sizeErr);

            (bool wrongHash, string? hashErr) = await OcrPackHashHelper.VerifyFileAsync(tempFile, 5, new string('0', 64));
            Assert.False(wrongHash);
            Assert.NotNull(hashErr);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private static void AssertEntry(
        OcrPackFileEntry entry,
        long expectedSize,
        string expectedSha256,
        string expectedPrimaryUrl,
        string? expectedArchiveEntryPath)
    {
        Assert.Equal(expectedSize, entry.ExpectedSizeBytes);
        Assert.Equal(expectedSha256, entry.ExpectedSha256);
        Assert.True(OcrPackHashHelper.IsValidSha256Hex(entry.ExpectedSha256));
        Assert.NotEmpty(entry.SourceUrls);
        Assert.Equal(expectedPrimaryUrl, entry.SourceUrls[0].AbsoluteUri);
        Assert.Equal(expectedArchiveEntryPath, entry.ArchiveEntryPath);
        Assert.Equal(expectedArchiveEntryPath is not null, entry.IsArchiveEntry);
    }
}
