using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.Core.Pipeline;

/// <summary>
/// 自定义动作静态/运行时校验错误码。
/// </summary>
public enum CustomActionValidationErrorCode
{
    NullConfig,
    EmptyName,
    NameTooLong,
    EmptyExecutable,
    InvalidExecutableCharacters,
    InvalidWorkingDirectory,
    TimeoutOutOfRange,
    EmbeddedFilesPlaceholderNotAllowed,
    BatBadButUnsafePlaceholder,
    BatBadButUnsafePathArgument,
    InvalidArgumentControlCharacter,
    RecordingActionCannotUseOcrPlaceholder
}

/// <summary>
/// 单条校验错误详情。
/// </summary>
public sealed record CustomActionValidationError(
    CustomActionValidationErrorCode Code,
    string Message,
    int? ArgumentIndex = null);

/// <summary>
/// 自定义动作校验结果。
/// </summary>
public sealed record CustomActionValidationResult(
    bool IsValid,
    IReadOnlyList<CustomActionValidationError> Errors)
{
    public static readonly CustomActionValidationResult Valid = new(true, []);

    public string? FirstErrorMessage => Errors.Count > 0 ? Errors[0].Message : null;
}

/// <summary>
/// 自定义本地 CLI 动作静态校验器与 CVE-2024-24576（BatBadBut）安全硬护栏。
/// </summary>
public static class CustomActionValidator
{
    private static readonly char[] BatchInjectionMetaChars = ['&', '|', '<', '>', '^', '%', '!', '"'];

    public static CustomActionValidationResult Validate(CustomActionConfig? action)
    {
        if (action is null)
        {
            return new CustomActionValidationResult(
                false,
                [new CustomActionValidationError(CustomActionValidationErrorCode.NullConfig, "动作配置不能为空。")]);
        }

        List<CustomActionValidationError> errors = [];

        if (string.IsNullOrWhiteSpace(action.Name))
        {
            errors.Add(new CustomActionValidationError(
                CustomActionValidationErrorCode.EmptyName,
                "动作名称不能为空。"));
        }
        else if (action.Name.Trim().Length > CustomActionConfig.MaxNameLength)
        {
            errors.Add(new CustomActionValidationError(
                CustomActionValidationErrorCode.NameTooLong,
                $"动作名称不能超过 {CustomActionConfig.MaxNameLength} 个字符。"));
        }

        if (string.IsNullOrWhiteSpace(action.Executable))
        {
            errors.Add(new CustomActionValidationError(
                CustomActionValidationErrorCode.EmptyExecutable,
                "可执行文件路径或命令名不能为空。"));
        }
        else if (ContainsControlChar(action.Executable))
        {
            errors.Add(new CustomActionValidationError(
                CustomActionValidationErrorCode.InvalidExecutableCharacters,
                "可执行文件路径包含非法控制字符。"));
        }

        if (!string.IsNullOrEmpty(action.WorkingDirectory) &&
            (ContainsControlChar(action.WorkingDirectory) || ContainsInvalidPathChars(action.WorkingDirectory)))
        {
            errors.Add(new CustomActionValidationError(
                CustomActionValidationErrorCode.InvalidWorkingDirectory,
                "工作目录路径包含非法字符。"));
        }

        if (action.TimeoutSeconds < CustomActionConfig.MinTimeoutSeconds ||
            action.TimeoutSeconds > CustomActionConfig.MaxTimeoutSeconds)
        {
            errors.Add(new CustomActionValidationError(
                CustomActionValidationErrorCode.TimeoutOutOfRange,
                $"超时时间必须在 {CustomActionConfig.MinTimeoutSeconds} 至 {CustomActionConfig.MaxTimeoutSeconds} 秒之间。"));
        }

        bool isBatchOrCmd = IsBatchOrCmdExecutable(action.Executable);
        IReadOnlyList<string> args = action.Arguments ?? [];

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i] ?? string.Empty;

            if (arg.Contains('\0'))
            {
                errors.Add(new CustomActionValidationError(
                    CustomActionValidationErrorCode.InvalidArgumentControlCharacter,
                    $"第 {i + 1} 项参数包含非法空字符。",
                    i));
            }

