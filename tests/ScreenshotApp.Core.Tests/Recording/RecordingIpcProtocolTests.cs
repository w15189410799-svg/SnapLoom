using ScreenshotApp.Platform.Abstractions.Recording;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording;

public sealed class RecordingIpcProtocolTests
{
    [Theory]
    [InlineData(-1920, 100, 1921, 1081, -1920, 100, 1920, 1080)]
    [InlineData(0, 0, 1280, 720, 0, 0, 1280, 720)]
    [InlineData(10, 20, 3, 1, 10, 20, 2, 2)]
    [InlineData(5, 5, 0, -4, 5, 5, 2, 2)]
    public void RecordingRegion_AlignEvenForVideo_DownAlignsOddDimensionsWithMinimumTwo(
        int left, int top, int width, int height,
        int expectedLeft, int expectedTop, int expectedWidth, int expectedHeight)
    {
        RecordingRegion region = new(left, top, width, height);

        RecordingRegion instanceAligned = region.AlignEvenForVideo();
        RecordingRegion staticAligned = RecordingRegion.AlignEvenForVideo(region);

        RecordingRegion expected = new(expectedLeft, expectedTop, expectedWidth, expectedHeight);
        Assert.Equal(expected, instanceAligned);
        Assert.Equal(expected, staticAligned);
    }

    [Fact]
    public void IpcProtocol_AllCommands_RoundTripAsSingleLineNdjson()
    {
        RecordingWorkerCommand[] commands =
        [
            RecordingWorkerCommand.CreateStart(new RecordingStartRequest
            {
                Format = RecordingFormat.Mp4,
                Region = new RecordingRegion(-1280, 40, 1280, 720),
                Fps = 60,
                Mp4Quality = 78,
                CaptureCursor = true,
                OutputFilePath = @"C:\Users\Demo\Videos\SnapLoom\rec.mp4",
                TempDirectory = @"C:\Temp\SnapLoom",
                MaxDurationSeconds = 300,
                SourceWindowTitle = "Visual Studio Code — 中文窗口"
            }),
            RecordingWorkerCommand.CreateStop(),
            RecordingWorkerCommand.CreateCancel()
        ];

        foreach (RecordingWorkerCommand original in commands)
        {
            string line = RecordingIpcJsonProtocol.SerializeCommand(original);
            Assert.DoesNotContain('\n', line);
            Assert.DoesNotContain('\r', line);

            bool ok = RecordingIpcJsonProtocol.TryDeserializeCommand(line, out RecordingWorkerCommand? parsed, out string? error);
            Assert.True(ok, error);
            Assert.Equal(original, parsed);
        }
    }

    [Fact]
    public void IpcProtocol_AllEvents_RoundTripAsSingleLineNdjson()
    {
        RecordingWorkerEvent[] events =
        [
            RecordingWorkerEvent.CreateReady(usedHardwareEncoder: true),
            RecordingWorkerEvent.CreateProgress(elapsedMs: 12345, capturedFrames: 370, droppedFrames: 2, approximateBytes: 4_567_890),
            RecordingWorkerEvent.CreateEncodingProgress(64),
            RecordingWorkerEvent.CreateCompleted(
                outputFilePath: @"C:\Videos\SnapLoom\clip.gif",
                elapsedMs: 15000,
                capturedFrames: 180,
                droppedFrames: 0,
                approximateBytes: 1_234_567,
                usedHardwareEncoder: false),
            RecordingWorkerEvent.CreateCancelled(elapsedMs: 4200, capturedFrames: 126),
            RecordingWorkerEvent.CreateError(RecordingErrorCode.MediaFeaturePackMissing, "未检测到 Media Foundation H.264 编码组件，可切换 GIF 录制。")
        ];

        foreach (RecordingWorkerEvent original in events)
        {
            string line = RecordingIpcJsonProtocol.SerializeEvent(original);
            Assert.DoesNotContain('\n', line);
            Assert.DoesNotContain('\r', line);

            bool ok = RecordingIpcJsonProtocol.TryDeserializeEvent(line + "\r\n", out RecordingWorkerEvent? parsed, out string? error);
            Assert.True(ok, error);
            Assert.Equal(original, parsed);
        }
    }

