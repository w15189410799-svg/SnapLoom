using ScreenshotApp.Core.Recording.Audio;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording.Audio;

public sealed class SystemAudioTimelineClockTests
{
    [Fact]
    public void Advance_CumulativeSampleDerivation_HasZeroDriftAndZeroTruncationGap()
    {
        SystemAudioTimelineClock clock = new();

        // 连续写入 300 个非整除 100ns 的包（如 441 帧或 1024 帧 AAC 帧长），验证无截断漂移与零间隙
        long expectedPrevEnd = 0;
        const int packetFrames = 1024;
        const int packetCount = 300;

        for (int i = 0; i < packetCount; i++)
        {
            AudioSampleTiming timing = clock.Advance(packetFrames);
            Assert.Equal(expectedPrevEnd, timing.SampleTimeHns);
            Assert.Equal(packetFrames, timing.FrameCount);
            Assert.True(timing.DurationHns > 0);
            expectedPrevEnd = timing.SampleTimeHns + timing.DurationHns;
        }

        long totalFrames = (long)packetFrames * packetCount;
        Assert.Equal(totalFrames, clock.WrittenFrames);
        Assert.Equal((totalFrames * 10_000_000L) / 48_000L, expectedPrevEnd);
        Assert.Equal(expectedPrevEnd, clock.WrittenDurationHns);
    }

    [Fact]
    public void ComputeIdleSilenceFrames_TriggersOnlyAtOrAbove10msThreshold()
    {
        SystemAudioTimelineClock clock = new();

        // 9.9ms -> 475 帧 < 480，不补静音
        Assert.Equal(0L, clock.ComputeIdleSilenceFrames(99_000L));

        // 10.0ms -> 480 帧 == 480，触发补 480 帧
        long fill1 = clock.ComputeIdleSilenceFrames(100_000L);
        Assert.Equal(480L, fill1);

        AudioSampleTiming t1 = clock.Advance(fill1);
        Assert.Equal(0L, t1.SampleTimeHns);
        Assert.Equal(100_000L, t1.DurationHns);

        // 19.5ms -> 差值 456 < 480，不补
        Assert.Equal(0L, clock.ComputeIdleSilenceFrames(195_000L));

        // 25.0ms -> 目标 1200，已写 480，差值 720 >= 480，补 720 帧
        long fill2 = clock.ComputeIdleSilenceFrames(250_000L);
        Assert.Equal(720L, fill2);
    }

    [Fact]
    public void ComputeResumeGapSilenceFrames_Applies20msDebounceThreshold()
    {
        SystemAudioTimelineClock clock = new();
        _ = clock.Advance(480); // 已写 10ms

        // 经过 40ms（1920 帧），到来 10ms 实采包（480 帧）：空洞 = (1920 - 480) - 480 = 960 帧 == 20ms，严格不抖动
        Assert.Equal(0L, clock.ComputeResumeGapSilenceFrames(elapsedHns: 400_000L, incomingPacketFrames: 480));

        // 经过 40.1ms（1924 帧），到来 480 帧包：空洞 = 964 > 960，触发补洞 964 帧
        long gap = clock.ComputeResumeGapSilenceFrames(elapsedHns: 401_000L, incomingPacketFrames: 480);
        Assert.Equal(964L, gap);

        // 经过 200ms（9600 帧），到来 480 帧包：空洞 = (9600 - 480) - 480 = 8640 帧
        long bigGap = clock.ComputeResumeGapSilenceFrames(elapsedHns: 2_000_000L, incomingPacketFrames: 480);
        Assert.Equal(8640L, bigGap);
    }

    [Fact]
    public void ComputeTrailingSilenceFrames_AlignsAudioToTargetVideoDuration()
    {
        SystemAudioTimelineClock clock = new();
        _ = clock.Advance(48_000); // 已写 1.000s

        // 目标总时长 1.250s -> 需要补齐 12000 帧
        long trailing = clock.ComputeTrailingSilenceFrames(12_500_000L);
        Assert.Equal(12_000L, trailing);

        _ = clock.Advance(trailing);
        Assert.Equal(12_500_000L, clock.WrittenDurationHns);

        // 已对齐或超前时返回 0
        Assert.Equal(0L, clock.ComputeTrailingSilenceFrames(12_500_000L));
        Assert.Equal(0L, clock.ComputeTrailingSilenceFrames(10_000_000L));
    }
}
