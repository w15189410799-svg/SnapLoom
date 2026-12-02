using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class RemoteZipEntryExtractorTests
{
    [Fact]
    public async Task ExtractEntry_DeflateCompressedEntry_DownloadsOnlyTargetRangeAndMatchesSha256()
    {
        byte[] unrelatedHugeBlob = CreateDeterministicBytes(220_000, seed: 11);
        byte[] targetPayload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("ONNX-WIN-X64-RUNTIME-PAYLOAD-", 1800)));
        byte[] zipBytes = InMemoryRangeHttpHandler.BuildZipArchive(
            ("runtimes/linux-x64/native/libonnxruntime.so", unrelatedHugeBlob, CompressionLevel.NoCompression),
            ("runtimes/win-x64/native/onnxruntime.dll", targetPayload, CompressionLevel.Optimal),
            ("readme.txt", "metadata"u8.ToArray(), CompressionLevel.Optimal));

        Uri archiveUri = new("https://nuget.test/microsoft.ml.onnxruntime.1.29.0.nupkg");
        using InMemoryRangeHttpHandler handler = new();
        handler.AddResource(archiveUri.AbsoluteUri, zipBytes, supportsRange: true);
        using HttpClient client = new(handler);

        string tempOut = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_ZipDeflate_{Guid.NewGuid():N}.dll");
        try
        {
            long lastProgressRead = 0;
            RemoteZipExtractionResult result = await RemoteZipEntryExtractor.ExtractEntryToFileAsync(
                client,
                archiveUri,
                "runtimes/win-x64/native/onnxruntime.dll",
                tempOut,
                expectedUncompressedSize: targetPayload.Length,
                onCompressedProgress: (read, _) => lastProgressRead = read);

            Assert.Equal(targetPayload.Length, result.UncompressedBytesWritten);
            Assert.True(result.CompressedBytesRead > 0);
            Assert.Equal(result.CompressedBytesRead, lastProgressRead);
            Assert.True(
                handler.TotalBytesSent < 80_000,
                $"Expected zero-excess Range transfer (< 80 KB out of {zipBytes.Length} bytes), actual: {handler.TotalBytesSent}.");

            byte[] extracted = await File.ReadAllBytesAsync(tempOut);
            Assert.Equal(
                OcrPackHashHelper.ComputeSha256Hex(targetPayload),
                OcrPackHashHelper.ComputeSha256Hex(extracted));
        }
        finally
        {
            TryDeleteFile(tempOut);
        }
    }

    [Fact]
    public async Task ExtractEntry_StoredUncompressedAndHead405SuffixFallback_ExtractsExactBytes()
    {
        byte[] storedPayload = CreateDeterministicBytes(4096, seed: 73);
        byte[] zipBytes = InMemoryRangeHttpHandler.BuildZipArchive(
            ("runtimes/win-x64/native/onnxruntime.dll", storedPayload, CompressionLevel.NoCompression));

        Uri archiveUri = new("https://mirror.test/stored.nupkg");
        using InMemoryRangeHttpHandler handler = new();
        handler.AddResource(archiveUri.AbsoluteUri, zipBytes, supportsRange: true, supportsHead: false);
        using HttpClient client = new(handler);

        string tempOut = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_ZipStored_{Guid.NewGuid():N}.dll");
        try
        {
            RemoteZipExtractionResult result = await RemoteZipEntryExtractor.ExtractEntryToFileAsync(
                client,
                archiveUri,
                "runtimes/win-x64/native/onnxruntime.dll",
                tempOut,
                expectedUncompressedSize: storedPayload.Length);

            Assert.Equal(storedPayload.Length, result.CompressedBytesRead);
            Assert.Equal(storedPayload.Length, result.UncompressedBytesWritten);
            Assert.Equal(storedPayload, await File.ReadAllBytesAsync(tempOut));
        }
        finally
        {
            TryDeleteFile(tempOut);
        }
    }

    [Fact]
    public async Task ExtractEntry_WhenServerReturnsNon206_ThrowsRangeNotSupportedException()
    {
        byte[] zipBytes = InMemoryRangeHttpHandler.BuildZipArchive(
            ("runtimes/win-x64/native/onnxruntime.dll", "payload"u8.ToArray(), CompressionLevel.Optimal));

        Uri archiveUri = new("https://no-range.test/archive.nupkg");
        using InMemoryRangeHttpHandler handler = new();
        handler.AddResource(archiveUri.AbsoluteUri, zipBytes, supportsRange: false);
        using HttpClient client = new(handler);

        string tempOut = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_ZipNo206_{Guid.NewGuid():N}.dll");
        try
        {
            await Assert.ThrowsAsync<OcrPackRangeNotSupportedException>(() =>
                RemoteZipEntryExtractor.ExtractEntryToFileAsync(
                    client,
                    archiveUri,
                    "runtimes/win-x64/native/onnxruntime.dll",
                    tempOut));
        }
        finally
        {
            TryDeleteFile(tempOut);
        }
    }

    [Fact]
    public async Task ExtractEntry_CorruptOrOutOfBoundsOrMissingEntryZip_FailsSafely()
    {
        byte[] validZip = InMemoryRangeHttpHandler.BuildZipArchive(
            ("runtimes/win-x64/native/onnxruntime.dll", "hello-onnx"u8.ToArray(), CompressionLevel.Optimal));

        // 1. 篡改 EOCD 中 Central Directory 偏移越界
        byte[] outOfBoundsZip = validZip.ToArray();
        int eocdIndex = outOfBoundsZip.Length - 22;
        Assert.Equal(0x06054b50u, BinaryPrimitives.ReadUInt32LittleEndian(outOfBoundsZip.AsSpan(eocdIndex, 4)));
        BinaryPrimitives.WriteUInt32LittleEndian(outOfBoundsZip.AsSpan(eocdIndex + 16, 4), 0x00FF_FFFFu);

        // 2. 随机损坏数据
        byte[] garbageBytes = CreateDeterministicBytes(128, seed: 5);

        using InMemoryRangeHttpHandler handler = new();
        handler.AddResource("https://zip.test/valid.nupkg", validZip);
        handler.AddResource("https://zip.test/oob.nupkg", outOfBoundsZip);
        handler.AddResource("https://zip.test/corrupt.nupkg", garbageBytes);
        using HttpClient client = new(handler);

        string tempOut = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_ZipErr_{Guid.NewGuid():N}.dll");
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                RemoteZipEntryExtractor.ExtractEntryToFileAsync(
                    client, new Uri("https://zip.test/oob.nupkg"), "runtimes/win-x64/native/onnxruntime.dll", tempOut));

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                RemoteZipEntryExtractor.ExtractEntryToFileAsync(
                    client, new Uri("https://zip.test/corrupt.nupkg"), "runtimes/win-x64/native/onnxruntime.dll", tempOut));

            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                RemoteZipEntryExtractor.ExtractEntryToFileAsync(
                    client, new Uri("https://zip.test/valid.nupkg"), "missing/entry.dll", tempOut));

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                RemoteZipEntryExtractor.ExtractEntryToFileAsync(
                    client, new Uri("https://zip.test/valid.nupkg"), "runtimes/win-x64/native/onnxruntime.dll", tempOut, expectedUncompressedSize: 9999));
        }
        finally
        {
            TryDeleteFile(tempOut);
        }
    }

    private static byte[] CreateDeterministicBytes(int length, int seed)
    {
        byte[] data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
