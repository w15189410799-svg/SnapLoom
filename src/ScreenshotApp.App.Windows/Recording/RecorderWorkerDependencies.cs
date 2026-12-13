using System.Diagnostics;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// <see cref="RecorderWorkerHost"/> 可注入依赖集合（生产默认接入 WGC + MediaFoundation，单测可 100% 确定性替身注入）。
/// </summary>
public sealed class RecorderWorkerDependencies
{
    public Func<RecordingRegion, bool, IRecordingFrameSource> CreateFrameSource { get; init; } =
        static (region, captureCursor) => new WgcRegionCaptureSession(region, captureCursor);

    public Func<string, int, int, int, int, IMp4Nv12Encoder> CreateMp4Encoder { get; init; } =
        static (outputPath, width, height, fps, quality) =>
            new MfH264Mp4Encoder(outputPath, width, height, fps, quality, allowHardware: true);

    public Func<MediaFoundationProbeResult> ProbeMediaFoundation { get; init; } =
        MediaFoundationProbe.Probe;

    public Func<long> GetMonotonicMilliseconds { get; init; } =
        static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    public Func<TimeSpan, CancellationToken, Task> DelayAsync { get; init; } =
        static (delay, token) => Task.Delay(delay, token);

    public TimeSpan FirstFrameWaitTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan ProgressReportInterval { get; init; } = TimeSpan.FromMilliseconds(250);
}
