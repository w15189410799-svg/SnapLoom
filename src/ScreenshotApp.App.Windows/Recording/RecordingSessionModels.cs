using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 区域录屏交互协调器状态枚举。
/// </summary>
public enum RecordingSessionState
{
    Idle = 0,
    Ready = 1,
    Recording = 2,
    Encoding = 3
}

/// <summary>
/// 悬浮录屏控制条渲染快照。
/// </summary>
public sealed record RecordingControlBarSnapshot(
    RecordingSessionState State,
    RecordingFormat Format,
    int Fps,
    bool CaptureCursor,
    int Width,
    int Height,
    long ElapsedMs,
    int EncodingPercent,
    bool WasCrossMonitorCropped,
    bool MissingMediaFeaturePack,
    string? NoticeText,
    bool IsNoticeWarning,
    bool CanStartRecording,
    bool CaptureSystemAudio = false,
    bool IsAacAvailable = true,
    bool HasAudioTrack = false);

/// <summary>
/// 录屏完成交付信息（供交付胶囊与兼容 CLI 管道消费，严禁写入静图历史库）。
/// </summary>
public sealed record RecordingCompletedInfo(
    string OutputFilePath,
    RecordingFormat Format,
    int Width,
    int Height,
    long ElapsedMs,
    long FileSizeBytes,
    bool UsedHardwareEncoder,
    bool CopiedToClipboard,
    string SourceWindowTitle,
    string SourceProcessName,
    MonitorInfo TargetMonitor);

/// <summary>
/// 录屏失败摘要信息（供托盘气泡或温和状态提示展示）。
/// </summary>
public sealed record RecordingSessionFailureInfo(
    RecordingErrorCode ErrorCode,
    string Title,
    string Message,
    bool CanFallbackToGif);

/// <summary>
/// 悬浮录屏控制条向协调器派发用户操作的极轻回调契约，便于窗体独立单测与解耦。
/// </summary>
public interface IRecordingControlBarCallbacks
{
    void RequestStartRecording();

    void RequestStopRecording();

    void RequestCancelSession();

    void RequestSwitchFormat(RecordingFormat format);

    void RequestToggleCaptureCursor();

    void RequestToggleCaptureSystemAudio();

    void CommitDraggedControlBarBounds(ScreenshotApp.Platform.Abstractions.Primitives.PixelRect draggedBounds);

    void AlignControlBarAfterLayout(ScreenshotApp.Platform.Abstractions.Primitives.PixelRect actualBounds);

    void HandleControlBarClosedExternally(RecordingControlBarWindow closedWindow);
}
