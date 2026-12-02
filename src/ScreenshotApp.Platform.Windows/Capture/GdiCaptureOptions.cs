namespace ScreenshotApp.Platform.Windows.Capture;

/// <summary>
/// GDI BitBlt 抓屏配置项。
/// </summary>
public sealed record GdiCaptureOptions
{
    /// <summary>
    /// 默认不启用 CAPTUREBLT（仅使用 SRCCOPY）。
    /// Win11 26200 / 2560x1600@150% 实测：去掉 CAPTUREBLT 后中位耗时 24.02ms vs 24.30ms、P95 25.76ms vs 28.10ms，
    /// 且 DWM 合成下 LWA_ALPHA 与 ULW_ALPHA 分层透明窗均可逐像素完整捕获，同时避免光标闪烁。
    /// </summary>
    public const bool DefaultUseCaptureBlt = false;

    public bool UseCaptureBlt { get; init; } = DefaultUseCaptureBlt;

    /// <summary>
    /// 将 GDI BitBlt 返回的 32bpp 像素 Alpha 通道统一归一化为 0xFF（不透明），避免下游 BGRA32/SkiaSharp 误判透明。
    /// </summary>
    public bool NormalizeOpaqueAlpha { get; init; } = true;

    public static GdiCaptureOptions Default { get; } = new();
}
