using System.Globalization;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using SkiaSharp;

namespace ScreenshotApp.Core.Imaging;

/// <summary>
/// 与平台句柄完全解耦的顶部向下 32bpp BGRA 图像快照。
/// 退出截屏会话前完成裁剪后，即可安全释放全部底层 GDI DIBSection（确保 LiveDIBs=0）。
/// </summary>
public sealed class CapturedImage
{
    private readonly byte[] _bgra32Pixels;

    public CapturedImage(PixelRect sourceBounds, int width, int height, int stride, byte[] bgra32Pixels)
    {
        ArgumentNullException.ThrowIfNull(bgra32Pixels);

        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Image width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Image height must be positive.");
        }

        long minStride = (long)width * 4L;
        if (stride < minStride)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), stride, $"Stride must be at least {minStride} bytes.");
        }

        long requiredBytes = (long)stride * height;
        if (bgra32Pixels.Length < requiredBytes)
        {
            throw new ArgumentException($"Pixel buffer length ({bgra32Pixels.Length}) is smaller than required ({requiredBytes}).", nameof(bgra32Pixels));
        }

        SourceBounds = sourceBounds;
        Width = width;
        Height = height;
        Stride = stride;
        _bgra32Pixels = bgra32Pixels;
    }

    public PixelRect SourceBounds { get; }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    public ReadOnlyMemory<byte> Pixels => _bgra32Pixels;

    public ReadOnlySpan<byte> GetPixelBytes() => _bgra32Pixels;
}

/// <summary>
/// 跨单屏、负坐标副屏及异形 L 型多屏的物理像素裁剪器。
/// </summary>
public static class ImageCropper
{
    public static CapturedImage Crop(PixelRect physicalSelection, IReadOnlyList<ICapturedFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);

        if (physicalSelection.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(physicalSelection), physicalSelection, "Selection must not be empty.");
        }

        int width = physicalSelection.Width;
        int height = physicalSelection.Height;
        long stride64 = (long)width * 4L;
        long totalBytes64 = stride64 * height;
        if (stride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(physicalSelection), physicalSelection, "Selection exceeds maximum supported image buffer size.");
        }

        int stride = (int)stride64;
        byte[] output = new byte[(int)totalBytes64];

        // 异形 L 型多屏的选区虚空区域默认填充不透明黑（A=255），避免出现透明黑洞。
        for (int alphaIndex = 3; alphaIndex < output.Length; alphaIndex += 4)
        {
            output[alphaIndex] = 255;
        }

        foreach (ICapturedFrame frame in frames)
        {
            PixelRect intersection = SelectionMath.Clamp(physicalSelection, frame.Bounds);
            if (intersection.IsEmpty)
            {
                continue;
            }

            ReadOnlySpan<byte> sourcePixels = frame.GetPixelBytes();
            int srcStartX = intersection.Left - frame.Bounds.Left;
            int srcStartY = intersection.Top - frame.Bounds.Top;
            int dstStartX = intersection.Left - physicalSelection.Left;
            int dstStartY = intersection.Top - physicalSelection.Top;
            int copyRowBytes = intersection.Width * 4;

            for (int row = 0; row < intersection.Height; row++)
            {
                int srcOffset = ((srcStartY + row) * frame.Stride) + (srcStartX * 4);
                int dstOffset = ((dstStartY + row) * stride) + (dstStartX * 4);
                sourcePixels.Slice(srcOffset, copyRowBytes).CopyTo(output.AsSpan(dstOffset, copyRowBytes));
            }
        }

        return new CapturedImage(physicalSelection, width, height, stride, output);
    }
}

/// <summary>
/// 基于 SkiaSharp 的纯 Core PNG 编解码与剪贴板图像还原器，所有 Skia 非托管对象均采用确定性 using 释放。
/// </summary>
public static class ImageCodec
{
    public static byte[] EncodePng(CapturedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);

        SKImageInfo info = new(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? skImage = SKImage.FromPixelCopy(info, image.GetPixelBytes(), image.Stride);
        if (skImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image from pixel buffer.");
        }

        using SKData? encoded = skImage.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null)
        {
            throw new InvalidOperationException("Failed to encode image as PNG.");
        }

