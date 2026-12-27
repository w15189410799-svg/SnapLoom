using System.Diagnostics;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Recording.Audio;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// <see cref="RecorderWorkerHost"/> 可注入依赖集合（生产默认接入 WGC + MediaFoundation + WASAPI Loopback，单测可 100% 确定性替身注入）。
/// </summary>
public sealed class RecorderWorkerDependencies
{
    private static readonly Func<string, int, int, int, int, IMp4Nv12Encoder> DefaultCreateMp4Encoder =
        static (outputPath, width, height, fps, quality) =>
            new MfH264Mp4Encoder(outputPath, width, height, fps, quality, allowHardware: true);

    private static readonly Func<long> DefaultGetMonotonicMilliseconds =
        static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    public Func<RecordingRegion, bool, IRecordingFrameSource> CreateFrameSource { get; init; } =
        static (region, captureCursor) => new WgcRegionCaptureSession(region, captureCursor);

    public Func<string, int, int, int, int, IMp4Nv12Encoder> CreateMp4Encoder { get; init; } =
        DefaultCreateMp4Encoder;

    public Func<string, int, int, int, int, bool, int, IMp4Nv12Encoder>? CreateDualStreamMp4Encoder { get; init; }

    public Func<ISystemAudioCaptureSource> CreateAudioCaptureSource { get; init; } =
        static () => new WasapiLoopbackCaptureSource();

    public Func<string, int, IAudioFileEncoder> CreateM4aEncoder { get; init; } =
        static (outputPath, audioBitrateBytesPerSecond) =>
            new MfAacM4aEncoder(outputPath, audioBitrateBytesPerSecond);

    public Func<MediaFoundationProbeResult> ProbeMediaFoundation { get; init; } =
        MediaFoundationProbe.Probe;

    public Func<long> GetMonotonicMilliseconds { get; init; } =
        DefaultGetMonotonicMilliseconds;

    public Func<long>? GetMonotonicHns { get; init; }

    public Func<TimeSpan, CancellationToken, Task> DelayAsync { get; init; } =
        static (delay, token) => Task.Delay(delay, token);

    public TimeSpan FirstFrameWaitTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan ProgressReportInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan AudioLevelReportInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    public TimeSpan AudioPollInterval { get; init; } = TimeSpan.FromMilliseconds(10);

    public TimeSpan AudioReconnectBackoff { get; init; } = TimeSpan.FromMilliseconds(500);

    public int MaxAudioReconnectAttempts { get; init; } = 3;

    internal IMp4Nv12Encoder CreateMp4EncoderInternal(
        string outputPath,
        int width,
        int height,
        int fps,
        int quality,
        bool enableAudio,
        int audioBitrateBytesPerSecond)
    {
        if (CreateDualStreamMp4Encoder is not null)
        {
            return CreateDualStreamMp4Encoder(
                outputPath,
                width,
                height,
                fps,
                quality,
                enableAudio,
                audioBitrateBytesPerSecond);
        }

        if (enableAudio && ReferenceEquals(CreateMp4Encoder, DefaultCreateMp4Encoder))
        {
            return new MfH264Mp4Encoder(
                outputPath,
                width,
                height,
                fps,
                quality,
                allowHardware: true,
                enableAudio: true,
                audioBitrateBytesPerSecond: audioBitrateBytesPerSecond);
        }

        return CreateMp4Encoder(outputPath, width, height, fps, quality);
    }

    internal long ReadMonotonicHns()
    {
        if (GetMonotonicHns is not null)
        {
            return GetMonotonicHns();
        }

        if (!ReferenceEquals(GetMonotonicMilliseconds, DefaultGetMonotonicMilliseconds))
        {
            return checked(GetMonotonicMilliseconds() * 10_000L);
        }

        return Stopwatch.GetElapsedTime(0).Ticks;
    }

    internal long ReadMonotonicMilliseconds()
    {
        if (GetMonotonicHns is not null && ReferenceEquals(GetMonotonicMilliseconds, DefaultGetMonotonicMilliseconds))
        {
            return GetMonotonicHns() / 10_000L;
        }

        return GetMonotonicMilliseconds();
    }
}
