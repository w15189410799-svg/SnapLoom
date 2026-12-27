using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ScreenshotApp.Core.Recording.Audio;

/// <summary>
/// 20Hz 实时电平采样值（RMS 与 Peak 均归一化至 [0, 1]）。
/// </summary>
public readonly record struct AudioLevelSample(float Rms, float Peak);

/// <summary>
/// 严格 0 堆分配立体声 16-bit PCM 电平计算器。
/// </summary>
public static class AudioLevelMeter
{
    private const double InvFullScale = 1.0 / 32_767.0;

    /// <summary>
    /// 计算交错立体声 16-bit 小端 PCM 缓冲的归一化 RMS 与 Peak（范围 [0, 1]）。
    /// </summary>
    public static AudioLevelSample ComputeStereoPcm16Level(ReadOnlySpan<byte> pcm16StereoBytes)
    {
        int frameCount = pcm16StereoBytes.Length / 4;
        if (frameCount <= 0)
        {
            return new AudioLevelSample(0f, 0f);
        }

        int sampleCount = frameCount * 2;
        double sumSquares = 0.0;
        double peak = 0.0;

        if (BitConverter.IsLittleEndian)
        {
            ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(pcm16StereoBytes[..(frameCount * 4)]);
            for (int i = 0; i < samples.Length; i++)
            {
                double amplitude = Math.Min(1.0, Math.Abs((int)samples[i]) * InvFullScale);
                sumSquares += amplitude * amplitude;
                if (amplitude > peak)
                {
                    peak = amplitude;
                }
            }
        }
        else
        {
            for (int i = 0; i < sampleCount; i++)
            {
                short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm16StereoBytes.Slice(i * 2, 2));
                double amplitude = Math.Min(1.0, Math.Abs((int)sample) * InvFullScale);
                sumSquares += amplitude * amplitude;
                if (amplitude > peak)
                {
                    peak = amplitude;
                }
            }
        }

        float rms = Math.Clamp((float)Math.Sqrt(sumSquares / sampleCount), 0f, 1f);
        float peakClamped = Math.Clamp((float)peak, 0f, 1f);
        return new AudioLevelSample(rms, peakClamped);
    }
}
