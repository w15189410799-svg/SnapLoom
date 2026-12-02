using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 表示一次抓屏产生的原始物理像素帧（BGRA32 布局），调用方必须显式释放。
/// </summary>
public interface ICapturedFrame : IDisposable
{
    PixelRect Bounds { get; }

    int Width { get; }

    int Height { get; }

    int Stride { get; }

    ReadOnlySpan<byte> GetPixelBytes();
}

/// <summary>
/// 平台屏幕抓取契约。
/// </summary>
public interface IScreenCaptureService
{
    ICapturedFrame CaptureRegion(PixelRect physicalRegion);
}
