using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Recording;

[Collection("MediaResources")]
public sealed class MediaFoundationProbeTests
{
    [Fact]
    public void Probe_NeverThrows_ReportsConsistentFlags_AndReleasesAllMfResources()
    {
        Assert.False(MediaResourceTracker.HasAnyLiveResources);

        MediaFoundationProbeResult first = MediaFoundationProbe.Probe();
        Assert.NotNull(first);
        Assert.False(string.IsNullOrWhiteSpace(first.DiagnosticSummary));
        Assert.Equal(first.HasHardwareH264Encoder || first.HasSoftwareH264Encoder, first.IsMp4Available);
        if (first.MissingMediaFeaturePack)
        {
            Assert.False(first.IsMp4Available);
            Assert.False(first.IsAacAvailable);
        }

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
        Assert.Equal(0, MediaResourceTracker.LiveMfObjects);

        MediaFoundationProbeResult second = MediaFoundationProbe.Probe();
        Assert.Equal(first.IsMp4Available, second.IsMp4Available);
        Assert.Equal(first.HasHardwareH264Encoder, second.HasHardwareH264Encoder);
        Assert.Equal(first.HasSoftwareH264Encoder, second.HasSoftwareH264Encoder);
        Assert.Equal(first.IsAacAvailable, second.IsAacAvailable);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public async Task Probe_ConcurrentCalls_AreSerializedConsistentAndLeaveZeroLiveResources()
    {
        Assert.False(MediaResourceTracker.HasAnyLiveResources);

        const int workerCount = 6;
        using ManualResetEventSlim startGate = new(false);
        Task<MediaFoundationProbeResult>[] tasks = new Task<MediaFoundationProbeResult>[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            tasks[i] = Task.Run(() =>
            {
                startGate.Wait(TimeSpan.FromSeconds(5));
                return MediaFoundationProbe.Probe();
            });
        }

        startGate.Set();
        MediaFoundationProbeResult[] results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(20));

        MediaFoundationProbeResult baseline = results[0];
        Assert.All(results, item =>
        {
            Assert.NotNull(item);
            Assert.Equal(baseline.IsMp4Available, item.IsMp4Available);
            Assert.Equal(baseline.HasHardwareH264Encoder, item.HasHardwareH264Encoder);
            Assert.Equal(baseline.HasSoftwareH264Encoder, item.HasSoftwareH264Encoder);
            Assert.Equal(baseline.IsAacAvailable, item.IsAacAvailable);
            Assert.Equal(baseline.MissingMediaFeaturePack, item.MissingMediaFeaturePack);
        });
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }
}
