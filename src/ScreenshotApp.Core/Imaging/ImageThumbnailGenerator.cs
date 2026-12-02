using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Imaging;

/// <summary>
/// 生成的缩略图结果（已编码 PNG 字节流与缩放后像素尺寸）。
/// </summary>
public sealed record ThumbnailData(int Width, int Height, ReadOnlyMemory<byte> PngBytes);

/// <summary>
/// 基于 SkiaSharp 的等比缩略图生成器，用于悬浮队列胶囊轻量化预览以压低常驻内存。
/// 所有 Skia 非托管对象均采用确定性 using 释放。
/// </summary>
public static class ImageThumbnailGenerator
{
    public static (int Width, int Height) ComputeTargetSize(int sourceWidth, int sourceHeight, int maxEdge)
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

        if (sourceWidth <= maxEdge && sourceHeight <= maxEdge)
        {
            return (sourceWidth, sourceHeight);
        }

        double scale = Math.Min((double)maxEdge / sourceWidth, (double)maxEdge / sourceHeight);
        int targetWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale, MidpointRounding.AwayFromZero));
        int targetHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale, MidpointRounding.AwayFromZero));

        targetWidth = Math.Min(targetWidth, maxEdge);
        targetHeight = Math.Min(targetHeight, maxEdge);
        return (targetWidth, targetHeight);
    }

    public static ThumbnailData GeneratePng(CapturedImage source, int maxEdge)
    {
        ArgumentNullException.ThrowIfNull(source);

        (int targetWidth, int targetHeight) = ComputeTargetSize(source.Width, source.Height, maxEdge);
        if (targetWidth == source.Width && targetHeight == source.Height)
        {
            byte[] originalPng = ImageCodec.EncodePng(source);
            return new ThumbnailData(source.Width, source.Height, originalPng);
        }

        SKImageInfo srcInfo = new(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? srcImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
        if (srcImage is null)
        {
            throw new InvalidOperationException("Failed to create source SkiaSharp image for thumbnail generation.");
        }

        SKImageInfo dstInfo = new(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(dstInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for thumbnail generation.");
        }

        using SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };

        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawImage(srcImage, new SKRect(0, 0, targetWidth, targetHeight), paint);
        surface.Canvas.Flush();

        using SKImage? snapshot = surface.Snapshot();
        if (snapshot is null)
        {
            throw new InvalidOperationException("Failed to snapshot thumbnail surface.");
        }

        using SKData? encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null)
        {
            throw new InvalidOperationException("Failed to encode thumbnail as PNG.");
        }

        return new ThumbnailData(targetWidth, targetHeight, encoded.ToArray());
    }

    public static CapturedImage Resize(CapturedImage source, int targetWidth, int targetHeight)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (targetWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetWidth), targetWidth, "Target width must be positive.");
        }

        if (targetHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetHeight), targetHeight, "Target height must be positive.");
        }

        long stride64 = (long)targetWidth * 4L;
        long totalBytes64 = stride64 * targetHeight;
        if (stride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "Target image dimensions exceed maximum supported buffer size.");
        }

        SKImageInfo srcInfo = new(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? srcImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
        if (srcImage is null)
        {
            throw new InvalidOperationException("Failed to create source SkiaSharp image.");
        }

        SKImageInfo dstInfo = new(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(dstInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface.");
        }

        using SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };

        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawImage(srcImage, new SKRect(0, 0, targetWidth, targetHeight), paint);
        surface.Canvas.Flush();

        using SKPixmap? pixmap = surface.PeekPixels();
        if (pixmap is null)
        {
            throw new InvalidOperationException("Failed to peek pixels from resized SkiaSharp surface.");
        }

        int stride = targetWidth * 4;
        byte[] output = new byte[stride * targetHeight];
        ReadOnlySpan<byte> srcSpan = pixmap.GetPixelSpan();
        int srcRowBytes = pixmap.RowBytes;

        for (int row = 0; row < targetHeight; row++)
        {
            srcSpan.Slice(row * srcRowBytes, stride)
                .CopyTo(output.AsSpan(row * stride, stride));
        }

        for (int alphaIdx = 3; alphaIdx < output.Length; alphaIdx += 4)
        {
            output[alphaIdx] = 255;
        }

        return new CapturedImage(
            new PixelRect(0, 0, targetWidth, targetHeight),
            targetWidth,
            targetHeight,
            stride,
            output);
    }
}
