using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Core.Recording;

/// <summary>
/// 动态截屏（MP4 / GIF）安全文件名模板格式化辅助：
/// 100% 复用 ExportFileNameTemplate 的占位符展开、空 {window} 折叠、路径穿越剥离与 Windows 保留设备名拦截逻辑。
/// </summary>
public static class RecordingFileNaming
{
    public const string DefaultFallbackPrefix = "SnapLoom_Rec";

    public static string GetDefaultExtension(RecordingFormat format)
    {
        return format switch
        {
            RecordingFormat.Mp4 => ".mp4",
            RecordingFormat.Gif => ".gif",
            _ => ".mp4"
        };
    }

    public static string FormatBaseName(
        string? template,
        DateTimeOffset timestamp,
        int width,
        int height,
        string? sourceWindowTitle = null)
    {
        return ExportFileNameTemplate.FormatBaseName(
            template,
            timestamp,
            width,
            height,
            sourceWindowTitle,
            RecordingPreferences.DefaultFileNameTemplate,
            DefaultFallbackPrefix);
    }

    public static string FormatFileName(
        string? template,
        RecordingFormat format,
        DateTimeOffset timestamp,
        int width,
        int height,
        string? sourceWindowTitle = null)
    {
        string baseName = FormatBaseName(template, timestamp, width, height, sourceWindowTitle);
        string extension = GetDefaultExtension(format);
        return baseName + extension;
    }

    public static string FormatSamplePreview(
        string? template,
        RecordingFormat format,
        DateTimeOffset? sampleTimestamp = null)
    {
        return FormatFileName(
            template,
            format,
            sampleTimestamp ?? DateTimeOffset.Now,
            ExportFileNameTemplate.SamplePreviewWidth,
            ExportFileNameTemplate.SamplePreviewHeight,
            ExportFileNameTemplate.SamplePreviewWindowTitle);
    }
}
