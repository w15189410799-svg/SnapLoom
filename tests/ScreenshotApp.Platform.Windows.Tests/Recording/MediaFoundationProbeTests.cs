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
        }

        Assert.False(MediaResourceTracker.HasAnyLiveResources);

        MediaFoundationProbeResult second = MediaFoundationProbe.Probe();
        Assert.Equal(first.IsMp4Available, second.IsMp4Available);
        Assert.Equal(first.HasHardwareH264Encoder, second.HasHardwareH264Encoder);
        Assert.Equal(first.HasSoftwareH264Encoder, second.HasSoftwareH264Encoder);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }
}
