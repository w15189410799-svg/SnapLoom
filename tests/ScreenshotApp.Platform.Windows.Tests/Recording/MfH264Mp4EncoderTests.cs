using System.Buffers.Binary;
using System.Text;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Recording;

[Collection("MediaResources")]
public sealed class MfH264Mp4EncoderTests : IDisposable
{
    private readonly string _tempDir;

    public MfH264Mp4EncoderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_MfEncoderTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Constructor_RejectsInvalidDimensionsAndFps_WithoutLeakingResources()
    {
        string path = Path.Combine(_tempDir, "invalid.mp4");

        RecordingOperationException oddWidth = Assert.Throws<RecordingOperationException>(
            () => new MfH264Mp4Encoder(path, width: 321, height: 180, fps: 30));
        Assert.Equal(RecordingErrorCode.InvalidRequest, oddWidth.ErrorCode);

        RecordingOperationException badFps = Assert.Throws<RecordingOperationException>(
            () => new MfH264Mp4Encoder(path, width: 320, height: 180, fps: 0));
        Assert.Equal(RecordingErrorCode.InvalidRequest, badFps.ErrorCode);

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void SoftwareFallbackPath_EncodesValidIsoBmffMp4_AndReleasesAllResources()
    {
        string outputPath = Path.Combine(_tempDir, "software_bt709.mp4");
        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();

        if (!probe.IsMp4Available)
        {
            RecordingOperationException ex = Assert.Throws<RecordingOperationException>(
                () => new MfH264Mp4Encoder(outputPath, width: 320, height: 180, fps: 30, quality: 78, allowHardware: false));
            Assert.True(ex.ErrorCode is RecordingErrorCode.MediaFeaturePackMissing or RecordingErrorCode.EncoderInitFailed);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        EncodeAndVerifyMp4(outputPath, allowHardware: false, frameCount: 15, expectHardwareFalse: true);

        Mp4FastStartResult fastStart = Mp4FastStartRelocator.Relocate(outputPath);
        Assert.True(fastStart.Succeeded, $"FastStart failed: {fastStart.Reason}");

        List<string> boxesAfter = ReadTopLevelIsoBmffBoxes(outputPath);
        int moovIdx = boxesAfter.IndexOf("moov");
        int mdatIdx = boxesAfter.IndexOf("mdat");
        Assert.Contains("ftyp", boxesAfter);
        Assert.True(moovIdx >= 0 && mdatIdx >= 0 && moovIdx < mdatIdx, "moov 应位于 mdat 之前。");
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void DefaultAutoPath_EncodesValidIsoBmffMp4_AndReportsAccurateHardwareFlag()
    {
        string outputPath = Path.Combine(_tempDir, "auto_bt709.mp4");
        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();

        if (!probe.IsMp4Available)
        {
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        EncodeAndVerifyMp4(
            outputPath,
            allowHardware: true,
            frameCount: 10,
            expectHardwareFalse: !probe.HasHardwareH264Encoder);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    private static void EncodeAndVerifyMp4(
        string outputPath,
        bool allowHardware,
        int frameCount,
        bool expectHardwareFalse)
    {
        const int width = 320;
        const int height = 180;
        const int fps = 30;
        const int stride = width * 4;

        byte[] bgra = new byte[stride * height];
        byte[] nv12 = new byte[Bt709Nv12Converter.GetRequiredNv12ByteLength(width, height)];

        using (MfH264Mp4Encoder encoder = new(outputPath, width, height, fps, quality: 78, allowHardware: allowHardware))
        {
            if (expectHardwareFalse)
            {
                Assert.False(encoder.UsedHardwareEncoder);
            }

            for (int f = 0; f < frameCount; f++)
            {
                FillSyntheticBgraPattern(bgra, width, height, f);
                Bt709Nv12Converter.ConvertBgraToNv12(bgra, width, height, stride, nv12);

                long pts = (f * 10_000_000L) / fps;
                long nextPts = ((f + 1) * 10_000_000L) / fps;
                encoder.WriteNv12Frame(nv12, pts, nextPts - pts);
            }

            encoder.FinalizeVideo();
        }

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
        FileInfo fileInfo = new(outputPath);
        Assert.True(fileInfo.Exists && fileInfo.Length > 256, "编码生成的 MP4 文件应存在且非空。");

        List<string> boxes = ReadTopLevelIsoBmffBoxes(outputPath);
        Assert.Contains("ftyp", boxes);
        Assert.Contains("moov", boxes);
        Assert.Contains("mdat", boxes);
    }

    private static void FillSyntheticBgraPattern(byte[] bgra, int width, int height, int frameIndex)
    {
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int idx = row + (x * 4);
                bgra[idx] = (byte)((x + (frameIndex * 7)) & 0xFF);
                bgra[idx + 1] = (byte)((y + (frameIndex * 5)) & 0xFF);
                bgra[idx + 2] = (byte)(((x ^ y) + (frameIndex * 11)) & 0xFF);
                bgra[idx + 3] = 255;
            }
        }
    }

    private static List<string> ReadTopLevelIsoBmffBoxes(string filePath)
    {
        List<string> boxes = [];
        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];

        while (fs.Position + 8 <= fs.Length)
        {
            fs.ReadExactly(header);
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            string fourCc = Encoding.ASCII.GetString(header[4..8]);
            boxes.Add(fourCc);

            long boxSize = size32;
            long headerSize = 8;
            if (size32 == 1)
            {
                fs.ReadExactly(extSize);
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(extSize);
                headerSize = 16;
            }
            else if (size32 == 0)
            {
                break;
            }

            if (boxSize < headerSize)
            {
                break;
            }

            fs.Position += boxSize - headerSize;
        }

        return boxes;
    }
}
