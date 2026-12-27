using System.IO;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using SkiaSharp;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecorderWorkerHostReviewFixesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _gifTempDir;

    public RecorderWorkerHostReviewFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_WorkerFixTest_{Guid.NewGuid():N}");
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
    public async Task CancelOrFailure_NeverDeletesPreExistingOutputFile_AndCleansSessionTempFiles()
    {
        string existingMp4 = Path.Combine(_tempDir, "preexisting.mp4");
        const string mp4Sentinel = "PRE_EXISTING_MP4_USER_DATA";
        await File.WriteAllTextAsync(existingMp4, mp4Sentinel);

        // 1. MP4 取消：不得误删已存在的目标文件，且删除本会话 .tmp.mp4
        long virtualNowMs = 0;
        bool mp4CancelSent = false;
        using (AsyncLineInputReader input = new())
        using (RecordingEventCaptureWriter output = new())
        {
            output.OnEvent = evt =>
            {
                if (evt.Kind == RecordingEventKind.Progress && !mp4CancelSent)
                {
                    mp4CancelSent = true;
                    input.EnqueueCommand(RecordingWorkerCommand.CreateCancel());
                }
            };

            RecorderWorkerDependencies deps = new()
            {
                ProbeMediaFoundation = static () => new MediaFoundationProbeResult(true, false, true, false, "ok"),
                CreateFrameSource = (_, _) => new FakeRecordingFrameSource(64, 48),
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
                OutputFilePath = existingMp4,
                TempDirectory = _gifTempDir,
                MaxDurationSeconds = 30
            }));

            int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
            Assert.Equal(0, exitCode);
            Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Cancelled);
        }

        Assert.Equal(mp4Sentinel, await File.ReadAllTextAsync(existingMp4));
        Assert.DoesNotContain(Directory.GetFiles(_tempDir), f => f.Contains(".tmp", StringComparison.OrdinalIgnoreCase));

        // 2. GIF 启动失败（帧源异常）：不得误删已存在的目标文件
        string existingGif = Path.Combine(_tempDir, "preexisting.gif");
        const string gifSentinel = "PRE_EXISTING_GIF_USER_DATA";
        await File.WriteAllTextAsync(existingGif, gifSentinel);

        using (AsyncLineInputReader input = new())
        using (RecordingEventCaptureWriter output = new())
        {
            RecorderWorkerDependencies deps = new()
            {
                CreateFrameSource = (_, _) => throw new RecordingOperationException(
                    RecordingErrorCode.RegionOutOfBounds,
                    "simulated out-of-bounds")
            };

            input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
            {
                Format = RecordingFormat.Gif,
                Region = new RecordingRegion(0, 0, 64, 48),
                Fps = 12,
                OutputFilePath = existingGif,
                TempDirectory = _gifTempDir,
                MaxDurationSeconds = 10
            }));

            int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
            Assert.Equal(0, exitCode);
            Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Error && e.ErrorCode == RecordingErrorCode.RegionOutOfBounds);
        }

        Assert.Equal(gifSentinel, await File.ReadAllTextAsync(existingGif));
        Assert.Empty(Directory.GetFiles(_gifTempDir));
    }

    [Fact]
    public async Task Mp4SlowEncoding_PadsCatchUpSlots_MatchesWallClockDuration_AndReportsAccurateDroppedFrames()
    {
        string outputPath = Path.Combine(_tempDir, "slow_60fps.mp4");
        long virtualNowMs = 0;
        SlowStubMp4Nv12Encoder? slowEncoder = null;

        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(true, false, true, false, "ok"),
            CreateFrameSource = (_, _) => new FakeRecordingFrameSource(64, 48),
            CreateMp4Encoder = (path, _, _, _, _) => slowEncoder = new SlowStubMp4Nv12Encoder(
                path,
                onPrimaryWrite: () => Interlocked.Add(ref virtualNowMs, 35),
                onDuplicateWrite: () => Interlocked.Add(ref virtualNowMs, 1)),
            GetMonotonicMilliseconds = () => Volatile.Read(ref virtualNowMs),
            DelayAsync = (delay, _) =>
            {
                Interlocked.Add(ref virtualNowMs, Math.Max(1L, (long)delay.TotalMilliseconds));
                return Task.CompletedTask;
            },
            ProgressReportInterval = TimeSpan.FromMilliseconds(250)
        };

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 60,
            Mp4Quality = 78,
            OutputFilePath = outputPath,
            TempDirectory = _gifTempDir,
            MaxDurationSeconds = 1
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.NotNull(slowEncoder);

        RecordingWorkerEvent completed = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.True(File.Exists(outputPath));
        Assert.DoesNotContain(Directory.GetFiles(_tempDir), f => f.Contains(".tmp", StringComparison.OrdinalIgnoreCase));

        // 校验视频播放总时长与 1000ms 真实耗时一致（不出现 470ms 倍速快放）
        double totalEncodedMs = slowEncoder!.Inner.WrittenFrames.Sum(f => f.DurationHns) / 10_000.0;
        Assert.InRange(totalEncodedMs, 950.0, 1050.0);

        // 校验 PTS 连续无断层
        for (int i = 1; i < slowEncoder.Inner.WrittenFrames.Count; i++)
        {
            var prev = slowEncoder.Inner.WrittenFrames[i - 1];
            var curr = slowEncoder.Inner.WrittenFrames[i];
            Assert.Equal(prev.SampleTimeHns + prev.DurationHns, curr.SampleTimeHns);
        }

        // 校验 droppedFrames 反映真实补帧/丢失槽位，而非误计几乎全部写入帧
        Assert.InRange(completed.DroppedFrames, 20, 35);
        Assert.True(completed.DroppedFrames < completed.CapturedFrames);
    }

    [Fact]
    public async Task GifSlowCapture_AlignsFrameDelaysToWallClock_AndReportsAccurateDroppedFrames()
    {
        string outputPath = Path.Combine(_tempDir, "slow_12fps.gif");
        long virtualNowMs = 0;

        using AsyncLineInputReader input = new();
        using RecordingEventCaptureWriter output = new();

        RecorderWorkerDependencies deps = new()
        {
            CreateFrameSource = (_, _) => new SlowFakeFrameSource(
                width: 64,
                height: 48,
                onCopy: () => Interlocked.Add(ref virtualNowMs, 150)),
            GetMonotonicMilliseconds = () => Volatile.Read(ref virtualNowMs),
            DelayAsync = (delay, _) =>
            {
                Interlocked.Add(ref virtualNowMs, Math.Max(1L, (long)delay.TotalMilliseconds));
                return Task.CompletedTask;
            },
            ProgressReportInterval = TimeSpan.FromMilliseconds(250)
        };

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Gif,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 12,
            OutputFilePath = outputPath,
            TempDirectory = _gifTempDir,
            MaxDurationSeconds = 1
        }));

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);

        RecordingWorkerEvent completed = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.True(File.Exists(outputPath));
        Assert.Empty(Directory.GetFiles(_gifTempDir));

        using SKCodec? codec = SKCodec.Create(outputPath);
        Assert.NotNull(codec);
        int totalGifDurationMs = codec!.FrameInfo.Sum(info => info.Duration);
        Assert.InRange(totalGifDurationMs, 900, 1200);

        // 12fps × 1s = 12 槽位，单帧 150ms 约采集 7 帧、丢弃 5 槽位
        Assert.InRange(completed.DroppedFrames, 3, 7);
        Assert.InRange(completed.CapturedFrames + completed.DroppedFrames, 11, 13);
    }

    private sealed class SlowStubMp4Nv12Encoder : IMp4Nv12Encoder
    {
        private readonly Action _onPrimaryWrite;
        private readonly Action _onDuplicateWrite;
        private byte[]? _previousBytes;

        public SlowStubMp4Nv12Encoder(string outputPath, Action onPrimaryWrite, Action onDuplicateWrite)
        {
            Inner = new StubMp4Nv12Encoder(outputPath);
            _onPrimaryWrite = onPrimaryWrite;
            _onDuplicateWrite = onDuplicateWrite;
        }

        public StubMp4Nv12Encoder Inner { get; }

        public bool UsedHardwareEncoder => Inner.UsedHardwareEncoder;

        public bool HasAudioStream => Inner.HasAudioStream;

        public void WriteNv12Frame(ReadOnlySpan<byte> nv12Bytes, long sampleTimeHns, long sampleDurationHns)
        {
            bool isDuplicate = _previousBytes is not null && nv12Bytes.SequenceEqual(_previousBytes);
            if (isDuplicate)
            {
                _onDuplicateWrite();
            }
            else
            {
                _previousBytes = nv12Bytes.ToArray();
                _onPrimaryWrite();
            }

            Inner.WriteNv12Frame(nv12Bytes, sampleTimeHns, sampleDurationHns);
        }

        public void WritePcm16Audio(ReadOnlySpan<byte> pcm16Bytes, long sampleTimeHns, long sampleDurationHns) =>
            Inner.WritePcm16Audio(pcm16Bytes, sampleTimeHns, sampleDurationHns);

        public void FinalizeVideo() => Inner.FinalizeVideo();

        public void Dispose() => Inner.Dispose();
    }

    private sealed class SlowFakeFrameSource : IRecordingFrameSource
    {
        private readonly FakeRecordingFrameSource _inner;
        private readonly Action _onCopy;

        public SlowFakeFrameSource(int width, int height, Action onCopy)
        {
            _inner = new FakeRecordingFrameSource(width, height);
            _onCopy = onCopy;
        }

        public int Width => _inner.Width;

        public int Height => _inner.Height;

        public bool HasFrame => _inner.HasFrame;

        public void Start() => _inner.Start();

        public bool TryCopyLatestBgraFrame(Span<byte> destination, int destinationStride)
        {
            _onCopy();
            return _inner.TryCopyLatestBgraFrame(destination, destinationStride);
        }

        public void Dispose() => _inner.Dispose();
    }
}
