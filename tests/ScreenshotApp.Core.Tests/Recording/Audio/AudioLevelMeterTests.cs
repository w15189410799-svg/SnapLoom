using System.Buffers.Binary;
using ScreenshotApp.Core.Recording.Audio;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording.Audio;

public sealed class AudioLevelMeterTests
{
    [Fact]
    public void ComputeStereoPcm16Level_EmptyAndSilentBuffers_ReturnZero()
    {
        AudioLevelSample empty = AudioLevelMeter.ComputeStereoPcm16Level(ReadOnlySpan<byte>.Empty);
        Assert.Equal(0f, empty.Rms);
        Assert.Equal(0f, empty.Peak);

        AudioLevelSample tooShort = AudioLevelMeter.ComputeStereoPcm16Level(stackalloc byte[3]);
        Assert.Equal(0f, tooShort.Rms);
        Assert.Equal(0f, tooShort.Peak);

        byte[] silence = new byte[480 * 4];
        AudioLevelSample silent = AudioLevelMeter.ComputeStereoPcm16Level(silence);
        Assert.Equal(0f, silent.Rms);
        Assert.Equal(0f, silent.Peak);
    }

    [Fact]
    public void ComputeStereoPcm16Level_FullScaleSquareWave_ReturnsOne()
    {
        byte[] buffer = new byte[64 * 4];
        for (int i = 0; i < 64; i++)
        {
            short left = (i & 1) == 0 ? short.MaxValue : short.MinValue;
            short right = (i & 1) == 0 ? short.MinValue : short.MaxValue;
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * 4, 2), left);
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan((i * 4) + 2, 2), right);
        }

        AudioLevelSample level = AudioLevelMeter.ComputeStereoPcm16Level(buffer);
        Assert.InRange(level.Peak, 0.9999f, 1f);
        Assert.InRange(level.Rms, 0.9999f, 1f);
    }

    [Fact]
    public void ComputeStereoPcm16Level_Minus6dBfsSineWave_MatchesTheoryWithZeroAllocations()
    {
        // -6.02 dBFS = 0.5 峰值幅度，1kHz 完整 10 个周期（480 帧 @ 48kHz）
        const int frames = 480;
        const float amplitude = 0.5f;
        byte[] buffer = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            short sample = (short)MathF.Round(amplitude * 32_767f * MathF.Sin(2f * MathF.PI * 1000f * i / 48_000f));
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * 4, 2), sample);
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan((i * 4) + 2, 2), sample);
        }

        // 预热 JIT
        AudioLevelSample warm = AudioLevelMeter.ComputeStereoPcm16Level(buffer);
        Assert.InRange(warm.Peak, 0.499f, 0.501f);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        AudioLevelSample measured = AudioLevelMeter.ComputeStereoPcm16Level(buffer);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, allocAfter - allocBefore);

        float expectedRms = amplitude / MathF.Sqrt(2f); // ~0.353553
        Assert.InRange(measured.Peak, 0.499f, 0.501f);
        Assert.InRange(measured.Rms, expectedRms - 0.002f, expectedRms + 0.002f);
    }
}
