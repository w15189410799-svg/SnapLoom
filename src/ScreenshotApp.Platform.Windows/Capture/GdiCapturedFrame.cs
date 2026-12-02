using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Capture;

/// <summary>
/// 零拷贝持有原生顶部向下 32bpp BGRA DIBSection 的抓屏帧；调用 Dispose 后立即释放 HBITMAP 并使 LiveDIBs 归零。
/// </summary>
public sealed class GdiCapturedFrame : ICapturedFrame
{
    private readonly SafeDibSectionHandle _dibHandle;
    private readonly nint _bitsPointer;
    private readonly int _byteLength;
    private int _disposed;

    internal GdiCapturedFrame(
        PixelRect bounds,
        int stride,
        SafeDibSectionHandle dibHandle,
        nint bitsPointer,
        int byteLength)
    {
        Bounds = bounds;
        Stride = stride;
        _dibHandle = dibHandle;
        _bitsPointer = bitsPointer;
        _byteLength = byteLength;
    }

    public PixelRect Bounds { get; }

    public int Width => Bounds.Width;

    public int Height => Bounds.Height;

    public int Stride { get; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public unsafe ReadOnlySpan<byte> GetPixelBytes()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return new ReadOnlySpan<byte>((void*)_bitsPointer, _byteLength);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _dibHandle.Dispose();
        }
    }
}
