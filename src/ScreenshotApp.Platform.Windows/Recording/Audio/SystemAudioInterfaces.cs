using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Platform.Windows.Recording.Audio;

/// <summary>
/// 单路系统内录（WASAPI Loopback）采集源抽象，便于录制管线解耦与确定性单测注入。
/// </summary>
public interface ISystemAudioCaptureSource : IDisposable
{
    AudioPcmFormat Format { get; }

    bool IsDeviceInvalidated { get; }

    void StartAndDrainPreRoll();

    bool TryReadPacket(
        Span<byte> destination,
        out int bytesRead,
        out int framesRead,
        out bool isSilent,
        out bool deviceInvalidated);

    bool TryReconnectDefaultRenderDevice();
}
