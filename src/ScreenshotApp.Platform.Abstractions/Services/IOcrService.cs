namespace ScreenshotApp.Platform.Abstractions.Services;

/// <summary>
/// 本地离线 OCR 识别服务纯契约（零 WinRT / Win32 / WPF 依赖）。
/// </summary>
public interface IOcrService
{
    /// <summary>
    /// 查询当前系统离线 OCR 能力是否可用及首选语言标签（不应预热或常驻重型识别引擎）。
    /// </summary>
    OcrAvailability GetAvailability();

    /// <summary>
    /// 对输入 BGRA 像素图像执行本地离线文字识别，返回相对图像左上角 (0, 0) 的行与词物理像素坐标。
    /// </summary>
    Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default);
}
