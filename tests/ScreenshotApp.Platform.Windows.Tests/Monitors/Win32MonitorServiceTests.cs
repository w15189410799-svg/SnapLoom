using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Monitors;

public sealed class Win32MonitorServiceTests
{
    [Fact]
    public void GetMonitors_ReturnsAtLeastOneValidMonitorWithPrimaryAndValidDpi()
    {
        Win32MonitorService service = new();

        IReadOnlyList<MonitorInfo> monitors = service.GetMonitors();

        Assert.NotEmpty(monitors);
        Assert.Single(monitors, static m => m.IsPrimary);
        Assert.True(monitors[0].IsPrimary);

        foreach (MonitorInfo monitor in monitors)
        {
            Assert.False(string.IsNullOrWhiteSpace(monitor.DeviceName));
            Assert.False(monitor.PhysicalBounds.IsEmpty);
            Assert.False(monitor.WorkAreaBounds.IsEmpty);
            Assert.True(monitor.DpiX >= 96u);
            Assert.True(monitor.DpiY >= 96u);
            Assert.True(monitor.WorkAreaBounds.Left >= monitor.PhysicalBounds.Left);
            Assert.True(monitor.WorkAreaBounds.Top >= monitor.PhysicalBounds.Top);
            Assert.True(monitor.WorkAreaBounds.Right <= monitor.PhysicalBounds.Right);
            Assert.True(monitor.WorkAreaBounds.Bottom <= monitor.PhysicalBounds.Bottom);
        }
    }

    [Fact]
    public void GetVirtualScreenBounds_MatchesUnionOfEnumeratedMonitors()
    {
        Win32MonitorService service = new();

        IReadOnlyList<MonitorInfo> monitors = service.GetMonitors();
        PixelRect expectedUnion = MonitorTopologyCalculator.ComputeVirtualBounds(monitors);
        PixelRect actualVirtualBounds = service.GetVirtualScreenBounds();

        Assert.False(actualVirtualBounds.IsEmpty);
        Assert.Equal(expectedUnion, actualVirtualBounds);
    }
}
