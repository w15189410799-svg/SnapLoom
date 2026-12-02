using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 纯 Core + SkiaSharp 的贴图无损像素变换（顺时针 90° 旋转、水平翻转）。
/// 所有 SKImage / SKBitmap / SKCanvas 均采用确定性 using 立即释放，绝不持有非托管句柄。
/// </summary>
public static class PinImageTransformer
{
    /// <summary>
    /// 将贴图顺时针旋转 90°（新宽度为原高度，新高度为原宽度），输出干净 BGRA8888 图像。
    /// </summary>
    public static CapturedImage Rotate90Clockwise(CapturedImage source)
    {
        ArgumentNullException.ThrowIfNull(source);

        int srcWidth = source.Width;
        int srcHeight = source.Height;
        int dstWidth = srcHeight;
        int dstHeight = srcWidth;

        long dstStride64 = (long)dstWidth * 4L;
        long totalBytes64 = dstStride64 * dstHeight;
        if (dstStride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(source), "Transformed image dimensions exceed maximum supported buffer size.");
        }

        SKImageInfo srcInfo = new(srcWidth, srcHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? srcImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
        if (srcImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp source image for 90-degree rotation.");
        }

        SKImageInfo dstInfo = new(dstWidth, dstHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKBitmap dstBitmap = new(dstInfo);
        using (SKCanvas canvas = new(dstBitmap))
        {
            canvas.Clear(SKColors.Black);
            canvas.Translate(dstWidth, 0);
            canvas.RotateDegrees(90);
            canvas.DrawImage(srcImage, 0, 0);
            canvas.Flush();
        }

        byte[] outputPixels = CopyTightBgraPixels(dstBitmap, dstWidth, dstHeight, (int)dstStride64);
        PixelRect nextSourceBounds = source.SourceBounds.IsEmpty
            ? new PixelRect(0, 0, dstWidth, dstHeight)
            : new PixelRect(source.SourceBounds.X, source.SourceBounds.Y, dstWidth, dstHeight);

        return new CapturedImage(nextSourceBounds, dstWidth, dstHeight, (int)dstStride64, outputPixels);
    }

    /// <summary>
    /// 将贴图沿垂直中轴水平镜像翻转（尺寸不变），输出干净 BGRA8888 图像。
    /// </summary>
    public static CapturedImage FlipHorizontal(CapturedImage source)
    {
        ArgumentNullException.ThrowIfNull(source);

        int width = source.Width;
        int height = source.Height;
        long dstStride64 = (long)width * 4L;
        long totalBytes64 = dstStride64 * height;
        if (dstStride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(source), "Transformed image dimensions exceed maximum supported buffer size.");
        }

        SKImageInfo info = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? srcImage = SKImage.FromPixelCopy(info, source.GetPixelBytes(), source.Stride);
        if (srcImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp source image for horizontal flip.");
        }

        using SKBitmap dstBitmap = new(info);
        using (SKCanvas canvas = new(dstBitmap))
        {
            canvas.Clear(SKColors.Black);
            canvas.Translate(width, 0);
            canvas.Scale(-1, 1);
            canvas.DrawImage(srcImage, 0, 0);
            canvas.Flush();
        }

        byte[] outputPixels = CopyTightBgraPixels(dstBitmap, width, height, (int)dstStride64);
        PixelRect nextSourceBounds = source.SourceBounds.IsEmpty
            ? new PixelRect(0, 0, width, height)
            : source.SourceBounds;

        return new CapturedImage(nextSourceBounds, width, height, (int)dstStride64, outputPixels);
    }

    /// <summary>
    /// 按等比高质量缩放生成贴图缩略预览图（绝不放大原图、确定性释放所有 SkiaSharp 非托管句柄）。
    /// </summary>
    public static CapturedImage CreateThumbnail(CapturedImage source, int maxWidth, int maxHeight)
    {
        ArgumentNullException.ThrowIfNull(source);

        (int dstWidth, int dstHeight) = PinEdgeShelfMath.ComputeThumbnailPixelSize(
            source.Width,
            source.Height,
            maxWidth,
            maxHeight);

        if (dstWidth == source.Width && dstHeight == source.Height)
        {
            return source;
        }

        int dstStride = dstWidth * 4;
        SKImageInfo srcInfo = new(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? srcImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
        if (srcImage is null)
        {
            return source;
        }

        SKImageInfo dstInfo = new(dstWidth, dstHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKBitmap dstBitmap = new(dstInfo);
        using (SKCanvas canvas = new(dstBitmap))
        using (SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.Medium
        })
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(srcImage, new SKRect(0, 0, dstWidth, dstHeight), paint);
            canvas.Flush();
        }

        byte[] outputPixels = CopyTightBgraPixels(dstBitmap, dstWidth, dstHeight, dstStride);
        return new CapturedImage(new PixelRect(0, 0, dstWidth, dstHeight), dstWidth, dstHeight, dstStride, outputPixels);
    }

    private static byte[] CopyTightBgraPixels(SKBitmap bitmap, int width, int height, int dstStride)
    {
        byte[] pixels = new byte[dstStride * height];
        ReadOnlySpan<byte> srcSpan = bitmap.GetPixelSpan();
        int srcRowBytes = bitmap.RowBytes;

        if (srcRowBytes == dstStride)
        {
            srcSpan.Slice(0, pixels.Length).CopyTo(pixels);
            return pixels;
        }

        for (int row = 0; row < height; row++)
        {
            srcSpan.Slice(row * srcRowBytes, dstStride)
                .CopyTo(pixels.AsSpan(row * dstStride, dstStride));
        }

        return pixels;
    }
}
