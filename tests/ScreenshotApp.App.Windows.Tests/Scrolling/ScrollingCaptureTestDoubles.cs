using System.Windows.Threading;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;

namespace ScreenshotApp.App.Windows.Tests.Scrolling;

internal static class ScrollingCaptureTestHelpers
{
    public static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    public static readonly MonitorInfo LeftSecondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 200, 1920, 1080),
        new PixelRect(-1920, 200, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    public static void RunOnStaThread(Action<Dispatcher> testBody)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                testBody(dispatcher);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    public static byte[] CreateSyntheticScrollDocument(int width, int totalHeight, int seed = 7)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * totalHeight];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 246;
            pixels[i + 1] = 247;
            pixels[i + 2] = 249;
            pixels[i + 3] = 255;
        }

        Random rng = new(seed);
        for (int y = 4; y + 18 < totalHeight; y += 22)
        {
            byte b = (byte)rng.Next(25, 210);
            byte g = (byte)rng.Next(25, 210);
            byte r = (byte)rng.Next(25, 210);
            int barWidth = rng.Next(width / 3, Math.Max((width / 3) + 1, width - 48));
            int startX = 16 + rng.Next(0, 20);
            for (int dy = 0; dy < 12; dy++)
            {
                int rowOffset = (y + dy) * stride;
                for (int x = startX; x < Math.Min(width - 28, startX + barWidth); x++)
                {
                    int idx = rowOffset + (x * 4);
                    pixels[idx] = b;
                    pixels[idx + 1] = g;
                    pixels[idx + 2] = r;
                    pixels[idx + 3] = 255;
                }
            }
        }

        return pixels;
    }
}

internal sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
{
    private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

    public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

    public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
}

internal sealed class FakeScrollInputService : IScrollInputService
{
    private int _cursorX;
    private int _cursorY;

    public int SetCursorCalls { get; private set; }

    public int WheelCalls { get; private set; }

    public int LastWheelDelta { get; private set; }

    public Action<int>? OnWheelSent { get; set; }

    public void MoveUserCursorTo(int physicalX, int physicalY)
    {
        _cursorX = physicalX;
        _cursorY = physicalY;
    }

    public bool TryGetPhysicalCursorPosition(out int physicalX, out int physicalY)
    {
        physicalX = _cursorX;
        physicalY = _cursorY;
        return true;
    }

    public bool TrySetPhysicalCursorPosition(int physicalX, int physicalY)
    {
        SetCursorCalls++;
        _cursorX = physicalX;
        _cursorY = physicalY;
        return true;
    }

    public bool SendVerticalWheel(int wheelDelta)
    {
        WheelCalls++;
        LastWheelDelta = wheelDelta;
        OnWheelSent?.Invoke(wheelDelta);
        return true;
    }
}

internal sealed class FakeScrollingCaptureService : IScreenCaptureService
{
    private readonly byte[] _documentPixels;
    private readonly int _docWidth;
    private readonly int _docHeight;

    private int _liveFrames;

    public FakeScrollingCaptureService(int docWidth, int docHeight, int seed = 7)
    {
        _docWidth = docWidth;
        _docHeight = docHeight;
        _documentPixels = ScrollingCaptureTestHelpers.CreateSyntheticScrollDocument(docWidth, docHeight, seed);
    }

    public int ScrollOffsetY { get; set; }

    public int CaptureCalls { get; private set; }

    public int LiveFrames => Volatile.Read(ref _liveFrames);

    public bool ThrowOnCapture { get; set; }

    public bool ThrowWhenReadingPixels { get; set; }

    public void AdvanceScrollBy(int deltaPixels, int viewportHeight)
    {
        int maxOffset = Math.Max(0, _docHeight - viewportHeight);
        ScrollOffsetY = Math.Clamp(ScrollOffsetY + deltaPixels, 0, maxOffset);
    }

    public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
    {
        CaptureCalls++;
        if (ThrowOnCapture)
        {
            throw new InvalidOperationException("Simulated BitBlt capture failure.");
        }

        int width = physicalRegion.Width;
        int height = physicalRegion.Height;
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        int srcStride = _docWidth * 4;
        int copyRowBytes = Math.Min(stride, srcStride);
        int maxScroll = Math.Max(0, _docHeight - height);
        int clampedOffset = Math.Clamp(ScrollOffsetY, 0, maxScroll);

        for (int row = 0; row < height; row++)
        {
            int srcRow = Math.Min(_docHeight - 1, clampedOffset + row);
            Buffer.BlockCopy(_documentPixels, srcRow * srcStride, pixels, row * stride, copyRowBytes);
        }

        Interlocked.Increment(ref _liveFrames);
        return new TrackedFrame(physicalRegion, width, height, stride, pixels, ThrowWhenReadingPixels, () => Interlocked.Decrement(ref _liveFrames));
    }

    private sealed class TrackedFrame(
        PixelRect bounds,
        int width,
        int height,
        int stride,
        byte[] pixels,
        bool throwOnRead,
        Action onDispose) : ICapturedFrame
    {
        private int _disposed;

        public PixelRect Bounds { get; } = bounds;

        public int Width { get; } = width;

        public int Height { get; } = height;

        public int Stride { get; } = stride;

        public ReadOnlySpan<byte> GetPixelBytes()
        {
            if (throwOnRead)
            {
                throw new InvalidOperationException("Simulated pixel buffer read failure.");
            }

            return pixels;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                onDispose();
            }
        }
    }
}
