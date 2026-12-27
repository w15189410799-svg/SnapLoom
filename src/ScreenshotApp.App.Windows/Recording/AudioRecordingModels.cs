using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 独立纯系统内录悬浮胶囊渲染快照（支持 M4A / WAV 与缺 MFP 一键切 WAV）。
/// </summary>
public sealed record AudioRecordingBarSnapshot(
    RecordingSessionState State,
    RecordingFormat Format,
    long ElapsedMs,
    int EncodingPercent,
    bool MissingMediaFeaturePack,
    bool IsAacAvailable,
    string? NoticeText,
    bool IsNoticeWarning,
    bool CanStartRecording,
    bool ShowSwitchToWavAction);

/// <summary>
/// 独立纯系统内录悬浮胶囊向协调器派发用户操作的极轻回调契约，便于窗体独立单测与解耦。
/// </summary>
public interface IAudioRecordingBarCallbacks
{
    void RequestStartRecording();

    void RequestStopRecording();

    void RequestCancelSession();

    void RequestSwitchFormat(RecordingFormat format);

    void CommitDraggedBarBounds(PixelRect draggedBounds);

    void AlignBarAfterLayout(PixelRect actualBounds);

    void HandleBarClosedExternally(AudioRecordingBarWindow closedWindow);
}
