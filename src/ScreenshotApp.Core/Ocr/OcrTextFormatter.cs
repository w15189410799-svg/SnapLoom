using System.Text;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 将本地离线 OCR 识别结果排版为干净剪贴板纯文本：
/// 自动剔除 Windows 中文 OCR 在 CJK 汉字之间及中文与中文标点之间注入的多余单空格，
/// 同时完整保留英文/数字词间距与多行结构。
/// </summary>
public static class OcrTextFormatter
{
    public static string Format(OcrRecognitionResult? result, string? lineSeparator = null)
    {
        return OcrLayoutTextFormatter.Format(result, lineSeparator);
    }

    public static string FormatLine(string? rawLine)
    {
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return string.Empty;
        }

        string trimmed = rawLine.Trim();
        if (trimmed.Length <= 1)
        {
            return trimmed;
        }

        StringBuilder builder = new(trimmed.Length);
        for (int i = 0; i < trimmed.Length; i++)
        {
            char current = trimmed[i];
            if (current == ' ' &&
                i > 0 &&
                i + 1 < trimmed.Length &&
                trimmed[i - 1] != ' ' &&
                trimmed[i + 1] != ' ' &&
                ShouldRemoveSingleSpace(trimmed[i - 1], trimmed[i + 1]))
            {
                continue;
            }

            builder.Append(current);
        }

        return builder.ToString();
    }

    internal static string ResolveRawLineText(OcrLine line)
    {
        if (!string.IsNullOrWhiteSpace(line.Text))
        {
            return line.Text;
        }

        if (line.Words.Count == 0)
        {
            return string.Empty;
        }

        List<string> parts = new(line.Words.Count);
        for (int i = 0; i < line.Words.Count; i++)
        {
            string wordText = line.Words[i].Text?.Trim() ?? string.Empty;
            if (wordText.Length > 0)
            {
                parts.Add(wordText);
            }
        }

        return parts.Count == 0 ? string.Empty : string.Join(' ', parts);
    }

    internal static bool ShouldRemoveSingleSpace(char previous, char next)
    {
        bool prevCjk = IsCjkCharacter(previous);
        bool nextCjk = IsCjkCharacter(next);
        if (prevCjk && nextCjk)
        {
            return true;
        }

        bool prevFullwidthPunct = IsFullwidthCjkPunctuation(previous);
        bool nextFullwidthPunct = IsFullwidthCjkPunctuation(next);
        if (prevFullwidthPunct || nextFullwidthPunct)
        {
            return true;
        }

        bool prevSharedPunct = IsSharedCjkPunctuation(previous);
        bool nextSharedPunct = IsSharedCjkPunctuation(next);
        return (prevCjk && nextSharedPunct) ||
               (prevSharedPunct && nextCjk) ||
               (prevSharedPunct && nextSharedPunct);
    }

    internal static bool IsCjkCharacter(char c)
    {
        return (c >= '\u4E00' && c <= '\u9FFF') ||
               (c >= '\u3400' && c <= '\u4DBF') ||
               (c >= '\uF900' && c <= '\uFAFF') ||
               (c >= '\u3040' && c <= '\u30FF') ||
               (c >= '\u2E80' && c <= '\u2FDF');
    }

    internal static bool IsFullwidthCjkPunctuation(char c)
    {
        return (c >= '\u3001' && c <= '\u303F') ||
               (c >= '\uFF01' && c <= '\uFF0F') ||
               (c >= '\uFF1A' && c <= '\uFF20') ||
               (c >= '\uFF3B' && c <= '\uFF40') ||
               (c >= '\uFF5B' && c <= '\uFF65');
    }

    private static bool IsSharedCjkPunctuation(char c)
    {
        return c is '\u2018' or '\u2019' or '\u201C' or '\u201D' or '\u2026' or '\u2014' or '\u00B7';
    }
}
