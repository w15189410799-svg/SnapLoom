using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;

namespace ScreenshotApp.App.Windows.Text;

/// <summary>
/// 本机已安装字体的轻量只读展示项：
/// - FamilyKey 为规范字体族名（优先 en-US / Source），用于 WPF 与 SkiaSharp 1:1 渲染及配置持久化；
/// - DisplayName 为面向用户的本地化友好名称（优先当前界面语言 / 简体中文）。
/// </summary>
public sealed record SystemFontOption(
    string FamilyKey,
    string DisplayName,
    bool IsCommon);

/// <summary>
/// 本机已安装字体按需异步发现与轻量进程级缓存：
/// - 严禁在应用启动时扫描 Fonts.SystemFontFamilies，保证静默常驻 0.00 MB 增量；
/// - 首次打开文字工具或字体选择器时在后台线程异步枚举并缓存，并发调用共享同一任务。
/// </summary>
public static class SystemFontCatalog
{
    private const int MaxCachedRenderTypefaces = 64;
    private const int MaxCachedPreviewFontFamilies = 512;

    private static readonly XmlLanguage EnUsLanguage = XmlLanguage.GetLanguage("en-US");
    private static readonly XmlLanguage ZhCnLanguage = XmlLanguage.GetLanguage("zh-CN");
    private static readonly XmlLanguage ZhHansLanguage = XmlLanguage.GetLanguage("zh-Hans");
    private static readonly XmlLanguage ZhHansCnLanguage = XmlLanguage.GetLanguage("zh-Hans-CN");
    private static readonly XmlLanguage ZhSgLanguage = XmlLanguage.GetLanguage("zh-SG");

    private static readonly string[] CommonFamilyExactOrder =
    [
        "Microsoft YaHei UI",
        "Microsoft YaHei",
        "SimHei",
        "SimSun",
        "NSimSun",
        "KaiTi",
        "FangSong",
        "DengXian",
        "PingFang SC",
        "Source Han Sans CN",
        "Source Han Sans SC",
        "Noto Sans CJK SC",
        "Noto Sans SC",
        "Segoe UI",
        "Consolas",
        "Cascadia Code",
        "Cascadia Mono",
        "Arial",
        "Calibri",
        "Times New Roman"
    ];

    private static readonly string[] CommonFamilyPrefixes =
    [
        "PingFang",
        "Source Han",
        "Noto Sans"
    ];

