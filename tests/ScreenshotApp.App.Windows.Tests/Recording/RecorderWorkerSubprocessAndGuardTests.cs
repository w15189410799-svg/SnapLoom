using System.IO;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecorderWorkerSubprocessAndGuardTests : IDisposable
{
    private readonly string _tempDir;

    public RecorderWorkerSubprocessAndGuardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_WorkerSubprocTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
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
    public void Program_IsRecorderWorkerInvocation_DetectsFlagCorrectly()
    {
        Assert.False(Program.IsRecorderWorkerInvocation(null));
        Assert.False(Program.IsRecorderWorkerInvocation([]));
        Assert.False(Program.IsRecorderWorkerInvocation(["--minimized", "--silent"]));
        Assert.True(Program.IsRecorderWorkerInvocation(["--recorder-worker"]));
        Assert.True(Program.IsRecorderWorkerInvocation(["--foo", "--RECORDER-WORKER"]));
    }

    [Fact]
    public async Task MediaFeaturePackMissing_MapsToStructuredErrorCode_WithoutCreatingFrameSourceOrEncoder()
    {
        bool frameSourceCreated = false;
        bool encoderCreated = false;

        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(
                IsMp4Available: false,
                HasHardwareH264Encoder: false,
                HasSoftwareH264Encoder: false,
                MissingMediaFeaturePack: true,
                DiagnosticSummary: "未检测到 Windows Media Feature Pack"),
            CreateFrameSource = (_, _) =>
            {
                frameSourceCreated = true;
                return new FakeRecordingFrameSource(64, 48);
            },
            CreateMp4Encoder = (path, _, _, _, _) =>
            {
                encoderCreated = true;
                return new StubMp4Nv12Encoder(path);
            }
        };

        string outputPath = Path.Combine(_tempDir, "missing_mfp.mp4");
        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 30,
            OutputFilePath = outputPath,
            TempDirectory = _tempDir
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.False(frameSourceCreated);
        Assert.False(encoderCreated);
        Assert.False(File.Exists(outputPath));

        RecordingWorkerEvent err = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Error);
        Assert.Equal(RecordingErrorCode.MediaFeaturePackMissing, err.ErrorCode);
        Assert.Contains("Media Feature Pack", err.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RealAppExecutable_RecorderWorkerMode_BypassesWpf_AndValidatesRequestOverStdio()
    {
        string appExePath = Path.Combine(AppContext.BaseDirectory, "ScreenshotApp.App.Windows.exe");
        Assert.True(File.Exists(appExePath), $"测试输出目录应包含主程序可执行文件：{appExePath}");

        await using OutOfProcessRecordingClient client = new(new OutOfProcessRecordingOptions
        {
            WorkerExecutablePath = appExePath,
            WorkerArguments = [Program.RecorderWorkerArgument],
            GracefulExitTimeout = TimeSpan.FromSeconds(5)
        });

        TaskCompletionSource<RecordingWorkerEvent> errorTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Error += e => errorTcs.TrySetResult(e);

        // 传入非法尺寸区域，验证真实子进程不碰 WPF/Mutex 即刻通过 NDJSON 回报 InvalidRequest 并干净退出
        await client.StartAsync(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 0, 0),
            Fps = 30,
            OutputFilePath = Path.Combine(_tempDir, "invalid.mp4"),
            TempDirectory = _tempDir
        });

        RecordingWorkerEvent errorEvent = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RecordingEventKind.Error, errorEvent.Kind);
        Assert.Equal(RecordingErrorCode.InvalidRequest, errorEvent.ErrorCode);

        RecordingWorkerEvent terminal = await client.CompletionTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(RecordingErrorCode.InvalidRequest, terminal.ErrorCode);
    }
}
