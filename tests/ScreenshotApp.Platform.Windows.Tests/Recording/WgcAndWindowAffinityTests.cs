using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Recording;

[Collection("MediaResources")]
public sealed partial class WgcAndWindowAffinityTests
{
    private const uint WsPopup = 0x80000000u;

    [Fact]
    public void TryResolveMonitorCrop_AlignsEvenDimensions_AndSupportsNegativeSecondaryMonitor()
    {
        MonitorSurfaceInfo[] monitors =
        [
            new MonitorSurfaceInfo(new nint(100), new PixelRect(-1920, 0, 1920, 1080)),
            new MonitorSurfaceInfo(new nint(200), new PixelRect(0, 0, 2560, 1440))
        ];

        // 负坐标副屏选区 + 奇数宽高向下偶数对齐
        bool okLeft = WgcInterop.TryResolveMonitorCrop(
            new RecordingRegion(-1000, 120, 301, 201),
            monitors,
            out ResolvedMonitorCrop leftCrop);
        Assert.True(okLeft);
        Assert.Equal(new nint(100), leftCrop.HMonitor);
        Assert.Equal(920, leftCrop.CropX);
        Assert.Equal(120, leftCrop.CropY);
        Assert.Equal(300, leftCrop.Width);
        Assert.Equal(200, leftCrop.Height);

        // 跨屏选区应归属重叠面积更大的显示器
        bool okSpan = WgcInterop.TryResolveMonitorCrop(
            new RecordingRegion(-50, 100, 350, 200),
            monitors,
            out ResolvedMonitorCrop spanCrop);
        Assert.True(okSpan);
        Assert.Equal(new nint(200), spanCrop.HMonitor);
        Assert.Equal(0, spanCrop.CropX);
        Assert.Equal(100, spanCrop.CropY);
        Assert.Equal(300, spanCrop.Width);
        Assert.Equal(200, spanCrop.Height);
    }

    [Fact]
    public void TryResolveMonitorCrop_RejectsOutOfBoundsAndTinyOverlap()
    {
        MonitorSurfaceInfo[] monitors =
        [
            new MonitorSurfaceInfo(new nint(200), new PixelRect(0, 0, 1920, 1080))
        ];

        Assert.False(WgcInterop.TryResolveMonitorCrop(new RecordingRegion(50000, 50000, 200, 200), monitors, out _));
        Assert.False(WgcInterop.TryResolveMonitorCrop(new RecordingRegion(1919, 0, 100, 100), monitors, out _));
        Assert.False(WgcInterop.TryResolveMonitorCrop(new RecordingRegion(0, 0, 0, 100), monitors, out _));
    }

    [Fact]
    public void WgcRegionCaptureSession_RejectsInvalidAndOutOfBounds_WithZeroResourceLeak()
    {
        RecordingOperationException invalid = Assert.Throws<RecordingOperationException>(
            () => new WgcRegionCaptureSession(new RecordingRegion(0, 0, 0, 100)));
        Assert.Equal(RecordingErrorCode.InvalidRequest, invalid.ErrorCode);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);

        RecordingOperationException oob = Assert.Throws<RecordingOperationException>(
            () => new WgcRegionCaptureSession(new RecordingRegion(900_000, 900_000, 200, 200)));
        Assert.Equal(RecordingErrorCode.RegionOutOfBounds, oob.ErrorCode);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void WgcRegionCaptureSession_ShortLifecycleOrHeadlessFallback_NeverLeaksNativeResources()
    {
        IReadOnlyList<MonitorSurfaceInfo> monitors = WgcInterop.EnumerateMonitorSurfaces();
        if (monitors.Count == 0)
        {
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
            return;
        }

        MonitorSurfaceInfo mon = monitors[0];
        int w = Math.Min(64, mon.Bounds.Width & ~1);
        int h = Math.Min(64, mon.Bounds.Height & ~1);
        if (w < 2 || h < 2)
        {
            return;
        }

        RecordingRegion region = new(mon.Bounds.X, mon.Bounds.Y, w, h);
        try
        {
            using WgcRegionCaptureSession session = new(region, captureCursor: true);
            Assert.Equal(w, session.Width);
            Assert.Equal(h, session.Height);
            session.Start();
            Thread.Sleep(80);
        }
        catch (RecordingOperationException ex)
        {
            // CI 隔离会话或无合成桌面下允许 CaptureAccessDenied，但严禁泄漏句柄
            Assert.Equal(RecordingErrorCode.CaptureAccessDenied, ex.ErrorCode);
        }

        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void TrySetExcludeFromCapture_BoolOverload_HandlesInvalidAndRealWindowSafely()
    {
        Assert.False(Win32WindowHelper.TrySetExcludeFromCapture(nint.Zero, exclude: true));
        Assert.False(Win32WindowHelper.TrySetExcludeFromCapture(nint.Zero, exclude: false));
        Assert.False(Win32WindowHelper.TrySetExcludeFromCapture(new nint(0x123456), exclude: true));

        nint hwnd = CreateWindowExW(
            0,
            "STATIC",
            "SnapLoom_AffinityOverloadTest",
            WsPopup,
            100,
            100,
            120,
            80,
            nint.Zero,
            nint.Zero,
            nint.Zero,
            nint.Zero);
        Assert.NotEqual(nint.Zero, hwnd);

        try
        {
            bool excluded = Win32WindowHelper.TrySetExcludeFromCapture(hwnd, exclude: true);
            Assert.Equal(excluded, Win32WindowHelper.IsExcludedFromCapture(hwnd));

            if (excluded)
            {
                Assert.True(Win32WindowHelper.TrySetExcludeFromCapture(hwnd, exclude: false));
                Assert.False(Win32WindowHelper.IsExcludedFromCapture(hwnd));
            }
        }
        finally
        {
            _ = DestroyWindow(hwnd);
        }
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hWnd);
}
