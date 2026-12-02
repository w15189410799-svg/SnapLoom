using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Capture;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Monitors;

namespace CaptureBltBenchmark;

internal static class Program
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsVisible = 0x10000000;
    private const int WsExLayered = 0x00080000;
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 0x00000002;
    private const uint UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int SwShowNoActivate = 4;

    private static readonly WndProcDelegate DefaultWndProcDelegate = DefWindowProcW;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private static int Main(string[] args)
    {
        int warmupIterations = args.Length > 0 && int.TryParse(args[0], out int w) && w >= 0 ? w : 5;
        int iterations = args.Length > 1 && int.TryParse(args[1], out int n) && n > 0 ? n : 40;

        PrintEnvironment();

        Win32MonitorService monitorService = new();
        IReadOnlyList<MonitorInfo> monitors = monitorService.GetMonitors();
        PixelRect virtualBounds = monitorService.GetVirtualScreenBounds();

        Console.WriteLine();
        Console.WriteLine("=== Monitor Topology (PerMonitorV2 Physical Pixels) ===");
        foreach (MonitorInfo monitor in monitors)
        {
            Console.WriteLine(
                $"  {monitor.DeviceName} | Primary={monitor.IsPrimary} | Bounds=({monitor.PhysicalBounds.X},{monitor.PhysicalBounds.Y} {monitor.PhysicalBounds.Width}x{monitor.PhysicalBounds.Height}) | Work=({monitor.WorkAreaBounds.X},{monitor.WorkAreaBounds.Y} {monitor.WorkAreaBounds.Width}x{monitor.WorkAreaBounds.Height}) | DPI={monitor.DpiX}x{monitor.DpiY} ({monitor.ScaleX:P0})");
        }

        Console.WriteLine($"  VirtualScreenBounds = ({virtualBounds.X},{virtualBounds.Y} {virtualBounds.Width}x{virtualBounds.Height})");

        GdiScreenCaptureService rawCaptureService = new(new GdiCaptureOptions
        {
            UseCaptureBlt = true,
            NormalizeOpaqueAlpha = false
        });
        GdiScreenCaptureService normalizedCaptureService = new(new GdiCaptureOptions
        {
            UseCaptureBlt = true,
            NormalizeOpaqueAlpha = true
        });

        Console.WriteLine();
        Console.WriteLine("=== Raw GDI BitBlt Alpha Byte Inspection ===");
        try
        {
            InspectRawAlpha(rawCaptureService, virtualBounds, useCaptureBlt: true, "SRCCOPY | CAPTUREBLT");
            InspectRawAlpha(rawCaptureService, virtualBounds, useCaptureBlt: false, "SRCCOPY only        ");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 5 or 6)
        {
            Console.WriteLine($"  [BLOCKED] Desktop BitBlt denied (Win32 error {ex.NativeErrorCode}: {ex.Message}).");
            Console.WriteLine("  Please run this tool from an interactive Windows desktop session (WinSta0\\Default), not a locked or sandboxed desktop.");
            Console.WriteLine($"  LiveDIBs after failed capture = {GdiResourceTracker.LiveDIBs}");
            return 2;
        }

        Console.WriteLine();
        Console.WriteLine($"=== Full-Screen Capture Benchmark ({virtualBounds.Width}x{virtualBounds.Height}, warmup={warmupIterations}, runs={iterations} interleaved) ===");

        for (int i = 0; i < warmupIterations; i++)
        {
            using (normalizedCaptureService.CaptureRegion(virtualBounds, useCaptureBlt: true))
            {
            }

            using (normalizedCaptureService.CaptureRegion(virtualBounds, useCaptureBlt: false))
            {
            }

            using (rawCaptureService.CaptureRegion(virtualBounds, useCaptureBlt: false))
            {
            }
        }

        List<double> withCapNorm = new(iterations);
        List<double> withoutCapNorm = new(iterations);
        List<double> withoutCapRaw = new(iterations);

        for (int i = 0; i < iterations; i++)
        {
            int order = i % 3;
            if (order == 0)
            {
                withCapNorm.Add(MeasureCaptureMs(normalizedCaptureService, virtualBounds, true));
                withoutCapNorm.Add(MeasureCaptureMs(normalizedCaptureService, virtualBounds, false));
                withoutCapRaw.Add(MeasureCaptureMs(rawCaptureService, virtualBounds, false));
            }
            else if (order == 1)
            {
                withoutCapNorm.Add(MeasureCaptureMs(normalizedCaptureService, virtualBounds, false));
                withoutCapRaw.Add(MeasureCaptureMs(rawCaptureService, virtualBounds, false));
                withCapNorm.Add(MeasureCaptureMs(normalizedCaptureService, virtualBounds, true));
            }
            else
            {
                withoutCapRaw.Add(MeasureCaptureMs(rawCaptureService, virtualBounds, false));
                withCapNorm.Add(MeasureCaptureMs(normalizedCaptureService, virtualBounds, true));
                withoutCapNorm.Add(MeasureCaptureMs(normalizedCaptureService, virtualBounds, false));
            }
        }

        double medWith = PrintStats("SRCCOPY|CAPTUREBLT (AlphaNorm=ON )", withCapNorm);
        double medWithout = PrintStats("SRCCOPY only       (AlphaNorm=ON )", withoutCapNorm);
        double medWithoutRaw = PrintStats("SRCCOPY only       (AlphaNorm=OFF)", withoutCapRaw);

        double deltaMs = medWith - medWithout;
        double deltaPct = medWith > 0 ? (deltaMs / medWith) * 100.0 : 0.0;
        double alphaCostMs = medWithout - medWithoutRaw;
        Console.WriteLine($"  --> Median Delta (removing CAPTUREBLT): {deltaMs:+0.00;-0.00;0.00} ms ({deltaPct:+0.0;-0.0;0.0}%)");
        Console.WriteLine($"  --> Median Alpha Normalization Cost   : {alphaCostMs:+0.00;-0.00;0.00} ms");

        Console.WriteLine();
        Console.WriteLine("=== Layered Windows Capture Behavior Test ===");
        RunLayeredWindowTest(normalizedCaptureService, monitors[0].PhysicalBounds);

        Console.WriteLine();
        Console.WriteLine("=== GDI Resource Verification ===");
        Console.WriteLine($"  LiveDIBs={GdiResourceTracker.LiveDIBs}, TotalAllocated={GdiResourceTracker.TotalAllocatedDIBs}, TotalDisposed={GdiResourceTracker.TotalDisposedDIBs}");
        if (GdiResourceTracker.LiveDIBs != 0)
        {
            Console.Error.WriteLine($"ERROR: Expected LiveDIBs=0 but observed {GdiResourceTracker.LiveDIBs}.");
            return 1;
        }

        return 0;
    }

    private static void PrintEnvironment()
    {
        nint ws = GetProcessWindowStation();
        nint dt = GetThreadDesktop(GetCurrentThreadId());
        string wsName = ReadUserObjectName(ws);
        string dtName = ReadUserObjectName(dt);

        Console.WriteLine("=== Environment ===");
        Console.WriteLine($"  OS={RuntimeInformation.OSDescription}");
        Console.WriteLine($"  Runtime={RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"  WindowStation={wsName}, ThreadDesktop={dtName}, UserInteractive={Environment.UserInteractive}");
    }

    private static unsafe string ReadUserObjectName(nint handle)
    {
        char* buffer = stackalloc char[256];
        if (!GetUserObjectInformationW(handle, 2, (nint)buffer, 256 * sizeof(char), out _))
        {
            return "<unknown>";
        }

        return Marshal.PtrToStringUni((nint)buffer) ?? "<unknown>";
    }

    private static void InspectRawAlpha(GdiScreenCaptureService service, PixelRect region, bool useCaptureBlt, string label)
    {
        using GdiCapturedFrame frame = service.CaptureRegion(region, useCaptureBlt);
        ReadOnlySpan<byte> bytes = frame.GetPixelBytes();
        int a0 = 0;
        int a255 = 0;
        int aOther = 0;
        for (int i = 3; i < bytes.Length; i += 4)
        {
            byte a = bytes[i];
            if (a == 0)
            {
                a0++;
            }
            else if (a == 255)
            {
                a255++;
            }
            else
            {
                aOther++;
            }
        }

        Console.WriteLine($"  {label}: alpha==0: {a0}, alpha==255: {a255}, other: {aOther}");
    }

    private static double MeasureCaptureMs(GdiScreenCaptureService service, PixelRect region, bool useCaptureBlt)
    {
        Stopwatch sw = Stopwatch.StartNew();
        using GdiCapturedFrame frame = service.CaptureRegion(region, useCaptureBlt);
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double PrintStats(string label, List<double> values)
    {
        List<double> sorted = [.. values];
        sorted.Sort();
        double min = sorted[0];
        double p50 = sorted[sorted.Count / 2];
        double avg = sorted.Average();
        double p95 = sorted[(int)Math.Floor((sorted.Count - 1) * 0.95)];
        double max = sorted[^1];
        Console.WriteLine($"  {label} | min={min:F2}ms  median={p50:F2}ms  avg={avg:F2}ms  p95={p95:F2}ms  max={max:F2}ms");
        return p50;
    }

    private static (byte B, byte G, byte R) SamplePixel(GdiCapturedFrame frame, int x, int y)
    {
        ReadOnlySpan<byte> bytes = frame.GetPixelBytes();
        int offset = y * frame.Stride + x * 4;
        return (bytes[offset], bytes[offset + 1], bytes[offset + 2]);
    }

    private static void PumpMessages()
    {
        while (PeekMessageW(out Msg msg, nint.Zero, 0, 0, 1))
        {
            _ = TranslateMessage(ref msg);
            _ = DispatchMessageW(ref msg);
        }
    }

    private static void RunLayeredWindowTest(GdiScreenCaptureService service, PixelRect primaryBounds)
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        int testW = Math.Min(420, primaryBounds.Width);
        int testH = Math.Min(160, primaryBounds.Height);
        int testX = primaryBounds.X + Math.Min(120, Math.Max(0, primaryBounds.Width - testW));
        int testY = primaryBounds.Y + Math.Min(120, Math.Max(0, primaryBounds.Height - testH));
        PixelRect testRect = new(testX, testY, testW, testH);

        (byte B, byte G, byte R) baseP1;
        (byte B, byte G, byte R) baseP2;
        using (GdiCapturedFrame baseline = service.CaptureRegion(testRect, useCaptureBlt: true))
        {
            baseP1 = SamplePixel(baseline, 70, 80);
            baseP2 = SamplePixel(baseline, 280, 80);
        }

        nint hInst = GetModuleHandleW(null);
        string clsName = "ScreenshotApp_CaptureBltTest_" + Guid.NewGuid().ToString("N");
        nint hBrush = CreateSolidBrush(0x00FF00FF); // Magenta (R=255, G=0, B=255)
        nint hwnd1 = nint.Zero;
        nint hwnd2 = nint.Zero;

        try
        {
            WndClassExW wc = new()
            {
                Size = (uint)Marshal.SizeOf<WndClassExW>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(DefaultWndProcDelegate),
                Instance = hInst,
                BackgroundBrush = hBrush,
                ClassName = clsName
            };
            if (RegisterClassExW(ref wc) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassExW failed.");
            }

            // Window 1: WS_EX_LAYERED + SetLayeredWindowAttributes (LWA_ALPHA = 220, magenta)
            hwnd1 = CreateWindowExW(
                WsExLayered | WsExTopmost | WsExToolWindow | WsExNoActivate,
                clsName,
                string.Empty,
                WsPopup | WsVisible,
                testX + 10,
                testY + 20,
                120,
                120,
                nint.Zero,
                nint.Zero,
                hInst,
                nint.Zero);
            _ = SetLayeredWindowAttributes(hwnd1, 0, 220, LwaAlpha);
            _ = ShowWindow(hwnd1, SwShowNoActivate);
            _ = UpdateWindow(hwnd1);

            // Window 2: WS_EX_LAYERED + UpdateLayeredWindow (per-pixel premultiplied alpha=220, pure green)
            hwnd2 = CreateWindowExW(
                WsExLayered | WsExTopmost | WsExToolWindow | WsExNoActivate,
                clsName,
                string.Empty,
                WsPopup | WsVisible,
                testX + 220,
                testY + 20,
                120,
                120,
                nint.Zero,
                nint.Zero,
                hInst,
                nint.Zero);

            bool ulwOk = PopulateUpdateLayeredWindow(hwnd2, testX + 220, testY + 20, 120, 120);
            _ = ShowWindow(hwnd2, SwShowNoActivate);

            PumpMessages();
            _ = DwmFlush();
            Thread.Sleep(100);
            PumpMessages();
            _ = DwmFlush();

            (byte B, byte G, byte R) withP1;
            (byte B, byte G, byte R) withP2;
            using (GdiCapturedFrame withFrame = service.CaptureRegion(testRect, useCaptureBlt: true))
            {
                withP1 = SamplePixel(withFrame, 70, 80);
                withP2 = SamplePixel(withFrame, 280, 80);
            }

            (byte B, byte G, byte R) withoutP1;
            (byte B, byte G, byte R) withoutP2;
            using (GdiCapturedFrame withoutFrame = service.CaptureRegion(testRect, useCaptureBlt: false))
            {
                withoutP1 = SamplePixel(withoutFrame, 70, 80);
                withoutP2 = SamplePixel(withoutFrame, 280, 80);
            }

            Console.WriteLine($"  UpdateLayeredWindow call succeeded: {ulwOk}");
            Console.WriteLine($"  Baseline BGR       : W1=({baseP1.B},{baseP1.G},{baseP1.R})  W2=({baseP2.B},{baseP2.G},{baseP2.R})");
            Console.WriteLine($"  WITH    CAPTUREBLT : W1=({withP1.B},{withP1.G},{withP1.R})  W2=({withP2.B},{withP2.G},{withP2.R})");
            Console.WriteLine($"  WITHOUT CAPTUREBLT : W1=({withoutP1.B},{withoutP1.G},{withoutP1.R})  W2=({withoutP2.B},{withoutP2.G},{withoutP2.R})");
            Console.WriteLine($"  W1 (LWA_ALPHA translucent magenta): captured WITH={withP1 != baseP1}, WITHOUT={withoutP1 != baseP1}");
            Console.WriteLine($"  W2 (ULW_ALPHA per-pixel green)    : captured WITH={withP2 != baseP2}, WITHOUT={withoutP2 != baseP2}");
        }
        finally
        {
            if (hwnd1 != nint.Zero)
            {
                _ = DestroyWindow(hwnd1);
            }

            if (hwnd2 != nint.Zero)
            {
                _ = DestroyWindow(hwnd2);
            }

            _ = UnregisterClassW(clsName, hInst);
            _ = DeleteObject(hBrush);
        }
    }

    private static bool PopulateUpdateLayeredWindow(nint hwnd, int x, int y, int width, int height)
    {
        nint screenDc = GetDC(nint.Zero);
        nint memDc = CreateCompatibleDC(screenDc);
        BitmapInfo bmi = new()
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = 0
            }
        };

        nint hDib = CreateDIBSection(memDc, ref bmi, 0, out nint bits, nint.Zero, 0);
        nint oldObj = SelectObject(memDc, hDib);
        try
        {
            byte[] pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i + 0] = 0;
                pixels[i + 1] = 220;
                pixels[i + 2] = 0;
                pixels[i + 3] = 220;
            }

            Marshal.Copy(pixels, 0, bits, pixels.Length);
            NativePoint ptDst = new() { X = x, Y = y };
            NativeSize sz = new() { Width = width, Height = height };
            NativePoint ptSrc = new() { X = 0, Y = 0 };
            BlendFunction blend = new()
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };
            return UpdateLayeredWindow(hwnd, screenDc, ref ptDst, ref sz, memDc, ref ptSrc, 0, ref blend, UlwAlpha);
        }
        finally
        {
            _ = SelectObject(memDc, oldObj);
            _ = DeleteObject(hDib);
            _ = DeleteDC(memDc);
            _ = ReleaseDC(nint.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint Size;
        public uint Style;
        public nint WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint BackgroundBrush;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public NativePoint Point;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetProcessWindowStation();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetThreadDesktop(uint dwThreadId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint hObj, int nIndex, nint pvInfo, int nLength, out int lpnLengthNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint hdc);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint hdc, nint h);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint hdc, ref BitmapInfo pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateSolidBrush(uint color);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpwcx);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateWindow(nint hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint hdcDst, ref NativePoint pptDst, ref NativeSize psize, nint hdcSrc, ref NativePoint pptSrc, uint crKey, ref BlendFunction pblend, uint dwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Msg lpMsg);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
