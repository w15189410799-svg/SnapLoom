using System.Text;
using ScreenshotApp.Core.Queue;

namespace ScreenshotApp.Core.Delivery;

public enum AiPathFormatMode
{
    NewLineList,
    AtMention
}

public enum PathQuotingMode
{
    /// <summary>
    /// AtMention 模式中仅当路径包含空白或引号时自动加双引号；NewLineList 模式默认不加引号。
    /// </summary>
    Auto,
    Never,
    Always
}

/// <summary>
/// 面向 Coding Agent / CLI / IDE 助手的队列文件路径格式化选项。
/// </summary>
public sealed class AiPathFormatOptions
{
    private string _newLine = "\n";
    private string _atMentionSeparator = " ";

    public AiPathFormatMode Mode { get; set; } = AiPathFormatMode.NewLineList;

    public PathQuotingMode Quoting { get; set; } = PathQuotingMode.Auto;

    public bool UseForwardSlashes { get; set; }

    public bool NormalizeToFullPath { get; set; }

    public string NewLine
    {
        get => _newLine;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _newLine = value;
        }
    }

    public string AtMentionSeparator
    {
        get => _atMentionSeparator;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _atMentionSeparator = value;
        }
    }
}

/// <summary>
/// 将连拍队列的本地绝对路径格式化为换行列表或 @path1 @path2 形式，直接喂给 CLI Agent / IDE 助手。
/// </summary>
public static class AiPathFormatter
{
    public static string Format(IReadOnlyList<StagingQueueItem> items, AiPathFormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.Count == 0)
        {
            return string.Empty;
        }

        string[] paths = new string[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            StagingQueueItem item = items[i] ?? throw new ArgumentException($"Queue item at index {i} must not be null.", nameof(items));
            paths[i] = item.FilePath;
        }

        return Format(paths, options);
    }

    public static string Format(IReadOnlyList<string> filePaths, AiPathFormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        if (filePaths.Count == 0)
        {
            return string.Empty;
        }

        AiPathFormatOptions effective = options ?? new AiPathFormatOptions();
        string separator = effective.Mode switch
        {
            AiPathFormatMode.NewLineList => effective.NewLine,
            AiPathFormatMode.AtMention => effective.AtMentionSeparator,
            _ => throw new ArgumentOutOfRangeException(nameof(options), effective.Mode, "Unsupported AI path format mode.")
        };

        StringBuilder builder = new();
        for (int i = 0; i < filePaths.Count; i++)
        {
            string rawPath = filePaths[i];
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                throw new ArgumentException($"File path at index {i} must not be null or whitespace.", nameof(filePaths));
            }

            if (i > 0)
            {
                builder.Append(separator);
            }

            string normalized = effective.NormalizeToFullPath ? Path.GetFullPath(rawPath) : rawPath;
            if (effective.UseForwardSlashes)
            {
                normalized = normalized.Replace('\\', '/');
            }

            bool shouldQuote = effective.Quoting switch
            {
                PathQuotingMode.Always => true,
                PathQuotingMode.Never => false,
                PathQuotingMode.Auto => effective.Mode == AiPathFormatMode.AtMention && NeedsQuoting(normalized),
                _ => false
            };

            if (effective.Mode == AiPathFormatMode.AtMention)
            {
                builder.Append('@');
            }

            if (shouldQuote)
            {
                builder.Append('"');
                builder.Append(normalized.Replace("\"", "\\\"", StringComparison.Ordinal));
                builder.Append('"');
            }
            else
            {
                builder.Append(normalized);
            }
        }

        return builder.ToString();
    }

    public static string FormatNewLineList(IReadOnlyList<string> filePaths)
    {
        return Format(filePaths, new AiPathFormatOptions { Mode = AiPathFormatMode.NewLineList });
    }

    public static string FormatAtMentions(IReadOnlyList<string> filePaths)
    {
        return Format(filePaths, new AiPathFormatOptions { Mode = AiPathFormatMode.AtMention });
    }

    private static bool NeedsQuoting(string path)
    {
        foreach (char c in path)
        {
            if (char.IsWhiteSpace(c) || c == '"')
            {
                return true;
            }
        }

        return false;
    }
}
