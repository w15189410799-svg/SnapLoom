using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Core.Recording.Audio;

/// <summary>
/// 纯托管单路系统混音格式流式重采样与下混器：
/// 将任意合法 WASAPI PCM/Float32（8k~192kHz、1~8 声道、16/24/32-bit）无堆分配转换为标准 48kHz / 2ch / 16-bit PCM。
/// </summary>
public sealed class StreamingStereoResampler
{
    private AudioPcmFormat _inputFormat;
    private double _step;
    private double _phase;
    private float _prevLeft;
    private float _prevRight;
    private bool _hasPrevFrame;

    public StreamingStereoResampler(AudioPcmFormat inputFormat)
    {
        Reset(inputFormat);
    }

    public AudioPcmFormat InputFormat => _inputFormat;

    public void Reset(AudioPcmFormat inputFormat)
    {
        if (!inputFormat.IsValid)
        {
            throw new ArgumentException($"不支持的输入音频格式：{inputFormat}。", nameof(inputFormat));
        }

        _inputFormat = inputFormat;
        _step = (double)inputFormat.SampleRate / AudioEncodingSpec.StandardSampleRate;
        _phase = 0.0;
        _prevLeft = 0f;
        _prevRight = 0f;
        _hasPrevFrame = false;
    }

    public int GetMaxOutputFrames(int inputFrames)
    {
        if (inputFrames <= 0)
        {
            return 0;
        }

        if (_inputFormat.SampleRate == AudioEncodingSpec.StandardSampleRate)
        {
            return inputFrames;
        }

        return (int)Math.Ceiling(inputFrames / _step) + 2;
    }

    public int GetMaxOutputBytes(int inputBytes)
    {
        if (inputBytes <= 0)
        {
            return 0;
        }

        int inFrames = inputBytes / _inputFormat.BytesPerFrame;
        return GetMaxOutputFrames(inFrames) * AudioEncodingSpec.StandardBytesPerFrame;
    }

    public int Resample(ReadOnlySpan<byte> inputBytes, Span<byte> outputPcm16Bytes)
    {
        int bytesPerFrame = _inputFormat.BytesPerFrame;
        if (inputBytes.Length % bytesPerFrame != 0)
        {
            throw new ArgumentException(
                $"输入音频字节数（{inputBytes.Length}）必须是单帧字节数（{bytesPerFrame}）的整数倍。",
                nameof(inputBytes));
        }

        if (inputBytes.IsEmpty)
        {
            return 0;
        }

        int inFrames = inputBytes.Length / bytesPerFrame;

        if (_inputFormat.SampleRate == AudioEncodingSpec.StandardSampleRate)
        {
            int requiredBytes = inFrames * AudioEncodingSpec.StandardBytesPerFrame;
            if (outputPcm16Bytes.Length < requiredBytes)
            {
                throw new ArgumentException(
                    $"输出缓冲不足：需要至少 {requiredBytes} 字节，实际 {outputPcm16Bytes.Length}。",
                    nameof(outputPcm16Bytes));
            }

            return ConvertSameRate(inputBytes, inFrames, outputPcm16Bytes);
        }

        int expectedFrames = CountOutputFrames(inFrames);
        int expectedBytes = expectedFrames * AudioEncodingSpec.StandardBytesPerFrame;
        if (outputPcm16Bytes.Length < expectedBytes)
        {
            throw new ArgumentException(
                $"输出缓冲不足：需要至少 {expectedBytes} 字节，实际 {outputPcm16Bytes.Length}。",
                nameof(outputPcm16Bytes));
        }

        int outOffset = 0;
        int cachedIndex = -2;
        float cachedLeft = 0f;
        float cachedRight = 0f;
        double limit = inFrames - 1;

        while (_phase < limit)
        {
            float left;
            float right;
            if (_phase < 0.0)
            {
                float frac = (float)(_phase + 1.0);
                GetCachedFrame(inputBytes, 0, ref cachedIndex, ref cachedLeft, ref cachedRight, out float nextL, out float nextR);
                left = _hasPrevFrame ? _prevLeft + ((nextL - _prevLeft) * frac) : nextL;
                right = _hasPrevFrame ? _prevRight + ((nextR - _prevRight) * frac) : nextR;
            }
            else
            {
                int idx = (int)_phase;
                float frac = (float)(_phase - idx);
                GetCachedFrame(inputBytes, idx, ref cachedIndex, ref cachedLeft, ref cachedRight, out float l0, out float r0);
                PcmStereoFrameCodec.DecodeStereoFrame(inputBytes, _inputFormat, idx + 1, out float l1, out float r1);
                cachedIndex = idx + 1;
                cachedLeft = l1;
                cachedRight = r1;
                left = l0 + ((l1 - l0) * frac);
                right = r0 + ((r1 - r0) * frac);
            }

            PcmStereoFrameCodec.WriteStereoPcm16Frame(outputPcm16Bytes.Slice(outOffset, 4), left, right);
            outOffset += 4;
            _phase += _step;
        }

        PcmStereoFrameCodec.DecodeStereoFrame(inputBytes, _inputFormat, inFrames - 1, out _prevLeft, out _prevRight);
        _hasPrevFrame = true;
        _phase -= inFrames;
        return outOffset;
    }

    private int CountOutputFrames(int inFrames)
    {
        double phase = _phase;
        double limit = inFrames - 1;
        int count = 0;
        while (phase < limit)
        {
            count++;
            phase += _step;
        }

        return count;
    }

    private int ConvertSameRate(ReadOnlySpan<byte> inputBytes, int inFrames, Span<byte> outputPcm16Bytes)
    {
        if (_inputFormat.Channels == 2 && !_inputFormat.IsIeeeFloat && _inputFormat.BitsPerSample == 16)
        {
            inputBytes.CopyTo(outputPcm16Bytes);
            return inputBytes.Length;
        }

        if (_inputFormat.Channels == 2 && _inputFormat.IsIeeeFloat && BitConverter.IsLittleEndian)
        {
            ReadOnlySpan<float> srcFloats = MemoryMarshal.Cast<byte, float>(inputBytes);
            Span<short> dstShorts = MemoryMarshal.Cast<byte, short>(outputPcm16Bytes[..(inFrames * 4)]);
            int sampleCount = inFrames * 2;
            for (int i = 0; i < sampleCount; i++)
            {
                dstShorts[i] = PcmStereoFrameCodec.FloatToPcm16(srcFloats[i]);
            }

            return inFrames * 4;
        }

        for (int i = 0; i < inFrames; i++)
        {
            PcmStereoFrameCodec.DecodeStereoFrame(inputBytes, _inputFormat, i, out float left, out float right);
            PcmStereoFrameCodec.WriteStereoPcm16Frame(outputPcm16Bytes.Slice(i * 4, 4), left, right);
        }

        return inFrames * 4;
    }

    private void GetCachedFrame(
        ReadOnlySpan<byte> inputBytes,
        int frameIndex,
        ref int cachedIndex,
        ref float cachedLeft,
        ref float cachedRight,
        out float left,
        out float right)
    {
        if (frameIndex == cachedIndex)
        {
            left = cachedLeft;
            right = cachedRight;
            return;
        }

        PcmStereoFrameCodec.DecodeStereoFrame(inputBytes, _inputFormat, frameIndex, out left, out right);
        cachedIndex = frameIndex;
        cachedLeft = left;
        cachedRight = right;
    }
}
