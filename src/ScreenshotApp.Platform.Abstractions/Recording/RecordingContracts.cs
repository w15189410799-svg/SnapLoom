using System.Text.Json.Serialization;

namespace ScreenshotApp.Platform.Abstractions.Recording;

/// <summary>
/// 原生动态截屏支持的输出封装格式。
/// </summary>
public enum RecordingFormat
{
    Mp4 = 0,
    Gif = 1,
    M4a = 2,
    Wav = 3
}

/// <summary>
/// <see cref="RecordingFormat"/> 分类辅助扩展方法。
/// </summary>
public static class RecordingFormatExtensions
{
    public static bool IsAudioOnly(this RecordingFormat format)
    {
        return format is RecordingFormat.M4a or RecordingFormat.Wav;
    }
}

/// <summary>
/// 录制子进程与宿主之间约定的结构化错误码。
/// </summary>
public enum RecordingErrorCode
{
    None = 0,
    InvalidRequest = 1,
    MediaFeaturePackMissing = 2,
    CaptureAccessDenied = 3,
    EncoderInitFailed = 4,
    RegionOutOfBounds = 5,
    DiskFull = 6,
    WorkerCrashed = 7,
    Unknown = 8,
    AudioDeviceUnavailable = 9
}

/// <summary>
/// 物理像素坐标系下的录制选区（与显示器 Per-Monitor DPI 1:1 物理像素对齐）。
/// </summary>
public readonly record struct RecordingRegion(
    [property: JsonPropertyName("left")] int Left,
    [property: JsonPropertyName("top")] int Top,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height)
{
    public bool IsValid => Width > 0 && Height > 0;

    /// <summary>
    /// 将视频宽高向下对齐至偶数（NV12 / H.264 硬性要求），最小为 2。
    /// </summary>
    public static int AlignEvenDimension(int dimension)
    {
        return Math.Max(2, dimension & ~1);
    }

    /// <summary>
    /// 返回宽高向下对齐偶数后的视频录制区域（左上角原点不变）。
    /// </summary>
    public static RecordingRegion AlignEvenForVideo(RecordingRegion region)
    {
        return new RecordingRegion(
            region.Left,
            region.Top,
            AlignEvenDimension(region.Width),
            AlignEvenDimension(region.Height));
    }

    /// <summary>
    /// 返回当前区域宽高向下对齐偶数后的视频录制区域。
    /// </summary>
    public RecordingRegion AlignEvenForVideo()
    {
        return AlignEvenForVideo(this);
    }
}

/// <summary>
/// 主进程发送给 --recorder-worker 的启动录制载荷。
/// </summary>
public sealed record RecordingStartRequest
{
    [JsonPropertyName("format")]
    public RecordingFormat Format { get; init; } = RecordingFormat.Mp4;

    [JsonPropertyName("region")]
    public RecordingRegion Region { get; init; }

    [JsonPropertyName("fps")]
    public int Fps { get; init; } = 30;

    [JsonPropertyName("mp4_quality")]
    public int Mp4Quality { get; init; } = 78;

    [JsonPropertyName("capture_cursor")]
    public bool CaptureCursor { get; init; } = true;

    [JsonPropertyName("output_file_path")]
    public string OutputFilePath { get; init; } = string.Empty;

    [JsonPropertyName("temp_directory")]
    public string TempDirectory { get; init; } = string.Empty;

    [JsonPropertyName("max_duration_seconds")]
    public int MaxDurationSeconds { get; init; } = 300;

    [JsonPropertyName("source_window_title")]
    public string? SourceWindowTitle { get; init; }

    [JsonPropertyName("capture_system_audio")]
    public bool CaptureSystemAudio { get; init; }

    [JsonPropertyName("audio_bitrate_bytes_per_second")]
    public int AudioBitrateBytesPerSecond { get; init; } = AudioEncodingSpec.DefaultAacBitrateBytesPerSecond;
}

/// <summary>
/// 主进程经 stdin 下发给 --recorder-worker 的控制命令类型。
/// </summary>
public enum RecordingCommandKind
{
    Start = 0,
    Stop = 1,
    Cancel = 2
}

/// <summary>
/// 主进程下发给 --recorder-worker 的单行控制命令信封。
/// </summary>
public sealed record RecordingWorkerCommand
{
    [JsonRequired]
    [JsonPropertyName("kind")]
    public RecordingCommandKind Kind { get; init; }

    [JsonPropertyName("start")]
    public RecordingStartRequest? Start { get; init; }

    public static RecordingWorkerCommand CreateStart(RecordingStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new RecordingWorkerCommand
        {
            Kind = RecordingCommandKind.Start,
            Start = request
        };
    }

    public static RecordingWorkerCommand CreateStop()
    {
        return new RecordingWorkerCommand { Kind = RecordingCommandKind.Stop };
    }

    public static RecordingWorkerCommand CreateCancel()
    {
        return new RecordingWorkerCommand { Kind = RecordingCommandKind.Cancel };
    }
}

