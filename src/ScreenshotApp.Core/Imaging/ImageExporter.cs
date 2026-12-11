using ScreenshotApp.Core.Configuration;
using SkiaSharp;

namespace ScreenshotApp.Core.Imaging;

/// <summary>
/// 纯 Core 多格式图像编码器（基于 SkiaSharp）：
/// - PNG 复用无损编码路径；
/// - JPEG 有损质量钳位 [50, 100]；
/// - WebP 仅走高效有损路径，质量强制安全钳位 [50, 95]（避开 SkiaSharp 2.88.9 quality=100 无损 1~2s 卡顿坑）。
/// </summary>
public static class ImageExporter
{
    public const string SaveDialogFilter =
        "PNG 图像 (*.png)|*.png|JPEG 图像 (*.jpg;*.jpeg)|*.jpg;*.jpeg|WebP 图像 (*.webp)|*.webp";

    public static int ClampQuality(ExportImageFormat format, int lossyQuality)
    {
        ExportImageFormat safeFormat = Enum.IsDefined(format) ? format : ExportImageFormat.Png;
        return safeFormat switch
        {
            ExportImageFormat.Jpeg => Math.Clamp(lossyQuality, ExportPreferences.MinLossyQuality, ExportPreferences.MaxLossyQuality),
            ExportImageFormat.Webp => Math.Clamp(lossyQuality, ExportPreferences.MinLossyQuality, ExportPreferences.MaxWebpLossyQuality),
            _ => 100
        };
    }

    public static byte[] Encode(
        CapturedImage image,
        ExportImageFormat format,
        int lossyQuality = ExportPreferences.DefaultLossyQuality)
    {
        ArgumentNullException.ThrowIfNull(image);

        ExportImageFormat safeFormat = Enum.IsDefined(format) ? format : ExportImageFormat.Png;
        if (safeFormat == ExportImageFormat.Png)
        {
            return ImageCodec.EncodePng(image);
        }

        int effectiveQuality = ClampQuality(safeFormat, lossyQuality);
        SKEncodedImageFormat skFormat = safeFormat == ExportImageFormat.Webp
            ? SKEncodedImageFormat.Webp
            : SKEncodedImageFormat.Jpeg;

        SKImageInfo info = new(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? skImage = SKImage.FromPixelCopy(info, image.GetPixelBytes(), image.Stride);
        if (skImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image from pixel buffer.");
        }

        using SKData? encoded = skImage.Encode(skFormat, effectiveQuality);
        if (encoded is null)
        {
            throw new InvalidOperationException($"Failed to encode image as {safeFormat}.");
        }

        return encoded.ToArray();
    }

    public static string GetDefaultExtension(ExportImageFormat format)
    {
        ExportImageFormat safeFormat = Enum.IsDefined(format) ? format : ExportImageFormat.Png;
        return safeFormat switch
        {
            ExportImageFormat.Jpeg => ".jpg",
            ExportImageFormat.Webp => ".webp",
            _ => ".png"
        };
    }

    public static string GetFormatDisplayName(ExportImageFormat format)
    {
        ExportImageFormat safeFormat = Enum.IsDefined(format) ? format : ExportImageFormat.Png;
        return safeFormat switch
        {
            ExportImageFormat.Jpeg => "JPEG",
            ExportImageFormat.Webp => "WebP",
            _ => "PNG"
        };
    }

    public static int GetSaveDialogFilterIndex(ExportImageFormat format)
    {
        ExportImageFormat safeFormat = Enum.IsDefined(format) ? format : ExportImageFormat.Png;
        return safeFormat switch
        {
            ExportImageFormat.Jpeg => 2,
            ExportImageFormat.Webp => 3,
            _ => 1
        };
    }

    public static ExportImageFormat ResolveFormatFromPath(
        string? path,
        ExportImageFormat fallback = ExportImageFormat.Png)
    {
        ExportImageFormat safeFallback = Enum.IsDefined(fallback) ? fallback : ExportImageFormat.Png;
        if (TryResolveExplicitFormatFromPath(path, out ExportImageFormat matched))
        {
            return matched;
        }

        return safeFallback;
    }

    public static ExportImageFormat ResolveFormatFromDialog(
        string? path,
        int filterIndex,
        ExportImageFormat fallback = ExportImageFormat.Png)
    {
        if (TryResolveExplicitFormatFromPath(path, out ExportImageFormat matched))
        {
            return matched;
        }

        return filterIndex switch
        {
            1 => ExportImageFormat.Png,
            2 => ExportImageFormat.Jpeg,
            3 => ExportImageFormat.Webp,
            _ => Enum.IsDefined(fallback) ? fallback : ExportImageFormat.Png
        };
    }

    public static bool TryResolveExplicitFormatFromPath(string? path, out ExportImageFormat format)
    {
        format = ExportImageFormat.Png;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string extension = Path.GetExtension(path.Trim());
        if (string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
        {
            format = ExportImageFormat.Png;
            return true;
        }

        if (string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            format = ExportImageFormat.Jpeg;
            return true;
        }

        if (string.Equals(extension, ".webp", StringComparison.OrdinalIgnoreCase))
        {
            format = ExportImageFormat.Webp;
            return true;
        }

        return false;
    }
}
