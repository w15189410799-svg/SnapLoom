using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

internal static class PinWindowLiveAnnotationsTestSupport
{
    public static readonly MonitorInfo Primary100 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        96,
        96,
        IsPrimary: true);

    public static Point ImagePixelToPinLogical(PinWindow pin, double imgX, double imgY)
    {
        double contentW = pin.AnnotationCanvasControl is { ActualWidth: > 0 } c ? c.ActualWidth : Math.Max(1.0, pin.ActualWidth - 2.0);
        double contentH = pin.AnnotationCanvasControl is { ActualHeight: > 0 } ch ? ch.ActualHeight : Math.Max(1.0, pin.ActualHeight - 2.0);
        (double scaleX, double scaleY) = PinAnnotationMath.ComputeDisplayScale(contentW, contentH, pin.SourceWidth, pin.SourceHeight);
        (double lx, double ly) = PinAnnotationMath.ImagePixelToLogical(imgX, imgY, scaleX, scaleY);
        return new Point(lx, ly);
    }

    public static void RaiseKeyDown(PinWindow pin, Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        pin.ModifiersResolverForTesting = () => modifiers;
        PresentationSource source = PresentationSource.FromVisual(pin)!;
        pin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
    }

    public static void RaiseMouse(PinWindow pin, RoutedEvent routedEvent, Point pos)
    {
        pin.LocalMousePositionResolverForTesting = _ => pos;
        pin.LeftButtonStateResolverForTesting = _ => routedEvent == UIElement.MouseLeftButtonUpEvent ? MouseButtonState.Released : MouseButtonState.Pressed;
        if (routedEvent == UIElement.MouseMoveEvent)
        {
            pin.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = routedEvent });
        }
        else
        {
            pin.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = routedEvent });
        }
    }

    public static CapturedImage CreateSolidImage(PixelRect bounds, byte r, byte g, byte b)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }

    public static CapturedImage CreateCheckerImage(PixelRect bounds)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int y = 0; y < bounds.Height; y++)
        {
            for (int x = 0; x < bounds.Width; x++)
            {
                int idx = (y * stride) + (x * 4);
                bool alt = ((x / 4) + (y / 4)) % 2 == 0;
                pixels[idx] = alt ? (byte)180 : (byte)40;
                pixels[idx + 1] = alt ? (byte)120 : (byte)200;
                pixels[idx + 2] = alt ? (byte)30 : (byte)90;
                pixels[idx + 3] = 255;
            }
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }

    public static void AssertPixelRgb(CapturedImage image, int x, int y, byte expectedR, byte expectedG, byte expectedB)
    {
        ReadOnlySpan<byte> bytes = image.GetPixelBytes();
        int offset = (y * image.Stride) + (x * 4);
        Assert.Equal(expectedB, bytes[offset]);
        Assert.Equal(expectedG, bytes[offset + 1]);
        Assert.Equal(expectedR, bytes[offset + 2]);
    }

    public static void FlushUntil(Dispatcher dispatcher, Func<bool> condition, int timeoutMs = 4000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            DispatcherFrame frame = new();
            _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (!condition())
            {
                Thread.Sleep(10);
            }
        }

        Assert.True(condition(), "Timed out waiting for async UI continuation on STA dispatcher.");
    }

    public static void RunOnStaThread(Action<Dispatcher> action)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                action(dispatcher);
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

    internal sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(monitors);
    }

    internal sealed class FakeOcrService(Func<OcrImageInput, CancellationToken, Task<OcrRecognitionResult>> handler) : IOcrService
    {
        public OcrAvailability GetAvailability() => new(true, "zh-CN");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default) => handler(image, cancellationToken);
    }

    internal sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }

    internal sealed class SolidCaptureService(byte r, byte g, byte b) : IScreenCaptureService
    {
        public ICapturedFrame CaptureRegion(PixelRect physicalRegion) => new SolidFrame(physicalRegion, r, g, b);
    }

    private sealed class SolidFrame : ICapturedFrame
    {
        private readonly byte[] _pixels;

        public SolidFrame(PixelRect bounds, byte r, byte g, byte b)
        {
            Bounds = bounds;
            Width = bounds.Width;
            Height = bounds.Height;
            Stride = bounds.Width * 4;
            _pixels = new byte[Stride * Height];
            for (int i = 0; i < _pixels.Length; i += 4)
            {
                _pixels[i] = b;
                _pixels[i + 1] = g;
                _pixels[i + 2] = r;
                _pixels[i + 3] = 255;
            }
        }

        public PixelRect Bounds { get; }
        public int Width { get; }
        public int Height { get; }
        public int Stride { get; }
        public ReadOnlySpan<byte> GetPixelBytes() => _pixels;
        public void Dispose() { }
    }
}
