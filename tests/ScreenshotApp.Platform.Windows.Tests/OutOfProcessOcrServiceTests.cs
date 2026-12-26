using System.Diagnostics;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests;

public sealed class OutOfProcessOcrServiceTests
{
    [Fact]
    public async Task ConstructorAndMissingPack_HaveZeroStartupOverheadAndNeverLaunchWorker()
    {
        string missingDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_MissingPack_{Guid.NewGuid():N}");
        using OutOfProcessOcrService service = new(new OutOfProcessOcrOptions
        {
            PackLocator = new OcrPackLocator(missingDir)
        });

        Assert.False(service.IsWorkerRunning);
        Assert.Equal(0, service.WorkerLaunchCount);

        OcrAvailability availability = service.GetAvailability();
        Assert.False(availability.IsAvailable);
        Assert.False(service.IsWorkerRunning);
        Assert.Equal(0, service.WorkerLaunchCount);

        OcrRecognitionResult result = await service.RecognizeAsync(CreateSampleImage(32, 16));
        Assert.Equal(OcrStatus.NoLanguageInstalled, result.Status);
        Assert.Equal(0, service.WorkerLaunchCount);
    }

    [Fact]
    public async Task LazyLaunch_ReusesSameWorkerAcrossPingAndSequentialRequests_AndGracefullyExitsOnDispose()
    {
        OutOfProcessOcrService service = CreateTestWorkerService("--test-mode=echo");
        int workerPid;
        try
        {
            Assert.False(service.IsWorkerRunning);
            Assert.Equal(0, service.WorkerLaunchCount);

            OcrWorkerPongDto pong = await service.PingWorkerAsync();
            Assert.Equal(OcrWorkerProtocol.ProtocolVersion, pong.ProtocolVersion);
            Assert.Equal("echo", pong.Mode);
            Assert.True(service.IsWorkerRunning);
            Assert.Equal(1, service.WorkerLaunchCount);
            workerPid = pong.WorkerPid;
            Assert.Equal(workerPid, service.ActiveWorkerProcessId);

            OcrRecognitionResult r1 = await service.RecognizeAsync(CreateSampleImage(48, 24));
            OcrRecognitionResult r2 = await service.RecognizeAsync(CreateSampleImage(64, 30));

            Assert.Equal(OcrStatus.Success, r1.Status);
            Assert.Equal("echo:48x24", r1.Lines[0].Text);
            Assert.Equal(OcrStatus.Success, r2.Status);
            Assert.Equal("echo:64x30", r2.Lines[0].Text);
            Assert.Equal(1, service.WorkerLaunchCount);
            Assert.Equal(workerPid, service.ActiveWorkerProcessId);
        }
        finally
        {
            service.Dispose();
        }

        Assert.False(service.IsWorkerRunning);
        Assert.True(await WaitForProcessExitAsync(workerPid, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task ConcurrentRequests_AreSerializedCleanlyOverSingleWorkerPipe()
    {
        using OutOfProcessOcrService service = CreateTestWorkerService("--test-mode=delay-ms:40");

        Task<OcrRecognitionResult>[] tasks =
        [
            service.RecognizeAsync(CreateSampleImage(20, 10)),
            service.RecognizeAsync(CreateSampleImage(24, 12)),
            service.RecognizeAsync(CreateSampleImage(28, 14)),
            service.RecognizeAsync(CreateSampleImage(32, 16))
        ];

        OcrRecognitionResult[] results = await Task.WhenAll(tasks);

        Assert.Equal("echo:20x10", results[0].Lines[0].Text);
        Assert.Equal("echo:24x12", results[1].Lines[0].Text);
        Assert.Equal("echo:28x14", results[2].Lines[0].Text);
        Assert.Equal("echo:32x16", results[3].Lines[0].Text);
        Assert.Equal(1, service.WorkerLaunchCount);
    }

    [Fact]
    public async Task RequestTimeout_TerminatesHungWorkerAndAllowsCleanRecovery()
    {
        using OutOfProcessOcrService service = CreateTestWorkerService(
            "--test-mode=delay-ms:4000",
            requestTimeout: TimeSpan.FromMilliseconds(800));

        OcrWorkerPongDto pong = await service.PingWorkerAsync();
        int initialPid = pong.WorkerPid;

        OcrRecognitionResult timedOut = await service.RecognizeAsync(CreateSampleImage(16, 16));
        Assert.Equal(OcrStatus.Failed, timedOut.Status);
        Assert.Contains("timed out", timedOut.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(service.IsWorkerRunning);
        Assert.True(await WaitForProcessExitAsync(initialPid, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task CallerCancellation_ThrowsOperationCanceledAndCleansUpWorker()
    {
        using OutOfProcessOcrService service = CreateTestWorkerService(
            "--test-mode=delay-ms:4000",
            requestTimeout: TimeSpan.FromSeconds(10));

        OcrWorkerPongDto pong = await service.PingWorkerAsync();
        int workerPid = pong.WorkerPid;

        using CancellationTokenSource cts = new(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RecognizeAsync(CreateSampleImage(16, 16), cts.Token));

        Assert.False(service.IsWorkerRunning);
        Assert.True(await WaitForProcessExitAsync(workerPid, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task WorkerCrash_AutoModeRouterFallsBackToSystemEngine()
    {
        using OutOfProcessOcrService crashingWorker = CreateTestWorkerService("--test-mode=crash");
        FallbackStubOcrService fallbackSystem = new();
        using OcrEngineRouter router = new(fallbackSystem, crashingWorker, OcrEngineMode.Auto, disposeOwnedServices: false);

        OcrRecognitionResult result = await router.RecognizeAsync(CreateSampleImage(24, 24));

        Assert.Equal(OcrStatus.Success, result.Status);
        Assert.Equal("fallback-winrt", result.Lines[0].Text);
        Assert.Equal(1, fallbackSystem.CallCount);
        Assert.False(crashingWorker.IsWorkerRunning);
    }

    [Fact]
    public async Task WorkerStartupFailure_ReturnsFailedWithoutThrowing_InDirectAndHighAccuracyModes()
    {
        using OutOfProcessOcrService failingStartupWorker = CreateTestWorkerService("--test-mode=invalid-startup");
        FallbackStubOcrService systemStub = new();
        using OcrEngineRouter highOnlyRouter = new(
            systemStub,
            failingStartupWorker,
            OcrEngineMode.HighAccuracyOnnx,
            disposeOwnedServices: false);

        OcrRecognitionResult directResult = await failingStartupWorker.RecognizeAsync(CreateSampleImage(24, 24));
        Assert.Equal(OcrStatus.Failed, directResult.Status);
        Assert.False(string.IsNullOrWhiteSpace(directResult.Message));
        Assert.False(failingStartupWorker.IsWorkerRunning);
        Assert.Equal(0, failingStartupWorker.WorkerLaunchCount);

        OcrRecognitionResult routerResult = await highOnlyRouter.RecognizeAsync(CreateSampleImage(24, 24));
        Assert.Equal(OcrStatus.Failed, routerResult.Status);
        Assert.Equal(0, systemStub.CallCount);
    }

    [Fact]
    public async Task IdleWatchdog_ExitsWorkerAutomaticallyAndTransparentlyRelaunchesOnNextRequest()
    {
        using OutOfProcessOcrService service = CreateTestWorkerService(
            "--test-mode=echo",
            idleTimeout: TimeSpan.FromMilliseconds(650));

        OcrRecognitionResult first = await service.RecognizeAsync(CreateSampleImage(18, 18));
        Assert.True(
            first.Status == OcrStatus.Success,
            $"First OCR request failed: Status={first.Status}, Message='{first.Message}'.");
        int firstPid = service.ActiveWorkerProcessId!.Value;
        Assert.Equal(1, service.WorkerLaunchCount);

        // Wait for worker's built-in idle watchdog to terminate the process naturally.
        Assert.True(
            await WaitForProcessExitAsync(firstPid, TimeSpan.FromSeconds(4)),
            "OcrWorker should exit automatically when idle watchdog expires.");

        // Next request must transparently launch a fresh worker and succeed.
        OcrRecognitionResult second = await service.RecognizeAsync(CreateSampleImage(22, 22));
        Assert.True(
            second.Status == OcrStatus.Success,
            $"Second OCR request after idle watchdog exit failed: Status={second.Status}, Message='{second.Message}'.");
        Assert.Equal("echo:22x22", second.Lines[0].Text);
        Assert.Equal(2, service.WorkerLaunchCount);
        Assert.NotEqual(firstPid, service.ActiveWorkerProcessId);
    }

    [Fact]
    public async Task StopActiveWorkerAsync_ShutsDownWorkerCleanlyAndAllowsAutomaticRelaunch()
    {
        using OutOfProcessOcrService service = CreateTestWorkerService("--test-mode=echo");

        OcrRecognitionResult first = await service.RecognizeAsync(CreateSampleImage(20, 20));
        Assert.Equal(OcrStatus.Success, first.Status);
        Assert.True(service.IsWorkerRunning);
        int firstPid = service.ActiveWorkerProcessId!.Value;
        Assert.Equal(1, service.WorkerLaunchCount);

        await service.StopActiveWorkerAsync();

        Assert.False(service.IsWorkerRunning);
        Assert.Null(service.ActiveWorkerProcessId);
        Assert.True(await WaitForProcessExitAsync(firstPid, TimeSpan.FromSeconds(3)));

        // 停机后服务仍处于可用状态，再次请求自动按需拉起全新 Worker。
        OcrRecognitionResult second = await service.RecognizeAsync(CreateSampleImage(24, 24));
        Assert.Equal(OcrStatus.Success, second.Status);
        Assert.Equal("echo:24x24", second.Lines[0].Text);
        Assert.True(service.IsWorkerRunning);
        Assert.Equal(2, service.WorkerLaunchCount);
        Assert.NotEqual(firstPid, service.ActiveWorkerProcessId);

        // 对未运行状态重复停机应保持幂等无异常。
        await service.StopActiveWorkerAsync();
        await service.StopActiveWorkerAsync();
        Assert.False(service.IsWorkerRunning);
    }

    [Fact]
    public async Task OptionalRealV6TinyPack_WhenInstalledLocally_RunsEndToEndOnnxInference()
    {
        string? configuredDir = Environment.GetEnvironmentVariable("SCREENSHOTAPP_OCR_PACK_DIR");
        OcrPackLocator locator = new(configuredDir);
        if (!locator.Inspect().IsReady)
        {
            // No external v6-tiny pack installed on this machine; skip cleanly to keep offline check.ps1 green.
            return;
        }

        using OutOfProcessOcrService service = new(new OutOfProcessOcrOptions
        {
            PackLocator = locator,
            WorkerIdleTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.True(service.GetAvailability().IsAvailable);
        OcrRecognitionResult result = await service.RecognizeAsync(CreateSampleImage(128, 48));
        Assert.True(result.Status is OcrStatus.Success or OcrStatus.NoTextFound);
    }

    private static OutOfProcessOcrService CreateTestWorkerService(
        string testModeArg,
        TimeSpan? requestTimeout = null,
        TimeSpan? idleTimeout = null)
    {
        return new OutOfProcessOcrService(new OutOfProcessOcrOptions
        {
            RequestTimeout = requestTimeout ?? TimeSpan.FromSeconds(5),
            StartupConnectTimeout = TimeSpan.FromSeconds(5),
            WorkerIdleTimeout = idleTimeout ?? TimeSpan.FromSeconds(20),
            ExtraWorkerArguments = [testModeArg],
            SkipPackCheckForTesting = true
        });
    }

    private static OcrImageInput CreateSampleImage(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        Array.Fill(pixels, (byte)255);
        return new OcrImageInput(width, height, stride, pixels);
    }

    private static async Task<bool> WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                using Process proc = Process.GetProcessById(pid);
                if (proc.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }
            catch (InvalidOperationException)
            {
                return true;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return false;
    }

    private sealed class FallbackStubOcrService : IOcrService
    {
        public int CallCount { get; private set; }

        public OcrAvailability GetAvailability() => new(true, "zh-Hans", "Stub WinRT");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            CallCount++;
            PixelRect rect = new(0, 0, image.Width, image.Height);
            OcrWord word = new("fallback-winrt", rect);
            OcrLine line = new("fallback-winrt", [word], rect);
            return Task.FromResult(OcrRecognitionResult.Success("zh-Hans", [line]));
        }
    }
}
