using System.Globalization;
using System.Text;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.Core.Imaging;

/// <summary>
/// 纯 Core 安全文件名模板引擎：
/// - 支持大小写敏感占位符：{yyyy}/{MM}/{dd}/{HH}/{mm}/{ss}/{yyyyMMdd}/{HHmmss}/{window}/{w}/{h}；
/// - 未知花括号原样清洗保留不崩溃；空 {window} 自动折叠相邻/尾随单个分隔符；
/// - 防路径穿越（剥离 /、\、.. 与非法字符）并拦截 Windows 保留设备名（CON/PRN/AUX/NUL/COM1..9/LPT1..9），非法/全空安全回退默认名。
/// </summary>
public static class ExportFileNameTemplate
{
    public const int MaxWindowSegmentLength = 48;
    public const int MaxFinalBaseNameLength = 160;
    public const string SamplePreviewWindowTitle = "Visual Studio Code";
    public const int SamplePreviewWidth = 1920;
    public const int SamplePreviewHeight = 1080;

    private static readonly HashSet<string> WindowsReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string FormatFileName(
        string? template,
        ExportImageFormat format,
        DateTimeOffset timestamp,
        int width,
        int height,
        string? sourceWindowTitle = null)
    {
        string baseName = FormatBaseName(template, timestamp, width, height, sourceWindowTitle);
        string extension = ImageExporter.GetDefaultExtension(format);
        return baseName + extension;
    }

    public static string FormatSamplePreview(
        string? template,
        ExportImageFormat format,
        DateTimeOffset? sampleTimestamp = null)
    {
        return FormatFileName(
            template,
            format,
            sampleTimestamp ?? DateTimeOffset.Now,
            SamplePreviewWidth,
            SamplePreviewHeight,
            SamplePreviewWindowTitle);
    }

    public static string FormatBaseName(
        string? template,
        DateTimeOffset timestamp,
        int width,
        int height,
        string? sourceWindowTitle = null)
    {
        return FormatBaseName(
            template,
            timestamp,
            width,
            height,
            sourceWindowTitle,
            ExportPreferences.DefaultFileNameTemplate,
            "SnapLoom");
    }

    internal static string FormatBaseName(
        string? template,
        DateTimeOffset timestamp,
        int width,
        int height,
        string? sourceWindowTitle,
        string fallbackTemplate,
        string fallbackPrefix)
    {
        string effectiveTemplate = ExportPreferences.NormalizeFileNameTemplate(template, fallbackTemplate);
        string sanitizedWindow = SanitizeWindowSegment(sourceWindowTitle);
        string expanded = ExpandTemplateTokens(effectiveTemplate, timestamp, Math.Max(0, width), Math.Max(0, height), sanitizedWindow);
        string safeBaseName = SanitizeExpandedBaseName(expanded);

        if (string.IsNullOrEmpty(safeBaseName) || IsWindowsReservedDeviceName(safeBaseName))
        {
            return FormatDefaultFallbackBaseName(timestamp, fallbackPrefix);
        }

        return safeBaseName;
    }

    public static string SanitizeWindowSegment(string? rawWindowTitle)
    {
        string cleaned = HistoryPrivacyFilter.SanitizeWindowTitle(rawWindowTitle);
        if (string.IsNullOrEmpty(cleaned))
        {
            return string.Empty;
        }

        StringBuilder sb = new(cleaned.Length);
        bool lastWasSpace = false;

        for (int i = 0; i < cleaned.Length; i++)
        {
            char c = cleaned[i];
            if (IsInvalidWindowsFileNameChar(c) || char.IsWhiteSpace(c))
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            sb.Append(c);
            lastWasSpace = false;
        }

        string trimmed = sb.ToString().Trim(' ', '.');
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        string truncated = CustomActionConfig.TruncateCodeUnitsSafe(trimmed, MaxWindowSegmentLength);
        return truncated.Trim(' ', '.');
    }

    public static bool IsWindowsReservedDeviceName(string? candidateBaseName)
    {
        if (string.IsNullOrWhiteSpace(candidateBaseName))
        {
            return false;
        }

        string trimmed = candidateBaseName.Trim();
        int dotIndex = trimmed.IndexOf('.');
        string stem = (dotIndex >= 0 ? trimmed[..dotIndex] : trimmed).TrimEnd(' ');
        return WindowsReservedDeviceNames.Contains(stem);
    }

