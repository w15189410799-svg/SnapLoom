using System.Buffers.Binary;
using System.IO;
using System.Text;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Core.Recording.Audio;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecorderWorkerHostAudioOnlyTests : IDisposable
{
    private readonly string _tempDir;

    public RecorderWorkerHostAudioOnlyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_AudioOnlyTest_{Guid.NewGuid():N}");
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
    public async Task AudioOnlyM4a_NeverTouchesWgc_Emits20HzAudioLevelsAndRelocatesFastStart()
    {
        int frameSourceCalls = 0;
        FakeSystemAudioCaptureSource audioSource = new(AudioPcmFormat.StandardStereoPcm16);
        audioSource.Enqueue(FakeAudioPacket.Data(FakeSystemAudioCaptureSource.CreateStereoPcm16ToneBytes(960, 16_000), 960));
        audioSource.Enqueue(FakeAudioPacket.Data(FakeSystemAudioCaptureSource.CreateStereoPcm16ToneBytes(960, 16_000), 960));

        StubM4aAudioEncoder? m4aEncoder = null;
        long nowHns = 0;
        bool stopSent = false;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalM4a = Path.Combine(_tempDir, "capture.m4a");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.M4a,
            Region = default, // 允许 0×0 空区域
            Fps = 0,          // 跳过视频帧率校验
            CaptureSystemAudio = true,
            AudioBitrateBytesPerSecond = 21_000, // 自动规范化至 20_000
            OutputFilePath = finalM4a,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 60
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(false, false, false, false, "aac-only", IsAacAvailable: true),
            CreateFrameSource = (_, _) =>
            {
                frameSourceCalls++;
                throw new InvalidOperationException("纯内录管线严禁触碰 WGC 帧源！");
            },
            CreateAudioCaptureSource = () => audioSource,
            CreateM4aEncoder = (path, bitrate) =>
            {
                m4aEncoder = new StubM4aAudioEncoder(path, bitrate);
                return m4aEncoder;
            },
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                long t = Interlocked.Add(ref nowHns, 250_000L); // 25ms/step
                if (!stopSent && t >= 2_000_000L) // 200ms
                {
                    stopSent = true;
                    input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
                }

                await Task.Yield();
            },
            AudioLevelReportInterval = TimeSpan.FromMilliseconds(50),
            AudioPollInterval = TimeSpan.FromMilliseconds(10)
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.Equal(0, frameSourceCalls);
        Assert.Equal(1, audioSource.StartAndDrainPreRollCalls);
        Assert.True(audioSource.Disposed);
        Assert.NotNull(m4aEncoder);
        Assert.Equal(AudioEncodingSpec.MediumHighAacBitrateBytesPerSecond, m4aEncoder!.BitrateBytesPerSecond);
        Assert.True(m4aEncoder.Finalized);
        Assert.True(m4aEncoder.Disposed);
        Assert.NotEmpty(m4aEncoder.WrittenPackets);

        List<RecordingWorkerEvent> levelEvents = output.Events.Where(e => e.Kind == RecordingEventKind.AudioLevel).ToList();
        Assert.True(levelEvents.Count >= 3, $"Expected >= 3 AudioLevel events over 200ms @ 20Hz, got {levelEvents.Count}.");
        Assert.Contains(levelEvents, e => e.AudioRms > 0.1f && e.AudioPeak > 0.2f);

        Assert.True(File.Exists(finalM4a));
        Assert.Equal(["ftyp", "moov", "mdat"], StubM4aAudioEncoder.ReadTopLevelBoxTypes(finalM4a));
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Ready && e.HasAudioTrack);
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Completed && e.HasAudioTrack && e.OutputFilePath == finalM4a);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp.m4a"));
    }

    [Theory]
    [InlineData(true, false, false, RecordingErrorCode.MediaFeaturePackMissing)]
    [InlineData(false, false, false, RecordingErrorCode.EncoderInitFailed)]
    [InlineData(false, true, true, RecordingErrorCode.AudioDeviceUnavailable)]
    public async Task AudioOnlyM4a_MissingDependenciesOrNoDevice_ReturnsStructuredErrorCode(
        bool missingMfp,
        bool isAacAvailable,
        bool throwNoAudioDevice,
        RecordingErrorCode expectedCode)
    {
        int frameSourceCalls = 0;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalM4a = Path.Combine(_tempDir, $"err_{expectedCode}.m4a");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.M4a,
            OutputFilePath = finalM4a,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 60
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = () => new MediaFoundationProbeResult(false, false, false, missingMfp, "probe-msg", IsAacAvailable: isAacAvailable),
            CreateFrameSource = (_, _) => { frameSourceCalls++; throw new InvalidOperationException(); },
            CreateAudioCaptureSource = () => throwNoAudioDevice
                ? throw new RecordingOperationException(RecordingErrorCode.AudioDeviceUnavailable, "未检测到默认音频播放设备")
                : new FakeSystemAudioCaptureSource()
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.Equal(0, frameSourceCalls);
        Assert.False(File.Exists(finalM4a));

        RecordingWorkerEvent err = Assert.Single(output.Events, e => e.Kind == RecordingEventKind.Error);
        Assert.Equal(expectedCode, err.ErrorCode);
    }

    [Fact]
    public async Task AudioOnlyWav_SkipsMediaFoundationProbeAndWgc_WritesValidRiffWaveFileOnAutoMaxDuration()
    {
        int probeCalls = 0;
        int frameSourceCalls = 0;
        FakeSystemAudioCaptureSource audioSource = new(new AudioPcmFormat(44_100, 1, 32, IsIeeeFloat: true));
        audioSource.Enqueue(FakeAudioPacket.Data(FakeSystemAudioCaptureSource.CreateMonoFloat32ToneBytes(441, 0.5f), 441));
        audioSource.Enqueue(FakeAudioPacket.Silent(441));

        long nowHns = 0;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalWav = Path.Combine(_tempDir, "lossless.wav");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Wav,
            Region = default,
            Fps = 0,
            OutputFilePath = finalWav,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 1 // 到达 1 秒自动停止
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = () =>
            {
                probeCalls++;
                throw new InvalidOperationException("WAV 管线严禁调用 ProbeMediaFoundation！");
            },
            CreateFrameSource = (_, _) =>
            {
                frameSourceCalls++;
                throw new InvalidOperationException("WAV 管线严禁触碰 WGC！");
            },
            CreateAudioCaptureSource = () => audioSource,
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Add(ref nowHns, 2_000_000L); // 200ms/step -> 5 steps reach 1s
                await Task.Yield();
            },
            AudioLevelReportInterval = TimeSpan.FromMilliseconds(50),
            AudioPollInterval = TimeSpan.FromMilliseconds(10)
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.Equal(0, probeCalls);
        Assert.Equal(0, frameSourceCalls);
        Assert.True(audioSource.Disposed);
        Assert.True(File.Exists(finalWav));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp.wav"));

        byte[] wavBytes = File.ReadAllBytes(finalWav);
        Assert.True(wavBytes.Length > WavStreamWriter.HeaderSizeBytes);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wavBytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wavBytes, 8, 4));
        Assert.Equal("data", Encoding.ASCII.GetString(wavBytes, 36, 4));

        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.AsSpan(4, 4));
        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.AsSpan(40, 4));
        Assert.Equal((uint)(wavBytes.Length - 8), riffSize);
        Assert.Equal((uint)(wavBytes.Length - WavStreamWriter.HeaderSizeBytes), dataSize);
        Assert.Equal((uint)(AudioEncodingSpec.StandardSampleRate * AudioEncodingSpec.StandardBytesPerFrame), dataSize);

        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Completed && e.HasAudioTrack && e.OutputFilePath == finalWav);
    }

    [Fact]
    public async Task AudioOnlyWav_Cancel_DeletesTempFileAndDisposesAudioSource()
    {
        FakeSystemAudioCaptureSource audioSource = new();
        long nowHns = 0;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalWav = Path.Combine(_tempDir, "cancel.wav");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.Wav,
            OutputFilePath = finalWav,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 60
        }));

        RecorderWorkerDependencies deps = new()
        {
            CreateAudioCaptureSource = () => audioSource,
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (Interlocked.Add(ref nowHns, 200_000L) >= 400_000L)
                {
                    input.EnqueueCommand(RecordingWorkerCommand.CreateCancel());
                }

                await Task.Yield();
            }
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.True(audioSource.Disposed);
        Assert.False(File.Exists(finalWav));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp.wav"));
        Assert.Contains(output.Events, e => e.Kind == RecordingEventKind.Cancelled);
    }

    [Fact]
    public async Task AudioOnlyM4a_JitterWakeup50msWithFiveBackloggedPackets_InsertsZeroSilenceAndHasZeroClockDrift()
    {
        FakeSystemAudioCaptureSource audioSource = new(AudioPcmFormat.StandardStereoPcm16);
        byte[] tone10ms = FakeSystemAudioCaptureSource.CreateStereoPcm16ToneBytes(480, 16_000);
        for (int i = 0; i < 5; i++)
        {
            audioSource.Enqueue(FakeAudioPacket.Data(tone10ms, 480));
        }

        long nowHns = 0;
        // 模拟 50ms 调度抖动后首次唤醒，队列内已积压 5 个连续 10ms 有声包（合计 2400 帧）
        audioSource.OnStartAndDrainPreRoll = () => Interlocked.Exchange(ref nowHns, 500_000L);

        StubM4aAudioEncoder? m4aEncoder = null;
        bool stopSent = false;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalM4a = Path.Combine(_tempDir, "jitter_batch.m4a");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.M4a,
            OutputFilePath = finalM4a,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 60
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(false, false, false, false, "aac", IsAacAvailable: true),
            CreateFrameSource = static (_, _) => throw new InvalidOperationException("纯内录严禁触碰 WGC"),
            CreateAudioCaptureSource = () => audioSource,
            CreateM4aEncoder = (path, bitrate) =>
            {
                m4aEncoder = new StubM4aAudioEncoder(path, bitrate);
                return m4aEncoder;
            },
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (!stopSent)
                {
                    stopSent = true;
                    input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
                }

                await Task.Yield();
            },
            AudioPollInterval = TimeSpan.FromMilliseconds(10)
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.NotNull(m4aEncoder);

        // 严禁在连续有声包之间误插静音，且时间轴精确保持 50ms（0 超前漂移）
        Assert.Equal(5, m4aEncoder!.WrittenPackets.Count);
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(480 * 4, m4aEncoder.WrittenPackets[i].ByteLength);
            Assert.Equal(i * 100_000L, m4aEncoder.WrittenPackets[i].SampleTimeHns);
            Assert.Equal(100_000L, m4aEncoder.WrittenPackets[i].DurationHns);
            Assert.Contains(m4aEncoder.WrittenAudioBytes[i], b => b != 0);
        }

        long finalEndHns = m4aEncoder.WrittenPackets[^1].SampleTimeHns + m4aEncoder.WrittenPackets[^1].DurationHns;
        Assert.Equal(500_000L, finalEndHns);
    }

    [Fact]
    public async Task AudioOnlyM4a_RealSilence80msThenResumeTwoPackets_PrependsExact60msSilenceGap()
    {
        FakeSystemAudioCaptureSource audioSource = new(AudioPcmFormat.StandardStereoPcm16);
        byte[] tone10ms = FakeSystemAudioCaptureSource.CreateStereoPcm16ToneBytes(480, 14_000);

        long nowHns = 0;
        // 模拟真实静默后在 elapsed=80ms 时恢复到达 2 个 10ms（共 20ms）有声包，应在整批之前精准前补 60ms 静音
        audioSource.OnStartAndDrainPreRoll = () =>
        {
            Interlocked.Exchange(ref nowHns, 800_000L);
            audioSource.Enqueue(FakeAudioPacket.Data(tone10ms, 480));
            audioSource.Enqueue(FakeAudioPacket.Data(tone10ms, 480));
        };

        StubM4aAudioEncoder? m4aEncoder = null;
        bool stopSent = false;
        AsyncLineInputReader input = new();
        RecordingEventCaptureWriter output = new();
        string finalM4a = Path.Combine(_tempDir, "resume_gap.m4a");

        input.EnqueueCommand(RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.M4a,
            OutputFilePath = finalM4a,
            TempDirectory = _tempDir,
            MaxDurationSeconds = 60
        }));

        RecorderWorkerDependencies deps = new()
        {
            ProbeMediaFoundation = static () => new MediaFoundationProbeResult(false, false, false, false, "aac", IsAacAvailable: true),
            CreateFrameSource = static (_, _) => throw new InvalidOperationException("纯内录严禁触碰 WGC"),
            CreateAudioCaptureSource = () => audioSource,
            CreateM4aEncoder = (path, bitrate) =>
            {
                m4aEncoder = new StubM4aAudioEncoder(path, bitrate);
                return m4aEncoder;
            },
            GetMonotonicHns = () => Interlocked.Read(ref nowHns),
            DelayAsync = async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (!stopSent)
                {
                    stopSent = true;
                    input.EnqueueCommand(RecordingWorkerCommand.CreateStop());
                }

                await Task.Yield();
            },
            AudioPollInterval = TimeSpan.FromMilliseconds(10)
        };

        int exitCode = await RecorderWorkerHost.RunStdioAsync(input, output, deps);
        Assert.Equal(0, exitCode);
        Assert.NotNull(m4aEncoder);

        // 1 块精准 60ms 静音空洞（2880 帧 = 11520 字节）+ 2 块 10ms 连续有声包
        Assert.Equal(3, m4aEncoder!.WrittenPackets.Count);

        Assert.Equal(2_880 * 4, m4aEncoder.WrittenPackets[0].ByteLength);
        Assert.Equal(0L, m4aEncoder.WrittenPackets[0].SampleTimeHns);
        Assert.Equal(600_000L, m4aEncoder.WrittenPackets[0].DurationHns);
        Assert.All(m4aEncoder.WrittenAudioBytes[0], b => Assert.Equal(0, b));

        Assert.Equal(480 * 4, m4aEncoder.WrittenPackets[1].ByteLength);
        Assert.Equal(600_000L, m4aEncoder.WrittenPackets[1].SampleTimeHns);
        Assert.Equal(100_000L, m4aEncoder.WrittenPackets[1].DurationHns);
        Assert.Contains(m4aEncoder.WrittenAudioBytes[1], b => b != 0);

        Assert.Equal(480 * 4, m4aEncoder.WrittenPackets[2].ByteLength);
        Assert.Equal(700_000L, m4aEncoder.WrittenPackets[2].SampleTimeHns);
        Assert.Equal(100_000L, m4aEncoder.WrittenPackets[2].DurationHns);
        Assert.Contains(m4aEncoder.WrittenAudioBytes[2], b => b != 0);

        long finalEndHns = m4aEncoder.WrittenPackets[^1].SampleTimeHns + m4aEncoder.WrittenPackets[^1].DurationHns;
        Assert.Equal(800_000L, finalEndHns);
    }
}
