using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Recording.Audio;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Recording;

[Collection("MediaResources")]
public sealed unsafe class WasapiLoopbackCaptureSourceTests
{
    [Fact]
    public void TryParseMixFormat_ParsesWaveFormatExAndExtensibleCorrectly()
    {
        WasapiInterop.WaveFormatEx pcm16 = new()
        {
            FormatTag = WasapiInterop.WaveFormatTagPcm,
            Channels = 2,
            SamplesPerSec = 48_000,
            BitsPerSample = 16,
            BlockAlign = 4,
            AvgBytesPerSec = 192_000,
            CbSize = 0
        };

        Assert.True(WasapiInterop.TryParseMixFormat((nint)(&pcm16), out AudioPcmFormat parsedPcm));
        Assert.Equal(new AudioPcmFormat(48_000, 2, 16, IsIeeeFloat: false), parsedPcm);

        WasapiInterop.WaveFormatExtensible extFloat = new()
        {
            Format = new WasapiInterop.WaveFormatEx
            {
                FormatTag = WasapiInterop.WaveFormatTagExtensible,
                Channels = 6,
                SamplesPerSec = 48_000,
                BitsPerSample = 32,
                BlockAlign = 24,
                AvgBytesPerSec = 48_000 * 24,
                CbSize = 22
            },
            ValidBitsPerSample = 32,
            ChannelMask = 0x3F,
            SubFormat = WasapiInterop.KsDataFormatSubtypeIeeeFloat
        };

        Assert.True(WasapiInterop.TryParseMixFormat((nint)(&extFloat), out AudioPcmFormat parsedFloat));
        Assert.Equal(new AudioPcmFormat(48_000, 6, 32, IsIeeeFloat: true), parsedFloat);

        WasapiInterop.WaveFormatExtensible extUnknown = extFloat;
        extUnknown.SubFormat = Guid.NewGuid();
        Assert.False(WasapiInterop.TryParseMixFormat((nint)(&extUnknown), out _));
        Assert.False(WasapiInterop.TryParseMixFormat(nint.Zero, out _));
    }

    [Fact]
    public void Constructor_RejectsNonPositiveBufferDuration_WithZeroLeaks()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasapiLoopbackCaptureSource(0));
        Assert.False(WasapiLoopbackCaptureSource.TryCreate(out _, out _, out _, bufferDurationHns: -1));
        Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void Lifecycle_StartDrainReadAndDispose_LeavesStrictZeroLiveWasapiObjects()
    {
        Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);

        if (!WasapiLoopbackCaptureSource.TryCreate(out WasapiLoopbackCaptureSource? source, out _, out _))
        {
            // 无渲染设备（如 headless CI）安全跳过，但仍强断言零原生资源残留
            Assert.Null(source);
            Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        using (WasapiLoopbackCaptureSource activeSource = source!)
        {
            Assert.True(activeSource.Format.IsValid);
            Assert.False(activeSource.IsDeviceInvalidated);
            Assert.True(MediaResourceTracker.LiveWasapiObjects > 0);

            activeSource.StartAndDrainPreRoll();

            byte[] buffer = new byte[activeSource.RecommendedPacketBufferBytes];
            for (int i = 0; i < 5; i++)
            {
                bool hasPacket = activeSource.TryReadPacket(
                    buffer,
                    out int bytesRead,
                    out int framesRead,
                    out bool isSilent,
                    out bool deviceInvalidated);

                if (deviceInvalidated)
                {
                    Assert.True(activeSource.IsDeviceInvalidated);
                    Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);
                    break;
                }

                if (hasPacket)
                {
                    Assert.True(framesRead > 0);
                    if (isSilent)
                    {
                        Assert.Equal(0, bytesRead);
                    }
                    else
                    {
                        Assert.Equal(framesRead * activeSource.Format.BytesPerFrame, bytesRead);
                    }
                }
            }
        }

        Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void TryReconnectDefaultRenderDevice_ReinitializesCleanlyAndLeavesZeroLiveResourcesAfterDispose()
    {
        Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);

        if (!WasapiLoopbackCaptureSource.TryCreate(out WasapiLoopbackCaptureSource? source, out _, out _))
        {
            Assert.Null(source);
            Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        using (WasapiLoopbackCaptureSource activeSource = source!)
        {
            activeSource.StartAndDrainPreRoll();
            bool reconnected = activeSource.TryReconnectDefaultRenderDevice();
            if (reconnected)
            {
                Assert.True(activeSource.Format.IsValid);
                Assert.False(activeSource.IsDeviceInvalidated);
                Assert.True(MediaResourceTracker.LiveWasapiObjects > 0);
            }
            else
            {
                Assert.True(activeSource.IsDeviceInvalidated);
                Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);
            }
        }

        Assert.Equal(0, MediaResourceTracker.LiveWasapiObjects);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }
}
