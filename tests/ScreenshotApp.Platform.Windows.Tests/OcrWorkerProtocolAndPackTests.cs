using System.Buffers.Binary;
using System.Diagnostics;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests;

public sealed class OcrWorkerProtocolAndPackTests
{
    [Fact]
    public async Task OcrWorkerProtocol_WriteAndReadRecognizeRequest_CompactAndPaddedStrideRoundTrip()
    {
        // Stride with 8 bytes padding per row: 3x2 BGRA -> compactStride=12, stride=20
        const int width = 3;
        const int height = 2;
        const int stride = 20;
        byte[] source = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width * 4; x++)
            {
                source[(y * stride) + x] = (byte)((y * 32) + x + 1);
            }
        }

        using MemoryStream pipe = new();
        await OcrWorkerProtocol.WriteRecognizeRequestAsync(pipe, width, height, stride, source);
        pipe.Position = 0;

        // Read through chunked stream to verify fragmented pipe reads.
        using ChunkedReadStream chunked = new(pipe, maxChunkSize: 7);
        OcrWorkerFrame? frame = await OcrWorkerProtocol.TryReadFrameAsync(chunked);

        Assert.NotNull(frame);
        Assert.Equal(OcrWorkerMessageType.RecognizeRequest, frame.Value.Type);

        OcrWorkerImageFrame decoded = OcrWorkerProtocol.DecodeRecognizeRequest(frame.Value.Payload);
        Assert.Equal(width, decoded.Width);
        Assert.Equal(height, decoded.Height);
        Assert.Equal(width * 4, decoded.Stride);
        Assert.Equal(width * height * 4, decoded.BgraPixels.Length);
        Assert.Equal(1, decoded.BgraPixels[0]);
        Assert.Equal(12, decoded.BgraPixels[11]);
        Assert.Equal(33, decoded.BgraPixels[12]);
        Assert.Equal(44, decoded.BgraPixels[23]);

        // Subsequent EOF on frame boundary should return null gracefully.
        OcrWorkerFrame? eof = await OcrWorkerProtocol.TryReadFrameAsync(chunked);
        Assert.Null(eof);
    }

    [Fact]
    public async Task OcrWorkerProtocol_ExceedingMaxFramePayload_ThrowsInvalidDataException()
    {
        using MemoryStream stream = new();
        byte[] oversized = new byte[128];

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            OcrWorkerProtocol.WriteFrameAsync(stream, OcrWorkerMessageType.RecognizeResponse, oversized, maxPayloadBytes: 64));

        // Craft malformed frame header advertising payload beyond max limit.
        byte[] malformedHeader = new byte[OcrWorkerProtocol.FrameHeaderLength];
        BinaryPrimitives.WriteUInt32LittleEndian(malformedHeader.AsSpan(0, 4), OcrWorkerProtocol.FrameMagic);
        malformedHeader[4] = OcrWorkerProtocol.ProtocolVersion;
        malformedHeader[5] = (byte)OcrWorkerMessageType.RecognizeResponse;
        BinaryPrimitives.WriteInt32LittleEndian(malformedHeader.AsSpan(8, 4), 1024);

        using MemoryStream malformedStream = new(malformedHeader);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            OcrWorkerProtocol.TryReadFrameAsync(malformedStream, maxPayloadBytes: 256));
    }

    [Fact]
    public async Task OcrWorkerProtocol_InvalidMagicOrTruncatedFrame_Throws()
    {
        byte[] badMagic = new byte[OcrWorkerProtocol.FrameHeaderLength];
        BinaryPrimitives.WriteUInt32LittleEndian(badMagic.AsSpan(0, 4), 0x12345678u);
        using MemoryStream badMagicStream = new(badMagic);
        await Assert.ThrowsAsync<InvalidDataException>(() => OcrWorkerProtocol.TryReadFrameAsync(badMagicStream));

        using MemoryStream truncatedStream = new([0x53, 0x4F, 0x43]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => OcrWorkerProtocol.TryReadFrameAsync(truncatedStream));
    }

    [Fact]
    public void OcrPackLocator_InspectsMissingEmptyAndCompleteFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_OcrPackTest_{Guid.NewGuid():N}");
        try
        {
            OcrPackLocator locator = new(tempDir);
            OcrPackStatus missingAll = locator.Inspect();
            Assert.False(missingAll.IsReady);
            Assert.Equal(5, missingAll.MissingFiles.Count);

            Directory.CreateDirectory(tempDir);
            File.WriteAllBytes(Path.Combine(tempDir, OcrPackLocator.OnnxRuntimeFileName), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempDir, OcrPackLocator.DetModelFileName), []); // 0-byte invalid file
            File.WriteAllBytes(Path.Combine(tempDir, OcrPackLocator.RecModelFileName), [1]);
            File.WriteAllText(Path.Combine(tempDir, OcrPackLocator.DictFileName), "a\nb\n");

            OcrPackStatus partial = locator.Inspect();
            Assert.False(partial.IsReady);
            Assert.Contains(OcrPackLocator.DetModelFileName, partial.MissingFiles);
            Assert.Contains(OcrPackLocator.ClsModelFileName, partial.MissingFiles);

            File.WriteAllBytes(Path.Combine(tempDir, OcrPackLocator.DetModelFileName), [4, 5]);
            OcrPackLocator optionalClsLocator = new(tempDir, requireClsModel: false);
            Assert.True(optionalClsLocator.Inspect().IsReady);

            File.WriteAllBytes(Path.Combine(tempDir, OcrPackLocator.ClsModelFileName), [6, 7]);
            OcrPackStatus complete = locator.Inspect();
            Assert.True(complete.IsReady);
            Assert.True(complete.HasClsModel);
            Assert.Empty(complete.MissingFiles);
            Assert.Null(complete.DiagnosticMessage);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void OcrPackLocator_DefaultDirectory_TargetsLocalAppDataV6Tiny()
    {
        string defaultDir = OcrPackLocator.GetDefaultPackDirectory();
        Assert.EndsWith(
            Path.Combine("ScreenshotApp", "ocr-packs", "v6-tiny"),
            defaultDir,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OcrWorkerJobObject_LifecycleAndKillOnClose_TerminatesAssignedChildProcess()
    {
        if (Environment.Is64BitProcess)
        {
            Assert.Equal(144, OcrWorkerJobObject.ExtendedLimitInfoStructSize);
        }

        string workerExe = OutOfProcessOcrOptions.GetDefaultWorkerExecutablePath();
        Assert.True(File.Exists(workerExe), $"Expected OcrWorker executable at '{workerExe}'.");

        string unusedPipe = $"ScreenshotApp_JobTest_{Guid.NewGuid():N}";
        ProcessStartInfo startInfo = new()
        {
            FileName = workerExe,
            WorkingDirectory = Path.GetDirectoryName(workerExe)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add($"--pipe={unusedPipe}");
        startInfo.ArgumentList.Add("--test-mode=echo");
        startInfo.ArgumentList.Add("--idle-seconds=30");

        using Process child = Process.Start(startInfo)!;
        try
        {
            OcrWorkerJobObject job = new();
            Assert.False(job.IsDisposed);
            job.AssignProcess(child);
            Assert.False(child.HasExited);

            // Disposing Job Object must immediately terminate the assigned child via KILL_ON_JOB_CLOSE.
            job.Dispose();
            Assert.True(job.IsDisposed);
            job.Dispose(); // Idempotent dispose.

            Assert.True(child.WaitForExit(3000), "Assigned worker process should terminate when Job Object closes.");
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public void OutOfProcessOcrService_MapResponseToResult_ClampsBoundsAndFiltersEmptyBoxes()
    {
        OcrWorkerResponseDto dto = new(
            "Success",
            "zh-Hans",
            [
                new OcrWorkerLineDto(
                    "password: secret",
                    [
                        new OcrWorkerWordDto("password:", new OcrWorkerRectDto(-10, -5, 50, 25)),
                        new OcrWorkerWordDto("out", new OcrWorkerRectDto(120, 10, 20, 10)),
                        new OcrWorkerWordDto("secret", new OcrWorkerRectDto(50, 10, 80, 70))
                    ],
                    new OcrWorkerRectDto(-10, -5, 160, 90)),
                new OcrWorkerLineDto(
                    "empty-box",
                    [new OcrWorkerWordDto("x", new OcrWorkerRectDto(150, 10, 10, 10))],
                    new OcrWorkerRectDto(150, 10, 10, 10))
            ]);

        OcrRecognitionResult result = OcrWorkerResultMapper.MapResponseToResult(dto, imageWidth: 100, imageHeight: 60);

        Assert.Equal(OcrStatus.Success, result.Status);
        Assert.Single(result.Lines);
        OcrLine line = result.Lines[0];
        Assert.Equal(new PixelRect(0, 0, 100, 60), line.Bounds);
        Assert.Equal(2, line.Words.Count);
        Assert.Equal(new PixelRect(0, 0, 40, 20), line.Words[0].Bounds);
        Assert.Equal(new PixelRect(50, 10, 50, 50), line.Words[1].Bounds);
    }

    private sealed class ChunkedReadStream(Stream inner, int maxChunkSize) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(count, maxChunkSize));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int size = Math.Min(buffer.Length, maxChunkSize);
            return inner.ReadAsync(buffer.Slice(0, size), cancellationToken);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
