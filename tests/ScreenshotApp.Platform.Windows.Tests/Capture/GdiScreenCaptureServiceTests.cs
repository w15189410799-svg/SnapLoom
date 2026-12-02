using System.ComponentModel;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Capture;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Interop;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Capture;

[CollectionDefinition(nameof(GdiResourceTrackerSerialGroup), DisableParallelization = true)]
public sealed class GdiResourceTrackerSerialGroup;

[Collection(nameof(GdiResourceTrackerSerialGroup))]
public sealed partial class GdiScreenCaptureServiceTests
{
    [Fact]
    public void DefaultOptions_LocksCaptureBltOffAndOpaqueAlphaOn()
    {
        Assert.False(GdiCaptureOptions.DefaultUseCaptureBlt);
        Assert.False(GdiCaptureOptions.Default.UseCaptureBlt);
        Assert.True(GdiCaptureOptions.Default.NormalizeOpaqueAlpha);
    }

    [Fact]
    public void Constructor_NullOptions_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new GdiScreenCaptureService(null!));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-10, 100)]
    [InlineData(100, -10)]
    [InlineData(40000, 40000)]
    public void CaptureRegion_EmptyOrOverflowRegion_ThrowsArgumentOutOfRangeAndKeepsLiveDibsUnchanged(int width, int height)
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        GdiScreenCaptureService service = new();
        PixelRect invalidRegion = new(0, 0, width, height);

        Assert.Throws<ArgumentOutOfRangeException>(() => service.CaptureRegion(invalidRegion));
        Assert.Equal(baselineLiveDibs, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public void SafeDibSectionHandle_WhenDeleteObjectFails_DoesNotDecrementLiveDibsAndRecordsFailure()
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        long baselineAllocated = GdiResourceTracker.TotalAllocatedDIBs;
        long baselineDisposed = GdiResourceTracker.TotalDisposedDIBs;
        long baselineFailedDeletes = GdiResourceTracker.FailedDibDeletes;
        const long pressureBytes = 4096;

        SafeDibSectionHandle handle = new(
            new nint(0x00004321),
            pressureBytes,
            deleteObjectOverride: static _ => false);

        try
        {
            Assert.Equal(baselineLiveDibs + 1, GdiResourceTracker.LiveDIBs);
            Assert.Equal(baselineAllocated + 1, GdiResourceTracker.TotalAllocatedDIBs);

            handle.Dispose();

            // Failed DeleteObject must NOT decrement LiveDIBs or mask a real GDI leak.
            Assert.Equal(baselineLiveDibs + 1, GdiResourceTracker.LiveDIBs);
            Assert.Equal(baselineDisposed, GdiResourceTracker.TotalDisposedDIBs);
            Assert.Equal(baselineFailedDeletes + 1, GdiResourceTracker.FailedDibDeletes);
        }
        finally
        {
            // Restore global tracker and GC memory pressure for subsequent tests in this process.
            GdiResourceTracker.OnDibDisposed();
            GC.RemoveMemoryPressure(pressureBytes);
        }
    }

    [Fact]
    public void CaptureRegion_WhenAcquireScreenDcFails_ThrowsWin32ExceptionWithoutCallingReleaseOrAllocatingDib()
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        long baselineAllocated = GdiResourceTracker.TotalAllocatedDIBs;
        TestGdiCaptureBackend backend = new(sourceDc: nint.Zero);
        GdiScreenCaptureService service = new(GdiCaptureOptions.Default, backend);

        Assert.Throws<Win32Exception>(() => service.CaptureRegion(new PixelRect(0, 0, 16, 16)));
        Assert.Equal(1, backend.AcquireCount);
        Assert.Equal(0, backend.ReleaseCount);
        Assert.Equal(0, backend.BitBltCallCount);
        Assert.Equal(baselineAllocated, GdiResourceTracker.TotalAllocatedDIBs);
        Assert.Equal(baselineLiveDibs, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public void CaptureRegion_WhenBitBltFailsAfterDibAllocation_DisposesDibReleasesDcAndKeepsLiveDibsZero()
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        long baselineAllocated = GdiResourceTracker.TotalAllocatedDIBs;
        long baselineDisposed = GdiResourceTracker.TotalDisposedDIBs;
        long baselineFailedDeletes = GdiResourceTracker.FailedDibDeletes;

        using TestSourceSurface source = new(width: 24, height: 18);
        TestGdiCaptureBackend backend = new(source.DeviceContext, failBitBlt: true);
        GdiScreenCaptureService service = new(GdiCaptureOptions.Default, backend);

        Assert.Throws<Win32Exception>(() => service.CaptureRegion(new PixelRect(-320, -180, 16, 12)));

        Assert.Equal(1, backend.AcquireCount);
        Assert.Equal(1, backend.ReleaseCount);
        Assert.Equal(1, backend.BitBltCallCount);
        Assert.Equal(-320, backend.LastSourceX);
        Assert.Equal(-180, backend.LastSourceY);
        Assert.Equal(baselineAllocated + 1, GdiResourceTracker.TotalAllocatedDIBs);
        Assert.Equal(baselineDisposed + 1, GdiResourceTracker.TotalDisposedDIBs);
        Assert.Equal(baselineFailedDeletes, GdiResourceTracker.FailedDibDeletes);
        Assert.Equal(baselineLiveDibs, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public void CaptureRegion_NegativeVirtualCoordinates_PassesNegativeSourceToRealBitBltExtractsExactPixelsAndEnforcesPerMonitorV2()
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        long baselineAllocated = GdiResourceTracker.TotalAllocatedDIBs;
        long baselineDisposed = GdiResourceTracker.TotalDisposedDIBs;

        using TestSourceSurface source = new(width: 24, height: 18);

        // Source pixels use alpha=0x00 to simulate classic GDI BitBlt output without alpha channel.
        source.SetPixel(x: 4, y: 3, b: 0x11, g: 0x22, r: 0x33, a: 0x00);     // Captured top-left (0, 0)
        source.SetPixel(x: 19, y: 3, b: 0x44, g: 0x55, r: 0x66, a: 0x00);    // Captured top-right (15, 0)
        source.SetPixel(x: 4, y: 14, b: 0x77, g: 0x88, r: 0x99, a: 0x00);    // Captured bottom-left (0, 11)
        source.SetPixel(x: 19, y: 14, b: 0xAA, g: 0xBB, r: 0xCC, a: 0x00);   // Captured bottom-right (15, 11)

        // Shift source DC viewport origin so negative logical BitBlt coords (-1920, -100) map directly to device pixel (4, 3).
        source.SetViewportOrigin(x: 1924, y: 103);

        TestGdiCaptureBackend backend = new(source.DeviceContext);
        GdiScreenCaptureService service = new(
            new GdiCaptureOptions { UseCaptureBlt = false, NormalizeOpaqueAlpha = true },
            backend);

        PixelRect negativeVirtualRegion = new(-1920, -100, 16, 12);
        ICapturedFrame frame = service.CaptureRegion(negativeVirtualRegion);

        Assert.Equal(1, backend.AcquireCount);
        Assert.Equal(1, backend.ReleaseCount);
        Assert.Equal(1, backend.BitBltCallCount);
        Assert.Equal(-1920, backend.LastSourceX);
        Assert.Equal(-100, backend.LastSourceY);
        Assert.Equal(NativeMethods.SrcCopy, backend.LastRop);
        Assert.True(backend.WasPerMonitorV2DuringAcquire);
        Assert.True(backend.WasPerMonitorV2DuringBitBlt);

        Assert.Equal(baselineLiveDibs + 1, GdiResourceTracker.LiveDIBs);
        Assert.Equal(negativeVirtualRegion, frame.Bounds);
        Assert.Equal(16, frame.Width);
        Assert.Equal(12, frame.Height);
        Assert.Equal(16 * 4, frame.Stride);

        ReadOnlySpan<byte> bytes = frame.GetPixelBytes();
        Assert.Equal(16 * 12 * 4, bytes.Length);

        AssertPixel(bytes, frame.Stride, 0, 0, 0x11, 0x22, 0x33, 0xFF);
        AssertPixel(bytes, frame.Stride, 15, 0, 0x44, 0x55, 0x66, 0xFF);
        AssertPixel(bytes, frame.Stride, 0, 11, 0x77, 0x88, 0x99, 0xFF);
        AssertPixel(bytes, frame.Stride, 15, 11, 0xAA, 0xBB, 0xCC, 0xFF);

        // Verify idempotent disposal and immediate LiveDIBs reset.
        frame.Dispose();
        frame.Dispose();

        Assert.Equal(baselineLiveDibs, GdiResourceTracker.LiveDIBs);
        Assert.Equal(baselineAllocated + 1, GdiResourceTracker.TotalAllocatedDIBs);
        Assert.Equal(baselineDisposed + 1, GdiResourceTracker.TotalDisposedDIBs);
        Assert.Throws<ObjectDisposedException>(() => _ = frame.GetPixelBytes());
    }

    [Fact]
    public void CaptureRegion_OptionsPropagationAndCaptureBltOverride_AppliesExpectedRopAndAlphaSetting()
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        using TestSourceSurface source = new(width: 8, height: 8);
        source.SetPixel(x: 2, y: 2, b: 0x10, g: 0x20, r: 0x30, a: 0x00);

        TestGdiCaptureBackend backend = new(source.DeviceContext);
        GdiScreenCaptureService service = new(
            new GdiCaptureOptions { UseCaptureBlt = true, NormalizeOpaqueAlpha = false },
            backend);

        PixelRect region = new(2, 2, 4, 4);
        using (ICapturedFrame frameFromOptions = service.CaptureRegion(region))
        {
            Assert.Equal(NativeMethods.SrcCopy | NativeMethods.CaptureBlt, backend.LastRop);
            AssertPixel(frameFromOptions.GetPixelBytes(), frameFromOptions.Stride, 0, 0, 0x10, 0x20, 0x30, 0x00);
        }

        using (GdiCapturedFrame frameOverrideOff = service.CaptureRegion(region, useCaptureBlt: false))
        {
            Assert.Equal(NativeMethods.SrcCopy, backend.LastRop);
            AssertPixel(frameOverrideOff.GetPixelBytes(), frameOverrideOff.Stride, 0, 0, 0x10, 0x20, 0x30, 0x00);
        }

        GdiScreenCaptureService defaultService = new(GdiCaptureOptions.Default, backend);
        using (GdiCapturedFrame frameOverrideOn = defaultService.CaptureRegion(region, useCaptureBlt: true))
        {
            Assert.Equal(NativeMethods.SrcCopy | NativeMethods.CaptureBlt, backend.LastRop);
            AssertPixel(frameOverrideOn.GetPixelBytes(), frameOverrideOn.Stride, 0, 0, 0x10, 0x20, 0x30, 0xFF);
        }

        Assert.Equal(3, backend.AcquireCount);
        Assert.Equal(3, backend.ReleaseCount);
        Assert.Equal(baselineLiveDibs, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public void CaptureFromDeviceContext_InvalidSourceDc_ThrowsWin32ExceptionWithoutLeakingDibs()
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        nint invalidDc = new(0x00001234);

        Assert.Throws<Win32Exception>(() => GdiScreenCaptureService.CaptureFromDeviceContext(
            invalidDc,
            new PixelRect(0, 0, 16, 16),
            sourceX: 0,
            sourceY: 0,
            useCaptureBlt: false,
            normalizeOpaqueAlpha: true));

        Assert.Equal(baselineLiveDibs, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public void CaptureFromDeviceContext_RepeatedCaptureAndDisposeLoop_MaintainsZeroLiveDibs()
    {
        int baselineLiveDibs = GdiResourceTracker.LiveDIBs;
        long baselineAllocated = GdiResourceTracker.TotalAllocatedDIBs;
        long baselineDisposed = GdiResourceTracker.TotalDisposedDIBs;

        using TestSourceSurface source = new(width: 32, height: 32);

        const int iterations = 50;
        for (int i = 0; i < iterations; i++)
        {
            using GdiCapturedFrame frame = GdiScreenCaptureService.CaptureFromDeviceContext(
                source.DeviceContext,
                new PixelRect(-32, -32, 32, 32),
                sourceX: 0,
                sourceY: 0,
                useCaptureBlt: (i % 2) == 0,
                normalizeOpaqueAlpha: true);

            Assert.Equal(baselineLiveDibs + 1, GdiResourceTracker.LiveDIBs);
            Assert.Equal(32 * 32 * 4, frame.GetPixelBytes().Length);
        }

        Assert.Equal(baselineLiveDibs, GdiResourceTracker.LiveDIBs);
        Assert.Equal(iterations, GdiResourceTracker.TotalAllocatedDIBs - baselineAllocated);
        Assert.Equal(iterations, GdiResourceTracker.TotalDisposedDIBs - baselineDisposed);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(33)]
    [InlineData(257)]
    public void SetAlphaOpaque_UnalignedAndSimdSizes_SetsOnlyAlphaChannelTo255(int pixelCount)
    {
        byte[] buffer = new byte[pixelCount * 4];
        for (int i = 0; i < pixelCount; i++)
        {
            buffer[i * 4 + 0] = (byte)(i & 0xFF);
            buffer[i * 4 + 1] = (byte)((i * 3) & 0xFF);
            buffer[i * 4 + 2] = (byte)((i * 7) & 0xFF);
            buffer[i * 4 + 3] = (byte)(i % 251);
        }

        GdiScreenCaptureService.SetAlphaOpaque(buffer);

        for (int i = 0; i < pixelCount; i++)
        {
            Assert.Equal((byte)(i & 0xFF), buffer[i * 4 + 0]);
            Assert.Equal((byte)((i * 3) & 0xFF), buffer[i * 4 + 1]);
            Assert.Equal((byte)((i * 7) & 0xFF), buffer[i * 4 + 2]);
            Assert.Equal(0xFF, buffer[i * 4 + 3]);
        }
    }

    private static void AssertPixel(
        ReadOnlySpan<byte> pixels,
        int stride,
        int x,
        int y,
        byte expectedB,
        byte expectedG,
        byte expectedR,
        byte expectedA)
    {
        int offset = y * stride + x * 4;
        Assert.Equal(expectedB, pixels[offset + 0]);
        Assert.Equal(expectedG, pixels[offset + 1]);
        Assert.Equal(expectedR, pixels[offset + 2]);
        Assert.Equal(expectedA, pixels[offset + 3]);
    }

    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetViewportOrgEx(nint hdc, int x, int y, nint lppt);

    private sealed class TestGdiCaptureBackend : IGdiCaptureBackend
    {
        private readonly nint _sourceDc;
        private readonly bool _failBitBlt;

        public TestGdiCaptureBackend(nint sourceDc, bool failBitBlt = false)
        {
            _sourceDc = sourceDc;
            _failBitBlt = failBitBlt;
        }

        public int AcquireCount { get; private set; }

        public int ReleaseCount { get; private set; }

        public int BitBltCallCount { get; private set; }

        public int LastSourceX { get; private set; }

        public int LastSourceY { get; private set; }

        public uint LastRop { get; private set; }

        public bool WasPerMonitorV2DuringAcquire { get; private set; }

        public bool WasPerMonitorV2DuringBitBlt { get; private set; }

        public nint AcquireScreenDc()
        {
            AcquireCount++;
            WasPerMonitorV2DuringAcquire = NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
            return _sourceDc;
        }

        public void ReleaseScreenDc(nint screenDc)
        {
            Assert.Equal(_sourceDc, screenDc);
            ReleaseCount++;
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
            BitBltCallCount++;
            LastSourceX = xSrc;
            LastSourceY = ySrc;
            LastRop = rop;
            WasPerMonitorV2DuringBitBlt = NativeMethods.AreDpiAwarenessContextsEqual(
                NativeMethods.GetThreadDpiAwarenessContext(),
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2);

            if (_failBitBlt)
            {
                return false;
            }

            return NativeMethods.BitBlt(hdcDest, xDest, yDest, width, height, hdcSrc, xSrc, ySrc, rop);
        }
    }

    private sealed unsafe class TestSourceSurface : IDisposable
    {
        private readonly int _width;
        private readonly int _height;
        private readonly nint _hBitmap;
        private readonly nint _oldObject;
        private readonly byte* _bits;
        private bool _disposed;

        public TestSourceSurface(int width, int height)
        {
            _width = width;
            _height = height;

            DeviceContext = NativeMethods.CreateCompatibleDC(nint.Zero);
            Assert.NotEqual(nint.Zero, DeviceContext);

            BitmapInfo bmi = new()
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)sizeof(BitmapInfoHeader),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = NativeMethods.BiRgb
                }
            };

            _hBitmap = NativeMethods.CreateDIBSection(
                DeviceContext,
                &bmi,
                NativeMethods.DibRgbColors,
                out nint bitsPtr,
                nint.Zero,
                0);

            Assert.NotEqual(nint.Zero, _hBitmap);
            Assert.NotEqual(nint.Zero, bitsPtr);

            _bits = (byte*)bitsPtr;
            _oldObject = NativeMethods.SelectObject(DeviceContext, _hBitmap);
            Assert.NotEqual(nint.Zero, _oldObject);
        }

        public nint DeviceContext { get; }

        public void SetViewportOrigin(int x, int y)
        {
            Assert.True(SetViewportOrgEx(DeviceContext, x, y, nint.Zero));
        }

        public void SetPixel(int x, int y, byte b, byte g, byte r, byte a)
        {
            int offset = (y * _width + x) * 4;
            _bits[offset + 0] = b;
            _bits[offset + 1] = g;
            _bits[offset + 2] = r;
            _bits[offset + 3] = a;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _ = NativeMethods.SelectObject(DeviceContext, _oldObject);
            _ = NativeMethods.DeleteObject(_hBitmap);
            _ = NativeMethods.DeleteDC(DeviceContext);
        }
    }
}
