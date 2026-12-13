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
