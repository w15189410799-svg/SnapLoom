using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Core.Recording.Audio;

/// <summary>
/// 单次音频写入对应的精确 Media Foundation 100ns（HNS）时间戳切片。
/// </summary>
public readonly record struct AudioSampleTiming(
    long SampleTimeHns,
    long DurationHns,
    long FrameCount);

/// <summary>
/// 纯托管方案 B（单调 QPC 时钟静音补帧 + 累计采样帧精确 HNS 递推）时间轴状态机：
/// - 绝不直接以墙钟填写音频 sampleTimeHns，杜绝 100ns 截断误差与 AAC 爆音；
/// - 系统无声期间按 ≥10ms（480 帧）补写静音帧，零 Silent Render Client；
/// - 恢复出包时按 >20ms（960 帧）防抖阈值填平静音空洞；
/// - 停录前按目标总时长计算尾部对齐静音帧，确保音画同步差收敛至半帧 AAC 内。
/// </summary>
public sealed class SystemAudioTimelineClock
{
    public const int SampleRate = AudioEncodingSpec.StandardSampleRate;
    public const long HnsPerSecond = 10_000_000L;
    public const long IdleSilenceFillThresholdFrames = 480L; // 10ms @ 48kHz
    public const long ResumeGapDebounceFrames = 960L;        // 20ms @ 48kHz

    private long _writtenFrames;

    public long WrittenFrames => _writtenFrames;

    public long WrittenDurationHns => FramesToHns(_writtenFrames);

    public void Reset()
    {
        _writtenFrames = 0;
    }

    /// <summary>
    /// 按累计 48kHz 采样帧严格递推本次写入块的 (SampleTimeHns, DurationHns)。
    /// </summary>
    public AudioSampleTiming Advance(long frameCount)
    {
        if (frameCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), frameCount, "写入采样帧数必须大于 0。");
        }

        long currentHns = FramesToHns(_writtenFrames);
        long nextFrames = checked(_writtenFrames + frameCount);
        long nextHns = FramesToHns(nextFrames);
        _writtenFrames = nextFrames;

        return new AudioSampleTiming(
            SampleTimeHns: currentHns,
            DurationHns: nextHns - currentHns,
            FrameCount: frameCount);
    }

    /// <summary>
    /// 无实采包到达时，计算当前单调经过时间下需要补写的静音帧数（不足 10ms / 480 帧返回 0）。
    /// </summary>
    public long ComputeIdleSilenceFrames(long elapsedHns)
    {
        long targetFrames = HnsToFrames(elapsedHns);
        long deficit = targetFrames - _writtenFrames;
        return deficit >= IdleSilenceFillThresholdFrames ? deficit : 0L;
    }

    /// <summary>
    /// 新实采包到达时，计算包前是否出现超过 20ms（960 帧）的静音空洞需要补齐（≤960 帧返回 0 防抖）。
    /// </summary>
    public long ComputeResumeGapSilenceFrames(long elapsedHns, long incomingPacketFrames)
    {
        if (incomingPacketFrames < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(incomingPacketFrames), incomingPacketFrames, "输入包帧数不能为负。");
        }

        long targetFrames = HnsToFrames(elapsedHns);
        long gap = (targetFrames - incomingPacketFrames) - _writtenFrames;
        return gap > ResumeGapDebounceFrames ? gap : 0L;
    }

    /// <summary>
    /// 停录前计算对齐目标总时长（如视频尾帧总时长）所需的尾部静音帧数。
    /// </summary>
    public long ComputeTrailingSilenceFrames(long targetTotalDurationHns)
    {
        long targetFrames = HnsToFrames(targetTotalDurationHns);
        long remaining = targetFrames - _writtenFrames;
        return remaining > 0 ? remaining : 0L;
    }

    public static long FramesToHns(long frames)
    {
        if (frames < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frames), frames, "采样帧数不能为负。");
        }

        long wholeSeconds = frames / SampleRate;
        long remainderFrames = frames % SampleRate;
        return (wholeSeconds * HnsPerSecond) + ((remainderFrames * HnsPerSecond) / SampleRate);
    }

    public static long HnsToFrames(long elapsedHns)
    {
        if (elapsedHns <= 0)
        {
            return 0L;
        }

        long wholeSeconds = elapsedHns / HnsPerSecond;
        long remainderHns = elapsedHns % HnsPerSecond;
        return (wholeSeconds * SampleRate) + ((remainderHns * SampleRate) / HnsPerSecond);
    }

    public static long MicrosecondsToHns(long elapsedMicroseconds)
    {
        return elapsedMicroseconds <= 0 ? 0L : checked(elapsedMicroseconds * 10L);
    }
}