/// <summary>
/// --recorder-worker 经 stdout 回报给主进程的事件类型。
/// </summary>
public enum RecordingEventKind
{
    Ready = 0,
    Progress = 1,
    EncodingProgress = 2,
    Completed = 3,
    Cancelled = 4,
    Error = 5,
    AudioLevel = 6
}

/// <summary>
/// --recorder-worker 回报给主进程的单行状态/终态事件信封。
/// </summary>
public sealed record RecordingWorkerEvent
{
    [JsonRequired]
    [JsonPropertyName("kind")]
    public RecordingEventKind Kind { get; init; }

    [JsonPropertyName("elapsed_ms")]
    public long ElapsedMs { get; init; }

    [JsonPropertyName("captured_frames")]
    public long CapturedFrames { get; init; }

    [JsonPropertyName("dropped_frames")]
    public long DroppedFrames { get; init; }

    [JsonPropertyName("approximate_bytes")]
    public long ApproximateBytes { get; init; }

    [JsonPropertyName("encoding_percent")]
    public int EncodingPercent { get; init; }

    [JsonPropertyName("output_file_path")]
    public string? OutputFilePath { get; init; }

    [JsonPropertyName("used_hardware_encoder")]
    public bool UsedHardwareEncoder { get; init; }

    [JsonPropertyName("error_code")]
    public RecordingErrorCode ErrorCode { get; init; }

    [JsonPropertyName("error_message")]
    public string? ErrorMessage { get; init; }

    [JsonPropertyName("audio_rms")]
    public float AudioRms { get; init; }

    [JsonPropertyName("audio_peak")]
    public float AudioPeak { get; init; }

    [JsonPropertyName("has_audio_track")]
    public bool HasAudioTrack { get; init; }

    [JsonPropertyName("audio_notice")]
    public string? AudioNotice { get; init; }

    public static RecordingWorkerEvent CreateReady(
        bool usedHardwareEncoder = false,
        bool hasAudioTrack = false,
        string? audioNotice = null)
    {
        return new RecordingWorkerEvent
        {
            Kind = RecordingEventKind.Ready,
            UsedHardwareEncoder = usedHardwareEncoder,
            HasAudioTrack = hasAudioTrack,
            AudioNotice = audioNotice
        };
    }

    public static RecordingWorkerEvent CreateProgress(
        long elapsedMs,
        long capturedFrames,
        long droppedFrames,
        long approximateBytes)
    {
        return new RecordingWorkerEvent
        {
            Kind = RecordingEventKind.Progress,
            ElapsedMs = Math.Max(0, elapsedMs),
            CapturedFrames = Math.Max(0, capturedFrames),
            DroppedFrames = Math.Max(0, droppedFrames),
            ApproximateBytes = Math.Max(0, approximateBytes)
        };
    }

    public static RecordingWorkerEvent CreateEncodingProgress(int encodingPercent)
    {
        return new RecordingWorkerEvent
        {
            Kind = RecordingEventKind.EncodingProgress,
            EncodingPercent = Math.Clamp(encodingPercent, 0, 100)
        };
    }

    public static RecordingWorkerEvent CreateAudioLevel(
        long elapsedMs,
        float rms,
        float peak,
        string? audioNotice = null)
    {
        return new RecordingWorkerEvent
        {
            Kind = RecordingEventKind.AudioLevel,
            ElapsedMs = Math.Max(0, elapsedMs),
            AudioRms = float.IsFinite(rms) ? Math.Clamp(rms, 0f, 1f) : 0f,
            AudioPeak = float.IsFinite(peak) ? Math.Clamp(peak, 0f, 1f) : 0f,
            AudioNotice = audioNotice
        };
    }

    public static RecordingWorkerEvent CreateCompleted(
        string outputFilePath,
        long elapsedMs,
        long capturedFrames,
        long droppedFrames,
        long approximateBytes,
        bool usedHardwareEncoder,
        bool hasAudioTrack = false,
        string? audioNotice = null)
    {
        return new RecordingWorkerEvent
        {
            Kind = RecordingEventKind.Completed,
            OutputFilePath = outputFilePath,
            ElapsedMs = Math.Max(0, elapsedMs),
            CapturedFrames = Math.Max(0, capturedFrames),
            DroppedFrames = Math.Max(0, droppedFrames),
            ApproximateBytes = Math.Max(0, approximateBytes),
            EncodingPercent = 100,
            UsedHardwareEncoder = usedHardwareEncoder,
            HasAudioTrack = hasAudioTrack,
            AudioNotice = audioNotice
        };
    }

    public static RecordingWorkerEvent CreateCancelled(long elapsedMs = 0, long capturedFrames = 0)
    {
        return new RecordingWorkerEvent
        {
            Kind = RecordingEventKind.Cancelled,
            ElapsedMs = Math.Max(0, elapsedMs),
            CapturedFrames = Math.Max(0, capturedFrames)
        };
    }

    public static RecordingWorkerEvent CreateError(RecordingErrorCode errorCode, string errorMessage)
    {
        return new RecordingWorkerEvent
        {
            Kind = RecordingEventKind.Error,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage
        };
    }
}
