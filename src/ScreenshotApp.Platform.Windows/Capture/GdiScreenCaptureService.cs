using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Capture;

internal interface IGdiCaptureBackend
{
    nint AcquireScreenDc();

    void ReleaseScreenDc(nint screenDc);

    bool BitBlt(
        nint hdcDest,
        int xDest,
        int yDest,
        int width,
        int height,
        nint hdcSrc,
        int xSrc,
        int ySrc,
        uint rop);
}

internal sealed class Win32GdiCaptureBackend : IGdiCaptureBackend
{
    public static Win32GdiCaptureBackend Instance { get; } = new();

    private Win32GdiCaptureBackend()
    {
    }

    public nint AcquireScreenDc()
    {
        return NativeMethods.GetDC(nint.Zero);
    }

    public void ReleaseScreenDc(nint screenDc)
    {
        _ = NativeMethods.ReleaseDC(nint.Zero, screenDc);
    }

    public bool BitBlt(
        nint hdcDest,
        int xDest,
        int yDest,
        int width,
        int height,
        nint hdcSrc,
        int xSrc,
        int ySrc,
        uint rop)
    {
        return NativeMethods.BitBlt(hdcDest, xDest, yDest, width, height, hdcSrc, xSrc, ySrc, rop);
    }
}

/// <summary>
/// 基于 Win32 GDI CreateDIBSection + BitBlt 的物理像素抓屏服务。
/// 完整支持多屏虚拟桌面负坐标区域抓取，且在任意成功/异常路径下保证 HDC/HBITMAP 零泄漏（退出后 LiveDIBs=0）。
/// </summary>
public sealed class GdiScreenCaptureService : IScreenCaptureService
{
    private readonly IGdiCaptureBackend _backend;

    public GdiScreenCaptureService()
        : this(GdiCaptureOptions.Default, Win32GdiCaptureBackend.Instance)
    {
    }

    public GdiScreenCaptureService(GdiCaptureOptions options)
        : this(options, Win32GdiCaptureBackend.Instance)
    {
    }

    internal GdiScreenCaptureService(GdiCaptureOptions options, IGdiCaptureBackend backend)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(backend);

