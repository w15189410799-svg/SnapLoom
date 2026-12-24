using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.IO.Packaging;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;

namespace ScreenshotApp.App.Windows.Chrome;

/// <summary>
/// 按需懒加载、按 Dispatcher 复用的只读样式字典缓存中心：
/// - 进程启动静默期 0 加载、0.00 MB 常驻增量；
/// - 首次打开对应窗口时仅解析一次 BAML，冻结全部 Freezable 并封存全部 Style，同时拦截任何有状态 UIElement；
/// - 使用 ConditionalWeakTable&lt;Dispatcher, ...&gt; 实现生产主 UI 线程全进程单例共享，并保证多 STA 线程并行单测完全隔离且自动回收。
/// </summary>
public static class SharedResourceDictionaries
{
    public const string VectorIconsUriString = "/ScreenshotApp.App.Windows;component/Resources/VectorIcons.xaml";
    public const string SettingsStylesUriString = "/ScreenshotApp.App.Windows;component/Settings/SettingsStyles.xaml";

    private static readonly ConditionalWeakTable<Dispatcher, DispatcherDictionaryCache> CacheByDispatcher = [];

    public static ResourceDictionary GetVectorIcons() => GetOrLoad(VectorIconsUriString);

    public static ResourceDictionary GetSettingsStyles() => GetOrLoad(SettingsStylesUriString);

    public static ResourceDictionary GetOrLoad(string relativeOrPackUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeOrPackUri);
        string normalizedKey = NormalizeKey(relativeOrPackUri);
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        DispatcherDictionaryCache cache = CacheByDispatcher.GetOrCreateValue(dispatcher);

        if (cache.Dictionaries.TryGetValue(normalizedKey, out ResourceDictionary? existing))
        {
            return existing;
        }

        ResourceDictionary loaded = LoadReadOnlyDictionary(relativeOrPackUri);
        cache.Dictionaries[normalizedKey] = loaded;
        cache.TotalLoads++;
        return loaded;
    }

    internal static bool IsLoadedForCurrentDispatcher(string relativeOrPackUri)
    {
        if (string.IsNullOrWhiteSpace(relativeOrPackUri))
        {
            return false;
        }

        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        return CacheByDispatcher.TryGetValue(dispatcher, out DispatcherDictionaryCache? cache) &&
               cache.Dictionaries.ContainsKey(NormalizeKey(relativeOrPackUri));
    }

    internal static int GetLoadCountForCurrentDispatcherForTesting()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        return CacheByDispatcher.TryGetValue(dispatcher, out DispatcherDictionaryCache? cache)
            ? cache.TotalLoads
            : 0;
    }

    internal static void ResetForCurrentDispatcherForTesting()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        _ = CacheByDispatcher.Remove(dispatcher);
    }

    private static ResourceDictionary LoadReadOnlyDictionary(string sourceUri)
    {
        if (!UriParser.IsKnownScheme("pack"))
        {
            _ = PackUriHelper.UriSchemePack;
        }

        ResourceDictionary dictionary = new()
        {
            Source = new Uri(sourceUri, UriKind.RelativeOrAbsolute)
        };

        EnsureReadOnlyAndStateless(dictionary, sourceUri);
        return dictionary;
    }

    private static void EnsureReadOnlyAndStateless(ResourceDictionary dictionary, string sourceUri)
    {
        foreach (DictionaryEntry entry in dictionary)
        {
            switch (entry.Value)
            {
                case UIElement:
                    throw new InvalidOperationException(
                        $"Shared resource dictionary '{sourceUri}' must not contain stateful UIElement '{entry.Key}'.");
                case Freezable { CanFreeze: true, IsFrozen: false } freezable:
                    freezable.Freeze();
                    break;
                case Style { IsSealed: false } style:
                    style.Seal();
                    break;
            }
        }

        foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
        {
            EnsureReadOnlyAndStateless(merged, sourceUri);
        }
    }

    private static string NormalizeKey(string uri) => uri.Trim().ToLowerInvariant();

    private sealed class DispatcherDictionaryCache
    {
        public Dictionary<string, ResourceDictionary> Dictionaries { get; } = new(StringComparer.Ordinal);

        public int TotalLoads { get; set; }
    }
}

/// <summary>
/// 供 XAML &lt;ResourceDictionary.MergedDictionaries&gt; 直接引用的只读共享字典桥接器，避免每次开关窗重复解析 BAML。
/// </summary>
[SuppressMessage(
    "Design",
    "CA1010:Generic interface should also be implemented",
    Justification = "Inherits WPF ResourceDictionary for XAML MergedDictionaries compatibility.")]
public sealed class SharedResourceDictionary : ResourceDictionary
{
    private string? _sharedSource;

    public string? SharedSource
    {
        get => _sharedSource;
        set
        {
            if (string.Equals(_sharedSource, value, StringComparison.Ordinal))
            {
                return;
            }

            _sharedSource = value;
            MergedDictionaries.Clear();

            if (!string.IsNullOrWhiteSpace(value))
            {
                MergedDictionaries.Add(SharedResourceDictionaries.GetOrLoad(value));
            }
        }
    }
}
