using System.IO;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecorderWorkerHostDualStreamMp4Tests : IDisposable
{
    private readonly string _tempDir;

    public RecorderWorkerHostDualStreamMp4Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_DualMp4Test_{Guid.NewGuid():N}");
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
    public async Task DualStreamMp4_StartsAudioOnlyAfterFirstWgcFrame_FillsSilenceAndAlignsTailAndFastStart()
    {
        FakeRecordingFrameSource frameSource = new(64, 48) { HasFrame = false };
        FakeSystemAudioCaptureSource audioSource = new(AudioPcmFormat.StandardStereoPcm16);
        audioSource.Enqueue(FakeAudioPacket.Data(FakeSystemAudioCaptureSource.CreateStereoPcm16ToneBytes(480), 480));
        // 后续无包，验证静音空包自动补帧与尾部时长对齐

        StubMp4Nv12Encoder? encoder = null;
        long nowHns = 0;
        int waitCallsBeforeFirstFrame = 0;
        bool sawPreRollBeforeFirstFrame = false;

        audioSource.OnStartAndDrainPreRoll = () =>
        {
            if (!frameSource.HasFrame)
            {
                sawPreRollBeforeFirstFrame = true;
            }
        };

        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalMp4 = Path.Combine(_tempDir, "dual_sync.mp4");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 30,
            Mp4Quality = 78,
            CaptureSystemAudio = true,
            AudioBitrateBytesPerSecond = 17_000, // 非离散值，验证自动规范化为 16_000
            OutputFilePath = finalMp4,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 10
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(true, true, true, false, "ok", IsAacAvailable: true),
            CreateFrameSource = (_, _) => frameSource,
            CreateAudioCaptureSource = () => audioSource,
            CreateDualStreamMp4Encoder = (path, _, _, _, _, enableAudio, bitrate) =>
            {
                encoder = new StubMp4Nv12Encoder(path, usedHardware: true)
                {
                    HasAudioStream = enableAudio,
                    AudioBitrateBytesPerSecond = bitrate
                };
                return encoder;
            },
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (delay, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (!frameSource.HasFrame)
                {
                    // 模拟 WGC 首帧延迟 30ms，期间严禁启动音频
                    Interlocked.Add(ref nowHns, 100_000L);
                    if (Interlocked.Increment(ref waitCallsBeforeFirstFrame) >= 3)
                    {
                        Assert.Equal(0, audioSource.StartAndDrainPreRollCalls);
                        frameSource.HasFrame = true;
                    }

                    await Task.Yield();
                    return;
                }

                long step = Math.Max(100_000L, Math.Min(delay.Ticks, 333_333L));
                long updated = Interlocked.Add(ref nowHns, step);
                if (updated >= 3_500_000L) // ~350ms 后发送 Stop
                {
                    input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
                }

                await Task.Yield();
            },
            AudioPollInterval = TimeSpan.FromMilliseconds(10),
            ProgressReportInterval = TimeSpan.FromMilliseconds(100)
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.False(sawPreRollBeforeFirstFrame);
        Assert.Equal(1, audioSource.StartAndDrainPreRollCalls);
        Assert.True(audioSource.Disposed);
        Assert.True(frameSource.Disposed);
        Assert.NotNull(encoder);
        Assert.True(encoder!.HasAudioStream);
        Assert.Equal(AudioEncodingSpec.DefaultAacBitrateBytesPerSecond, encoder.AudioBitrateBytesPerSecond);
        Assert.True(encoder.Finalized);
        Assert.True(encoder.Disposed);
        Assert.NotEmpty(encoder.WrittenFrames);
        Assert.NotEmpty(encoder.WrittenAudioPackets);

        // 校验尾部对齐：累计音频时长 >= 视频总时长（差值收敛在 1 采样帧误差内）
        long totalVideoDurationHns = (encoder.WrittenFrames.Count * 10_000_000L) / 30;
        long lastAudioEndHns = encoder.WrittenAudioPackets[^1].SampleTimeHns + encoder.WrittenAudioPackets[^1].DurationHns;
        Assert.True(lastAudioEndHns >= totalVideoDurationHns - 500L,
            $"Audio end ({lastAudioEndHns}) should align with video duration ({totalVideoDurationHns}).");

        // 校验时间戳单调无重叠
        for (int i = 1; i < encoder.WrittenAudioPackets.Count; i++)
        {
            long prevEnd = encoder.WrittenAudioPackets[i - 1].SampleTimeHns + encoder.WrittenAudioPackets[i - 1].DurationHns;
            Assert.Equal(prevEnd, encoder.WrittenAudioPackets[i].SampleTimeHns);
        }

        Assert.True(File.Exists(finalMp4));
        Assert.Equal(["ftyp", "moov", "mdat"], StubM4aAudioEncoder.ReadTopLevelBoxTypes(finalMp4));
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Ready && e.HasAudioTrack && e.AudioNotice is null);
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Completed && e.HasAudioTrack);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp.mp4"));
    }

    [Fact]
    public async Task DualStreamMp4_DeviceInvalidatedHotPlug_FillsSilenceReconnectsResamplesAndEmitsNotice()
    {
        FakeRecordingFrameSource frameSource = new(64, 48) { HasFrame = true };
        AudioPcmFormat initial44kMonoFloat = new(44_100, 1, 32, IsIeeeFloat: true);
        FakeSystemAudioCaptureSource audioSource = new(initial44kMonoFloat);
        audioSource.Enqueue(FakeAudioPacket.Data(FakeSystemAudioCaptureSource.CreateMonoFloat32ToneBytes(441, 0.4f), 441));
        audioSource.Enqueue(FakeAudioPacket.DeviceInvalidated());

        audioSource.OnReconnect = attempt =>
        {
            if (attempt == 1)
            {
                return (false, initial44kMonoFloat);
            }

            // 第 2 次退避重连成功并切为 48kHz 立体声 PCM16，立刻注入有声包验证恢复
            audioSource.Enqueue(FakeAudioPacket.Data(FakeSystemAudioCaptureSource.CreateStereoPcm16ToneBytes(480, 18_000), 480));
            return (true, AudioPcmFormat.StandardStereoPcm16);
        };

        StubMp4Nv12Encoder? encoder = null;
        long nowHns = 0;
        bool stopSent = false;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalMp4 = Path.Combine(_tempDir, "hotplug.mp4");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 30,
            CaptureSystemAudio = true,
            OutputFilePath = finalMp4,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 10
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(true, true, true, false, "ok", IsAacAvailable: true),
            CreateFrameSource = (_, _) => frameSource,
            CreateAudioCaptureSource = () => audioSource,
            CreateDualStreamMp4Encoder = (path, _, _, _, _, enableAudio, bitrate) =>
            {
                encoder = new StubMp4Nv12Encoder(path) { HasAudioStream = enableAudio, AudioBitrateBytesPerSecond = bitrate };
                return encoder;
            },
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                long t = Interlocked.Add(ref nowHns, 150_000L); // 15ms/step
                if (!stopSent && audioSource.ReconnectCalls >= 2 && t >= 4_000_000L)
                {
                    stopSent = true;
                    input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
                }

                await Task.Yield();
            },
            AudioReconnectBackoff = TimeSpan.FromMilliseconds(50),
            AudioPollInterval = TimeSpan.FromMilliseconds(10)
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.True(audioSource.ReconnectCalls >= 2);
        Assert.True(File.Exists(finalMp4));
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Completed && e.HasAudioTrack);
        Assert.Contains(output.Events, e => !string.IsNullOrWhiteSpace(e.AudioNotice) && e.AudioNotice!.Contains("断开", StringComparison.Ordinal));
        Assert.Contains(output.Events, e => !string.IsNullOrWhiteSpace(e.AudioNotice) && e.AudioNotice!.Contains("恢复", StringComparison.Ordinal));
        // 校验重连后确实写出了非零有声数据
        Assert.Contains(encoder!.WrittenAudioBytes, buf => buf.Any(b => b != 0));
    }

    [Theory]
    [InlineData(false, false, "AAC")]
    [InlineData(true, true, "音频输出设备")]
    public async Task DualStreamMp4_WhenAacMissingOrNoAudioDevice_GracefullyDegradesToSilentMp4WithNotice(
        bool isAacAvailable,
        bool throwOnAudioSource,
        string expectedNoticeFragment)
    {
        FakeRecordingFrameSource frameSource = new(64, 48) { HasFrame = true };
        StubMp4Nv12Encoder? encoder = null;
        long nowHns = 0;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalMp4 = Path.Combine(_tempDir, $"degrade_{isAacAvailable}_{throwOnAudioSource}.mp4");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 30,
            CaptureSystemAudio = true,
            OutputFilePath = finalMp4,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 5
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = () => new MediaFoundationProbeResult(true, true, true, false, "ok", IsAacAvailable: isAacAvailable),
            CreateFrameSource = (_, _) => frameSource,
            CreateAudioCaptureSource = () => throwOnAudioSource
                ? throw new RecordingOperationException(RecordingErrorCode.AudioDeviceUnavailable, "无默认播放设备")
                : new FakeSystemAudioCaptureSource(),
            CreateDualStreamMp4Encoder = (path, _, _, _, _, enableAudio, _) =>
            {
                encoder = new StubMp4Nv12Encoder(path) { HasAudioStream = enableAudio };
                return encoder;
            },
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (Interlocked.Add(ref nowHns, 400_000L) >= 800_000L)
                {
                    input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
                }

                return Task.CompletedTask;
            }
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.NotNull(encoder);
        Assert.False(encoder!.HasAudioStream);
        Assert.Empty(encoder.WrittenAudioPackets);
        Assert.True(File.Exists(finalMp4));

        RecordingWorkerEvent ready = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Ready);
        Assert.False(ready.HasAudioTrack);
        Assert.Contains(expectedNoticeFragment, ready.AudioNotice, StringComparison.Ordinal);

        RecordingWorkerEvent completed = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Completed);
        Assert.False(completed.HasAudioTrack);
    }

    [Fact]
    public async Task DualStreamMp4_Cancel_DisposesAudioAndVideoSourcesAndDeletesTempFiles()
    {
        FakeRecordingFrameSource frameSource = new(64, 48) { HasFrame = true };
        FakeSystemAudioCaptureSource audioSource = new();
        StubMp4Nv12Encoder? encoder = null;
        long nowHns = 0;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalMp4 = Path.Combine(_tempDir, "cancelled.mp4");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Mp4,
            Region = new RecordingRegion(0, 0, 64, 48),
            Fps = 30,
            CaptureSystemAudio = true,
            OutputFilePath = finalMp4,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 30
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(true, true, true, false, "ok", IsAacAvailable: true),
            CreateFrameSource = (_, _) => frameSource,
            CreateAudioCaptureSource = () => audioSource,
            CreateDualStreamMp4Encoder = (path, _, _, _, _, enableAudio, _) =>
            {
                encoder = new StubMp4Nv12Encoder(path) { HasAudioStream = enableAudio };
                return encoder;
            },
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (Interlocked.Add(ref nowHns, 200_000L) >= 600_000L)
                {
                    input.EnqueueCommand(RecordingWorkerCommand.CreateCancel());
                }

                await Task.Yield();
            }
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.True(audioSource.Disposed);
        Assert.True(frameSource.Disposed);
        Assert.True(encoder!.Disposed);
        Assert.False(encoder.Finalized);
        Assert.False(File.Exists(finalMp4));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp.mp4"));
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Cancelled);
    }
}
