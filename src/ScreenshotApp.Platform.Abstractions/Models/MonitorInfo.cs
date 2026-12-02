using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Abstractions.Models;

/// <summary>
/// 表示一块物理显示器的拓扑坐标与 DPI 信息。
/// </summary>
public sealed record MonitorInfo(
    string DeviceName,
    PixelRect PhysicalBounds,
    PixelRect WorkAreaBounds,
    uint DpiX,
    uint DpiY,
    bool IsPrimary)
{
    public double ScaleX => DpiX / 96.0;

    public double ScaleY => DpiY / 96.0;
}
