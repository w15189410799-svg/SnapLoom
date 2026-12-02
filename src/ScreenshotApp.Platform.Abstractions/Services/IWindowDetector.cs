using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 探测当前桌面可见顶层窗口的物理像素边界（用于智能吸附选区）。
/// </summary>
public interface IWindowDetector
{
    IReadOnlyList<PixelRect> GetVisibleWindowBounds();
}