        return encoded.ToArray();
    }

    public static CapturedImage? DecodePng(ReadOnlySpan<byte> pngBytes)
    {
        return DecodeImage(pngBytes);
    }

    /// <summary>
    /// 通过 SkiaSharp SKCodec 统一解码常见编码图像（PNG / JPEG / BMP / WebP / GIF / ICO / TIFF 等）。
    /// </summary>
    public static CapturedImage? DecodeImage(ReadOnlySpan<byte> encodedBytes)
    {
        if (encodedBytes.IsEmpty)
        {
            return null;
        }

        using SKData data = SKData.CreateCopy(encodedBytes);
        using SKCodec? codec = SKCodec.Create(data);
        if (codec is null)
        {
            return null;
        }

        SKImageInfo srcInfo = codec.Info;
        if (srcInfo.Width <= 0 || srcInfo.Height <= 0)
        {
            return null;
        }

        long stride64 = (long)srcInfo.Width * 4L;
        long totalBytes64 = stride64 * srcInfo.Height;
        if (stride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            return null;
        }

        SKImageInfo targetInfo = new(srcInfo.Width, srcInfo.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKBitmap decoded = new(targetInfo);
        SKCodecResult result = codec.GetPixels(targetInfo, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return null;
        }

        int stride = (int)stride64;
        byte[] pixels = new byte[(int)totalBytes64];
        ReadOnlySpan<byte> srcSpan = decoded.GetPixelSpan();
        int srcRowBytes = decoded.RowBytes;

        for (int row = 0; row < srcInfo.Height; row++)
        {
            srcSpan.Slice(row * srcRowBytes, stride)
                .CopyTo(pixels.AsSpan(row * stride, stride));
        }

        // 若外部图像含透明区域，将其复合为不透明底色（白底）以供无透明贴图窗准确清晰展示。
        FlattenAlphaOverWhiteIfNeeded(pixels);

        return new CapturedImage(
            new PixelRect(0, 0, srcInfo.Width, srcInfo.Height),
            srcInfo.Width,
            srcInfo.Height,
            stride,
            pixels);
    }

    public static CapturedImage? TryFromClipboard(ClipboardImageData? data)
    {
        return TryFromClipboard(data, out _);
    }

    public static CapturedImage? TryFromClipboard(ClipboardImageData? data, out string? failureReason)
    {
        failureReason = null;
        if (data is null)
        {
            failureReason = "Clipboard image payload is null.";
            return null;
        }

        bool attemptedPng = false;
        bool attemptedEncoded = false;

        if (data.HasPng)
        {
            attemptedPng = true;
            CapturedImage? fromPng = DecodeImage(data.PngBytes.Span);
            if (fromPng is not null)
            {
                return fromPng;
            }
        }

        if (data.HasEncodedImage)
        {
            attemptedEncoded = true;
            CapturedImage? fromEncoded = DecodeImage(data.EncodedImageBytes.Span);
            if (fromEncoded is not null)
            {
                return fromEncoded;
            }
        }

        if (data.Bitmap is { } bmp && bmp.Width > 0 && bmp.Height > 0 && bmp.Stride >= bmp.Width * 4)
        {
            long required = (long)bmp.Stride * bmp.Height;
            if (bmp.Bgra32Pixels.Length >= required)
            {
                byte[] copy = bmp.Bgra32Pixels.ToArray();
                FlattenUnpremulAlphaOverWhiteIfNeeded(copy, bmp.Width, bmp.Height, bmp.Stride);
                return new CapturedImage(
                    new PixelRect(0, 0, bmp.Width, bmp.Height),
                    bmp.Width,
                    bmp.Height,
                    bmp.Stride,
                    copy);
            }

            failureReason = $"Clipboard bitmap buffer ({bmp.Bgra32Pixels.Length} bytes) is smaller than required ({required} bytes).";
            return null;
        }

        if (attemptedPng || attemptedEncoded)
        {
            failureReason = $"Failed to decode clipboard image stream ({data.SourceFormat ?? "encoded"}) and no valid bitmap fallback was available.";
        }
        else
        {
            failureReason = "Clipboard image payload contained neither encoded stream nor valid bitmap pixels.";
        }

        return null;
    }

    private static void FlattenUnpremulAlphaOverWhiteIfNeeded(byte[] bgra, int width, int height, int stride)
    {
        bool hasTransparency = false;
        for (int y = 0; y < height && !hasTransparency; y++)
        {
            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                if (bgra[rowStart + (x * 4) + 3] != 255)
                {
                    hasTransparency = true;
                    break;
                }
            }
        }

        if (!hasTransparency)
        {
            return;
        }

        for (int y = 0; y < height; y++)
        {
            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                int i = rowStart + (x * 4);
                int a = bgra[i + 3];
                if (a == 255)
                {
                    continue;
                }

                int invA = 255 - a;
                bgra[i] = (byte)(((bgra[i] * a) + (255 * invA) + 127) / 255);
                bgra[i + 1] = (byte)(((bgra[i + 1] * a) + (255 * invA) + 127) / 255);
                bgra[i + 2] = (byte)(((bgra[i + 2] * a) + (255 * invA) + 127) / 255);
                bgra[i + 3] = 255;
            }
        }
    }

    private static void FlattenAlphaOverWhiteIfNeeded(byte[] premulBgra)
    {
        bool hasTransparency = false;
        for (int i = 3; i < premulBgra.Length; i += 4)
        {
            if (premulBgra[i] != 255)
            {
                hasTransparency = true;
                break;
            }
        }

        if (!hasTransparency)
        {
            return;
        }

        for (int i = 0; i < premulBgra.Length; i += 4)
        {
            int a = premulBgra[i + 3];
            if (a == 255)
            {
                continue;
            }

            int invA = 255 - a;
            premulBgra[i] = (byte)Math.Min(255, premulBgra[i] + invA);
            premulBgra[i + 1] = (byte)Math.Min(255, premulBgra[i + 1] + invA);
            premulBgra[i + 2] = (byte)Math.Min(255, premulBgra[i + 2] + invA);
            premulBgra[i + 3] = 255;
        }
    }
}

/// <summary>
/// 截图保存默认文件名生成器。
/// </summary>
public static class ImageFileNaming
{
    public static string CreateDefaultPngFileName(DateTimeOffset timestamp)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "Screenshot_{0:yyyyMMdd_HHmmss}.png",
            timestamp);
    }
}
