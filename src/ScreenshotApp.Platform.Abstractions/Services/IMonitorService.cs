using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 查询当前桌面的多显示器物理像素拓扑与 DPI 缩放信息。
/// </summary>
public interface IMonitorService
{
    IReadOnlyList<MonitorInfo> GetMonitors();

    PixelRect GetVirtualScreenBounds();
}
