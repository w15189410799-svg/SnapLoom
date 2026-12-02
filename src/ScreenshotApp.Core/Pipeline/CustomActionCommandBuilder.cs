using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Pipeline;

/// <summary>
/// 自定义动作本次触发模式（用于 meta_file JSON 字段 mode）。
/// </summary>
public enum CustomActionExecutionMode
{
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Domain execution mode name matching meta_file schema.")]
    Single,
    Queue
}

/// <summary>
/// 自定义动作构建时的运行时上下文输入。
/// </summary>
public sealed record CustomActionContext
{
    public required IReadOnlyList<string> Files { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public string? SourceWindowTitle { get; init; }

    public string? OcrText { get; init; }

    public DateTimeOffset CapturedAt { get; init; } = DateTimeOffset.UtcNow;

    public CustomActionExecutionMode Mode { get; init; } = CustomActionExecutionMode.Single;

    public string? OcrFilePath { get; init; }

    public string? MetaFilePath { get; init; }
}

/// <summary>
/// 落盘至 {meta_file} 的结构化 UTF-8 无 BOM JSON 上下文模型。
/// </summary>
public sealed record CustomActionMetaPayload
{
    [JsonPropertyName("file")]
    public required string File { get; init; }

    [JsonPropertyName("files")]
    public required IReadOnlyList<string> Files { get; init; }

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("source_window")]
    public string SourceWindow { get; init; } = string.Empty;

    [JsonPropertyName("ocr_text")]
    public string OcrText { get; init; } = string.Empty;

    [JsonPropertyName("captured_at")]
    public string CapturedAt { get; init; } = string.Empty;

    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "single";
}

/// <summary>
/// 命令构建结果：成功时提供可直接交由 ICustomActionRunner 执行的强类型请求。
/// </summary>
public sealed record CustomActionBuildResult(
    bool Succeeded,
    CustomActionExecutionRequest? Request,
    string? ErrorMessage)
{
    public static CustomActionBuildResult Fail(string errorMessage) => new(false, null, errorMessage);

    public static CustomActionBuildResult Success(CustomActionExecutionRequest request) => new(true, request, null);
}

/// <summary>
/// 占位符安全单趟展开器（支持 {files} 参数数组展开、{dir} 尾反斜杠防转义、{window} 净化、
/// BatBadBut 路径注入检查及 {ocr_file}/{meta_file} 临时上下文规格生成）。
/// </summary>
public static class CustomActionCommandBuilder
{
    private static readonly JsonSerializerOptions MetaJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static CustomActionBuildResult Build(CustomActionConfig action, CustomActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        CustomActionValidationResult validation = CustomActionValidator.Validate(action);
        if (!validation.IsValid)
        {
            return CustomActionBuildResult.Fail(validation.FirstErrorMessage ?? "动作配置校验失败。");
        }

        if (context.Files is null || context.Files.Count == 0)
        {
            return CustomActionBuildResult.Fail("没有可传递给自定义动作的图片文件。");
        }

        List<string> normalizedFiles = new(context.Files.Count);
        for (int i = 0; i < context.Files.Count; i++)
        {
            string? file = context.Files[i];
            if (string.IsNullOrWhiteSpace(file))
            {
                return CustomActionBuildResult.Fail("图片文件路径列表包含空路径。");
            }

            normalizedFiles.Add(file.Trim());
        }

        string primaryFile = normalizedFiles[0];
        string directoryPath = CustomActionPlaceholders.NormalizeDirectoryPath(primaryFile);
        string sanitizedWindow = CustomActionPlaceholders.SanitizeWindowTitle(context.SourceWindowTitle);
        string ocrText = context.OcrText ?? string.Empty;

        bool requiresOcrFile = CustomActionPlaceholders.RequiresOcrFile(action);
        bool requiresMetaFile = CustomActionPlaceholders.RequiresMetaFile(action);
        string? ocrFilePath = string.IsNullOrWhiteSpace(context.OcrFilePath) ? null : context.OcrFilePath.Trim();
        string? metaFilePath = string.IsNullOrWhiteSpace(context.MetaFilePath) ? null : context.MetaFilePath.Trim();

        if (requiresOcrFile && string.IsNullOrEmpty(ocrFilePath))
        {
            return CustomActionBuildResult.Fail("动作引用了 {ocr_file}，但未提供临时 OCR 文件路径。");
        }

        if (requiresMetaFile && string.IsNullOrEmpty(metaFilePath))
        {
            return CustomActionBuildResult.Fail("动作引用了 {meta_file}，但未提供临时元数据文件路径。");
        }

        bool isBatchOrCmd = CustomActionValidator.IsBatchOrCmdExecutable(action.Executable);
        if (isBatchOrCmd)
        {
            string? batchPathError = ValidateBatchPaths(
                action,
                normalizedFiles,
                directoryPath,
                ocrFilePath,
                metaFilePath);
            if (batchPathError is not null)
            {
                return CustomActionBuildResult.Fail(batchPathError);
            }
        }

        List<string> expandedArguments = ExpandArguments(
            action.Arguments ?? [],
            primaryFile,
            normalizedFiles,
            directoryPath,
            sanitizedWindow,
            ocrText,
            ocrFilePath ?? string.Empty,
            metaFilePath ?? string.Empty);

        Dictionary<string, string> env = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PYTHONUTF8"] = "1",
            ["PYTHONIOENCODING"] = "utf-8",
            ["SNAPLOOM_FILE"] = primaryFile,
            ["SNAPLOOM_DIR"] = directoryPath,
            ["SNAPLOOM_WINDOW"] = sanitizedWindow,
            ["SNAPLOOM_COUNT"] = normalizedFiles.Count.ToString(CultureInfo.InvariantCulture)
        };

