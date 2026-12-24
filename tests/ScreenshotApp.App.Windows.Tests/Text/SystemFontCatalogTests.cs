using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Text;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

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

    [Fact]
    public void FontPickerItemViewModel_LazilyResolvesPreviewFontAndDoesNotThrashRenderCache()
    {
        SystemFontCatalog.ResetCacheForTesting();

        // 1. 构造 200 个列表项但不访问 PreviewFontFamily：零提前创建，渲染缓存与预览缓存均为 0
        List<FontPickerItemViewModel> items = new(200);
        for (int i = 0; i < 200; i++)
        {
            items.Add(new FontPickerItemViewModel($"SyntheticFont_{i}", $"字体 {i}", isSelected: i == 0, isCommon: false));
        }

        Assert.Equal(0, SystemFontCatalog.PreviewFontFamilyCacheCount);
        Assert.Equal(0, SystemFontCatalog.RenderFontFamilyCacheCount);

        // 2. 画布热路径缓存一只字体，再模拟浏览 120 个预览项（远超原 64 上限）：
        // 画布渲染缓存不被冲刷，预览缓存也持续命中不出现全量清空抖动
        FontFamily renderConsolasBefore = SystemFontCatalog.ResolveWpfFontFamily("Consolas");
        Assert.Equal(1, SystemFontCatalog.RenderFontFamilyCacheCount);

        FontFamily firstPreview = items[0].PreviewFontFamily;
        for (int i = 1; i < 120; i++)
        {
            _ = items[i].PreviewFontFamily;
        }

        Assert.Equal(1, SystemFontCatalog.RenderFontFamilyCacheCount);
        Assert.Same(renderConsolasBefore, SystemFontCatalog.ResolveWpfFontFamily("Consolas"));
        Assert.Equal(120, SystemFontCatalog.PreviewFontFamilyCacheCount);
        Assert.Same(firstPreview, SystemFontCatalog.ResolvePreviewWpfFontFamily("SyntheticFont_0"));
    }

    [Fact]
    public void PopupToggleReopenGuard_BlocksSameClickReopenAfterExternalCloseOnTriggerOnly()
    {
        RunOnStaThread(_ =>
        {
            long nowTicks = Stopwatch.Frequency; // 1.0s
            bool pointerInsideTrigger = true;
            FrameworkElement trigger = new();
            PopupToggleReopenGuard guard = new(
                timestampProvider: () => nowTicks,
                pointerInsideChecker: _ => pointerInsideTrigger);

            // 场景 1：StaysOpen=False 外部点击触发按钮关闭 -> 紧接着的同一次鼠标按下被拦截，后续再次点击正常放行
            guard.NotifyOpened();
            guard.NotifyClosed(trigger);
            nowTicks += Stopwatch.Frequency / 100; // +10ms
            Assert.True(guard.ShouldHandleTriggerPreviewMouseLeftButtonDown());
            Assert.False(guard.ShouldHandleTriggerPreviewMouseLeftButtonDown()); // 下一次正常点击放行

            // 场景 2：如果跳过 PreviewMouseDown 直接派发 Click（仍在窗口内）-> ConsumeClickSuppression 拦截重开
            guard.NotifyOpened();
            guard.NotifyClosed(trigger);
            nowTicks += Stopwatch.Frequency / 50; // +20ms
            Assert.True(guard.ConsumeClickSuppression());
            Assert.False(guard.ConsumeClickSuppression());

            // 场景 3：代码主动关闭（如按钮切关/点芯片/按 Esc）-> 绝不拦截下一次打开
            guard.NotifyOpened();
            guard.MarkProgrammaticClose();
            guard.NotifyClosed(trigger);
            Assert.False(guard.ShouldHandleTriggerPreviewMouseLeftButtonDown());
            Assert.False(guard.ConsumeClickSuppression());

            // 场景 4：点击外部空白处关闭（光标不在触发按钮内）-> 绝不拦截随后点击触发按钮
            pointerInsideTrigger = false;
            guard.NotifyOpened();
            guard.NotifyClosed(trigger);
            Assert.False(guard.ShouldHandleTriggerPreviewMouseLeftButtonDown());
            Assert.False(guard.ConsumeClickSuppression());
        });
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
