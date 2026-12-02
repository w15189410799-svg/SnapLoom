namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// OcrWorker 私有命名管道二进制帧消息类型。
/// </summary>
internal enum OcrWorkerMessageType : byte
{
    Ping = 1,
    Pong = 2,
    RecognizeRequest = 3,
    RecognizeResponse = 4,
    Shutdown = 5,
    ShutdownAck = 6,
    Error = 7
}

internal readonly record struct OcrWorkerFrame(OcrWorkerMessageType Type, byte[] Payload);

internal sealed record OcrWorkerImageFrame(int Width, int Height, int Stride, byte[] BgraPixels);

internal sealed record OcrWorkerRectDto(int X, int Y, int Width, int Height);

internal sealed record OcrWorkerWordDto(string Text, OcrWorkerRectDto Bounds);

internal sealed record OcrWorkerLineDto(
    string Text,
    IReadOnlyList<OcrWorkerWordDto> Words,
    OcrWorkerRectDto Bounds);

internal sealed record OcrWorkerResponseDto(
    string Status,
    string? LanguageTag,
    IReadOnlyList<OcrWorkerLineDto> Lines,
    string? Message = null);

internal sealed record OcrWorkerPongDto(
    int ProtocolVersion,
    int WorkerPid,
    bool EngineInitialized,
    string Mode);

internal sealed record OcrWorkerErrorDto(string Message);
