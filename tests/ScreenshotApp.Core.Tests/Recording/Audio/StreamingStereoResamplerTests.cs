using System.Buffers.Binary;
using ScreenshotApp.Core.Recording.Audio;
using ScreenshotApp.Platform.Abstractions.Recording;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording.Audio;

public sealed class StreamingStereoResamplerTests
{
    [Fact]
    public void AudioEncodingSpec_NormalizeAacBitrate_MapsToAllowedDiscreteValues()
    {
        Assert.Equal(16_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(0));
        Assert.Equal(16_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(-100));
        Assert.Equal(12_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(10_000));
        Assert.Equal(12_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(12_000));
        Assert.Equal(16_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(16_000));
        Assert.Equal(16_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(17_500));
        Assert.Equal(20_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(20_000));
        Assert.Equal(24_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(24_000));
        Assert.Equal(24_000, AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(32_000));
    }

    [Fact]
    public void FastPath_48kHzStereoFloat32_ConvertsAccuratelyWithZeroAllocations()
    {
        AudioPcmFormat format = new(48_000, 2, 32, IsIeeeFloat: true);
        StreamingStereoResampler resampler = new(format);

        const int frames = 480;
        byte[] input = new byte[frames * format.BytesPerFrame];
        byte[] output = new byte[resampler.GetMaxOutputBytes(input.Length)];

        for (int i = 0; i < frames; i++)
        {
            float left = 0.5f * MathF.Sin(2f * MathF.PI * 1000f * i / 48_000f);
            float right = -0.25f * MathF.Cos(2f * MathF.PI * 1000f * i / 48_000f);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(i * 8, 4), left);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan((i * 8) + 4, 4), right);
        }

        // 预热一次后断言稳态 0 堆分配
        int written = resampler.Resample(input, output);
        Assert.Equal(frames * 4, written);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int writtenSteady = resampler.Resample(input, output);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(frames * 4, writtenSteady);
        Assert.Equal(0L, allocAfter - allocBefore);

        // 验证第 12 帧（1kHz @ 48kHz 的 1/4 周期，sin(pi/2)=1 -> 0.5）
        short leftSample12 = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(12 * 4, 2));
        Assert.InRange(leftSample12, (short)16_380, (short)16_388);
    }

    [Fact]
    public void Resample_44100HzFloat32_ChunkedMatchesSingleShotBitExactAndZeroAlloc()
    {
        AudioPcmFormat format = new(44_100, 2, 32, IsIeeeFloat: true);
        const int totalFrames = 2205; // 50ms @ 44.1kHz
        byte[] input = new byte[totalFrames * format.BytesPerFrame];

        for (int i = 0; i < totalFrames; i++)
        {
            float l = 0.6f * MathF.Sin(2f * MathF.PI * 440f * i / 44_100f);
            float r = 0.4f * MathF.Sin(2f * MathF.PI * 880f * i / 44_100f);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(i * 8, 4), l);
            BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan((i * 8) + 4, 4), r);
        }

        StreamingStereoResampler singleShot = new(format);
        byte[] singleOut = new byte[singleShot.GetMaxOutputBytes(input.Length)];
        int singleBytes = singleShot.Resample(input, singleOut);

        StreamingStereoResampler chunked = new(format);
        byte[] chunkOut = new byte[singleOut.Length];
        int[] chunkFrameSizes = [1, 73, 441, 128, 512, 300, 750];
        int inFrameCursor = 0;
        int outByteCursor = 0;

        // 预热后再验证稳态零分配
        byte[] scratch = new byte[chunked.GetMaxOutputBytes(1024 * format.BytesPerFrame)];
        for (int c = 0; c < chunkFrameSizes.Length; c++)
        {
            int count = chunkFrameSizes[c];
            ReadOnlySpan<byte> slice = input.AsSpan(inFrameCursor * 8, count * 8);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int n = chunked.Resample(slice, scratch);
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(0L, after - before);

            scratch.AsSpan(0, n).CopyTo(chunkOut.AsSpan(outByteCursor));
            outByteCursor += n;
            inFrameCursor += count;
        }

        Assert.Equal(totalFrames, inFrameCursor);
        Assert.Equal(singleBytes, outByteCursor);
        Assert.Equal(singleOut.AsSpan(0, singleBytes).ToArray(), chunkOut.AsSpan(0, outByteCursor).ToArray());

        // 50ms @ 48kHz 约 2400 帧（误差 ±2 帧）
        Assert.InRange(singleBytes / 4, 2398, 2401);
    }

    [Fact]
    public void Resample_16kHzMonoInt16_UpsamplesToIdenticalStereoChannels()
    {
        AudioPcmFormat format = new(16_000, 1, 16, IsIeeeFloat: false);
        StreamingStereoResampler resampler = new(format);

        const int inFrames = 160; // 10ms @ 16kHz -> ~480 帧 @ 48kHz
        byte[] input = new byte[inFrames * 2];
        for (int i = 0; i < inFrames; i++)
        {
            short val = (short)(MathF.Sin(2f * MathF.PI * 500f * i / 16_000f) * 16_000f);
            BinaryPrimitives.WriteInt16LittleEndian(input.AsSpan(i * 2, 2), val);
        }

        byte[] output = new byte[resampler.GetMaxOutputBytes(input.Length)];
        int writtenBytes = resampler.Resample(input, output);
        int outFrames = writtenBytes / 4;

        Assert.InRange(outFrames, 475, 480);
        for (int i = 0; i < outFrames; i++)
        {
            short left = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(i * 4, 2));
            short right = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan((i * 4) + 2, 2));
            Assert.Equal(left, right);
        }
    }

    [Fact]
    public void Downmix_5Point1AndHighAmplitude_SoftLimitsWithoutHardClippingOrWrapAround()
    {
        AudioPcmFormat format = new(48_000, 6, 32, IsIeeeFloat: true);
        StreamingStereoResampler resampler = new(format);

        // 构造 4 帧 5.1 测试数据：
        // 帧 0：仅左前/中置/低音/左后，验证声道下混差异；
        // 帧 1：超大幅度正值（+1.5 每声道）与帧 2（+4.0 每声道）单调软限幅无溢出回绕；
        // 帧 3：含 NaN 与 +Infinity，安全置 0 不炸音频。
        float[,] framesData =
        {
            { 0.30f, 0.10f, 0.20f, 0.10f, 0.10f, 0.00f },
            { 0.90f, 0.90f, 0.50f, 0.20f, 0.20f, 0.20f },
            { 2.50f, -2.50f, 1.00f, 0.50f, 1.00f, -1.00f },
            { float.NaN, float.PositiveInfinity, 0f, 0f, 0f, 0f }
        };

        byte[] input = new byte[4 * format.BytesPerFrame];
        for (int f = 0; f < 4; f++)
        {
            for (int c = 0; c < 6; c++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(((f * 6) + c) * 4, 4), framesData[f, c]);
            }
        }

        byte[] output = new byte[resampler.GetMaxOutputBytes(input.Length)];
        int bytesWritten = resampler.Resample(input, output);
        Assert.Equal(16, bytesWritten);

        short f0L = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(0, 2));
        short f0R = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(2, 2));
        Assert.True(f0L > f0R && f0R > 0);

        short f1L = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(4, 2));
        short f2L = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(8, 2));
        short f2R = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(10, 2));
        Assert.InRange(f1L, (short)28_000, (short)32_767);
        Assert.True(f2L >= f1L && f2L <= 32_767);
        Assert.InRange(f2R, (short)-32_767, (short)-28_000);

        short f3L = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(12, 2));
        short f3R = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(14, 2));
        Assert.Equal((short)0, f3L);
        Assert.Equal((short)0, f3R);
    }

    [Fact]
    public void Reset_SupportsInt24AndInt32PcmSwitchAfterHotPlug()
    {
        StreamingStereoResampler resampler = new(new AudioPcmFormat(48_000, 2, 24, IsIeeeFloat: false));
        byte[] int24Input = new byte[6]; // 1 帧 24-bit 立体声：L=+0.5 (0x400000), R=-0.5 (0xC00000)
        int24Input[0] = 0x00;
        int24Input[1] = 0x00;
        int24Input[2] = 0x40;
        int24Input[3] = 0x00;
        int24Input[4] = 0x00;
        int24Input[5] = 0xC0;

        byte[] output = new byte[16];
        Assert.Equal(4, resampler.Resample(int24Input, output));
        Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(0, 2)), (short)16_380, (short)16_388);
        Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(2, 2)), (short)-16_388, (short)-16_380);

        // 模拟热插拔切换至 48kHz / 2ch / 32-bit Int PCM
        resampler.Reset(new AudioPcmFormat(48_000, 2, 32, IsIeeeFloat: false));
        byte[] int32Input = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(int32Input.AsSpan(0, 4), int.MaxValue / 2);
        BinaryPrimitives.WriteInt32LittleEndian(int32Input.AsSpan(4, 4), int.MinValue / 2);

        Assert.Equal(4, resampler.Resample(int32Input, output));
        Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(0, 2)), (short)16_380, (short)16_388);
        Assert.InRange(BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(2, 2)), (short)-16_388, (short)-16_380);
    }
}
