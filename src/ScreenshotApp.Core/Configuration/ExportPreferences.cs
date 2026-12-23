using System.Text;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 支持的截屏导出图像格式。
/// </summary>
public enum ExportImageFormat
{
    Png = 0,
    Jpeg = 1,
    Webp = 2
}

/// <summary>
/// 多格式导出、文件名模板与静默快速保存持久化偏好（纯 net8.0，与旧版 config.json 100% 向后兼容）。
/// </summary>
public sealed record ExportPreferences
{
    public const ExportImageFormat DefaultFormatValue = ExportImageFormat.Png;
    public const int DefaultLossyQuality = 90;
    public const int MinLossyQuality = 50;
    public const int MaxLossyQuality = 100;
    public const int MaxWebpLossyQuality = 95;
    public const string DefaultFileNameTemplate = "SnapLoom_{yyyyMMdd}_{HHmmss}";
    public const int MaxFileNameTemplateLength = 120;

    private static readonly char[] ForbiddenDirectoryPathChars = ['<', '>', '"', '|', '?', '*'];

    public ExportImageFormat DefaultFormat { get; init; } = DefaultFormatValue;

    public int LossyQuality { get; init; } = DefaultLossyQuality;

    public int? JpegQuality { get; init; }

    public int? WebpQuality { get; init; }

    public string FileNameTemplate { get; init; } = DefaultFileNameTemplate;

    public string? QuickSaveDirectory { get; init; }

    public bool AutoSaveOnCopy { get; init; }

    public bool DefaultSaveToQuickSaveDirectory { get; init; }

    public int GetEffectiveJpegQuality()
    {
        return Math.Clamp(JpegQuality ?? LossyQuality, MinLossyQuality, MaxLossyQuality);
    }

    public int GetEffectiveWebpQuality()
    {
        return Math.Clamp(WebpQuality ?? LossyQuality, MinLossyQuality, MaxWebpLossyQuality);
    }

    public int GetEffectiveQuality(ExportImageFormat format)
    {
        ExportImageFormat safeFormat = Enum.IsDefined(format) ? format : DefaultFormatValue;
        return safeFormat switch
        {
            ExportImageFormat.Jpeg => GetEffectiveJpegQuality(),
            ExportImageFormat.Webp => GetEffectiveWebpQuality(),
            _ => 100
        };
    }

    public ExportPreferences Normalize()
    {
        ExportImageFormat safeFormat = Enum.IsDefined(DefaultFormat)
            ? DefaultFormat
            : DefaultFormatValue;

        int clampedQuality = Math.Clamp(LossyQuality, MinLossyQuality, MaxLossyQuality);
        int? clampedJpegQuality = JpegQuality.HasValue
            ? Math.Clamp(JpegQuality.Value, MinLossyQuality, MaxLossyQuality)
            : null;
        int? clampedWebpQuality = WebpQuality.HasValue
            ? Math.Clamp(WebpQuality.Value, MinLossyQuality, MaxWebpLossyQuality)
            : null;
        string normalizedTemplate = NormalizeFileNameTemplate(FileNameTemplate);
        string? normalizedDir = NormalizeQuickSaveDirectory(QuickSaveDirectory);

        return new ExportPreferences
        {
            DefaultFormat = safeFormat,
            LossyQuality = clampedQuality,
            JpegQuality = clampedJpegQuality,
            WebpQuality = clampedWebpQuality,
            FileNameTemplate = normalizedTemplate,
            QuickSaveDirectory = normalizedDir,
            AutoSaveOnCopy = AutoSaveOnCopy,
            DefaultSaveToQuickSaveDirectory = DefaultSaveToQuickSaveDirectory
        };
    }

    public static string NormalizeFileNameTemplate(string? rawTemplate)
    {
        return NormalizeFileNameTemplate(rawTemplate, DefaultFileNameTemplate);
    }

    public static string NormalizeFileNameTemplate(string? rawTemplate, string fallbackTemplate)
    {
        string safeFallback = string.IsNullOrWhiteSpace(fallbackTemplate)
            ? DefaultFileNameTemplate
            : fallbackTemplate.Trim();

        if (string.IsNullOrWhiteSpace(rawTemplate))
        {
            return safeFallback;
        }

        StringBuilder sb = new(Math.Min(rawTemplate.Length, MaxFileNameTemplateLength + 16));
        for (int i = 0; i < rawTemplate.Length; i++)
        {
            char c = rawTemplate[i];
            if (char.IsControl(c) || c == '\u200B' || c == '\uFEFF')
            {
                continue;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        if (string.IsNullOrEmpty(cleaned))
        {
            return safeFallback;
        }

        string truncated = CustomActionConfig.TruncateCodeUnitsSafe(cleaned, MaxFileNameTemplateLength).Trim();
        return string.IsNullOrEmpty(truncated) ? safeFallback : truncated;
    }

    public static string? NormalizeQuickSaveDirectory(string? rawDirectory)
    {
        if (string.IsNullOrWhiteSpace(rawDirectory))
        {
            return null;
        }

        string trimmed = rawDirectory.Trim();
        if (trimmed.Length == 0 || !Path.IsPathFullyQualified(trimmed))
        {
            return null;
        }

        // 拒绝 Win32 设备命名空间前缀，防止异常路径解析
        if (trimmed.StartsWith(@"\\.\", StringComparison.Ordinal)
            || trimmed.StartsWith(@"//./", StringComparison.Ordinal)
            || trimmed.StartsWith(@"\\?\", StringComparison.Ordinal)
            || trimmed.StartsWith(@"//?/", StringComparison.Ordinal))
        {
            return null;
        }

        char[] invalidPathChars = Path.GetInvalidPathChars();
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (char.IsControl(c)
                || Array.IndexOf(invalidPathChars, c) >= 0
                || Array.IndexOf(ForbiddenDirectoryPathChars, c) >= 0)
            {
                return null;
            }
        }

        try
        {
            string fullPath = Path.GetFullPath(trimmed);
            if (!Path.IsPathFullyQualified(fullPath))
            {
                return null;
            }

            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }

            // 驱动器根之后禁止再次出现冒号（阻断非法路径或 NTFS 备用数据流语法）
            if (fullPath.AsSpan(root.Length).IndexOf(':') >= 0)
            {
                return null;
            }

            return Path.TrimEndingDirectorySeparator(fullPath);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
