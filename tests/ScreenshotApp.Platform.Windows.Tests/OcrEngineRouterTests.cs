using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests;

public sealed class OcrEngineRouterTests
{
    [Fact]
    public async Task AutoMode_WhenHighAccuracyAvailableAndSucceeds_UsesHighAccuracyWithoutCallingSystem()
    {
        StubOcrService system = new(
            availability: new OcrAvailability(true, "zh-Hans", "System ready"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("system")));
        StubOcrService high = new(
            availability: new OcrAvailability(true, "zh-Hans", "ONNX ready"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("onnx")));

        using OcrEngineRouter router = new(system, high, OcrEngineMode.Auto);

        OcrAvailability availability = router.GetAvailability();
        Assert.True(availability.IsAvailable);
        Assert.Contains("HighAccuracyOnnx", availability.Message, StringComparison.Ordinal);

        OcrRecognitionResult result = await router.RecognizeAsync(CreateSampleImage());
        Assert.Equal(OcrStatus.Success, result.Status);
        Assert.Equal("onnx", result.Lines[0].Text);
        Assert.Equal(1, high.RecognizeCallCount);
        Assert.Equal(0, system.RecognizeCallCount);
    }

    [Fact]
    public async Task AutoMode_WhenHighAccuracyReturnsNoTextFound_DoesNotRedundantlyCallSystem()
    {
        StubOcrService system = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("system")));
        StubOcrService high = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, _) => Task.FromResult(OcrRecognitionResult.NoTextFound("zh-Hans")));

        using OcrEngineRouter router = new(system, high, OcrEngineMode.Auto);

        OcrRecognitionResult result = await router.RecognizeAsync(CreateSampleImage());
        Assert.Equal(OcrStatus.NoTextFound, result.Status);
        Assert.Equal(1, high.RecognizeCallCount);
        Assert.Equal(0, system.RecognizeCallCount);
    }

    [Fact]
    public async Task AutoMode_WhenHighAccuracyPackMissing_GoesDirectlyToSystemZeroWorkerCall()
    {
        StubOcrService system = new(
            availability: new OcrAvailability(true, "zh-Hans", "WinRT ready"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("winrt")));
        StubOcrService high = new(
            availability: new OcrAvailability(false, null, "Pack missing"),
            recognizeFunc: (_, _) => throw new InvalidOperationException("Should not be called"));

        using OcrEngineRouter router = new(system, high, OcrEngineMode.Auto);

        OcrAvailability availability = router.GetAvailability();
        Assert.True(availability.IsAvailable);
        Assert.Contains("SystemWinRt", availability.Message, StringComparison.Ordinal);

        OcrRecognitionResult result = await router.RecognizeAsync(CreateSampleImage());
        Assert.Equal(OcrStatus.Success, result.Status);
        Assert.Equal("winrt", result.Lines[0].Text);
        Assert.Equal(0, high.RecognizeCallCount);
        Assert.Equal(1, system.RecognizeCallCount);
    }

    [Fact]
    public async Task AutoMode_WhenHighAccuracyFailsOrThrows_SeamlesslyFallsBackToSystem()
    {
        StubOcrService system = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("fallback-winrt")));
        StubOcrService failingHigh = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, _) => Task.FromResult(OcrRecognitionResult.Failed("worker timeout", "zh-Hans")));

        using OcrEngineRouter routerFromFailed = new(system, failingHigh, OcrEngineMode.Auto);
        OcrRecognitionResult first = await routerFromFailed.RecognizeAsync(CreateSampleImage());
        Assert.Equal(OcrStatus.Success, first.Status);
        Assert.Equal("fallback-winrt", first.Lines[0].Text);
        Assert.Equal(1, failingHigh.RecognizeCallCount);
        Assert.Equal(1, system.RecognizeCallCount);

        StubOcrService throwingHigh = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, _) => throw new IOException("worker crashed"));

        using OcrEngineRouter routerFromException = new(system, throwingHigh, OcrEngineMode.Auto);
        OcrRecognitionResult second = await routerFromException.RecognizeAsync(CreateSampleImage());
        Assert.Equal(OcrStatus.Success, second.Status);
        Assert.Equal("fallback-winrt", second.Lines[0].Text);
        Assert.Equal(1, throwingHigh.RecognizeCallCount);
        Assert.Equal(2, system.RecognizeCallCount);
    }

    [Fact]
    public async Task AutoMode_WhenCallerCancels_PropagatesCancellationWithoutFallback()
    {
        using CancellationTokenSource cts = new();
        StubOcrService system = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("system")));
        StubOcrService high = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, ct) =>
            {
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(CreateSuccessResult("onnx"));
            });

        using OcrEngineRouter router = new(system, high, OcrEngineMode.Auto);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            router.RecognizeAsync(CreateSampleImage(), cts.Token));
        Assert.Equal(0, system.RecognizeCallCount);
    }

    [Fact]
    public async Task SystemWinRtAndHighAccuracyModes_AndHotSwitching_BehaveAsSpecified()
    {
        StubOcrService system = new(
            availability: new OcrAvailability(true, "zh-Hans"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("system")));
        StubOcrService high = new(
            availability: new OcrAvailability(false, null, "PP-OCRv6 Tiny pack not installed"),
            recognizeFunc: (_, _) => Task.FromResult(CreateSuccessResult("onnx")));

        using OcrEngineRouter router = new(system, high, OcrEngineMode.SystemWinRt);
        OcrRecognitionResult sysResult = await router.RecognizeAsync(CreateSampleImage());
        Assert.Equal("system", sysResult.Lines[0].Text);

        // Hot-switch to HighAccuracyOnnx while pack is missing -> clear status without falling back.
        router.Mode = OcrEngineMode.HighAccuracyOnnx;
        OcrAvailability missingAvailability = router.GetAvailability();
        Assert.False(missingAvailability.IsAvailable);
        Assert.Contains("HighAccuracyOnnx", missingAvailability.Message, StringComparison.Ordinal);

        OcrRecognitionResult missingResult = await router.RecognizeAsync(CreateSampleImage());
        Assert.Equal(OcrStatus.NoLanguageInstalled, missingResult.Status);
        Assert.Contains("PP-OCRv6 Tiny", missingResult.Message, StringComparison.Ordinal);
        Assert.Equal(1, system.RecognizeCallCount);
        Assert.Equal(0, high.RecognizeCallCount);

        // Hot-switch after pack becomes available -> uses high accuracy directly.
        high.Availability = new OcrAvailability(true, "zh-Hans", "Ready");
        OcrRecognitionResult onnxResult = await router.RecognizeAsync(CreateSampleImage());
        Assert.Equal(OcrStatus.Success, onnxResult.Status);
        Assert.Equal("onnx", onnxResult.Lines[0].Text);
        Assert.Equal(1, high.RecognizeCallCount);
    }

    [Fact]
    public void Dispose_DisposesOwnedServicesIdempotently()
    {
        StubOcrService system = new(new OcrAvailability(true, "zh-Hans"), (_, _) => Task.FromResult(CreateSuccessResult("s")));
        StubOcrService high = new(new OcrAvailability(true, "zh-Hans"), (_, _) => Task.FromResult(CreateSuccessResult("h")));

        OcrEngineRouter router = new(system, high, OcrEngineMode.Auto, disposeOwnedServices: true);
        router.Dispose();
        router.Dispose();

        Assert.Equal(1, system.DisposeCount);
        Assert.Equal(1, high.DisposeCount);
        Assert.False(router.GetAvailability().IsAvailable);
    }

    [Fact]
    public void WinRtLanguageTags_IdentifiesSimplifiedChineseOnlyAccurately()
    {
        Assert.True(WinRtOcrService.IsOnlySimplifiedChineseLanguageTags(["zh-Hans-CN"]));
        Assert.True(WinRtOcrService.IsOnlySimplifiedChineseLanguageTags(["zh-Hans", "zh-Hans-SG"]));
        Assert.False(WinRtOcrService.IsOnlySimplifiedChineseLanguageTags(["zh-Hans-CN", "en-US"]));
        Assert.False(WinRtOcrService.IsOnlySimplifiedChineseLanguageTags(["en-US"]));
        Assert.False(WinRtOcrService.IsOnlySimplifiedChineseLanguageTags(["zh-Hant-TW"]));
        Assert.False(WinRtOcrService.IsOnlySimplifiedChineseLanguageTags([]));
        Assert.False(WinRtOcrService.IsOnlySimplifiedChineseLanguageTags(null));
    }

    private static OcrImageInput CreateSampleImage()
    {
        return new OcrImageInput(4, 4, 16, new byte[64]);
    }

    private static OcrRecognitionResult CreateSuccessResult(string text)
    {
        PixelRect rect = new(0, 0, 4, 4);
        OcrWord word = new(text, rect);
        OcrLine line = new(text, [word], rect);
        return OcrRecognitionResult.Success("zh-Hans", [line]);
    }

    private sealed class StubOcrService(
        OcrAvailability availability,
        Func<OcrImageInput, CancellationToken, Task<OcrRecognitionResult>> recognizeFunc) : IOcrService, IDisposable
    {
        public OcrAvailability Availability { get; set; } = availability;

        public int RecognizeCallCount { get; private set; }

        public int DisposeCount { get; private set; }

        public OcrAvailability GetAvailability() => Availability;

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            RecognizeCallCount++;
            return recognizeFunc(image, cancellationToken);
        }

        public void Dispose()
        {
            DisposeCount++;
        }
    }
}
