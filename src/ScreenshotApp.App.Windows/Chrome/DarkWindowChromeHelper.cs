using System.Collections;
using System.IO;
using System.IO.Packaging;
using System.Reflection;
using System.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Chrome;

/// <summary>
/// 原生 WPF 无边框一体化深色窗口装扮助手（零第三方依赖）：
/// - 统一配置 WindowChrome、DWM 沉浸式深色模式与 Win11 原生圆角阴影；
/// - 自动处理 WindowState == Maximized 的外框防裁切安全内边距补偿，恢复 Normal 归零；
/// - 提供线程安全冻结单例品牌图标与 ICO 字节流读取，关窗自动解绑全部事件防止内存泄漏。
/// </summary>
internal static class DarkWindowChromeHelper
{
    public const double DefaultCaptionHeight = 38.0;

    private const string BrandLogoResourcePath = "resources/snaploomlogo.png";
    private const string BrandIcoResourcePath = "resources/snaploom.ico";
    private const string BrandLogoPackUri = "pack://application:,,,/ScreenshotApp.App.Windows;component/Resources/SnapLoomLogo.png";
    private const string BrandIcoPackUri = "pack://application:,,,/ScreenshotApp.App.Windows;component/Resources/SnapLoom.ico";

    private static readonly Lazy<BitmapImage?> FrozenBrandLogo = new(LoadFrozenBrandLogoCore, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<byte[]> BrandIcoBytes = new(LoadBrandIcoBytesCore, LazyThreadSafetyMode.ExecutionAndPublication);

    public static ImageSource? BrandLogoImage => FrozenBrandLogo.Value;

    public static ReadOnlyMemory<byte> GetBrandIcoBytes() => BrandIcoBytes.Value;

    public static void Apply(
        Window window,
        FrameworkElement? maximizedPaddingTarget = null,
        double captionHeight = DefaultCaptionHeight)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (BrandLogoImage is { } logo)
        {
            window.Icon = logo;
        }

        WindowChrome chrome = new()
        {
            CaptionHeight = captionHeight,
            ResizeBorderThickness = new Thickness(6),
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        };
        WindowChrome.SetWindowChrome(window, chrome);

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            ApplyDwmAttributes(window);
        }

        void OnStateChanged(object? sender, EventArgs e)
        {
            ApplyMaximizedPadding(window, maximizedPaddingTarget);
        }

        void OnClosed(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            window.StateChanged -= OnStateChanged;
            window.Closed -= OnClosed;
        }

        window.SourceInitialized += OnSourceInitialized;
        window.StateChanged += OnStateChanged;
        window.Closed += OnClosed;

        if (new WindowInteropHelper(window).Handle != nint.Zero)
        {
            ApplyDwmAttributes(window);
        }

        ApplyMaximizedPadding(window, maximizedPaddingTarget);
    }

    internal static Thickness ComputeMaximizedCompensationThickness()
    {
        Thickness resize = SystemParameters.WindowResizeBorderThickness;
        double left = resize.Left >= 7.0 ? resize.Left : resize.Left + SystemParameters.FixedFrameVerticalBorderWidth;
        double top = resize.Top >= 7.0 ? resize.Top : resize.Top + SystemParameters.FixedFrameHorizontalBorderHeight;
        double right = resize.Right >= 7.0 ? resize.Right : resize.Right + SystemParameters.FixedFrameVerticalBorderWidth;
        double bottom = resize.Bottom >= 7.0 ? resize.Bottom : resize.Bottom + SystemParameters.FixedFrameHorizontalBorderHeight;

        return new Thickness(
            Math.Clamp(left, 6.0, 10.0),
            Math.Clamp(top, 6.0, 10.0),
            Math.Clamp(right, 6.0, 10.0),
            Math.Clamp(bottom, 6.0, 10.0));
    }

    private static void ApplyDwmAttributes(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
        {
            return;
        }

        _ = Win32WindowHelper.TryApplyImmersiveDarkMode(hwnd, enabled: true);
        _ = Win32WindowHelper.TryApplyRoundedCorners(hwnd, smallRadius: false);
    }

    private static void ApplyMaximizedPadding(Window window, FrameworkElement? target)
    {
        if (target is null)
        {
            return;
        }

        Thickness compensation = window.WindowState == WindowState.Maximized
            ? ComputeMaximizedCompensationThickness()
            : new Thickness(0);

        if (target is Border border)
        {
            border.Padding = compensation;
        }
        else
        {
            target.Margin = compensation;
        }
    }

    private static BitmapImage? LoadFrozenBrandLogoCore()
    {
        try
        {
            byte[] bytes = ReadEmbeddedWpfResourceBytes(BrandLogoPackUri, BrandLogoResourcePath);
            if (bytes.Length == 0)
            {
                return null;
            }

            using MemoryStream ms = new(bytes, writable: false);
            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] LoadBrandIcoBytesCore()
    {
        try
        {
            return ReadEmbeddedWpfResourceBytes(BrandIcoPackUri, BrandIcoResourcePath);
        }
        catch
        {
            return [];
        }
    }

    private static byte[] ReadEmbeddedWpfResourceBytes(string packUri, string lowercaseBamlKey)
    {
        if (Application.Current is not null)
        {
            try
            {
                if (!UriParser.IsKnownScheme("pack"))
                {
                    _ = PackUriHelper.UriSchemePack;
                }

                var info = Application.GetResourceStream(new Uri(packUri, UriKind.Absolute));
                if (info?.Stream is not null)
                {
                    using Stream stream = info.Stream;
                    using MemoryStream copy = new();
                    stream.CopyTo(copy);
                    return copy.ToArray();
                }
            }
            catch
            {
                // 回退至直接读取编译期嵌入的 .g.resources 流（兼容无 Application 实例的单元测试宿主）。
            }
        }

        Assembly assembly = typeof(DarkWindowChromeHelper).Assembly;
        string manifestName = assembly.GetName().Name + ".g.resources";
        using Stream? resStream = assembly.GetManifestResourceStream(manifestName);
        if (resStream is null)
        {
            return [];
        }

        using ResourceReader reader = new(resStream);
        foreach (DictionaryEntry entry in reader)
        {
            if (entry.Key is string key &&
                string.Equals(key, lowercaseBamlKey, StringComparison.OrdinalIgnoreCase) &&
                entry.Value is Stream entryStream)
            {
                using Stream owned = entryStream;
                using MemoryStream copy = new();
                owned.CopyTo(copy);
                return copy.ToArray();
            }
        }

        return [];
    }
}
