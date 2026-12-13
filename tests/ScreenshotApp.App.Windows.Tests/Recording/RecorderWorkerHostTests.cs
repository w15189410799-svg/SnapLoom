using System.Buffers.Binary;
using System.IO;
using System.Text;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Recording;
using SkiaSharp;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecorderWorkerHostTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _gifTempDir;

    public RecorderWorkerHostTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_WorkerHostTest_{Guid.NewGuid():N}");
        _gifTempDir = Path.Combine(_tempDir, "tmp");
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(_gifTempDir);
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
    public async Task Mp4FullPipeline_ConvertsBt709Nv12_RelocatesFastStart_AndReusesStaticFrames()
    {
        string outputPath = Path.Combine(_tempDir, "stub_faststart.mp4");
        FakeRecordingFrameSource fakeSource = new(width: 64, height: 48, maxDynamicFrames: 2);
        StubMp4Nv12Encoder? stubEncoder = null;

        long virtualNowMs = 0;
        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();

        output.OnEvent = evt =>
        {
            if (evt.Kind == RecordingEventKind.Progress && evt.CapturedFrames >= 5)
            {
                input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
            }
        };

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(true, false, true, false, "ok"),
            CreateFrameSource = (_, _) => fakeSource,
            CreateMp4Encoder = (path, _, _, _, _) => stubEncoder = new StubMp4Nv12Encoder(path, usedHardware: true),
            GetMonotonicMilliseconds = () => Volatile.Read(ref virtualNowMs),
            DelayAsync = (delay, _) =>
            {
                Interlocked.Add(ref virtualNowMs, Math.Max(1L, (long)delay.TotalMilliseconds));
                return Task.CompletedTask;
            },
            ProgressReportInterval = TimeSpan.FromMilliseconds(50)
        };

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 20,
            Mp4Quality = 78,
            OutputFilePath = outputPath,
            TempDirectory = _gifTempDir,
            MaxDurationSeconds = 30
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.True(fakeSource.Started);
        Assert.True(fakeSource.Disposed);
        Assert.NotNull(stubEncoder);
        Assert.True(stubEncoder!.Finalized);
        Assert.True(stubEncoder.Disposed);
        Assert.True(stubEncoder.WrittenFrames.Count >= 5, "CFR 应支持桌面静止后复用上一帧继续写入。");
        Assert.All(stubEncoder.WrittenFrames, frame => Assert.Equal((64 * 48 * 3) / 2, frame.ByteLength));

        // 校验 Ready → Progress → Completed 完整顺序
        Assert.Equal(RecordingEventKind.Ready, output.Events[0].Kind);
        Assert.True(output.Events[0].UsedHardwareEncoder);
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Progress);
        RecordingWorkerEvent completed = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.Equal(outputPath, completed.OutputFilePath);

        // 校验 Mp4FastStartRelocator 已把 moov 移至 mdat 前方
        List<string> boxes = ReadTopLevelBoxes(outputPath);
        int moovIndex = boxes.IndexOf("moov");
        int mdatIndex = boxes.IndexOf("mdat");
        Assert.True(moovIndex >= 0 && mdatIndex >= 0 && moovIndex < mdatIndex);
    }

    [Fact]
    public async Task Mp4FullPipeline_WithRealMfEncoder_ProducesFastStartMp4_AndZeroResourceLeak()
    {
        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();
        if (!probe.IsMp4Available)
        {
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        string outputPath = Path.Combine(_tempDir, "real_worker.mp4");
        FakeRecordingFrameSource fakeSource = new(width: 160, height: 120);
        long virtualNowMs = 0;

        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();
        output.OnEvent = evt =>
        {
            if (evt.Kind == RecordingEventKind.Progress && evt.CapturedFrames >= 6)
            {
                input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
            }
        };

        RecorderWorkerDependencies deps = new()
        {
            CreateFrameSource = (_, _) => fakeSource,
            CreateMp4Encoder = (path, w, h, fps, q) => new MfH264Mp4Encoder(path, w, h, fps, q, allowHardware: false),
            GetMonotonicMilliseconds = () => Volatile.Read(ref virtualNowMs),
            DelayAsync = (delay, _) =>
            {
                Interlocked.Add(ref virtualNowMs, Math.Max(1L, (long)delay.TotalMilliseconds));
                return Task.CompletedTask;
            },
            ProgressReportInterval = TimeSpan.FromMilliseconds(50)
        };

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 160, 120),
            Fps = 20,
            OutputFilePath = outputPath,
            TempDirectory = _gifTempDir,
            MaxDurationSeconds = 10
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);

        RecordingWorkerEvent completed = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.True(completed.ApproximateBytes > 256);

        List<string> boxes = ReadTopLevelBoxes(outputPath);
        Assert.Contains("ftyp", boxes);
        Assert.True(boxes.IndexOf("moov") >= 0 && boxes.IndexOf("moov") < boxes.IndexOf("mdat"));
    }

    [Fact]
    public async Task GifFullPipeline_ProducesSkiaDecodableGif_EmitsEncodingProgress_AndLeavesZeroTempFiles()
    {
        string outputPath = Path.Combine(_tempDir, "demo.gif");
        FakeRecordingFrameSource fakeSource = new(width: 80, height: 60);
        long virtualNowMs = 0;

        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();
        output.OnEvent = evt =>
        {
            if (evt.Kind == RecordingEventKind.Progress && evt.CapturedFrames >= 6)
            {
                input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
            }
        };

        RecorderWorkerDependencies deps = new()
        {
            CreateFrameSource = (_, _) => fakeSource,
            GetMonotonicMilliseconds = () => Volatile.Read(ref virtualNowMs),
            DelayAsync = (delay, _) =>
            {
                Interlocked.Add(ref virtualNowMs, Math.Max(1L, (long)delay.TotalMilliseconds));
                return Task.CompletedTask;
            },
            ProgressReportInterval = TimeSpan.FromMilliseconds(50)
        };

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Gif,
            Region = new RecordingRegion(0, 0, 80, 60),
            Fps = 12,
            OutputFilePath = outputPath,
            TempDirectory = _gifTempDir,
            MaxDurationSeconds = 30
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);

        List<RecordingWorkerEvent> encodingEvents = output.Events
            .Where(e => e.Kind == RecordingEventKind.EncodingProgress)
            .ToList();
        Assert.NotEmpty(encodingEvents);
        Assert.Equal(100, encodingEvents[^1].EncodingPercent);

        RecordingWorkerEvent completed = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.Equal(outputPath, completed.OutputFilePath);
        Assert.True(File.Exists(outputPath));

        // 零临时文件残留验证
        Assert.Empty(Directory.GetFiles(_gifTempDir));
        Assert.DoesNotContain(Directory.GetFiles(_tempDir), f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

        // SkiaSharp SKCodec 零错解码校验
        using SKCodec? codec = SKCodec.Create(outputPath);
        Assert.NotNull(codec);
        Assert.Equal(SKEncodedImageFormat.Gif, codec!.EncodedFormat);
        Assert.Equal(80, codec.Info.Width);
        Assert.Equal(60, codec.Info.Height);
        Assert.True(codec.FrameCount >= 2);

        using SKBitmap decoded = new(codec.Info.Width, codec.Info.Height);
        SKCodecResult result = codec.GetPixels(decoded.Info, decoded.GetPixels());
        Assert.Equal(SKCodecResult.Success, result);
    }

    [Fact]
    public async Task CancelCommand_DeletesPartialOutputAndTempFiles_AndEmitsCancelled()
    {
        string outputPath = Path.Combine(_tempDir, "cancelled.mp4");
        FakeRecordingFrameSource fakeSource = new(width: 64, height: 48);
        long virtualNowMs = 0;
        bool cancelSent = false;

        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();
        output.OnEvent = evt =>
        {
            if (evt.Kind == RecordingEventKind.Progress && !cancelSent)
            {
                cancelSent = true;
                input.EnqueueCommand(RecordingWorkerCommand.CreateCancel());
            }
        };

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(true, false, true, false, "ok"),
            CreateFrameSource = (_, _) => fakeSource,
            CreateMp4Encoder = (path, _, _, _, _) => new StubMp4Nv12Encoder(path),
            GetMonotonicMilliseconds = () => Volatile.Read(ref virtualNowMs),
            DelayAsync = (delay, token) =>
            {
                Interlocked.Add(ref virtualNowMs, Math.Max(1L, (long)delay.TotalMilliseconds));
                return Task.Delay(1, token);
            },
            ProgressReportInterval = TimeSpan.FromMilliseconds(50)
        };

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 20,
            OutputFilePath = outputPath,
            TempDirectory = _gifTempDir,
            MaxDurationSeconds = 60
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Cancelled);
        Assert.DoesNotContain(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.False(File.Exists(outputPath), "取消后半成品输出文件必须被彻底删除。");
        Assert.Empty(Directory.GetFiles(_gifTempDir));
    }

    [Fact]
    public async Task MaxDurationSeconds_AutoStopsRecording_AndCompletesCleanly()
    {
        string outputPath = Path.Combine(_tempDir, "max_duration.gif");
        FakeRecordingFrameSource fakeSource = new(width: 48, height: 32);
        long virtualNowMs = 0;

        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();

        RecorderWorkerDependencies deps = new()
        {
            CreateFrameSource = (_, _) => fakeSource,
            GetMonotonicMilliseconds = () => Volatile.Read(ref virtualNowMs),
            DelayAsync = (delay, _) =>
            {
                Interlocked.Add(ref virtualNowMs, Math.Max(1L, (long)delay.TotalMilliseconds));
                return Task.CompletedTask;
            },
            ProgressReportInterval = TimeSpan.FromMilliseconds(500)
        };

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Gif,
            Region = new RecordingRegion(0, 0, 48, 32),
            Fps = 10,
            OutputFilePath = outputPath,
            TempDirectory = _gifTempDir,
            MaxDurationSeconds = 2
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);

        RecordingWorkerEvent completed = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.InRange(completed.CapturedFrames, 19, 22);
        Assert.True(File.Exists(outputPath));
        Assert.Empty(Directory.GetFiles(_gifTempDir));
    }

    private static List<string> ReadTopLevelBoxes(string filePath)
    {
        List<string> boxes = [];
        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];

        while (fs.Position + 8 <= fs.Length)
        {
            fs.ReadExactly(header);
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            boxes.Add(Encoding.ASCII.GetString(header[4..8]));

            long boxSize = size32;
            long headerSize = 8;
            if (size32 == 1)
            {
                fs.ReadExactly(extSize);
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(extSize);
                headerSize = 16;
            }
            else if (size32 == 0)
            {
                break;
            }

            if (boxSize < headerSize)
            {
                break;
            }

            fs.Position += boxSize - headerSize;
        }

        return boxes;
    }
}