        Options = options;
        _backend = backend;
    }

    public GdiCaptureOptions Options { get; }

    public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
    {
        return CaptureRegion(physicalRegion, Options.UseCaptureBlt);
    }

    public GdiCapturedFrame CaptureRegion(PixelRect physicalRegion, bool useCaptureBlt)
    {
        ValidateRegion(physicalRegion, out _, out _);

        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        nint screenDc = _backend.AcquireScreenDc();
        if (screenDc == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "GetDC(NULL) failed.");
        }

        try
        {
            return CaptureFromDeviceContext(
                screenDc,
                physicalRegion,
                physicalRegion.X,
                physicalRegion.Y,
                useCaptureBlt,
                Options.NormalizeOpaqueAlpha,
                _backend);
        }
        finally
        {
            _backend.ReleaseScreenDc(screenDc);
        }
    }

    internal static unsafe GdiCapturedFrame CaptureFromDeviceContext(
        nint sourceDc,
        PixelRect physicalRegion,
        int sourceX,
        int sourceY,
        bool useCaptureBlt,
        bool normalizeOpaqueAlpha,
        IGdiCaptureBackend? backend = null)
    {
        if (sourceDc == nint.Zero)
        {
            throw new ArgumentException("Source device context handle must not be zero.", nameof(sourceDc));
        }

        ValidateRegion(physicalRegion, out int stride, out int byteLength);

        IGdiCaptureBackend activeBackend = backend ?? Win32GdiCaptureBackend.Instance;
        int width = physicalRegion.Width;
        int height = physicalRegion.Height;

        SafeDibSectionHandle? dibHandle = null;
        try
        {
            nint bitsPointer;
            nint memoryDc = NativeMethods.CreateCompatibleDC(sourceDc);
            if (memoryDc == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateCompatibleDC failed.");
            }

            nint oldObject = nint.Zero;
            try
            {
                BitmapInfo bmi = CreateTopDownBgra32BitmapInfo(width, height);
                nint hBitmap = NativeMethods.CreateDIBSection(
                    memoryDc,
                    &bmi,
                    NativeMethods.DibRgbColors,
                    out bitsPointer,
                    nint.Zero,
                    0);

                if (hBitmap == nint.Zero || bitsPointer == nint.Zero)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (hBitmap != nint.Zero)
                    {
                        _ = NativeMethods.DeleteObject(hBitmap);
                    }

                    throw new Win32Exception(error, $"CreateDIBSection failed for {width}x{height}.");
                }

                dibHandle = new SafeDibSectionHandle(hBitmap, byteLength);

                oldObject = NativeMethods.SelectObject(memoryDc, dibHandle.DangerousGetHandle());
                if (oldObject == nint.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "SelectObject failed for DIBSection.");
                }

                uint rop = useCaptureBlt
                    ? NativeMethods.SrcCopy | NativeMethods.CaptureBlt
                    : NativeMethods.SrcCopy;

                if (!activeBackend.BitBlt(memoryDc, 0, 0, width, height, sourceDc, sourceX, sourceY, rop))
                {
                    int error = Marshal.GetLastPInvokeError();
                    throw new Win32Exception(
                        error,
                        $"BitBlt failed for region ({physicalRegion.X}, {physicalRegion.Y}, {width}x{height}) with ROP 0x{rop:X8}.");
                }
            }
            finally
            {
                if (oldObject != nint.Zero)
                {
                    _ = NativeMethods.SelectObject(memoryDc, oldObject);
                }

                _ = NativeMethods.DeleteDC(memoryDc);
            }

            // Ensure GDI batch operations complete after deselecting DIBSection before CPU reads/writes ppvBits.
            _ = NativeMethods.GdiFlush();

            if (normalizeOpaqueAlpha)
            {
                SetAlphaOpaque((byte*)bitsPointer, byteLength);
            }

            GdiCapturedFrame frame = new(physicalRegion, stride, dibHandle, bitsPointer, byteLength);
            dibHandle = null;
            return frame;
        }
        catch
        {
            dibHandle?.Dispose();
            throw;
        }
    }

    internal static unsafe void SetAlphaOpaque(Span<byte> pixels)
    {
        if (pixels.Length < 4)
        {
            return;
        }

        fixed (byte* ptr = pixels)
        {
            SetAlphaOpaque(ptr, pixels.Length);
        }
    }

    internal static unsafe void SetAlphaOpaque(byte* pixels, int byteLength)
    {
        int pixelCount = byteLength / 4;
        if (pixelCount <= 0)
        {
            return;
        }

        if (!BitConverter.IsLittleEndian)
        {
            for (int offset = 3; offset < byteLength; offset += 4)
            {
                pixels[offset] = 0xFF;
            }

            return;
        }

        uint* pixelPtr = (uint*)pixels;
        int i = 0;

        if (Vector.IsHardwareAccelerated && pixelCount >= Vector<uint>.Count)
        {
            Vector<uint> alphaMask = new(0xFF000000u);
            int vectorEnd = pixelCount - Vector<uint>.Count;
            for (; i <= vectorEnd; i += Vector<uint>.Count)
            {
                Vector<uint> vector = Unsafe.ReadUnaligned<Vector<uint>>(pixelPtr + i);
                Unsafe.WriteUnaligned(pixelPtr + i, vector | alphaMask);
            }
        }

        for (; i < pixelCount; i++)
        {
            pixelPtr[i] |= 0xFF000000u;
        }
    }

    private static void ValidateRegion(PixelRect physicalRegion, out int stride, out int byteLength)
    {
        if (physicalRegion.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(
                nameof(physicalRegion),
                physicalRegion,
                "Physical capture region width and height must be positive.");
        }

        long stride64 = (long)physicalRegion.Width * 4L;
        long byteLength64 = stride64 * physicalRegion.Height;
        if (stride64 > int.MaxValue || byteLength64 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(physicalRegion),
                physicalRegion,
                "Physical capture region exceeds maximum supported BGRA32 buffer size.");
        }

        stride = (int)stride64;
        byteLength = (int)byteLength64;
    }

    private static unsafe BitmapInfo CreateTopDownBgra32BitmapInfo(int width, int height)
    {
        return new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = NativeMethods.BiRgb,
                SizeImage = 0
            }
        };
    }
}