        List<CustomActionTempFileSpec> tempFiles = [];
        if (requiresOcrFile && !string.IsNullOrEmpty(ocrFilePath))
        {
            env["SNAPLOOM_OCR_FILE"] = ocrFilePath;
            tempFiles.Add(new CustomActionTempFileSpec(ocrFilePath, ocrText));
        }

        if (requiresMetaFile && !string.IsNullOrEmpty(metaFilePath))
        {
            env["SNAPLOOM_META_FILE"] = metaFilePath;
            string metaJson = SerializeMetaJson(new CustomActionMetaPayload
            {
                File = primaryFile,
                Files = normalizedFiles,
                Width = context.Width,
                Height = context.Height,
                SourceWindow = sanitizedWindow,
                OcrText = ocrText,
                CapturedAt = context.CapturedAt.ToString("O", CultureInfo.InvariantCulture),
                Mode = context.Mode == CustomActionExecutionMode.Queue ? "queue" : "single"
            });
            tempFiles.Add(new CustomActionTempFileSpec(metaFilePath, metaJson));
        }

        string? workingDir = string.IsNullOrWhiteSpace(action.WorkingDirectory)
            ? null
            : ExpandSingleTokenPass(
                action.WorkingDirectory.Trim(),
                primaryFile,
                directoryPath,
                sanitizedWindow,
                ocrText,
                ocrFilePath ?? string.Empty,
                metaFilePath ?? string.Empty);

        CustomActionExecutionRequest request = new()
        {
            Executable = action.Executable.Trim(),
            Arguments = expandedArguments,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? null : workingDir,
            EnvironmentVariables = env,
            OutputEncoding = Enum.IsDefined(action.OutputEncoding)
                ? action.OutputEncoding
                : CustomActionOutputEncoding.Utf8,
            Timeout = TimeSpan.FromSeconds(
                Math.Clamp(action.TimeoutSeconds, CustomActionConfig.MinTimeoutSeconds, CustomActionConfig.MaxTimeoutSeconds)),
            TempFiles = tempFiles
        };

