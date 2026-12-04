using ScreenshotApp.Core.Imaging;
using SkiaSharp;

namespace ScreenshotApp.Core.History;

/// <summary>
/// 历史记录 320px JPEG 缩略图构建结果（兼容 Win10 LTSC WIC，严禁输出 WebP）。
/// </summary>
public sealed record HistoryThumbnailResult(int Width, int Height, byte[] JpegBytes);

/// <summary>
/// 纯 Core SkiaSharp 历史缩略图构建器：
/// - 统一输出长边 ≤ 320px 的 JPEG（quality = 82）；
/// - 极端超长滚动图保护：当 height / width > 2.5 时，先裁取顶部 width × (int)(width * 1.5) 区域再缩放，
///   避免长截图被压缩成细线无法辨认；
/// - 全部 Skia 非托管对象采用确定性 using 释放。
/// </summary>
public static class HistoryThumbnailBuilder
{
    public const int DefaultMaxEdge = 320;
    public const int DefaultJpegQuality = 82;
    public const double UltraTallAspectRatioThreshold = 2.5;
    public const double UltraTallCropHeightFactor = 1.5;

    public static HistoryThumbnailResult BuildFromCapturedImage(
        CapturedImage source,
        int maxEdge = DefaultMaxEdge,
        int jpegQuality = DefaultJpegQuality)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateParameters(maxEdge, jpegQuality);

        SKImageInfo srcInfo = new(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? skImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
        if (skImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image from captured pixel buffer.");
        }

        return EncodeThumbnail(skImage, maxEdge, jpegQuality);
    }

    public static HistoryThumbnailResult BuildFromPngBytes(
        ReadOnlySpan<byte> pngBytes,
        int maxEdge = DefaultMaxEdge,
        int jpegQuality = DefaultJpegQuality)
    {
        if (pngBytes.IsEmpty)
        {
            throw new ArgumentException("PNG byte buffer must not be empty.", nameof(pngBytes));
        }

        ValidateParameters(maxEdge, jpegQuality);

        using SKData data = SKData.CreateCopy(pngBytes);
        using SKImage? skImage = SKImage.FromEncodedData(data);
        if (skImage is null || skImage.Width <= 0 || skImage.Height <= 0)
        {
            throw new InvalidOperationException("Failed to decode encoded image bytes for history thumbnail.");
        }

        return EncodeThumbnail(skImage, maxEdge, jpegQuality);
    }

    public static (int CropWidth, int CropHeight, int TargetWidth, int TargetHeight) ComputePlan(
        int sourceWidth,
        int sourceHeight,
        int maxEdge = DefaultMaxEdge)
    {
        if (sourceWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), sourceWidth, "Source width must be positive.");
        }

        if (sourceHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceHeight), sourceHeight, "Source height must be positive.");
        }

        if (maxEdge <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEdge), maxEdge, "Max edge must be positive.");
        }

        int cropWidth = sourceWidth;
        int cropHeight = sourceHeight;

        // 精确判断 height / width > 2.5（等价于 2 * height > 5 * width），避免浮点边界误差。
        if ((long)sourceHeight * 2L > (long)sourceWidth * 5L)
        {
            cropHeight = Math.Clamp((int)(sourceWidth * UltraTallCropHeightFactor), 1, sourceHeight);
        }

        (int targetWidth, int targetHeight) = ImageThumbnailGenerator.ComputeTargetSize(cropWidth, cropHeight, maxEdge);
        return (cropWidth, cropHeight, targetWidth, targetHeight);
    }

    private static HistoryThumbnailResult EncodeThumbnail(SKImage sourceImage, int maxEdge, int jpegQuality)
    {
        (int cropWidth, int cropHeight, int targetWidth, int targetHeight) = ComputePlan(
            sourceImage.Width,
            sourceImage.Height,
            maxEdge);

        SKImageInfo dstInfo = new(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKSurface? surface = SKSurface.Create(dstInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for history thumbnail.");
        }

        using SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };

        // JPEG 无透明通道，统一白底复合防透明图出现黑边。
        surface.Canvas.Clear(SKColors.White);
        SKRect srcRect = new(0, 0, cropWidth, cropHeight);
        SKRect dstRect = new(0, 0, targetWidth, targetHeight);
        surface.Canvas.DrawImage(sourceImage, srcRect, dstRect, paint);
        surface.Canvas.Flush();

        using SKImage? snapshot = surface.Snapshot();
        if (snapshot is null)
        {
            throw new InvalidOperationException("Failed to snapshot history thumbnail surface.");
        }

        using SKData? encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, jpegQuality);
        if (encoded is null)
        {
            throw new InvalidOperationException("Failed to encode history thumbnail as JPEG.");
        }

        return new HistoryThumbnailResult(targetWidth, targetHeight, encoded.ToArray());
    }

    private static void ValidateParameters(int maxEdge, int jpegQuality)
    {
        if (maxEdge <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEdge), maxEdge, "Max edge must be positive.");
        }

        if (jpegQuality < 1 || jpegQuality > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(jpegQuality), jpegQuality, "JPEG quality must be in 1..100.");
        }
    }
}