    [Fact]
    public void IpcProtocol_OversizedLine_RejectedSafelyWithoutThrowingOnDeserialize()
    {
        string oversizedAscii = "{\"kind\":\"error\",\"error_message\":\"" + new string('A', RecordingIpcJsonProtocol.MaxLineLengthChars + 16) + "\"}";
        Assert.False(RecordingIpcJsonProtocol.TryDeserializeEvent(oversizedAscii, out RecordingWorkerEvent? ev, out string? err));
        Assert.Null(ev);
        Assert.False(string.IsNullOrWhiteSpace(err));

        // UTF-8 3 字节中文字符：字符数 < 64K，但字节数 > 64 KB
        string oversizedUtf8 = "{\"kind\":\"error\",\"error_message\":\"" + new string('汉', 25_000) + "\"}";
        Assert.False(RecordingIpcJsonProtocol.TryDeserializeEvent(oversizedUtf8, out ev, out err));
        Assert.Null(ev);
        Assert.False(string.IsNullOrWhiteSpace(err));

        RecordingWorkerEvent tooLargeEvent = RecordingWorkerEvent.CreateError(
            RecordingErrorCode.Unknown,
            new string('B', RecordingIpcJsonProtocol.MaxLineLengthChars + 10));
        Assert.Throws<InvalidDataException>(() => RecordingIpcJsonProtocol.SerializeEvent(tooLargeEvent));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{invalid json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"kind\":\"start\"}")]
    [InlineData("{\"kind\":999}")]
    [InlineData("{\"kind\":\"stop\"}\n{\"kind\":\"cancel\"}")]
    public void IpcProtocol_MalformedCommandJson_ReturnsFalseWithoutThrowing(string? badLine)
    {
        bool ok = RecordingIpcJsonProtocol.TryDeserializeCommand(badLine, out RecordingWorkerCommand? command, out string? error);

        Assert.False(ok);
        Assert.Null(command);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{broken")]
    [InlineData("{}")]
    [InlineData("{\"kind\":\"unknown_event\"}")]
    [InlineData("{\"kind\":777}")]
    [InlineData("{\"kind\":\"error\",\"error_code\":999}")]
    public void IpcProtocol_MalformedEventJson_ReturnsFalseWithoutThrowing(string? badLine)
    {
        bool ok = RecordingIpcJsonProtocol.TryDeserializeEvent(badLine, out RecordingWorkerEvent? workerEvent, out string? error);

        Assert.False(ok);
        Assert.Null(workerEvent);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public async Task IpcProtocol_ReadBoundedLineAsync_EnforcesLimitAndReadsSubsequentLine()
    {
        string streamContent = new string('X', 120) + "\n{\"kind\":\"ready\"}\n";
        using StringReader reader = new(streamContent);

        BoundedLineReadResult first = await RecordingIpcJsonProtocol.ReadBoundedLineAsync(reader, maxChars: 64);
        Assert.False(first.ReachedEof);
        Assert.True(first.ExceededLimit);
        Assert.Null(first.Line);

        BoundedLineReadResult second = await RecordingIpcJsonProtocol.ReadBoundedLineAsync(reader, maxChars: 64);
        Assert.False(second.ReachedEof);
        Assert.False(second.ExceededLimit);
        Assert.True(RecordingIpcJsonProtocol.TryDeserializeEvent(second.Line, out RecordingWorkerEvent? parsed, out _));
        Assert.Equal(RecordingEventKind.Ready, parsed.Kind);

        BoundedLineReadResult eof = await RecordingIpcJsonProtocol.ReadBoundedLineAsync(reader, maxChars: 64);
        Assert.True(eof.ReachedEof);
    }

    [Fact]
    public void IpcProtocol_AudioExtensionsAndLegacyPayloadCompatibility_RoundTripCorrectly()
    {
        Assert.False(RecordingFormat.Mp4.IsAudioOnly());
        Assert.False(RecordingFormat.Gif.IsAudioOnly());
        Assert.True(RecordingFormat.M4a.IsAudioOnly());
        Assert.True(RecordingFormat.Wav.IsAudioOnly());

        RecordingWorkerCommand m4aStart = RecordingWorkerCommand.CreateStart(new RecordingStartRequest
        {
            Format = RecordingFormat.M4a,
            Region = default,
            Fps = 0,
            CaptureSystemAudio = true,
            AudioBitrateBytesPerSecond = AudioEncodingSpec.HighAacBitrateBytesPerSecond,
            OutputFilePath = @"C:\Audio\clip.m4a",
            TempDirectory = @"C:\Temp",
            MaxDurationSeconds = 1800
        });

        string cmdJson = RecordingIpcJsonProtocol.SerializeCommand(m4aStart);
        Assert.True(RecordingIpcJsonProtocol.TryDeserializeCommand(cmdJson, out RecordingWorkerCommand? parsedCmd, out string? cmdErr), cmdErr);
        Assert.Equal(m4aStart, parsedCmd);

        // 旧版 JSON 缺少 capture_system_audio 与 audio_bitrate_bytes_per_second 时必须向后兼容
        const string legacyStartJson =
            """{"kind":"start","start":{"format":"mp4","region":{"left":0,"top":0,"width":640,"height":360},"fps":30,"mp4_quality":78,"capture_cursor":true,"output_file_path":"C:\\a.mp4","temp_directory":"C:\\tmp","max_duration_seconds":300}}""";
        Assert.True(RecordingIpcJsonProtocol.TryDeserializeCommand(legacyStartJson, out RecordingWorkerCommand? legacyCmd, out string? legacyErr), legacyErr);
        Assert.NotNull(legacyCmd?.Start);
        Assert.False(legacyCmd!.Start!.CaptureSystemAudio);
        Assert.Equal(AudioEncodingSpec.DefaultAacBitrateBytesPerSecond, legacyCmd.Start.AudioBitrateBytesPerSecond);

        RecordingWorkerEvent[] audioEvents =
        [
            RecordingWorkerEvent.CreateReady(usedHardwareEncoder: true, hasAudioTrack: true, audioNotice: "系统内录就绪"),
            RecordingWorkerEvent.CreateAudioLevel(elapsedMs: 250, rms: 0.35f, peak: 0.82f, audioNotice: "设备已重连"),
            RecordingWorkerEvent.CreateAudioLevel(elapsedMs: 300, rms: float.NaN, peak: float.PositiveInfinity),
            RecordingWorkerEvent.CreateCompleted(@"C:\Audio\clip.wav", 5000, 240_000, 0, 960_044, usedHardwareEncoder: false, hasAudioTrack: true, audioNotice: "完成"),
            RecordingWorkerEvent.CreateError(RecordingErrorCode.AudioDeviceUnavailable, "无可用默认音频播放设备")
        ];

        Assert.Equal(0f, audioEvents[2].AudioRms);
        Assert.Equal(0f, audioEvents[2].AudioPeak);

        foreach (RecordingWorkerEvent evt in audioEvents)
        {
            string line = RecordingIpcJsonProtocol.SerializeEvent(evt);
            Assert.True(RecordingIpcJsonProtocol.TryDeserializeEvent(line, out RecordingWorkerEvent? parsedEvt, out string? err), err);
            Assert.Equal(evt, parsedEvt);
        }

        // 旧版事件 JSON 缺少新音频字段时向后兼容
        const string legacyReadyJson = """{"kind":"ready","used_hardware_encoder":true}""";
        Assert.True(RecordingIpcJsonProtocol.TryDeserializeEvent(legacyReadyJson, out RecordingWorkerEvent? legacyReady, out string? lrErr), lrErr);
        Assert.NotNull(legacyReady);
        Assert.False(legacyReady!.HasAudioTrack);
        Assert.Null(legacyReady.AudioNotice);
        Assert.Equal(0f, legacyReady.AudioRms);
        Assert.Equal(0f, legacyReady.AudioPeak);
    }
}
