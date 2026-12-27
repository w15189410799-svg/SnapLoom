using System.Diagnostics;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Recording;

public sealed class OutOfProcessRecordingClientTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _shellPath;
    private readonly string _cmdPath;

    public OutOfProcessRecordingClientTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_RecClientTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        _shellPath = Path.Combine(
            systemDir,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        _cmdPath = Path.Combine(systemDir, "cmd.exe");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task StartAndStop_ExchangesNdjsonEvents_AndCleansUpWorkerProcess()
    {
        string scriptPath = WriteMockScript("""
            [Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $startLine = [Console]::In.ReadLine()
            if (-not $startLine) { exit 2 }
            $start = $startLine | ConvertFrom-Json
            [Console]::Out.WriteLine('{"kind":"ready","used_hardware_encoder":true}')
            [Console]::Out.WriteLine('{"kind":"progress","elapsed_ms":120,"captured_frames":4,"dropped_frames":0,"approximate_bytes":4096}')
            [Console]::Out.Flush()
            $stopLine = [Console]::In.ReadLine()
            $stop = $stopLine | ConvertFrom-Json
            if ($stop.kind -eq 'stop') {
                $outPath = $start.start.output_file_path
                $payload = @{
                    kind = 'completed'
                    output_file_path = $outPath
                    elapsed_ms = 240
                    captured_frames = 8
                    dropped_frames = 0
                    approximate_bytes = 8192
                    encoding_percent = 100
                    used_hardware_encoder = $true
                } | ConvertTo-Json -Compress
                [Console]::Out.WriteLine($payload)
                [Console]::Out.Flush()
            }
            """);

        await using OutOfProcessRecordingClient client = CreateClientForScript(scriptPath);
        TaskCompletionSource<RecordingWorkerEvent> readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<RecordingWorkerEvent> progressEvents = [];

        client.Ready += e => readyTcs.TrySetResult(e);
        client.Progress += e => progressEvents.Add(e);

        string expectedOut = Path.Combine(_tempDir, "demo.mp4");
        await client.StartAsync(CreateValidRequest(expectedOut));
        int? workerPid = client.WorkerProcessId;
        Assert.NotNull(workerPid);

        RecordingWorkerEvent ready = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(ready.UsedHardwareEncoder);

        RecordingWorkerEvent completed = await client.StopAsync(CancellationToken.None);
        Assert.Equal(RecordingEventKind.Completed, completed.Kind);
        Assert.Equal(expectedOut, completed.OutputFilePath);
        Assert.Equal(8, completed.CapturedFrames);
        Assert.True(completed.UsedHardwareEncoder);
        Assert.NotEmpty(progressEvents);

        Assert.True(WaitUntilProcessGone(workerPid.Value, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task AudioLevelEvent_RoutedToAudioLevelSubscriberWithRmsPeakAndNotice()
    {
        string scriptPath = WriteMockScript("""
            [Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $startLine = [Console]::In.ReadLine()
            if (-not $startLine) { exit 2 }
            $start = $startLine | ConvertFrom-Json
            [Console]::Out.WriteLine('{"kind":"ready","used_hardware_encoder":false,"has_audio_track":true}')
            [Console]::Out.WriteLine('{"kind":"audioLevel","elapsed_ms":150,"audio_rms":0.42,"audio_peak":0.88,"audio_notice":"\u8bbe\u5907\u5df2\u81ea\u52a8\u91cd\u8fde"}')
            [Console]::Out.Flush()
            $stopLine = [Console]::In.ReadLine()
            $payload = @{
                kind = 'completed'
                output_file_path = $start.start.output_file_path
                elapsed_ms = 200
                captured_frames = 9600
                dropped_frames = 0
                approximate_bytes = 38444
                encoding_percent = 100
                used_hardware_encoder = $false
                has_audio_track = $true
            } | ConvertTo-Json -Compress
            [Console]::Out.WriteLine($payload)
            [Console]::Out.Flush()
            """);

        await using OutOfProcessRecordingClient client = CreateClientForScript(scriptPath);
        TaskCompletionSource<RecordingWorkerEvent> levelTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<RecordingWorkerEvent> readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        client.Ready += e => readyTcs.TrySetResult(e);
        client.AudioLevel += e => levelTcs.TrySetResult(e);

        await client.StartAsync(new RecordingStartRequest
        {
            Format = RecordingFormat.Wav,
            CaptureSystemAudio = true,
            OutputFilePath = Path.Combine(_tempDir, "audio.wav"),
            TempDirectory = _tempDir
        });

        RecordingWorkerEvent ready = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(ready.HasAudioTrack);

        RecordingWorkerEvent level = await levelTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RecordingEventKind.AudioLevel, level.Kind);
        Assert.Equal(150, level.ElapsedMs);
        Assert.InRange(level.AudioRms, 0.41f, 0.43f);
        Assert.InRange(level.AudioPeak, 0.87f, 0.89f);
        Assert.Equal("设备已自动重连", level.AudioNotice);

        RecordingWorkerEvent completed = await client.StopAsync(CancellationToken.None);
        Assert.Equal(RecordingEventKind.Completed, completed.Kind);
        Assert.True(completed.HasAudioTrack);
    }

    [Fact]
    public async Task InvalidRequestEvent_SurfacesStructuredErrorCode()
    {
        string scriptPath = WriteMockScript("""
            [Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $null = [Console]::In.ReadLine()
            [Console]::Out.WriteLine('{"kind":"error","error_code":"invalidRequest","error_message":"invalid test region"}')
            [Console]::Out.Flush()
            """);

        await using OutOfProcessRecordingClient client = CreateClientForScript(scriptPath);
        TaskCompletionSource<RecordingWorkerEvent> errorTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Error += e => errorTcs.TrySetResult(e);

        await client.StartAsync(CreateValidRequest(Path.Combine(_tempDir, "bad.mp4")));

        RecordingWorkerEvent err = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RecordingEventKind.Error, err.Kind);
        Assert.Equal(RecordingErrorCode.InvalidRequest, err.ErrorCode);
        Assert.Contains("invalid test region", err.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        RecordingWorkerEvent terminal = await client.CompletionTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(RecordingErrorCode.InvalidRequest, terminal.ErrorCode);
    }

    [Fact]
    public async Task WorkerCrashWithoutTerminalEvent_EmitsWorkerCrashed_AndReleasesHandles()
    {
        string scriptPath = WriteMockScript("""
            [Console]::Error.WriteLine('simulated native fault')
            [Console]::Error.Flush()
            exit 42
            """);

        await using OutOfProcessRecordingClient client = CreateClientForScript(scriptPath);
        TaskCompletionSource<RecordingWorkerEvent> errorTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Error += e => errorTcs.TrySetResult(e);

        await client.StartAsync(CreateValidRequest(Path.Combine(_tempDir, "crash.mp4")));
        int? workerPid = client.WorkerProcessId;

        RecordingWorkerEvent crashed = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RecordingEventKind.Error, crashed.Kind);
        Assert.Equal(RecordingErrorCode.WorkerCrashed, crashed.ErrorCode);
        Assert.Contains("42", crashed.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("simulated native fault", crashed.ErrorMessage, StringComparison.Ordinal);

        if (workerPid.HasValue)
        {
            Assert.True(WaitUntilProcessGone(workerPid.Value, TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public async Task CancelAsync_OnHungWorker_TerminatesJobObject_WithZeroOrphanProcess()
    {
        string scriptPath = WriteMockScript("""
            [Console]::Out.WriteLine('{"kind":"ready","used_hardware_encoder":false}')
            [Console]::Out.Flush()
            Start-Sleep -Seconds 60
            """);

        OutOfProcessRecordingOptions options = new()
        {
            WorkerExecutablePath = _shellPath,
            WorkerArguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath],
            CancelExitTimeout = TimeSpan.FromMilliseconds(350),
            GracefulExitTimeout = TimeSpan.FromMilliseconds(350)
        };

        await using OutOfProcessRecordingClient client = new(options);
        TaskCompletionSource<RecordingWorkerEvent> readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Ready += e => readyTcs.TrySetResult(e);

        await client.StartAsync(CreateValidRequest(Path.Combine(_tempDir, "hung.mp4")));
        int? workerPid = client.WorkerProcessId;
        Assert.NotNull(workerPid);

        _ = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        RecordingWorkerEvent cancelEvent = await client.CancelAsync(CancellationToken.None);
        Assert.Equal(RecordingEventKind.Cancelled, cancelEvent.Kind);
        Assert.True(WaitUntilProcessGone(workerPid.Value, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task DisposeAsync_WhileSessionActive_TerminatesPromptlyWithoutEmittingWorkerCrashed()
    {
        string scriptPath = WriteMockScript("""
            [Console]::Out.WriteLine('{"kind":"ready","used_hardware_encoder":false}')
            [Console]::Out.Flush()
            Start-Sleep -Seconds 60
            """);

        OutOfProcessRecordingClient client = CreateClientForScript(scriptPath);
        TaskCompletionSource<RecordingWorkerEvent> readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<RecordingWorkerEvent> unexpectedErrors = [];

        client.Ready += e => readyTcs.TrySetResult(e);
        client.Error += e => unexpectedErrors.Add(e);

        await client.StartAsync(CreateValidRequest(Path.Combine(_tempDir, "active_dispose.mp4")));
        int? workerPid = client.WorkerProcessId;
        Assert.NotNull(workerPid);
        _ = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Stopwatch disposeSw = Stopwatch.StartNew();
        await client.DisposeAsync();
        disposeSw.Stop();

        await Task.Delay(150);
        Assert.Empty(unexpectedErrors);
        Assert.True(disposeSw.Elapsed < TimeSpan.FromMilliseconds(900), $"主动 DisposeAsync 不应空等 1s，实际耗时 {disposeSw.ElapsedMilliseconds}ms。");
        Assert.True(WaitUntilProcessGone(workerPid.Value, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ImmediateExitWorker_RepeatedRounds_NeverThrowsObjectDisposedAndEmitsWorkerCrashed()
    {
        for (int round = 0; round < 10; round++)
        {
            await using OutOfProcessRecordingClient client = new(new OutOfProcessRecordingOptions
            {
                WorkerExecutablePath = _cmdPath,
                WorkerArguments = ["/d", "/c", "echo fast crash fault 1>&2 & exit /b 42"]
            });

            TaskCompletionSource<RecordingWorkerEvent> errorTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            client.Error += e => errorTcs.TrySetResult(e);

            await client.StartAsync(CreateValidRequest(Path.Combine(_tempDir, $"fast_crash_{round}.mp4")));
            int? workerPid = client.WorkerProcessId;

            RecordingWorkerEvent crashed = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            RecordingWorkerEvent terminal = await client.CompletionTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(RecordingEventKind.Error, crashed.Kind);
            Assert.Equal(RecordingErrorCode.WorkerCrashed, crashed.ErrorCode);
            Assert.Equal(RecordingErrorCode.WorkerCrashed, terminal.ErrorCode);
            Assert.Contains("42", crashed.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("fast crash fault", crashed.ErrorMessage, StringComparison.Ordinal);

            if (workerPid.HasValue)
            {
                Assert.True(WaitUntilProcessGone(workerPid.Value, TimeSpan.FromSeconds(5)));
            }
        }
    }

    [Fact]
    public async Task ImmediateExitWorker_ConcurrentDisposeRace_CompletesCleanlyWithoutDeadlock()
    {
        for (int round = 0; round < 8; round++)
        {
            OutOfProcessRecordingClient client = new(new OutOfProcessRecordingOptions
            {
                WorkerExecutablePath = _cmdPath,
                WorkerArguments = ["/d", "/c", "exit /b 42"]
            });

            await client.StartAsync(CreateValidRequest(Path.Combine(_tempDir, $"dispose_race_{round}.mp4")));
            int? workerPid = client.WorkerProcessId;

            Stopwatch sw = Stopwatch.StartNew();
            await client.DisposeAsync();
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"并发早退与 DisposeAsync 不应阻塞，实际耗时 {sw.ElapsedMilliseconds}ms。");
            Assert.Null(client.WorkerProcessId);
            if (workerPid.HasValue)
            {
                Assert.True(WaitUntilProcessGone(workerPid.Value, TimeSpan.FromSeconds(5)));
            }
        }
    }

    [Fact]
    public async Task StartAsync_WhenCancellationTokenCancelled_ThrowsOperationCanceledAndCleansUpWorker()
    {
        string scriptPath = WriteMockScript("""
            Start-Sleep -Seconds 60
            """);

        await using OutOfProcessRecordingClient client = CreateClientForScript(scriptPath);
        using CancellationTokenSource cts = new();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.StartAsync(CreateValidRequest(Path.Combine(_tempDir, "cancelled_start.mp4")), cts.Token));

        Assert.Null(client.WorkerProcessId);
    }

    private OutOfProcessRecordingClient CreateClientForScript(string scriptPath)
    {
        return new OutOfProcessRecordingClient(new OutOfProcessRecordingOptions
        {
            WorkerExecutablePath = _shellPath,
            WorkerArguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath]
        });
    }

    private string WriteMockScript(string scriptContent)
    {
        string path = Path.Combine(_tempDir, $"mock_worker_{Guid.NewGuid():N}.ps1");
        File.WriteAllText(path, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private RecordingStartRequest CreateValidRequest(string outputPath)
    {
        return new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 320, 180),
            Fps = 30,
            OutputFilePath = outputPath,
            TempDirectory = _tempDir
        };
    }

    private static bool WaitUntilProcessGone(int pid, TimeSpan timeout)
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

            Thread.Sleep(50);
        }

        return false;
    }
}
