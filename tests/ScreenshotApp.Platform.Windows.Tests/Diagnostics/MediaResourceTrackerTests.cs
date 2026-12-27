using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Diagnostics;

[Collection("MediaResources")]
public sealed class MediaResourceTrackerTests
{
    [Fact]
    public void AcquireAndRelease_AllFourResourceCategories_ReturnsStrictZero()
    {
        MediaResourceSnapshot before = MediaResourceTracker.CaptureSnapshot();
        Assert.False(before.HasAnyLiveResources);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);

        MediaResourceTracker.OnD3D11ObjectAcquired();
        MediaResourceTracker.OnDxgiObjectAcquired();
        MediaResourceTracker.OnMfObjectAcquired();
        MediaResourceTracker.OnWgcSessionAcquired();
        MediaResourceTracker.OnWasapiObjectAcquired();

        Assert.Equal(1, MediaResourceTracker.LiveD3D11Objects);
        Assert.Equal(1, MediaResourceTracker.LiveDxgiObjects);
        Assert.Equal(1, MediaResourceTracker.LiveMfObjects);
        Assert.Equal(1, MediaResourceTracker.LiveWgcSessions);
        Assert.Equal(1, MediaResourceTracker.LiveWasapiObjects);
        Assert.True(MediaResourceTracker.HasAnyLiveResources);

        MediaResourceSnapshot mid = MediaResourceTracker.CaptureSnapshot();
        Assert.True(mid.HasAnyLiveResources);
        Assert.Equal(before.TotalAllocatedD3D11Objects + 1, mid.TotalAllocatedD3D11Objects);
        Assert.Equal(before.TotalAllocatedDxgiObjects + 1, mid.TotalAllocatedDxgiObjects);
        Assert.Equal(before.TotalAllocatedMfObjects + 1, mid.TotalAllocatedMfObjects);
        Assert.Equal(before.TotalAllocatedWgcSessions + 1, mid.TotalAllocatedWgcSessions);
        Assert.Equal(before.TotalAllocatedWasapiObjects + 1, mid.TotalAllocatedWasapiObjects);

        MediaResourceTracker.OnD3D11ObjectReleased();
        MediaResourceTracker.OnDxgiObjectReleased();
        MediaResourceTracker.OnMfObjectReleased();
        MediaResourceTracker.OnWgcSessionReleased();
        MediaResourceTracker.OnWasapiObjectReleased();

        MediaResourceSnapshot after = MediaResourceTracker.CaptureSnapshot();
        Assert.False(after.HasAnyLiveResources);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
        Assert.Equal(0, after.LiveD3D11Objects);
        Assert.Equal(0, after.LiveDxgiObjects);
        Assert.Equal(0, after.LiveMfObjects);
        Assert.Equal(0, after.LiveWgcSessions);
        Assert.Equal(0, after.LiveWasapiObjects);
        Assert.Equal(before.TotalReleasedD3D11Objects + 1, after.TotalReleasedD3D11Objects);
        Assert.Equal(before.TotalReleasedDxgiObjects + 1, after.TotalReleasedDxgiObjects);
        Assert.Equal(before.TotalReleasedMfObjects + 1, after.TotalReleasedMfObjects);
        Assert.Equal(before.TotalReleasedWgcSessions + 1, after.TotalReleasedWgcSessions);
        Assert.Equal(before.TotalReleasedWasapiObjects + 1, after.TotalReleasedWasapiObjects);
    }

    [Fact]
    public void ParallelAcquireAndRelease_RemainsAtomicAndReturnsToZero()
    {
        const int iterations = 200;
        Parallel.For(0, iterations, _ =>
        {
            MediaResourceTracker.OnD3D11ObjectAcquired();
            MediaResourceTracker.OnDxgiObjectAcquired();
            MediaResourceTracker.OnMfObjectAcquired();
            MediaResourceTracker.OnWgcSessionAcquired();
            MediaResourceTracker.OnWasapiObjectAcquired();

            MediaResourceTracker.OnWasapiObjectReleased();
            MediaResourceTracker.OnWgcSessionReleased();
            MediaResourceTracker.OnMfObjectReleased();
            MediaResourceTracker.OnDxgiObjectReleased();
            MediaResourceTracker.OnD3D11ObjectReleased();
        });

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }
}
