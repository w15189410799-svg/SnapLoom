using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 截屏前枚举的可探测顶层窗口目标快照（含最大化/全屏前景应用，按 Z-order 自顶向下排序）。
/// </summary>
public sealed record WindowProbeTarget(
    nint WindowHandle,
    string ClassName,
    PixelRect VisibleBounds,
    bool IsFullscreenWindow);

/// <summary>
/// 单个物理光标坐标的子区域异步探测结果。
/// <see cref="HierarchyRects"/> 按由内到外（innermost → outermost）排序。
/// </summary>
public sealed record SubRegionProbeResult(
    int QueryX,
    int QueryY,
    PixelRect WindowBounds,
    bool IsFullscreenWindow,
    IReadOnlyList<PixelRect> HierarchyRects);

/// <summary>
/// 截屏会话级子区域异步探测会话：单槽最新位置覆盖合并、退出即销毁后台资源。
/// </summary>
public interface ISubRegionProbeSession : IDisposable
{
    void RequestProbe(int physicalX, int physicalY, Action<SubRegionProbeResult> onResult);
}

/// <summary>
/// 窗口内部子区域探测器抽象（纯 net8.0 契约，零 Win32 / COM / WPF 依赖）。
/// </summary>
public interface ISubRegionDetector
{
    IReadOnlyList<WindowProbeTarget> CaptureProbeTargets();

    ISubRegionProbeSession CreateSession(IReadOnlyList<WindowProbeTarget> targets);
}
