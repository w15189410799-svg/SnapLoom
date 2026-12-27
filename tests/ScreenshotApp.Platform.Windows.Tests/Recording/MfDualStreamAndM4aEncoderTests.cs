using System.Buffers.Binary;
using System.Text;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Core.Recording.Audio;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Recording;

[Collection("MediaResources")]
public sealed class MfDualStreamAndM4aEncoderTests : IDisposable
{
    private readonly string _tempDir;

    public MfDualStreamAndM4aEncoderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_MfAudioEncTest_{Guid.NewGuid():N}");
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
    public void MfAacM4aEncoder_RejectsEmptyPath_AndLeavesZeroLiveResources()
    {
        RecordingOperationException ex = Assert.Throws<RecordingOperationException>(
            () => new MfAacM4aEncoder("   "));
        Assert.Equal(RecordingErrorCode.InvalidRequest, ex.ErrorCode);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void MfH264Mp4Encoder_WithoutAudio_ThrowsWhenWritePcm16AudioIsCalled()
    {
        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();
        if (!probe.IsMp4Available)
        {
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        string path = Path.Combine(_tempDir, "video_only.mp4");
        using (MfH264Mp4Encoder encoder = new(path, width: 320, height: 180, fps: 30, allowHardware: false, enableAudio: false))
        {
            Assert.False(encoder.HasAudioStream);
            Assert.Throws<InvalidOperationException>(() => encoder.WritePcm16Audio(new byte[480 * 4], 0, 100_000));
        }

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void MfH264Mp4Encoder_DualStreamVideoPlusAudio_EncodesAndRelocatesFastStartCleanly()
    {
        string outputPath = Path.Combine(_tempDir, "dual_stream.mp4");
        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();

        if (!probe.IsMp4Available || !probe.IsAacAvailable)
        {
            RecordingOperationException ex = Assert.Throws<RecordingOperationException>(
                () => new MfH264Mp4Encoder(outputPath, width: 320, height: 180, fps: 30, allowHardware: false, enableAudio: true));
            Assert.True(ex.ErrorCode is RecordingErrorCode.MediaFeaturePackMissing or RecordingErrorCode.EncoderInitFailed);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        const int width = 320;
        const int height = 180;
        const int fps = 30;
        const int videoFrameCount = 15; // 500ms

        byte[] bgra = new byte[width * height * 4];
        byte[] nv12 = new byte[Bt709Nv12Converter.GetRequiredNv12ByteLength(width, height)];
        byte[] pcm10ms = Build1kHzStereoPcm16(480);
        SystemAudioTimelineClock audioClock = new();

        using (MfH264Mp4Encoder encoder = new(
            outputPath,
            width,
            height,
            fps,
            quality: 78,
            allowHardware: false,
            enableAudio: true,
            audioBitrateBytesPerSecond: 17_777)) // 故意传非标码率验证自动归一化守卫
        {
            Assert.True(encoder.HasAudioStream);

            for (int f = 0; f < videoFrameCount; f++)
            {
                FillBgra(bgra, width, height, f);
                Bt709Nv12Converter.ConvertBgraToNv12(bgra, width, height, width * 4, nv12);

                long vPts = (f * 10_000_000L) / fps;
                long vNextPts = ((f + 1) * 10_000_000L) / fps;
                encoder.WriteNv12Frame(nv12, vPts, vNextPts - vPts);

                // 交替写入对应区间音频包（10ms × 3~4 包），确保交错无竞争
                while (audioClock.WrittenDurationHns < vNextPts)
                {
                    AudioSampleTiming timing = audioClock.Advance(480);
                    encoder.WritePcm16Audio(pcm10ms, timing.SampleTimeHns, timing.DurationHns);
                }
            }

            encoder.FinalizeVideo();
        }

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
        Assert.True(new FileInfo(outputPath).Length > 1024);

        Mp4FastStartResult fastStart = Mp4FastStartRelocator.Relocate(outputPath);
        Assert.True(fastStart.Succeeded, $"Dual-stream MP4 FastStart failed: {fastStart.Reason}");

        byte[] raw = File.ReadAllBytes(outputPath);
        List<string> boxes = ReadTopLevelBoxes(raw);
        int moovIdx = boxes.IndexOf("moov");
        int mdatIdx = boxes.IndexOf("mdat");
        Assert.Contains("ftyp", boxes);
        Assert.True(moovIdx >= 0 && mdatIdx >= 0 && moovIdx < mdatIdx);

        // 验证容器内同时存在 vide 与 soun 两条媒体轨
        Assert.True(raw.AsSpan().IndexOf("vide"u8) >= 0, "双流 MP4 应包含 vide 轨道。");
        Assert.True(raw.AsSpan().IndexOf("soun"u8) >= 0, "双流 MP4 应包含 soun 轨道。");
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void MfAacM4aEncoder_EncodesValidM4aAndRelocatesFastStartWithZeroLeaks()
    {
        string outputPath = Path.Combine(_tempDir, "system_audio.m4a");
        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();

        if (!probe.IsAacAvailable)
        {
            RecordingOperationException ex = Assert.Throws<RecordingOperationException>(
                () => new MfAacM4aEncoder(outputPath));
            Assert.True(ex.ErrorCode is RecordingErrorCode.MediaFeaturePackMissing or RecordingErrorCode.EncoderInitFailed);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        byte[] pcm20ms = Build1kHzStereoPcm16(960);
        SystemAudioTimelineClock clock = new();

        using (MfAacM4aEncoder encoder = new(outputPath, AudioEncodingSpec.HighAacBitrateBytesPerSecond))
        {
            for (int i = 0; i < 25; i++) // 500ms 1kHz 正弦波
            {
                AudioSampleTiming timing = clock.Advance(960);
                encoder.WritePcm16(pcm20ms, timing.SampleTimeHns, timing.DurationHns);
            }

            encoder.FinalizeAudio();
        }

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
        Assert.True(new FileInfo(outputPath).Length > 512);

        Mp4FastStartResult fastStart = Mp4FastStartRelocator.Relocate(outputPath);
        Assert.True(fastStart.Succeeded, $"M4A FastStart failed: {fastStart.Reason}");

        byte[] raw = File.ReadAllBytes(outputPath);
        List<string> boxes = ReadTopLevelBoxes(raw);
        Assert.Contains("ftyp", boxes);
        Assert.True(boxes.IndexOf("moov") < boxes.IndexOf("mdat"));
        Assert.True(raw.AsSpan().IndexOf("soun"u8) >= 0, "M4A 文件应包含 soun 音轨。");
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    private static byte[] Build1kHzStereoPcm16(int frames)
    {
        byte[] buffer = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            short sample = (short)MathF.Round(0.4f * 32_767f * MathF.Sin(2f * MathF.PI * 1000f * i / 48_000f));
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * 4, 2), sample);
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan((i * 4) + 2, 2), sample);
        }

        return buffer;
    }

    private static void FillBgra(byte[] bgra, int width, int height, int frameIndex)
    {
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int idx = row + (x * 4);
                bgra[idx] = (byte)((x + (frameIndex * 9)) & 0xFF);
                bgra[idx + 1] = (byte)((y + (frameIndex * 5)) & 0xFF);
                bgra[idx + 2] = (byte)(((x + y) + (frameIndex * 3)) & 0xFF);
                bgra[idx + 3] = 255;
            }
        }
    }

    private static List<string> ReadTopLevelBoxes(ReadOnlySpan<byte> data)
    {
        List<string> boxes = [];
        int offset = 0;
        while (offset + 8 <= data.Length)
        {
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            boxes.Add(Encoding.ASCII.GetString(data.Slice(offset + 4, 4)));
            long size = size32 == 1 && offset + 16 <= data.Length
                ? (long)BinaryPrimitives.ReadUInt64BigEndian(data.Slice(offset + 8, 8))
                : size32;
            if (size < 8)
            {
                break;
            }

            offset += (int)size;
        }

        return boxes;
    }
}
