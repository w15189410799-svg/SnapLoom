using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Monitors;

public sealed class MonitorTopologyCalculatorTests
{
    [Fact]
    public void ComputeVirtualBounds_NegativeSecondaryAndMixedDpiMonitors_PreservesNegativeOrigin()
    {
        MonitorInfo leftMonitor = new(
            DeviceName: @"\\.\DISPLAY2",
            PhysicalBounds: new PixelRect(-1920, -200, 1920, 1080),
            WorkAreaBounds: new PixelRect(-1920, -200, 1920, 1040),
            DpiX: 96,
            DpiY: 96,
            IsPrimary: false);

        MonitorInfo primaryMonitor = new(
            DeviceName: @"\\.\DISPLAY1",
            PhysicalBounds: new PixelRect(0, 0, 2560, 1600),
            WorkAreaBounds: new PixelRect(0, 0, 2560, 1528),
            DpiX: 144,
            DpiY: 144,
            IsPrimary: true);

        MonitorInfo rightMonitor = new(
            DeviceName: @"\\.\DISPLAY3",
            PhysicalBounds: new PixelRect(2560, 0, 3840, 2160),
            WorkAreaBounds: new PixelRect(2560, 0, 3840, 2080),
            DpiX: 192,
            DpiY: 192,
            IsPrimary: false);

        PixelRect virtualBounds = MonitorTopologyCalculator.ComputeVirtualBounds(
            [leftMonitor, primaryMonitor, rightMonitor]);

        Assert.Equal(new PixelRect(-1920, -200, 8320, 2360), virtualBounds);
        Assert.Equal(1.0, leftMonitor.ScaleX);
        Assert.Equal(1.5, primaryMonitor.ScaleX);
        Assert.Equal(2.0, rightMonitor.ScaleX);
    }

    [Fact]
    public void NormalizeOrder_PrimaryFirstThenLeftToRight_OrdersDeterministically()
    {
        MonitorInfo rightSecondary = new(@"\\.\DISPLAY3", new PixelRect(2560, 0, 1920, 1080), new PixelRect(2560, 0, 1920, 1040), 96, 96, false);
        MonitorInfo leftSecondary = new(@"\\.\DISPLAY2", new PixelRect(-1920, 0, 1920, 1080), new PixelRect(-1920, 0, 1920, 1040), 120, 120, false);
        MonitorInfo primary = new(@"\\.\DISPLAY1", new PixelRect(0, 0, 2560, 1600), new PixelRect(0, 0, 2560, 1528), 144, 144, true);

        IReadOnlyList<MonitorInfo> ordered = MonitorTopologyCalculator.NormalizeOrder(
            [rightSecondary, leftSecondary, primary]);

        Assert.Collection(
            ordered,
            m => Assert.Equal(@"\\.\DISPLAY1", m.DeviceName),
            m => Assert.Equal(@"\\.\DISPLAY2", m.DeviceName),
            m => Assert.Equal(@"\\.\DISPLAY3", m.DeviceName));
    }

    [Fact]
    public void ComputeVirtualBounds_EmptyList_ReturnsEmpty()
    {
        PixelRect bounds = MonitorTopologyCalculator.ComputeVirtualBounds([]);

        Assert.True(bounds.IsEmpty);
        Assert.Equal(PixelRect.Empty, bounds);
    }

    [Fact]
    public void FindMonitorContainingPoint_NegativeCoordinatesAndEdges_ReturnsExactMonitor()
    {
        MonitorInfo left = new(@"\\.\DISPLAY2", new PixelRect(-1920, 0, 1920, 1080), new PixelRect(-1920, 0, 1920, 1040), 96, 96, false);
        MonitorInfo primary = new(@"\\.\DISPLAY1", new PixelRect(0, 0, 2560, 1600), new PixelRect(0, 0, 2560, 1528), 144, 144, true);
        IReadOnlyList<MonitorInfo> monitors = [primary, left];

        Assert.Equal(@"\\.\DISPLAY2", MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, -1920, 0)?.DeviceName);
        Assert.Equal(@"\\.\DISPLAY2", MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, -1, 1079)?.DeviceName);
        Assert.Equal(@"\\.\DISPLAY1", MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, 0, 0)?.DeviceName);
        Assert.Null(MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, 2560, 0));
        Assert.Null(MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, -100, 1080));
    }
}
