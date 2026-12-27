namespace ScreenshotApp.Platform.Abstractions.Recording;

/// <summary>
/// 原始 PCM 音频流格式描述（用于 WASAPI 混音格式解析与 Core 层流式重采样）。
/// </summary>
public readonly record struct AudioPcmFormat(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    bool IsIeeeFloat)
{
    public const int MinSupportedSampleRate = 8_000;
    public const int MaxSupportedSampleRate = 192_000;
    public const int MinSupportedChannels = 1;
    public const int MaxSupportedChannels = 8;

    /// <summary>
    /// 标准内部音频格式（48000 Hz / 2 声道 / 16-bit 有符号整型 PCM）。
    /// </summary>
    public static AudioPcmFormat StandardStereoPcm16 => new(
        AudioEncodingSpec.StandardSampleRate,
        AudioEncodingSpec.StandardChannels,
        AudioEncodingSpec.StandardBitsPerSample,
        IsIeeeFloat: false);

    /// <summary>
    /// 单采样帧字节数（Channels × BitsPerSample / 8）；格式位宽非法时返回 0。
    /// </summary>
    public int BytesPerFrame =>
        Channels > 0 && BitsPerSample > 0 && (BitsPerSample % 8 == 0)
            ? Channels * (BitsPerSample / 8)
            : 0;

    /// <summary>
    /// 校验当前格式是否为受支持的单路 PCM / IEEE Float 采集格式。
    /// </summary>
    public bool IsValid =>
        SampleRate is >= MinSupportedSampleRate and <= MaxSupportedSampleRate
        && Channels is >= MinSupportedChannels and <= MaxSupportedChannels
        && (IsIeeeFloat
            ? BitsPerSample == 32
            : BitsPerSample is 16 or 24 or 32);
}

/// <summary>
/// 系统内录标准内部 PCM 规格与 Microsoft AAC MFT 离散合法码率守卫。
/// </summary>
public static class AudioEncodingSpec
{
    public const int StandardSampleRate = 48_000;
    public const int StandardChannels = 2;
    public const int StandardBitsPerSample = 16;
    public const int StandardBytesPerFrame = 4;
    public const int StandardBytesPerSecond = 192_000;

    public const int MinAacBitrateBytesPerSecond = 12_000;
    public const int DefaultAacBitrateBytesPerSecond = 16_000;
    public const int MediumHighAacBitrateBytesPerSecond = 20_000;
    public const int HighAacBitrateBytesPerSecond = 24_000;

    /// <summary>
    /// Microsoft AAC Encoder MFT 严格支持的离散字节码率集合（96 / 128 / 160 / 192 kbps）。
    /// </summary>
    public static ReadOnlySpan<int> AllowedAacBitratesBytesPerSecond =>
        [
            MinAacBitrateBytesPerSecond,
            DefaultAacBitrateBytesPerSecond,
            MediumHighAacBitrateBytesPerSecond,
            HighAacBitrateBytesPerSecond
        ];

    /// <summary>
    /// 将请求码率归一化至 Microsoft AAC MFT 合法离散值，防止触发 0xC00D36B4 (MF_E_INVALIDMEDIATYPE)。
    /// </summary>
    public static int NormalizeAacBitrateBytesPerSecond(int bitrateBytesPerSecond)
    {
        if (bitrateBytesPerSecond <= 0)
        {
            return DefaultAacBitrateBytesPerSecond;
        }

        if (bitrateBytesPerSecond < 14_000)
        {
            return MinAacBitrateBytesPerSecond;
        }

        if (bitrateBytesPerSecond < 18_000)
        {
            return DefaultAacBitrateBytesPerSecond;
        }

        if (bitrateBytesPerSecond < 22_000)
        {
            return MediumHighAacBitrateBytesPerSecond;
        }

        return HighAacBitrateBytesPerSecond;
    }
}
