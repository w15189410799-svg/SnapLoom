using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 离线 OCR 服务输入图像（顶部向下 32bpp BGRA 像素缓冲）。
/// </summary>
public sealed class OcrImageInput
{
    public OcrImageInput(int width, int height, int stride, byte[] bgraPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(bgraPixels);

        long minRowBytes = (long)width * 4L;
        if (stride < minRowBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stride),
                stride,
                $"Stride must be at least Width * 4 ({minRowBytes} bytes).");
        }

        long requiredBytes = ((long)(height - 1) * stride) + minRowBytes;
        if (bgraPixels.LongLength < requiredBytes)
        {
            throw new ArgumentException(
                $"BGRA pixel buffer length ({bgraPixels.LongLength}) is smaller than required ({requiredBytes} bytes).",
                nameof(bgraPixels));
        }

        Width = width;
        Height = height;
        Stride = stride;
        BgraPixels = bgraPixels;
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    public byte[] BgraPixels { get; }
}

/// <summary>
/// OCR 识别出的单个词块及其相对输入图像左上角 (0, 0) 的物理像素包围盒。
/// </summary>
public sealed record OcrWord(string Text, PixelRect Bounds);

/// <summary>
/// OCR 识别出的单行文本、词块列表及整行相对输入图像左上角 (0, 0) 的物理像素包围盒。
/// </summary>
public sealed record OcrLine(
    string Text,
    IReadOnlyList<OcrWord> Words,
    PixelRect Bounds);

/// <summary>
/// 离线 OCR 路由模式（支持运行期热切换，供托盘菜单与配置持久化直连）。
/// </summary>
public enum OcrEngineMode
{
    Auto = 0,
    SystemWinRt = 1,
    HighAccuracyOnnx = 2
}

/// <summary>
/// OCR 识别结果状态码。
/// </summary>
public enum OcrStatus
{
    Success,
    NoTextFound,
    NoLanguageInstalled,
    UnsupportedPlatform,
    Failed
}

/// <summary>
/// 当前系统离线 OCR 能力可用性快照。
/// </summary>
public sealed record OcrAvailability(
    bool IsAvailable,
    string? PreferredLanguageTag,
    string? Message = null);

/// <summary>
/// 离线 OCR 识别结果（包含状态、所用语言标签、行/词坐标与诊断说明）。
/// </summary>
public sealed record OcrRecognitionResult(
    OcrStatus Status,
    string? LanguageTag,
    IReadOnlyList<OcrLine> Lines,
    string? Message = null)
{
    public bool Succeeded => Status == OcrStatus.Success;

    public bool HasText => Status == OcrStatus.Success && Lines.Count > 0;

    public static OcrRecognitionResult Success(
        string? languageTag,
        IReadOnlyList<OcrLine> lines,
        string? message = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Count == 0
            ? NoTextFound(languageTag, message)
            : new OcrRecognitionResult(OcrStatus.Success, languageTag, lines, message);
    }

    public static OcrRecognitionResult NoTextFound(string? languageTag = null, string? message = null)
    {
        return new OcrRecognitionResult(OcrStatus.NoTextFound, languageTag, [], message);
    }

    public static OcrRecognitionResult NoLanguageInstalled(string? message = null)
    {
        return new OcrRecognitionResult(OcrStatus.NoLanguageInstalled, null, [], message);
    }

    public static OcrRecognitionResult UnsupportedPlatform(string? message = null)
    {
        return new OcrRecognitionResult(OcrStatus.UnsupportedPlatform, null, [], message);
    }

    public static OcrRecognitionResult Failed(string? message, string? languageTag = null)
    {
        return new OcrRecognitionResult(OcrStatus.Failed, languageTag, [], message);
    }
}
