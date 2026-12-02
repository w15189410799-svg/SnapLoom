using System.Collections.ObjectModel;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 本地智能脱敏支持的高置信敏感信息大类。
/// </summary>
public enum SensitiveDataCategory
{
    ApiKeyOrToken,
    Email,
    PhoneNumber,
    IpAddress,
    IdCard,
    AccountOrServerField
}

/// <summary>
/// 敏感信息检测与打码矩形生成参数。
/// </summary>
public sealed record SensitiveRedactionOptions
{
    public static SensitiveRedactionOptions Default { get; } = new();

    /// <summary>
    /// 命中矩形左右附加的克制安全边距（物理像素，默认 5px；映射同行键值对时自动钳位以防侵入前置键名）。
    /// </summary>
    public int HorizontalPaddingPixels { get; init; } = 5;

    /// <summary>
    /// 命中矩形上下附加的克制安全边距（物理像素，默认 2px）。
    /// </summary>
    public int VerticalPaddingPixels { get; init; } = 2;

    /// <summary>
    /// 同行相邻命中矩形允许自动合并的最大水平间距（物理像素，默认 4px）。
    /// </summary>
    public int MergeGapPixels { get; init; } = 4;

    public bool DetectApiKeyOrToken { get; init; } = true;

    public bool DetectEmail { get; init; } = true;

    public bool DetectPhoneNumber { get; init; } = true;

    public bool DetectIpAddress { get; init; } = true;

    public bool DetectIdCard { get; init; } = true;

    public bool DetectAccountAndServerFields { get; init; }
}

/// <summary>
/// 合并后的单个敏感脱敏物理矩形及其主敏感类别（仅含简短分类元数据，绝不泄露原文）。
/// </summary>
public readonly record struct SensitiveRedactionRegion(
    PixelRect Bounds,
    SensitiveDataCategory PrimaryCategory)
{
    public string DisplayLabel => SensitiveRedactionSummaryFormatter.GetCategoryDisplayName(PrimaryCategory);
}

/// <summary>
/// 本地敏感信息检测输出的脱敏计划：仅包含合并后的虚拟桌面物理打码矩形、分类元数据与按类别统计，绝不暴露敏感原文。
/// </summary>
public sealed record SensitiveRedactionPlan
{
    private static readonly IReadOnlyDictionary<SensitiveDataCategory, int> EmptyCounts =
        new ReadOnlyDictionary<SensitiveDataCategory, int>(new Dictionary<SensitiveDataCategory, int>());

    public static SensitiveRedactionPlan Empty { get; } = new([], EmptyCounts, 0, []);

    public SensitiveRedactionPlan(
        IReadOnlyList<PixelRect> regions,
        IReadOnlyDictionary<SensitiveDataCategory, int> categoryCounts,
        int totalMatches,
        IReadOnlyList<SensitiveRedactionRegion>? labeledRegions = null)
    {
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(categoryCounts);
        ArgumentOutOfRangeException.ThrowIfNegative(totalMatches);

        Regions = regions;
        CategoryCounts = categoryCounts;
        TotalMatches = totalMatches;
        LabeledRegions = labeledRegions ?? BuildFallbackLabeledRegions(regions, categoryCounts);
    }

    public IReadOnlyList<PixelRect> Regions { get; }

    public IReadOnlyList<SensitiveRedactionRegion> LabeledRegions { get; }

    public IReadOnlyDictionary<SensitiveDataCategory, int> CategoryCounts { get; }

    public int TotalMatches { get; }

    public bool HasSensitiveData => Regions.Count > 0;

    public int GetCategoryCount(SensitiveDataCategory category)
    {
        return CategoryCounts.TryGetValue(category, out int count) ? count : 0;
    }

    private static ReadOnlyCollection<SensitiveRedactionRegion> BuildFallbackLabeledRegions(
        IReadOnlyList<PixelRect> regions,
        IReadOnlyDictionary<SensitiveDataCategory, int> categoryCounts)
    {
        if (regions.Count == 0)
        {
            return ReadOnlyCollection<SensitiveRedactionRegion>.Empty;
        }

        SensitiveDataCategory fallbackCategory = SensitiveDataCategory.ApiKeyOrToken;
        foreach (SensitiveDataCategory candidate in new[]
                 {
                     SensitiveDataCategory.ApiKeyOrToken,
                     SensitiveDataCategory.IdCard,
                     SensitiveDataCategory.Email,
                     SensitiveDataCategory.PhoneNumber,
                     SensitiveDataCategory.IpAddress,
                     SensitiveDataCategory.AccountOrServerField
                 })
        {
            if (categoryCounts.TryGetValue(candidate, out int count) && count > 0)
            {
                fallbackCategory = candidate;
                break;
            }
        }

        SensitiveRedactionRegion[] fallback = new SensitiveRedactionRegion[regions.Count];
        for (int i = 0; i < regions.Count; i++)
        {
            fallback[i] = new SensitiveRedactionRegion(regions[i], fallbackCategory);
        }

        return Array.AsReadOnly(fallback);
    }
}
