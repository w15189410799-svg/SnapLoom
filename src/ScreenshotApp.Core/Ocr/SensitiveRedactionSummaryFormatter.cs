using System.Globalization;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 智能脱敏与离线取字结果的人话中文摘要格式化器（零 WinRT / WPF 依赖，严格不泄露任何敏感原文）。
/// </summary>
public static class SensitiveRedactionSummaryFormatter
{
    public const string ScanningSensitiveMessage = "正在本地扫描敏感信息...";
    public const string RecognizingTextMessage = "正在本地识别文字...";
    public const string NoSensitiveDataMessage = "未检测到高置信敏感信息";
    public const string AllSensitiveAlreadyCoveredMessage = "敏感信息均已打码";
    public const string NoTextFoundMessage = "未识别到可提取文字";
    public const string NoLanguagePackMessage = "未安装 Windows OCR 语言包，请在系统语言设置中添加";
    public const string UnsupportedPlatformMessage = "当前系统版本不支持原生离线 OCR（需 Windows 10 1809+）";
    public const string RecognitionFailedMessage = "本地识别失败，请重试";
    public const string ClipboardBusyMessage = "剪贴板当前被占用，未能写入提取文本";
    public const string ServiceUnavailableMessage = "当前未启用本地离线 OCR 服务";
    public const string AllRulesDisabledMessage = "智能脱敏规则已全部关闭，可在托盘菜单开启";
    public const string SingleRedactionRemovedMessage = "已取消 1 处脱敏 · Ctrl+Z 恢复";
    public const string DefaultAutoRedactionLabel = "敏感信息";

    public const string PinRecognizingBadge = "识别中...";
    public const string PinNoTextBadge = "未识别到文字";
    public const string PinNoLanguageBadge = "未安装 OCR 语言包";
    public const string PinUnsupportedPlatformBadge = "系统不支持 OCR";
    public const string PinClipboardBusyBadge = "剪贴板占用";
    public const string PinFailedBadge = "提取失败";

    private static readonly SensitiveDataCategory[] CategoryDisplayOrder =
    [
        SensitiveDataCategory.ApiKeyOrToken,
        SensitiveDataCategory.Email,
        SensitiveDataCategory.PhoneNumber,
        SensitiveDataCategory.IpAddress,
        SensitiveDataCategory.IdCard,
        SensitiveDataCategory.AccountOrServerField
    ];

    /// <summary>
    /// 根据脱敏计划与实际新增马赛克块数，生成简洁的人话中文反馈（绝不包含任何敏感原文）。
    /// </summary>
    public static string FormatRedactionResult(SensitiveRedactionPlan? plan, int addedRegionCount)
    {
        if (plan is null || !plan.HasSensitiveData)
        {
            return NoSensitiveDataMessage;
        }

        if (addedRegionCount <= 0)
        {
            return AllSensitiveAlreadyCoveredMessage;
        }

        int skippedCount = Math.Max(0, plan.Regions.Count - addedRegionCount);
        if (skippedCount > 0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"已新增打码 {addedRegionCount} 处（其余 {skippedCount} 处已打码）· 单击块取消 · Alt 透视");
        }

        List<string> breakdownParts = new(CategoryDisplayOrder.Length);
        int countedTotal = 0;

        for (int i = 0; i < CategoryDisplayOrder.Length; i++)
        {
            SensitiveDataCategory category = CategoryDisplayOrder[i];
            int count = plan.GetCategoryCount(category);
            if (count <= 0)
            {
                continue;
            }

            countedTotal += count;
            breakdownParts.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{count} {GetCategoryDisplayName(category)}"));
        }

        if (breakdownParts.Count == 0)
        {
            int fallbackCount = plan.TotalMatches > 0 ? plan.TotalMatches : addedRegionCount;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"已自动打码 {fallbackCount} 处 · 单击块取消 · Alt 透视");
        }

        string breakdown = string.Join(" · ", breakdownParts);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"已自动打码 {countedTotal} 处（{breakdown}）· 单击块取消 · Alt 透视");
    }

    public static string FormatAutoRedactionHoverHint(string? label)
    {
        string display = string.IsNullOrWhiteSpace(label) ? DefaultAutoRedactionLabel : label.Trim();
        return $"{display} · 单击取消 · Alt 透视";
    }

    public static string FormatOverlayOcrStatusFailure(OcrStatus status)
    {
        return status switch
        {
            OcrStatus.NoTextFound => NoTextFoundMessage,
            OcrStatus.NoLanguageInstalled => NoLanguagePackMessage,
            OcrStatus.UnsupportedPlatform => UnsupportedPlatformMessage,
            _ => RecognitionFailedMessage
        };
    }

    public static string FormatSelectionTextCopiedTrayMessage(int characterCount)
    {
        int safeCount = Math.Max(0, characterCount);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"已提取文字到剪贴板（共 {safeCount} 字）");
    }

    public static string FormatPinTextCopiedBadge(int characterCount)
    {
        int safeCount = Math.Max(0, characterCount);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"已提取 {safeCount} 字");
    }

    public static string FormatPinOcrStatusFailure(OcrStatus status)
    {
        return status switch
        {
            OcrStatus.NoTextFound => PinNoTextBadge,
            OcrStatus.NoLanguageInstalled => PinNoLanguageBadge,
            OcrStatus.UnsupportedPlatform => PinUnsupportedPlatformBadge,
            _ => PinFailedBadge
        };
    }

    /// <summary>
    /// 统计提取出的可读字符数（排除回车与换行符，贴合中文“共 N 字”直觉）。
    /// </summary>
    public static int CountExtractedCharacters(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is not '\r' and not '\n')
            {
                count++;
            }
        }

        return count;
    }

    public static string GetCategoryDisplayName(SensitiveDataCategory category)
    {
        return category switch
        {
            SensitiveDataCategory.ApiKeyOrToken => "密钥",
            SensitiveDataCategory.Email => "邮箱",
            SensitiveDataCategory.PhoneNumber => "手机号",
            SensitiveDataCategory.IpAddress => "IP",
            SensitiveDataCategory.IdCard => "身份证",
            SensitiveDataCategory.AccountOrServerField => "账号/运维",
            _ => DefaultAutoRedactionLabel
        };
    }
}
