using System.Diagnostics.CodeAnalysis;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 录制帧源抽象：向录制编排层提供最新 BGRA32 物理像素帧，便于端到端单测注入确定性假帧源。
/// </summary>
public interface IRecordingFrameSource : IDisposable
{
    int Width { get; }

    int Height { get; }

    bool HasFrame { get; }

    void Start();

    bool TryCopyLatestBgraFrame(Span<byte> destination, int destinationStride);
}

/// <summary>
/// 原生 NV12 → H.264 MP4 编码器抽象（由调用方提供已转好的 BT.709 NV12 帧，保持 Platform.Windows 零 Core 依赖）。
/// </summary>
public interface IMp4Nv12Encoder : IDisposable
{
    bool UsedHardwareEncoder { get; }

    void WriteNv12Frame(ReadOnlySpan<byte> nv12Bytes, long sampleTimeHns, long sampleDurationHns);

    void FinalizeVideo();
}

/// <summary>
/// 录制底层结构化异常，携带映射至 IPC 协议的 <see cref="RecordingErrorCode"/> 与可选 HRESULT。
/// </summary>
public sealed class RecordingOperationException : Exception
{
    public RecordingOperationException(
        RecordingErrorCode errorCode,
        string message,
        int? hResultCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        HResultCode = hResultCode;
    }

    public RecordingErrorCode ErrorCode { get; }

    public int? HResultCode { get; }
}

/// <summary>
/// 宿主侧录制会话客户端抽象（默认实现为 <see cref="OutOfProcessRecordingClient"/>），
/// 便于 UI 协调器在无真屏环境下进行 100% 确定性状态机与交付单测。
/// </summary>
public interface IRecordingSessionClient : IAsyncDisposable, IDisposable
{
    event Action<RecordingWorkerEvent>? EventReceived;

    event Action<RecordingWorkerEvent>? Ready;

    event Action<RecordingWorkerEvent>? Progress;

    event Action<RecordingWorkerEvent>? EncodingProgress;

    event Action<RecordingWorkerEvent>? Completed;

    event Action<RecordingWorkerEvent>? Cancelled;

    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches OutOfProcessRecordingClient.Error event contract.")]
    event Action<RecordingWorkerEvent>? Error;

    Task<RecordingWorkerEvent> CompletionTask { get; }

    Task StartAsync(RecordingStartRequest request, CancellationToken cancellationToken = default);

    Task<RecordingWorkerEvent> StopAsync(CancellationToken cancellationToken = default);

    Task<RecordingWorkerEvent> CancelAsync(CancellationToken cancellationToken = default);
}
