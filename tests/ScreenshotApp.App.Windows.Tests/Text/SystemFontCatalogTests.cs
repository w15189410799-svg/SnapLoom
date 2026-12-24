using System.Globalization;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Text;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Text;

public sealed class SystemFontCatalogTests
{
    [Fact]
    public void BuildCatalogFromFamilies_DeduplicatesFiltersVerticalAndSymbolFontsAndPinsCommonFonts()
    {
        FontFamily[] synthetic =
        [
            new("@Microsoft YaHei"),
            new("@SimSun"),
            new("Wingdings"),
            new("Segoe MDL2 Assets"),
            new("Georgia"),
            new("Consolas"),
            new("consolas"),
            new("Microsoft YaHei UI"),
            new("Arial"),
            new("SimSun")
        ];

        IReadOnlyList<SystemFontOption> zhCatalog = SystemFontCatalog.BuildCatalogFromFamilies(
            synthetic,
            new CultureInfo("zh-CN"));

        Assert.DoesNotContain(zhCatalog, f => f.FamilyKey.StartsWith('@') || f.DisplayName.StartsWith('@'));
        Assert.DoesNotContain(zhCatalog, f => string.Equals(f.FamilyKey, "Wingdings", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(zhCatalog, f => f.FamilyKey.Contains("MDL2 Assets", StringComparison.OrdinalIgnoreCase));

        // 严格去重
        Assert.Equal(
            zhCatalog.Count,
            zhCatalog.Select(f => f.FamilyKey).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // 常用字体置顶并标 IsCommon = true，非常用字体（如 Georgia）排在常用字体之后
        int yaheiIndex = IndexOfFamily(zhCatalog, "Microsoft YaHei UI");
        int simSunIndex = IndexOfFamily(zhCatalog, "SimSun");
        int consolasIndex = IndexOfFamily(zhCatalog, "Consolas");
        int georgiaIndex = IndexOfFamily(zhCatalog, "Georgia");

        Assert.True(yaheiIndex >= 0 && simSunIndex > yaheiIndex && consolasIndex > simSunIndex);
        Assert.True(georgiaIndex > consolasIndex, $"Expected Georgia ({georgiaIndex}) after Consolas ({consolasIndex}).");
        Assert.True(zhCatalog[yaheiIndex].IsCommon);
        Assert.True(zhCatalog[simSunIndex].IsCommon);
        Assert.False(zhCatalog[georgiaIndex].IsCommon);

        // 中文界面下本地化展示名映射
        Assert.Equal("宋体", zhCatalog[simSunIndex].DisplayName);
        Assert.Equal("Consolas", zhCatalog[consolasIndex].DisplayName);
    }

    [Fact]
    public async Task GetFontsAsync_LoadsOnDemandCachesResultsAndExcludesVerticalFonts()
    {
        SystemFontCatalog.ResetCacheForTesting();
        Assert.False(SystemFontCatalog.IsLoaded);
        Assert.Null(SystemFontCatalog.TryGetCachedFonts());

        Task<IReadOnlyList<SystemFontOption>> task1 = SystemFontCatalog.GetFontsAsync();
        Task<IReadOnlyList<SystemFontOption>> task2 = SystemFontCatalog.GetFontsAsync();
        IReadOnlyList<SystemFontOption>[] results = await Task.WhenAll(task1, task2);

        Assert.True(SystemFontCatalog.IsLoaded);
        Assert.Same(results[0], results[1]);
        Assert.Same(results[0], SystemFontCatalog.TryGetCachedFonts());
        Assert.NotEmpty(results[0]);
        Assert.DoesNotContain(results[0], f => f.FamilyKey.StartsWith('@') || f.DisplayName.StartsWith('@'));
        Assert.Equal(
            results[0].Count,
            results[0].Select(f => f.FamilyKey).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // 真实 WPF FontFamily 与 Typeface 解析带安全回退链
        FontFamily resolved = SystemFontCatalog.ResolveWpfFontFamily("Consolas");
        Assert.Contains("Consolas", resolved.Source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Microsoft YaHei UI", resolved.Source, StringComparison.OrdinalIgnoreCase);
    }

    private static int IndexOfFamily(IReadOnlyList<SystemFontOption> catalog, string familyKey)
    {
        for (int i = 0; i < catalog.Count; i++)
        {
            if (string.Equals(catalog[i].FamilyKey, familyKey, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
