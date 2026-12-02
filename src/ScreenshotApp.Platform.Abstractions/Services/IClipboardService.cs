namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 平台无关的顶部向下 32bpp BGRA 图像像素数据。
/// </summary>
public sealed record ClipboardBitmapData(int Width, int Height, int Stride, ReadOnlyMemory<byte> Bgra32Pixels);

/// <summary>
/// 剪贴板图像读取失败的细粒度诊断分类，用于向上层提供可观测提示而绝不静默吞掉失败原因。
/// </summary>
public enum ClipboardImageFailureKind
{
    None,
    ClipboardBusy,
    EmptyClipboard,
    NoImageFormat,
    MultipleFilesNotSupported,
    FileTooLarge,
    FileReadFailed,
    UnsupportedOrCorruptImage
}

/// <summary>
/// 从系统剪贴板读取到的图像数据（优先保留原始 PNG/通用编码图像字节流，同时保留解码后的 BGRA32 位图后备）。
/// </summary>
public sealed record ClipboardImageData(
    ReadOnlyMemory<byte> PngBytes,
    ClipboardBitmapData? Bitmap,
    ReadOnlyMemory<byte> EncodedImageBytes = default,
    string? SourceFormat = null)
{
    public bool HasPng => !PngBytes.IsEmpty;

    public bool HasEncodedImage => !EncodedImageBytes.IsEmpty;

    public bool HasBitmap => Bitmap is not null && !Bitmap.Bgra32Pixels.IsEmpty;
}

/// <summary>
/// 带诊断信息的剪贴板图像读取结果。
/// </summary>
public sealed record ClipboardImageReadResult(
    bool Succeeded,
    ClipboardImageData? ImageData,
    ClipboardImageFailureKind FailureKind,
    IReadOnlyList<string> AvailableFormats,
    string? DiagnosticDetail = null)
{
    public static ClipboardImageReadResult Success(
        ClipboardImageData imageData,
        IReadOnlyList<string> availableFormats,
        string? detail = null) =>
        new(true, imageData, ClipboardImageFailureKind.None, availableFormats, detail);

    public static ClipboardImageReadResult Failure(
        ClipboardImageFailureKind failureKind,
        IReadOnlyList<string> availableFormats,
        string? detail = null) =>
        new(false, null, failureKind, availableFormats, detail);
}

/// <summary>
/// 平台剪贴板服务契约（支持单图、多文件列表 CF_HDROP、纯文本写入及单图读取）。
/// </summary>
public interface IClipboardService
{
    bool SetImagePng(ReadOnlySpan<byte> pngBytes);

    bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes);

    bool SetFileDropList(IReadOnlyList<string> filePaths);

    bool SetText(string text);

    bool TryGetImage(out ClipboardImageData? imageData);
}
