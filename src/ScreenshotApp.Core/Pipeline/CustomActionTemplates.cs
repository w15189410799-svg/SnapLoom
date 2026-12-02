using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Pipeline;

/// <summary>
/// 内置只读自定义 CLI 参考模板元数据（供后续设置页一键套用）。
/// </summary>
public sealed record CustomActionTemplate(
    string TemplateId,
    string DisplayName,
    string Description,
    Func<CustomActionConfig> CreateConfig);

/// <summary>
/// 只读内置参考模板工厂：全部严格采用结构化参数数组、防注入规范（PowerShell 强制 -NoProfile -File，严禁 -Command）。
/// </summary>
public static class CustomActionTemplates
{
    private static readonly IReadOnlyList<CustomActionTemplate> BuiltInTemplates =
    [
        new CustomActionTemplate(
            TemplateId: "python-script",
            DisplayName: "Python 本地脚本（含元数据 JSON）",
            Description: "调用本地 Python 脚本处理单图或连拍队列，自动传递 UTF-8 元数据上下文文件并把 stdout 写回剪贴板。",
            CreateConfig: static () => new CustomActionConfig
            {
                Name = "Python 脚本处理",
                Enabled = true,
                Executable = "python",
                Arguments = [@"C:\Scripts\snaploom_handler.py", "--meta", CustomActionPlaceholders.MetaFile, CustomActionPlaceholders.Files],
                TargetScope = CustomActionTargetScope.Both,
                CopyStdoutToClipboard = true,
                TrimTrailingNewlines = true,
                OutputEncoding = CustomActionOutputEncoding.Utf8,
                TimeoutSeconds = 30
            }.Normalize()),

        new CustomActionTemplate(
            TemplateId: "powershell-file",
            DisplayName: "PowerShell 本地脚本（安全 -File 模式）",
            Description: "使用 -NoProfile -File 直接执行本地 .ps1 脚本（严禁 -Command 拼接），适合本地重命名、归档或调用本地服务。",
            CreateConfig: static () => new CustomActionConfig
            {
                Name = "PowerShell 脚本处理",
                Enabled = true,
                Executable = "pwsh",
                Arguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", @"C:\Scripts\snaploom_action.ps1", CustomActionPlaceholders.File],
                TargetScope = CustomActionTargetScope.Single,
                CopyStdoutToClipboard = true,
                TrimTrailingNewlines = true,
                OutputEncoding = CustomActionOutputEncoding.Utf8,
                TimeoutSeconds = 20
            }.Normalize()),

        new CustomActionTemplate(
            TemplateId: "png-compress-cli",
            DisplayName: "本地 PNG 无损压缩 CLI（如 oxipng）",
            Description: "对截图或连拍队列图片就地执行无损压缩，不覆盖当前系统剪贴板。",
            CreateConfig: static () => new CustomActionConfig
            {
                Name = "无损压缩 PNG",
                Enabled = true,
                Executable = "oxipng",
                Arguments = ["-o", "4", "--strip", "safe", CustomActionPlaceholders.Files],
                TargetScope = CustomActionTargetScope.Both,
                CopyStdoutToClipboard = false,
                TrimTrailingNewlines = true,
                OutputEncoding = CustomActionOutputEncoding.Utf8,
                TimeoutSeconds = 30
            }.Normalize()),

        new CustomActionTemplate(
            TemplateId: "image-upload-cli",
            DisplayName: "图床上传 CLI（如 PicGo）",
            Description: "通过本地图床 CLI 上传截图并将输出的 Markdown / URL 链接自动写回剪贴板。",
            CreateConfig: static () => new CustomActionConfig
            {
                Name = "上传图床并复制链接",
                Enabled = true,
                Executable = "picgo",
                Arguments = ["upload", CustomActionPlaceholders.Files],
                TargetScope = CustomActionTargetScope.Both,
                CopyStdoutToClipboard = true,
                TrimTrailingNewlines = true,
                OutputEncoding = CustomActionOutputEncoding.Utf8,
                TimeoutSeconds = 30
            }.Normalize())
    ];

    public static IReadOnlyList<CustomActionTemplate> GetBuiltInTemplates() => BuiltInTemplates;

    public static CustomActionTemplate? FindById(string? templateId)
    {
        if (string.IsNullOrWhiteSpace(templateId))
        {
            return null;
        }

        for (int i = 0; i < BuiltInTemplates.Count; i++)
        {
            if (string.Equals(BuiltInTemplates[i].TemplateId, templateId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return BuiltInTemplates[i];
            }
        }

        return null;
    }
}