        return CustomActionBuildResult.Success(request);
    }

    public static string SerializeMetaJson(CustomActionMetaPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return JsonSerializer.Serialize(payload, MetaJsonOptions);
    }

    private static string? ValidateBatchPaths(
        CustomActionConfig action,
        IReadOnlyList<string> files,
        string directoryPath,
        string? ocrFilePath,
        string? metaFilePath)
    {
        IReadOnlyList<string> args = action.Arguments ?? [];
        bool usesFile = false;
        bool usesFiles = false;
        bool usesDir = false;
        bool usesOcrFile = false;
        bool usesMetaFile = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i] ?? string.Empty;
            if (arg.Contains(CustomActionPlaceholders.File, StringComparison.Ordinal))
            {
                usesFile = true;
            }

            if (string.Equals(arg, CustomActionPlaceholders.Files, StringComparison.Ordinal))
            {
                usesFiles = true;
            }

            if (arg.Contains(CustomActionPlaceholders.Dir, StringComparison.Ordinal))
            {
                usesDir = true;
            }

            if (arg.Contains(CustomActionPlaceholders.OcrFile, StringComparison.Ordinal))
            {
                usesOcrFile = true;
            }

            if (arg.Contains(CustomActionPlaceholders.MetaFile, StringComparison.Ordinal))
            {
                usesMetaFile = true;
            }
        }

        if (usesFile && !CustomActionValidator.IsSafePathForBatchCommandLine(files[0]))
        {
            return "安全拦截（CVE-2024-24576）：图片路径包含批处理命令注入元字符（& | < > ^ % ! \"），已拒绝传递给 .bat/.cmd。";
        }

        if (usesFiles)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (!CustomActionValidator.IsSafePathForBatchCommandLine(files[i]))
                {
                    return "安全拦截（CVE-2024-24576）：队列图片路径包含批处理命令注入元字符（& | < > ^ % ! \"），已拒绝传递给 .bat/.cmd。";
                }
            }
        }

        if (usesDir && !CustomActionValidator.IsSafePathForBatchCommandLine(directoryPath))
        {
            return "安全拦截（CVE-2024-24576）：图片目录路径包含批处理命令注入元字符，已拒绝传递给 .bat/.cmd。";
        }

        if (usesOcrFile && !CustomActionValidator.IsSafePathForBatchCommandLine(ocrFilePath))
        {
            return "安全拦截（CVE-2024-24576）：临时 OCR 文件路径包含批处理命令注入元字符，已拒绝传递给 .bat/.cmd。";
        }

        if (usesMetaFile && !CustomActionValidator.IsSafePathForBatchCommandLine(metaFilePath))
        {
            return "安全拦截（CVE-2024-24576）：临时元数据文件路径包含批处理命令注入元字符，已拒绝传递给 .bat/.cmd。";
        }

        return null;
    }

    private static List<string> ExpandArguments(
        IReadOnlyList<string> rawArguments,
        string primaryFile,
        IReadOnlyList<string> files,
        string directoryPath,
        string sanitizedWindow,
        string ocrText,
        string ocrFilePath,
        string metaFilePath)
    {
        List<string> result = new(rawArguments.Count + files.Count);
        for (int i = 0; i < rawArguments.Count; i++)
        {
            string arg = rawArguments[i] ?? string.Empty;
            if (string.Equals(arg, CustomActionPlaceholders.Files, StringComparison.Ordinal))
            {
                for (int fileIndex = 0; fileIndex < files.Count; fileIndex++)
                {
                    result.Add(files[fileIndex]);
                }

                continue;
            }

            result.Add(ExpandSingleTokenPass(
                arg,
                primaryFile,
                directoryPath,
                sanitizedWindow,
                ocrText,
                ocrFilePath,
                metaFilePath));
        }

        return result;
    }

    /// <summary>
    /// 单趟扫描占位符替换：杜绝窗口标题或 OCR 文本内出现 "{file}" 等字面量导致二次展开注入。
    /// </summary>
    private static string ExpandSingleTokenPass(
        string template,
        string primaryFile,
        string directoryPath,
        string sanitizedWindow,
        string ocrText,
        string ocrFilePath,
        string metaFilePath)
    {
        if (string.IsNullOrEmpty(template) || template.IndexOf('{') < 0)
        {
            return template;
        }

        ReadOnlySpan<char> span = template.AsSpan();
        StringBuilder sb = new(template.Length + 32);
        int i = 0;

        while (i < span.Length)
        {
            if (span[i] == '{')
            {
                ReadOnlySpan<char> slice = span[i..];
                if (slice.StartsWith(CustomActionPlaceholders.File.AsSpan(), StringComparison.Ordinal))
                {
                    sb.Append(primaryFile);
                    i += CustomActionPlaceholders.File.Length;
                    continue;
                }

                if (slice.StartsWith(CustomActionPlaceholders.Dir.AsSpan(), StringComparison.Ordinal))
                {
                    sb.Append(directoryPath);
                    i += CustomActionPlaceholders.Dir.Length;
                    continue;
                }

                if (slice.StartsWith(CustomActionPlaceholders.Window.AsSpan(), StringComparison.Ordinal))
                {
                    sb.Append(sanitizedWindow);
                    i += CustomActionPlaceholders.Window.Length;
                    continue;
                }

                if (slice.StartsWith(CustomActionPlaceholders.OcrFile.AsSpan(), StringComparison.Ordinal))
                {
                    sb.Append(ocrFilePath);
                    i += CustomActionPlaceholders.OcrFile.Length;
                    continue;
                }

                if (slice.StartsWith(CustomActionPlaceholders.Ocr.AsSpan(), StringComparison.Ordinal))
                {
                    sb.Append(ocrText);
                    i += CustomActionPlaceholders.Ocr.Length;
                    continue;
                }

                if (slice.StartsWith(CustomActionPlaceholders.MetaFile.AsSpan(), StringComparison.Ordinal))
                {
                    sb.Append(metaFilePath);
                    i += CustomActionPlaceholders.MetaFile.Length;
                    continue;
                }
            }

            sb.Append(span[i]);
            i++;
        }

        return sb.ToString();
    }
}