    private static string ExpandTemplateTokens(
        string template,
        DateTimeOffset timestamp,
        int width,
        int height,
        string sanitizedWindow)
    {
        StringBuilder output = new(template.Length + 32);
        int i = 0;

        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                int closeIndex = template.IndexOf('}', i + 1);
                if (closeIndex > i + 1)
                {
                    string token = template.Substring(i + 1, closeIndex - i - 1);
                    if (TryResolvePlaceholder(token, timestamp, width, height, sanitizedWindow, out string value, out bool isWindowToken))
                    {
                        int nextIndex = closeIndex + 1;
                        if (isWindowToken && string.IsNullOrEmpty(value))
                        {
                            i = CollapseEmptyWindowSeparator(output, template, nextIndex);
                            continue;
                        }

                        output.Append(value);
                        i = nextIndex;
                        continue;
                    }
                }
            }

            output.Append(template[i]);
            i++;
        }

        return output.ToString();
    }

    private static bool TryResolvePlaceholder(
        string token,
        DateTimeOffset timestamp,
        int width,
        int height,
        string sanitizedWindow,
        out string value,
        out bool isWindowToken)
    {
        isWindowToken = false;
        switch (token)
        {
            case "yyyy":
                value = timestamp.ToString("yyyy", CultureInfo.InvariantCulture);
                return true;
            case "MM":
                value = timestamp.ToString("MM", CultureInfo.InvariantCulture);
                return true;
            case "dd":
                value = timestamp.ToString("dd", CultureInfo.InvariantCulture);
                return true;
            case "HH":
                value = timestamp.ToString("HH", CultureInfo.InvariantCulture);
                return true;
            case "mm":
                value = timestamp.ToString("mm", CultureInfo.InvariantCulture);
                return true;
            case "ss":
                value = timestamp.ToString("ss", CultureInfo.InvariantCulture);
                return true;
            case "yyyyMMdd":
                value = timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                return true;
            case "HHmmss":
                value = timestamp.ToString("HHmmss", CultureInfo.InvariantCulture);
                return true;
            case "w":
                value = width.ToString(CultureInfo.InvariantCulture);
                return true;
            case "h":
                value = height.ToString(CultureInfo.InvariantCulture);
                return true;
            case "window":
                isWindowToken = true;
                value = sanitizedWindow;
                return true;
            default:
                value = string.Empty;
                return false;
        }
    }

    private static int CollapseEmptyWindowSeparator(StringBuilder output, string template, int nextIndex)
    {
        bool leftIsSep = output.Length > 0 && IsTemplateSeparator(output[^1]);
        bool rightIsEnd = nextIndex >= template.Length;
        bool rightIsSep = !rightIsEnd && IsTemplateSeparator(template[nextIndex]);

        if (output.Length == 0 && rightIsSep)
        {
            return nextIndex + 1;
        }

        if (leftIsSep && rightIsSep)
        {
            return nextIndex + 1;
        }

        if (leftIsSep && rightIsEnd)
        {
            output.Length--;
        }

        return nextIndex;
    }

    private static string SanitizeExpandedBaseName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        StringBuilder sb = new(raw.Length);
        bool lastWasSpace = false;

        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (IsInvalidWindowsFileNameChar(c) || c == '\u200B' || c == '\uFEFF')
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            sb.Append(c);
            lastWasSpace = false;
        }

        string cleaned = sb.ToString();
        while (cleaned.Contains("..", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("..", string.Empty, StringComparison.Ordinal);
        }

        cleaned = cleaned.Trim(' ', '.');
        if (string.IsNullOrEmpty(cleaned))
        {
            return string.Empty;
        }

        string truncated = CustomActionConfig.TruncateCodeUnitsSafe(cleaned, MaxFinalBaseNameLength);
        return truncated.Trim(' ', '.');
    }

    private static string FormatDefaultFallbackBaseName(DateTimeOffset timestamp, string fallbackPrefix = "SnapLoom")
    {
        string prefix = string.IsNullOrWhiteSpace(fallbackPrefix) ? "SnapLoom" : fallbackPrefix;
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}_{timestamp:yyyyMMdd}_{timestamp:HHmmss}");
    }

    private static bool IsTemplateSeparator(char c) => c is '_' or '-' or ' ';

    private static bool IsInvalidWindowsFileNameChar(char c)
    {
        return c < 0x20 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';
    }
}
