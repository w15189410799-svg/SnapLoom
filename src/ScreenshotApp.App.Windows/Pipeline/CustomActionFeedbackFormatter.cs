using System.Globalization;
using System.IO;
using System.Text;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows.Pipeline;

/// <summary>
/// 自定义动作非模态反馈消息模型（供托盘气泡或胶囊内联提示统一消费）。
/// </summary>
public sealed record CustomActionFeedbackNotice(
    string Title,
    string Message,
    TrayBalloonIcon Icon,
    bool IsError);

/// <summary>
/// 自定义本地 CLI 动作执行结果的轻量化摘要格式化器（stderr 首行截断 ≤ 180 字，绝不弹模态框）。
/// </summary>
public static class CustomActionFeedbackFormatter
{
    public const int MaxStderrSummaryLength = 180;

    public static string ExtractStderrFirstLineSummary(string? stderr, int maxLength = MaxStderrSummaryLength)
    {
        if (string.IsNullOrWhiteSpace(stderr) || maxLength <= 0)
        {
            return string.Empty;
        }

        string firstLine = string.Empty;
        using (StringReader reader = new(stderr))
        {
            while (reader.ReadLine() is { } line)
            {
                string cleaned = SanitizeLine(line);
                if (!string.IsNullOrEmpty(cleaned))
                {
                    firstLine = cleaned;
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(firstLine))
        {
            return string.Empty;
        }

        if (firstLine.Length <= maxLength)
        {
            return firstLine;
        }

        int cut = Math.Max(1, maxLength - 1);
        if (cut > 0 && char.IsHighSurrogate(firstLine[cut - 1]))
        {
            cut--;
        }

        return firstLine[..cut].TrimEnd() + "…";
    }

    public static CustomActionFeedbackNotice FormatSuccessNotice(
        string actionName,
        bool copiedToClipboard,
        bool clipboardWriteFailed,
        bool outputTruncated)
    {
        string safeName = NormalizeDisplayName(actionName);

        if (clipboardWriteFailed)
        {
            return new CustomActionFeedbackNotice(
                Title: $"动作「{safeName}」已完成",
                Message: "命令执行成功，但剪贴板当前被占用，未能写入输出结果。",
                Icon: TrayBalloonIcon.Warning,
                IsError: true);
        }

        if (copiedToClipboard)
        {
            string suffix = outputTruncated ? "（输出超过 2 MB 已截断）" : string.Empty;
            return new CustomActionFeedbackNotice(
                Title: $"动作「{safeName}」已完成",
                Message: $"输出已复制到剪贴板{suffix}。",
                Icon: TrayBalloonIcon.Info,
                IsError: false);
        }

        return new CustomActionFeedbackNotice(
            Title: $"动作「{safeName}」已完成",
            Message: "本地 CLI 后处理已执行成功。",
            Icon: TrayBalloonIcon.Info,
            IsError: false);
    }

    public static CustomActionFeedbackNotice FormatFailureNotice(
        CustomActionConfig action,
        CustomActionExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(result);

        string safeName = NormalizeDisplayName(action.Name);
        string stderrSummary = ExtractStderrFirstLineSummary(result.StandardError);

        return result.Status switch
        {
            CustomActionExecutionStatus.TimedOut => new CustomActionFeedbackNotice(
                Title: $"动作「{safeName}」超时",
                Message: string.IsNullOrEmpty(stderrSummary)
                    ? string.Create(CultureInfo.InvariantCulture, $"已超过 {action.TimeoutSeconds} 秒并终止子进程。")
                    : string.Create(CultureInfo.InvariantCulture, $"已超过 {action.TimeoutSeconds} 秒并终止子进程：{stderrSummary}"),
                Icon: TrayBalloonIcon.Warning,
                IsError: true),

            CustomActionExecutionStatus.ExecutableNotFound => new CustomActionFeedbackNotice(
                Title: $"动作「{safeName}」启动失败",
                Message: $"找不到可执行程序「{action.Executable}」，请检查路径或系统 PATH。",
                Icon: TrayBalloonIcon.Error,
                IsError: true),

            CustomActionExecutionStatus.ConcurrencyLimitReached => new CustomActionFeedbackNotice(
                Title: $"动作「{safeName}」繁忙",
                Message: "当前并行执行的自定义动作已达上限，请稍候重试。",
                Icon: TrayBalloonIcon.Info,
                IsError: true),

            CustomActionExecutionStatus.StartFailed => new CustomActionFeedbackNotice(
                Title: $"动作「{safeName}」启动失败",
                Message: TruncateSummary(string.IsNullOrWhiteSpace(result.ErrorMessage) ? "进程启动失败。" : result.ErrorMessage!),
                Icon: TrayBalloonIcon.Error,
                IsError: true),

            CustomActionExecutionStatus.Cancelled => new CustomActionFeedbackNotice(
                Title: $"动作「{safeName}」已取消",
                Message: "外部后处理任务已中止。",
                Icon: TrayBalloonIcon.Info,
                IsError: false),

            _ => FormatNonZeroExitNotice(safeName, result.ExitCode, stderrSummary)
        };
    }

    private static CustomActionFeedbackNotice FormatNonZeroExitNotice(
        string safeName,
        int? exitCode,
        string stderrSummary)
    {
        string codeText = exitCode.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"退出码 {exitCode.Value}")
            : "非零退出";

        string message = string.IsNullOrEmpty(stderrSummary)
            ? $"{safeName} 执行失败（{codeText}）。"
            : $"{safeName} 执行失败（{codeText}）：{stderrSummary}";

        return new CustomActionFeedbackNotice(
            Title: $"动作「{safeName}」失败",
            Message: message,
            Icon: TrayBalloonIcon.Warning,
            IsError: true);
    }

    private static string NormalizeDisplayName(string? name)
    {
        string trimmed = string.IsNullOrWhiteSpace(name) ? "自定义动作" : name.Trim();
        return trimmed.Length > CustomActionConfig.MaxNameLength
            ? trimmed[..CustomActionConfig.MaxNameLength]
            : trimmed;
    }

    private static string TruncateSummary(string raw)
    {
        return ExtractStderrFirstLineSummary(raw, MaxStderrSummaryLength);
    }

    private static string SanitizeLine(string line)
    {
        StringBuilder sb = new(line.Length);
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (char.IsControl(c))
            {
                if (c == '\t')
                {
                    sb.Append(' ');
                }

                continue;
            }

            sb.Append(c);
        }

        return sb.ToString().Trim();
    }
}