            if (arg.Contains(CustomActionPlaceholders.Files, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(arg, CustomActionPlaceholders.Files, StringComparison.Ordinal))
            {
                errors.Add(new CustomActionValidationError(
                    CustomActionValidationErrorCode.EmbeddedFilesPlaceholderNotAllowed,
                    $"第 {i + 1} 项参数非法：{CustomActionPlaceholders.Files} 必须作为独立参数项使用（例如直接填写 {CustomActionPlaceholders.Files}），禁止内嵌在参数子串中。",
                    i));
            }

            if (action.MediaScope == CustomActionMediaScope.RecordingOnly &&
                (arg.Contains(CustomActionPlaceholders.Ocr, StringComparison.Ordinal) ||
                 arg.Contains(CustomActionPlaceholders.OcrFile, StringComparison.Ordinal) ||
                 arg.Contains(CustomActionPlaceholders.MetaFile, StringComparison.Ordinal)))
            {
                errors.Add(new CustomActionValidationError(
                    CustomActionValidationErrorCode.RecordingActionCannotUseOcrPlaceholder,
                    $"仅录屏动作不支持 OCR 占位符（{CustomActionPlaceholders.Ocr}、{CustomActionPlaceholders.OcrFile}、{CustomActionPlaceholders.MetaFile}）：MP4/GIF 动态截屏不会执行静态图像 OCR。",
                    i));
            }

            if (isBatchOrCmd)
            {
                if (arg.Contains(CustomActionPlaceholders.Window, StringComparison.OrdinalIgnoreCase) ||
                    arg.Contains(CustomActionPlaceholders.Ocr, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new CustomActionValidationError(
                        CustomActionValidationErrorCode.BatBadButUnsafePlaceholder,
                        $"安全拦截（CVE-2024-24576）：目标为批处理或 cmd.exe 时，禁止在命令行参数中直接使用 {CustomActionPlaceholders.Window} 或 {CustomActionPlaceholders.Ocr}。获取窗口标题请直接读取自动注入的环境变量 SNAPLOOM_WINDOW；需要 OCR 文本时请在参数中传递 {CustomActionPlaceholders.OcrFile} 或 {CustomActionPlaceholders.MetaFile}（启用后同时会注入 SNAPLOOM_OCR_FILE / SNAPLOOM_META_FILE 环境变量）。",
                        i));
                }

                if (ContainsControlChar(arg))
                {
                    errors.Add(new CustomActionValidationError(
                        CustomActionValidationErrorCode.InvalidArgumentControlCharacter,
                        $"批处理目标的第 {i + 1} 项参数包含换行或控制字符，已拦截。",
                        i));
                }
            }
        }

        return errors.Count == 0
            ? CustomActionValidationResult.Valid
            : new CustomActionValidationResult(false, errors);
    }

    /// <summary>
    /// 检测可执行目标是否指向 .bat / .cmd / cmd.exe（忽略路径、大小写及 Windows 尾随点/空格规范化）。
    /// </summary>
    public static bool IsBatchOrCmdExecutable(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            return false;
        }

        string cleaned = executable.Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(cleaned))
        {
            return false;
        }

        int slashIndex = cleaned.LastIndexOfAny(['\\', '/']);
        string fileName = slashIndex >= 0 ? cleaned[(slashIndex + 1)..] : cleaned;
        fileName = fileName.TrimEnd('.', ' ');

        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        return fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "cmd.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "cmd", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 校验向 .bat / .cmd / cmd.exe 命令行传递的本地路径参数是否安全：
    /// 拒绝包含 &amp; | &lt; &gt; ^ % ! " 及控制字符的异常路径。
    /// </summary>
    public static bool IsSafePathForBatchCommandLine(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (char.IsControl(c))
            {
                return false;
            }

            for (int j = 0; j < BatchInjectionMetaChars.Length; j++)
            {
                if (c == BatchInjectionMetaChars[j])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool ContainsControlChar(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsControl(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsInvalidPathChars(string path)
    {
        char[] invalidChars = Path.GetInvalidPathChars();
        return path.IndexOfAny(invalidChars) >= 0;
    }
}
