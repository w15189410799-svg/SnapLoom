using System.Text.Json.Serialization;
using ScreenshotApp.Core.Ocr;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 本地智能脱敏分类开关持久化偏好（强类型不可变 record：5 大默认高置信类别全开，严格账号/运维字段模式默认关闭）。
/// </summary>
public sealed record PrivacyPreferences
{
    public bool DetectApiKeyOrToken { get; init; } = true;

    public bool DetectEmail { get; init; } = true;

    public bool DetectPhoneNumber { get; init; } = true;

    public bool DetectIpAddress { get; init; } = true;

    public bool DetectIdCard { get; init; } = true;

    public bool DetectAccountAndServerFields { get; init; }

    [JsonIgnore]
    public bool HasAnyEnabled =>
        DetectApiKeyOrToken ||
        DetectEmail ||
        DetectPhoneNumber ||
        DetectIpAddress ||
        DetectIdCard ||
        DetectAccountAndServerFields;

    public SensitiveRedactionOptions ToRedactionOptions()
    {
        return new SensitiveRedactionOptions
        {
            DetectApiKeyOrToken = DetectApiKeyOrToken,
            DetectEmail = DetectEmail,
            DetectPhoneNumber = DetectPhoneNumber,
            DetectIpAddress = DetectIpAddress,
            DetectIdCard = DetectIdCard,
            DetectAccountAndServerFields = DetectAccountAndServerFields
        };
    }

    public PrivacyPreferences Normalize()
    {
        return new PrivacyPreferences
        {
            DetectApiKeyOrToken = DetectApiKeyOrToken,
            DetectEmail = DetectEmail,
            DetectPhoneNumber = DetectPhoneNumber,
            DetectIpAddress = DetectIpAddress,
            DetectIdCard = DetectIdCard,
            DetectAccountAndServerFields = DetectAccountAndServerFields
        };
    }
}