    private static readonly HashSet<string> ExcludedSymbolFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Marlett",
        "Symbol",
        "Webdings",
        "Wingdings",
        "Wingdings 2",
        "Wingdings 3",
        "Segoe MDL2 Assets",
        "Segoe Fluent Icons",
        "HoloLens MDL2 Assets",
        "Segoe UI Symbol",
        "Segoe UI Emoji",
        "MT Extra",
        "Bookshelf Symbol 7",
        "MS Reference Specialty",
        "MS Outlook"
    };

    private static readonly Dictionary<string, string> BuiltinZhDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft YaHei UI"] = "微软雅黑 UI",
        ["Microsoft YaHei"] = "微软雅黑",
        ["SimHei"] = "黑体",
        ["SimSun"] = "宋体",
        ["NSimSun"] = "新宋体",
        ["KaiTi"] = "楷体",
        ["FangSong"] = "仿宋",
        ["DengXian"] = "等线",
        ["YouYuan"] = "幼圆",
        ["LiSu"] = "隶书",
        ["STXihei"] = "华文细黑",
        ["STKaiti"] = "华文楷体",
        ["STSong"] = "华文宋体",
        ["STFangsong"] = "华文仿宋"
    };

    private static readonly object SyncRoot = new();
    private static Task<IReadOnlyList<SystemFontOption>>? s_inFlightLoadTask;
    private static IReadOnlyList<SystemFontOption>? s_cachedFonts;
    private static Dictionary<string, string>? s_displayNameByKey;

    private static readonly object RenderCacheSyncRoot = new();
    private static readonly Dictionary<string, FontFamily> FontFamilyCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> FontFamilyCacheOrder = new();
    private static readonly Dictionary<string, Typeface> TypefaceCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> TypefaceCacheOrder = new();

    private static readonly object PreviewCacheSyncRoot = new();
    private static readonly Dictionary<string, FontFamily> PreviewFontFamilyCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> PreviewFontFamilyCacheOrder = new();

    public static bool IsLoaded => Volatile.Read(ref s_cachedFonts) is not null;

    internal static int RenderFontFamilyCacheCount
    {
        get
        {
            lock (RenderCacheSyncRoot)
            {
                return FontFamilyCache.Count;
            }
        }
    }

    internal static int PreviewFontFamilyCacheCount
    {
        get
        {
            lock (PreviewCacheSyncRoot)
            {
                return PreviewFontFamilyCache.Count;
            }
        }
    }

    public static IReadOnlyList<SystemFontOption>? TryGetCachedFonts() => Volatile.Read(ref s_cachedFonts);

    public static Task<IReadOnlyList<SystemFontOption>> GetFontsAsync()
    {
        IReadOnlyList<SystemFontOption>? cached = Volatile.Read(ref s_cachedFonts);
        if (cached is not null)
        {
            return Task.FromResult(cached);
        }

        lock (SyncRoot)
        {
            if (s_cachedFonts is not null)
            {
                return Task.FromResult(s_cachedFonts);
            }

            if (s_inFlightLoadTask is not null && !s_inFlightLoadTask.IsFaulted && !s_inFlightLoadTask.IsCanceled)
            {
                return s_inFlightLoadTask;
            }

            s_inFlightLoadTask = Task.Run(LoadAndCacheSystemFonts);
            return s_inFlightLoadTask;
        }
    }

    public static string ResolveDisplayName(string? familyKey)
    {
        string normalized = AnnotationStyleMetrics.NormalizeFontFamily(familyKey);

        Dictionary<string, string>? cachedMap = Volatile.Read(ref s_displayNameByKey);
        if (cachedMap is not null && cachedMap.TryGetValue(normalized, out string? cachedDisplay))
        {
            return cachedDisplay;
        }

        if (IsChineseUiCulture() && BuiltinZhDisplayNames.TryGetValue(normalized, out string? builtinZh))
        {
            return builtinZh;
        }

        return normalized;
    }

    public static FontFamily ResolveWpfFontFamily(string? canonicalFamilyKey)
    {
        string normalized = AnnotationStyleMetrics.NormalizeFontFamily(canonicalFamilyKey);
        lock (RenderCacheSyncRoot)
        {
            if (FontFamilyCache.TryGetValue(normalized, out FontFamily? cached))
            {
                return cached;
            }
        }

        FontFamily fontFamily = CreateFallbackFontFamily(normalized);
        lock (RenderCacheSyncRoot)
        {
            if (FontFamilyCache.TryGetValue(normalized, out FontFamily? existing))
            {
                return existing;
            }

            while (FontFamilyCache.Count >= MaxCachedRenderTypefaces && FontFamilyCacheOrder.Count > 0)
            {
                string evicted = FontFamilyCacheOrder.Dequeue();
                _ = FontFamilyCache.Remove(evicted);
            }

            FontFamilyCache[normalized] = fontFamily;
            FontFamilyCacheOrder.Enqueue(normalized);
            return fontFamily;
        }
    }

    /// <summary>
    /// 专供字体下拉列表虚拟化可见项懒加载使用的预览 FontFamily 缓存：
    /// 与画布渲染热路径缓存隔离，避免浏览本机百余种字体时冲刷画布缓存或触发全量清空抖动。
    /// </summary>
    public static FontFamily ResolvePreviewWpfFontFamily(string? canonicalFamilyKey)
    {
        string normalized = AnnotationStyleMetrics.NormalizeFontFamily(canonicalFamilyKey);
        lock (PreviewCacheSyncRoot)
        {
            if (PreviewFontFamilyCache.TryGetValue(normalized, out FontFamily? cached))
            {
                return cached;
            }
        }

        FontFamily fontFamily = CreateFallbackFontFamily(normalized);
        lock (PreviewCacheSyncRoot)
        {
            if (PreviewFontFamilyCache.TryGetValue(normalized, out FontFamily? existing))
            {
                return existing;
            }

            while (PreviewFontFamilyCache.Count >= MaxCachedPreviewFontFamilies && PreviewFontFamilyCacheOrder.Count > 0)
            {
                string evicted = PreviewFontFamilyCacheOrder.Dequeue();
                _ = PreviewFontFamilyCache.Remove(evicted);
            }

            PreviewFontFamilyCache[normalized] = fontFamily;
            PreviewFontFamilyCacheOrder.Enqueue(normalized);
            return fontFamily;
        }
    }

    public static Typeface ResolveAnnotationTypeface(string? canonicalFamilyKey)
    {
        string normalized = AnnotationStyleMetrics.NormalizeFontFamily(canonicalFamilyKey);
        lock (RenderCacheSyncRoot)
        {
            if (TypefaceCache.TryGetValue(normalized, out Typeface? cached))
            {
                return cached;
            }
        }

        FontFamily resolvedFamily = ResolveWpfFontFamily(normalized);
        Typeface typeface = new(
            resolvedFamily,
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal);

        lock (RenderCacheSyncRoot)
        {
            if (TypefaceCache.TryGetValue(normalized, out Typeface? existing))
            {
                return existing;
            }

            while (TypefaceCache.Count >= MaxCachedRenderTypefaces && TypefaceCacheOrder.Count > 0)
            {
                string evicted = TypefaceCacheOrder.Dequeue();
                _ = TypefaceCache.Remove(evicted);
            }

            TypefaceCache[normalized] = typeface;
            TypefaceCacheOrder.Enqueue(normalized);
            return typeface;
        }
    }

    private static FontFamily CreateFallbackFontFamily(string normalizedFamilyKey)
    {
        string chain = string.Equals(normalizedFamilyKey, AnnotationStyleMetrics.DefaultTextFontFamily, StringComparison.OrdinalIgnoreCase)
            ? $"{AnnotationStyleMetrics.DefaultTextFontFamily}, Segoe UI"
            : $"{normalizedFamilyKey}, {AnnotationStyleMetrics.DefaultTextFontFamily}, Segoe UI";
        return new FontFamily(chain);
    }

    internal static IReadOnlyList<SystemFontOption> BuildCatalogFromFamilies(
        IEnumerable<FontFamily> families,
        CultureInfo? uiCulture = null)
    {
        ArgumentNullException.ThrowIfNull(families);
        CultureInfo effectiveCulture = uiCulture ?? CultureInfo.CurrentUICulture;
        Dictionary<string, SystemFontOption> deduplicated = new(StringComparer.OrdinalIgnoreCase);

        foreach (FontFamily family in families)
        {
            if (family is null)
            {
                continue;
            }

            if (!TryExtractCanonicalKey(family, out string canonicalKey))
            {
                continue;
            }

            if (ShouldExcludeFamily(canonicalKey))
            {
                continue;
            }

            string displayName = ExtractDisplayName(family, canonicalKey, effectiveCulture);
            if (displayName.StartsWith('@'))
            {
                continue;
            }

            bool isCommon = GetCommonRank(canonicalKey) < int.MaxValue;
            if (!deduplicated.ContainsKey(canonicalKey))
            {
                deduplicated[canonicalKey] = new SystemFontOption(canonicalKey, displayName, isCommon);
            }
        }

        List<SystemFontOption> sorted = [.. deduplicated.Values];
        StringComparer displayComparer = StringComparer.Create(effectiveCulture, ignoreCase: true);
        sorted.Sort((left, right) =>
        {
            int leftRank = GetCommonRank(left.FamilyKey);
            int rightRank = GetCommonRank(right.FamilyKey);
            int rankCmp = leftRank.CompareTo(rightRank);
            if (rankCmp != 0)
            {
                return rankCmp;
            }

            int displayCmp = displayComparer.Compare(left.DisplayName, right.DisplayName);
            return displayCmp != 0
                ? displayCmp
                : StringComparer.OrdinalIgnoreCase.Compare(left.FamilyKey, right.FamilyKey);
        });

        return sorted.AsReadOnly();
    }

    internal static void ResetCacheForTesting()
    {
        lock (SyncRoot)
        {
            s_inFlightLoadTask = null;
            s_cachedFonts = null;
            s_displayNameByKey = null;
        }

        lock (RenderCacheSyncRoot)
        {
            FontFamilyCache.Clear();
            FontFamilyCacheOrder.Clear();
            TypefaceCache.Clear();
            TypefaceCacheOrder.Clear();
        }

        lock (PreviewCacheSyncRoot)
        {
            PreviewFontFamilyCache.Clear();
            PreviewFontFamilyCacheOrder.Clear();
        }
    }

    private static IReadOnlyList<SystemFontOption> LoadAndCacheSystemFonts()
    {
        try
        {
            IReadOnlyList<SystemFontOption> catalog = BuildCatalogFromFamilies(Fonts.SystemFontFamilies);
            Dictionary<string, string> map = new(catalog.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < catalog.Count; i++)
            {
                SystemFontOption option = catalog[i];
                map[option.FamilyKey] = option.DisplayName;
            }

            lock (SyncRoot)
            {
                s_cachedFonts = catalog;
                s_displayNameByKey = map;
            }

            return catalog;
        }
        catch
        {
            lock (SyncRoot)
            {
                s_inFlightLoadTask = null;
            }

            throw;
        }
    }

    private static bool TryExtractCanonicalKey(FontFamily family, out string canonicalKey)
    {
        canonicalKey = string.Empty;
        string? raw = null;

        LanguageSpecificStringDictionary? names = family.FamilyNames;
        if (names is not null && names.Count > 0)
        {
            if (names.TryGetValue(EnUsLanguage, out string? enUs) &&
                !string.IsNullOrWhiteSpace(enUs) &&
                !IsWpfVirtualCompositeFamily(enUs))
            {
                raw = enUs;
            }
            else
            {
                foreach (KeyValuePair<XmlLanguage, string> pair in names)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Value) &&
                        !IsWpfVirtualCompositeFamily(pair.Value) &&
                        pair.Key.IetfLanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                    {
                        raw = pair.Value;
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            string? source = family.Source;
            if (!string.IsNullOrWhiteSpace(source))
            {
                int hashIndex = source.LastIndexOf('#');
                raw = hashIndex >= 0 && hashIndex + 1 < source.Length
                    ? source[(hashIndex + 1)..]
                    : source;
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('@'))
        {
            return false;
        }

        canonicalKey = AnnotationStyleMetrics.NormalizeFontFamily(trimmed);
        return !string.IsNullOrWhiteSpace(canonicalKey) && !canonicalKey.StartsWith('@');
    }

    private static string ExtractDisplayName(FontFamily family, string canonicalKey, CultureInfo uiCulture)
    {
        LanguageSpecificStringDictionary? names = family.FamilyNames;
        if (names is not null && names.Count > 0)
        {
            XmlLanguage? currentUiLang = TryCreateXmlLanguage(uiCulture.Name);
            if (currentUiLang is not null &&
                names.TryGetValue(currentUiLang, out string? exactUiName) &&
                !string.IsNullOrWhiteSpace(exactUiName))
            {
                return exactUiName.Trim();
            }

            bool preferZh = uiCulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            if (preferZh)
            {
                if (TryGetLanguageName(names, ZhCnLanguage, out string zhName) ||
                    TryGetLanguageName(names, ZhHansLanguage, out zhName) ||
                    TryGetLanguageName(names, ZhHansCnLanguage, out zhName) ||
                    TryGetLanguageName(names, ZhSgLanguage, out zhName))
                {
                    return zhName;
                }
            }

            string twoLetter = uiCulture.TwoLetterISOLanguageName;
            if (!string.IsNullOrWhiteSpace(twoLetter))
            {
                foreach (KeyValuePair<XmlLanguage, string> pair in names)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Value) &&
                        pair.Key.IetfLanguageTag.StartsWith(twoLetter, StringComparison.OrdinalIgnoreCase))
                    {
                        return pair.Value.Trim();
                    }
                }
            }
        }

        if (uiCulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) &&
            BuiltinZhDisplayNames.TryGetValue(canonicalKey, out string? builtinZh))
        {
            return builtinZh;
        }

        return canonicalKey;
    }

    private static bool TryGetLanguageName(
        LanguageSpecificStringDictionary names,
        XmlLanguage language,
        out string value)
    {
        if (names.TryGetValue(language, out string? raw) && !string.IsNullOrWhiteSpace(raw))
        {
            value = raw.Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static XmlLanguage? TryCreateXmlLanguage(string? cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName))
        {
            return null;
        }

        try
        {
            return XmlLanguage.GetLanguage(cultureName);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool ShouldExcludeFamily(string canonicalKey)
    {
        if (canonicalKey.StartsWith('@'))
        {
            return true;
        }

        if (ExcludedSymbolFamilies.Contains(canonicalKey))
        {
            return true;
        }

        return canonicalKey.Contains("MDL2 Assets", StringComparison.OrdinalIgnoreCase) ||
               canonicalKey.Contains("Fluent Icons", StringComparison.OrdinalIgnoreCase);
    }

    private static int GetCommonRank(string canonicalKey)
    {
        for (int i = 0; i < CommonFamilyExactOrder.Length; i++)
        {
            if (string.Equals(canonicalKey, CommonFamilyExactOrder[i], StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        for (int i = 0; i < CommonFamilyPrefixes.Length; i++)
        {
            if (canonicalKey.StartsWith(CommonFamilyPrefixes[i], StringComparison.OrdinalIgnoreCase))
            {
                return CommonFamilyExactOrder.Length + i;
            }
        }

        return int.MaxValue;
    }

    private static bool IsWpfVirtualCompositeFamily(string name)
    {
        return name.StartsWith("Global ", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsChineseUiCulture()
    {
        return CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }
}
