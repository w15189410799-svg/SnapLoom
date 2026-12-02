namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 平台滚动输入与物理光标读写契约（零 Win32/WPF 依赖，支持测试替身注入）。
/// </summary>
public interface IScrollInputService
{
    /// <summary>标准滚轮单格增量（Win32 WHEEL_DELTA = 120）。</summary>
    public const int WheelDeltaUnit = 120;

    /// <summary>读取当前鼠标指针的真实物理像素坐标（Per-Monitor V2 感知）。</summary>
    bool TryGetPhysicalCursorPosition(out int physicalX, out int physicalY);

    /// <summary>将鼠标指针定位至指定真实物理像素坐标（支持负坐标副屏）。</summary>
    bool TrySetPhysicalCursorPosition(int physicalX, int physicalY);

    /// <summary>
    /// 发送垂直滚轮脉冲：负值向下滚动（如 -240），正值向上滚动。
    /// </summary>
    bool SendVerticalWheel(int wheelDelta);
}
