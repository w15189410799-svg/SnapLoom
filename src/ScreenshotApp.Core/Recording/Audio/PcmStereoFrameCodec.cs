using System.Buffers.Binary;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Core.Recording.Audio;

/// <summary>
/// 原始 PCM/Float32 单帧立体声解码、1~8 声道标准下混与平滑软限幅 PCM16 编码辅助。
/// 全静态零堆分配。
/// </summary>
internal static class PcmStereoFrameCodec
{
    private const float InvSqrt2 = 0.70710678f;
    private const float SoftLimitKnee = 0.85f;
    private const float SoftLimitHeadroom = 1f - SoftLimitKnee;

    internal static void DecodeStereoFrame(
        ReadOnlySpan<byte> inputBytes,
        AudioPcmFormat format,
        int frameIndex,
        out float left,
        out float right)
    {
        int channels = format.Channels;
        int bytesPerSample = format.BitsPerSample / 8;
        int baseOffset = frameIndex * channels * bytesPerSample;

        float c0 = ReadSampleFloat(inputBytes, format, baseOffset);
        if (channels == 1)
        {
            left = c0;
            right = c0;
            return;
        }

        float c1 = ReadSampleFloat(inputBytes, format, baseOffset + bytesPerSample);
        if (channels == 2)
        {
            left = c0;
            right = c1;
            return;
        }

        DownmixMultichannel(inputBytes, format, baseOffset, bytesPerSample, channels, c0, c1, out left, out right);
    }

    internal static void WriteStereoPcm16Frame(Span<byte> destination, float left, float right)
    {
        BinaryPrimitives.WriteInt16LittleEndian(destination[..2], FloatToPcm16(left));
        BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(2, 2), FloatToPcm16(right));
    }

    internal static short FloatToPcm16(float sample)
    {
        if (!float.IsFinite(sample))
        {
            return 0;
        }

        float abs = MathF.Abs(sample);
        float limited = abs <= SoftLimitKnee
            ? sample
            : MathF.CopySign(
                SoftLimitKnee + (SoftLimitHeadroom * MathF.Tanh((abs - SoftLimitKnee) / SoftLimitHeadroom)),
                sample);

        int scaled = (int)MathF.Round(limited * 32_767f);
        return (short)Math.Clamp(scaled, -32_767, 32_767);
    }

    private static void DownmixMultichannel(
        ReadOnlySpan<byte> inputBytes,
        AudioPcmFormat format,
        int baseOffset,
        int bytesPerSample,
        int channels,
        float fl,
        float fr,
        out float left,
        out float right)
    {
        left = fl;
        right = fr;

        switch (channels)
        {
            case 3:
                float fc3 = ReadSampleFloat(inputBytes, format, baseOffset + (2 * bytesPerSample)) * InvSqrt2;
                left += fc3;
                right += fc3;
                break;
            case 4:
                left += ReadSampleFloat(inputBytes, format, baseOffset + (2 * bytesPerSample)) * InvSqrt2;
                right += ReadSampleFloat(inputBytes, format, baseOffset + (3 * bytesPerSample)) * InvSqrt2;
                break;
            case 5:
                float fc5 = ReadSampleFloat(inputBytes, format, baseOffset + (2 * bytesPerSample)) * InvSqrt2;
                left += fc5 + (ReadSampleFloat(inputBytes, format, baseOffset + (3 * bytesPerSample)) * InvSqrt2);
                right += fc5 + (ReadSampleFloat(inputBytes, format, baseOffset + (4 * bytesPerSample)) * InvSqrt2);
                break;
            case 6:
                float fc6 = ReadSampleFloat(inputBytes, format, baseOffset + (2 * bytesPerSample)) * InvSqrt2;
                float lfe6 = ReadSampleFloat(inputBytes, format, baseOffset + (3 * bytesPerSample)) * 0.5f;
                left += fc6 + lfe6 + (ReadSampleFloat(inputBytes, format, baseOffset + (4 * bytesPerSample)) * InvSqrt2);
                right += fc6 + lfe6 + (ReadSampleFloat(inputBytes, format, baseOffset + (5 * bytesPerSample)) * InvSqrt2);
                break;
            case 7:
                float fc7 = ReadSampleFloat(inputBytes, format, baseOffset + (2 * bytesPerSample)) * InvSqrt2;
                float lfe7 = ReadSampleFloat(inputBytes, format, baseOffset + (3 * bytesPerSample)) * 0.5f;
                float bc7 = ReadSampleFloat(inputBytes, format, baseOffset + (4 * bytesPerSample)) * 0.5f;
                left += fc7 + lfe7 + bc7 + (ReadSampleFloat(inputBytes, format, baseOffset + (5 * bytesPerSample)) * InvSqrt2);
                right += fc7 + lfe7 + bc7 + (ReadSampleFloat(inputBytes, format, baseOffset + (6 * bytesPerSample)) * InvSqrt2);
                break;
            default:
                float fc8 = ReadSampleFloat(inputBytes, format, baseOffset + (2 * bytesPerSample)) * InvSqrt2;
                float lfe8 = ReadSampleFloat(inputBytes, format, baseOffset + (3 * bytesPerSample)) * 0.5f;
                left += fc8 + lfe8
                    + (ReadSampleFloat(inputBytes, format, baseOffset + (4 * bytesPerSample)) * InvSqrt2)
                    + (ReadSampleFloat(inputBytes, format, baseOffset + (6 * bytesPerSample)) * InvSqrt2);
                right += fc8 + lfe8
                    + (ReadSampleFloat(inputBytes, format, baseOffset + (5 * bytesPerSample)) * InvSqrt2)
                    + (ReadSampleFloat(inputBytes, format, baseOffset + (7 * bytesPerSample)) * InvSqrt2);
                break;
        }
    }

    private static float ReadSampleFloat(ReadOnlySpan<byte> buffer, AudioPcmFormat format, int offset)
    {
        if (format.IsIeeeFloat)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(buffer.Slice(offset, 4));
            return float.IsFinite(value) ? value : 0f;
        }

        return format.BitsPerSample switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(buffer.Slice(offset, 2)) * (1f / 32_768f),
            24 => (buffer[offset] | (buffer[offset + 1] << 8) | ((sbyte)buffer[offset + 2] << 16)) * (1f / 8_388_608f),
            _ => BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(offset, 4)) * (1f / 2_147_483_648f)
        };
    }
}
