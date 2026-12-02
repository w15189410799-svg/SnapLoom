using System.Text;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.Core.Pipeline;

/// <summary>
/// 自定义本地 CLI 后处理管道支持的占位符定义与纯文本/路径安全规范化工具。
/// </summary>
public static class CustomActionPlaceholders
{
    public const string File = "{file}";
    public const string Files = "{files}";
    public const string Dir = "{dir}";
    public const string Window = "{window}";
    public const string Ocr = "{ocr}";
    public const string OcrFile = "{ocr_file}";
    public const string MetaFile = "{meta_file}";

    public const int MaxWindowTitleLength = 256;

    /// <summary>
    /// 仅当动作配置实际引用了 {ocr} / {ocr_file} / {meta_file} 时返回 true，
    /// 供编排器懒执行离线 OCR，绝不无故拖慢普通动作。
    /// </summary>
    public static bool RequiresOcr(CustomActionConfig? action)
    {
        if (action?.Arguments is null || action.Arguments.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < action.Arguments.Count; i++)
        {
            string? arg = action.Arguments[i];
            if (string.IsNullOrEmpty(arg))
            {
                continue;
            }

            if (arg.Contains(Ocr, StringComparison.Ordinal) ||
                arg.Contains(OcrFile, StringComparison.Ordinal) ||
                arg.Contains(MetaFile, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool RequiresOcrFile(CustomActionConfig? action)
    {
        return ContainsToken(action, OcrFile);
    }

    public static bool RequiresMetaFile(CustomActionConfig? action)
    {
        return ContainsToken(action, MetaFile);
    }

    /// <summary>
    /// 净化不可信前台窗口标题：剥离 \r \n \0 及所有控制字符，首尾去空并截断 ≤ 256 字符（代理对安全）。
    /// </summary>
    public static string SanitizeWindowTitle(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return string.Empty;
        }

        StringBuilder sb = new(Math.Min(rawTitle.Length, MaxWindowTitleLength + 16));
        for (int i = 0; i < rawTitle.Length; i++)
        {
            char c = rawTitle[i];
            if (char.IsControl(c))
            {
                continue;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        return CustomActionConfig.TruncateCodeUnitsSafe(cleaned, MaxWindowTitleLength);
    }

    /// <summary>
    /// 从图片文件路径提取并规范化所在目录：剥离尾部反斜杠（防 Windows 命令行尾 \ 转义双引号坑），
    /// 同时保留盘符根目录（如 C:\）或 UNC 根目录。
    /// </summary>
    public static string NormalizeDirectoryPath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return string.Empty;
        }

        string trimmed = filePath.Trim();
        string? directory = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(directory))
        {
            return string.Empty;
        }

        return TrimTrailingSeparatorsPreservingRoot(directory);
    }

    /// <summary>
    /// 规范化目录路径字符串，剥离非根目录尾部的 \ 与 /。
    /// </summary>
    public static string TrimTrailingSeparatorsPreservingRoot(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return string.Empty;
        }

        string current = directoryPath.Trim();
        string? root = Path.GetPathRoot(current);

        while (current.Length > 0 && (current[^1] == '\\' || current[^1] == '/'))
        {
            if (!string.IsNullOrEmpty(root) && string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            string trimmed = current[..^1];
            if (!string.IsNullOrEmpty(root) &&
                root.Length == current.Length &&
                string.Equals(trimmed + "\\", root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            // 兼容形如 "C:\\" 连续反斜杠根目录，收敛回 "C:\"
            if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsAsciiLetter(trimmed[0]))
            {
                return trimmed + "\\";
            }

            current = trimmed;
        }

        // 若剥离后恰好是形如 "C:" 的盘符，补回根目录反斜杠 "C:\"
        if (current.Length == 2 && current[1] == ':' && char.IsAsciiLetter(current[0]))
        {
            return current + "\\";
        }

        return current;
    }

    private static bool ContainsToken(CustomActionConfig? action, string token)
    {
        if (action?.Arguments is null || action.Arguments.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < action.Arguments.Count; i++)
        {
            string? arg = action.Arguments[i];
            if (!string.IsNullOrEmpty(arg) && arg.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
