using ScreenshotApp.Core.Imaging;
using SkiaSharp;

namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 增量保存的紧凑水平像素条带，避免每帧全量拷贝整张巨型长图画布。
/// </summary>
internal sealed class StitchStrip
{
    public StitchStrip(int width, int height, byte[] compactBgraPixels)
    {
        Width = width;
        Height = height;
        Stride = width * 4;
        Pixels = compactBgraPixels;
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    public byte[] Pixels { get; }

    public static StitchStrip Extract(CapturedImage source, int startY, int rowCount)
    {
        int width = source.Width;
        int compactStride = width * 4;
        byte[] buffer = new byte[compactStride * rowCount];
        ReadOnlySpan<byte> srcPixels = source.GetPixelBytes();
        int srcStride = source.Stride;

        for (int row = 0; row < rowCount; row++)
        {
            int srcOffset = (startY + row) * srcStride;
            int dstOffset = row * compactStride;
            srcPixels.Slice(srcOffset, compactStride).CopyTo(buffer.AsSpan(dstOffset, compactStride));
        }

        return new StitchStrip(width, rowCount, buffer);
    }
}

/// <summary>
/// 直接基于分段条带绘制轻量级实时预览缩略图，全程不构造完整巨型画布，
/// 所有 SkiaSharp 非托管资源确定性释放。
/// </summary>
internal static class ScrollStitchPreviewRenderer
{
    public static (int Width, int Height) ComputePreviewSize(
        int sourceWidth,
        int sourceHeight,
        int maxWidth,
        int maxHeight)
    {
        if (sourceWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), sourceWidth, "Source width must be positive.");
        }

        if (sourceHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceHeight), sourceHeight, "Source height must be positive.");
        }

        if (maxWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWidth), maxWidth, "Max width must be positive.");
        }

        if (maxHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxHeight), maxHeight, "Max height must be positive.");
        }

        if (sourceWidth <= maxWidth && sourceHeight <= maxHeight)
        {
            return (sourceWidth, sourceHeight);
        }

        double scale = Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight);
        int targetWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale, MidpointRounding.AwayFromZero));
        int targetHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale, MidpointRounding.AwayFromZero));

        targetWidth = Math.Min(targetWidth, maxWidth);
        targetHeight = Math.Min(targetHeight, maxHeight);
        return (targetWidth, targetHeight);
    }

    public static ThumbnailData RenderPreviewPng(
        int totalWidth,
        int totalHeight,
        IReadOnlyList<StitchStrip> committedStrips,
        CapturedImage? tailFrame,
        int tailStartY,
        int tailRowCount,
        int maxWidth,
        int maxHeight)
    {
        (int targetWidth, int targetHeight) = ComputePreviewSize(totalWidth, totalHeight, maxWidth, maxHeight);

        SKImageInfo dstInfo = new(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(dstInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for scroll preview.");
        }

        using SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.Medium
        };

        surface.Canvas.Clear(SKColors.Black);
        float scaleY = (float)targetHeight / totalHeight;
        int currentY = 0;

        for (int i = 0; i < committedStrips.Count; i++)
        {
            StitchStrip strip = committedStrips[i];
            if (strip.Height <= 0)
            {
                continue;
            }

            DrawSlice(surface.Canvas, strip.Pixels, strip.Width, strip.Height, strip.Stride, currentY, scaleY, targetWidth, paint);
            currentY += strip.Height;
        }

        if (tailFrame is not null && tailRowCount > 0)
        {
            ReadOnlySpan<byte> tailPixels = tailFrame.GetPixelBytes();
            int byteOffset = tailStartY * tailFrame.Stride;
            int byteLength = tailRowCount * tailFrame.Stride;
            ReadOnlySpan<byte> slice = tailPixels.Slice(byteOffset, byteLength);
            DrawSlice(surface.Canvas, slice, tailFrame.Width, tailRowCount, tailFrame.Stride, currentY, scaleY, targetWidth, paint);
        }

        surface.Canvas.Flush();

        using SKImage? snapshot = surface.Snapshot();
        if (snapshot is null)
        {
            throw new InvalidOperationException("Failed to snapshot scroll preview surface.");
        }

        using SKData? encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null)
        {
            throw new InvalidOperationException("Failed to encode scroll preview PNG.");
        }

        return new ThumbnailData(targetWidth, targetHeight, encoded.ToArray());
    }

    public static ThumbnailData RenderTailPreviewPng(
        int totalWidth,
        int totalHeight,
        IReadOnlyList<StitchStrip> committedStrips,
        CapturedImage? tailFrame,
        int tailStartY,
        int tailRowCount,
        int maxWidth,
        int maxHeight)
    {
        if (totalWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalWidth), totalWidth, "Source width must be positive.");
        }

        if (totalHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalHeight), totalHeight, "Source height must be positive.");
        }

        if (maxWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWidth), maxWidth, "Max width must be positive.");
        }

        if (maxHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxHeight), maxHeight, "Max height must be positive.");
        }

        double widthScale = Math.Min(1.0, (double)maxWidth / totalWidth);
        double fullScaledHeight = totalHeight * widthScale;

        int targetWidth = Math.Clamp((int)Math.Round(totalWidth * widthScale, MidpointRounding.AwayFromZero), 1, maxWidth);
        int targetHeight;
        int visibleRows;
        int cropStartY;

        if (fullScaledHeight <= maxHeight)
        {
            targetHeight = Math.Clamp((int)Math.Round(fullScaledHeight, MidpointRounding.AwayFromZero), 1, maxHeight);
            visibleRows = totalHeight;
            cropStartY = 0;
        }
        else
        {
            targetHeight = maxHeight;
            visibleRows = Math.Clamp((int)Math.Ceiling(targetHeight / widthScale), 1, totalHeight);
            cropStartY = totalHeight - visibleRows;
        }

        SKImageInfo dstInfo = new(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(dstInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for scroll tail preview.");
        }

        using SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.Medium
        };

        surface.Canvas.Clear(SKColors.Black);
        float scaleY = (float)targetHeight / visibleRows;
        int currentY = 0;

        for (int i = 0; i < committedStrips.Count; i++)
        {
            StitchStrip strip = committedStrips[i];
            if (strip.Height <= 0)
            {
                continue;
            }

            int segStart = currentY;
            int segEnd = currentY + strip.Height;
            currentY = segEnd;

            int overlapStart = Math.Max(segStart, cropStartY);
            int overlapEnd = Math.Min(segEnd, totalHeight);
            if (overlapEnd <= overlapStart)
            {
                continue;
            }

            int localRowOffset = overlapStart - segStart;
            int rowsToDraw = overlapEnd - overlapStart;
            ReadOnlySpan<byte> slice = strip.Pixels.AsSpan(localRowOffset * strip.Stride, rowsToDraw * strip.Stride);
            DrawSlice(surface.Canvas, slice, strip.Width, rowsToDraw, strip.Stride, overlapStart - cropStartY, scaleY, targetWidth, paint);
        }

        if (tailFrame is not null && tailRowCount > 0)
        {
            int segStart = currentY;
            int segEnd = currentY + tailRowCount;
            int overlapStart = Math.Max(segStart, cropStartY);
            int overlapEnd = Math.Min(segEnd, totalHeight);
            if (overlapEnd > overlapStart)
            {
                int localFrameRow = tailStartY + (overlapStart - segStart);
                int rowsToDraw = overlapEnd - overlapStart;
                ReadOnlySpan<byte> tailPixels = tailFrame.GetPixelBytes();
                ReadOnlySpan<byte> slice = tailPixels.Slice(localFrameRow * tailFrame.Stride, rowsToDraw * tailFrame.Stride);
                DrawSlice(surface.Canvas, slice, tailFrame.Width, rowsToDraw, tailFrame.Stride, overlapStart - cropStartY, scaleY, targetWidth, paint);
            }
        }

        surface.Canvas.Flush();

        using SKImage? snapshot = surface.Snapshot();
        if (snapshot is null)
        {
            throw new InvalidOperationException("Failed to snapshot scroll tail preview surface.");
        }

        using SKData? encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null)
        {
            throw new InvalidOperationException("Failed to encode scroll tail preview PNG.");
        }

        return new ThumbnailData(targetWidth, targetHeight, encoded.ToArray());
    }

    private static void DrawSlice(
        SKCanvas canvas,
        ReadOnlySpan<byte> bgraPixels,
        int width,
        int height,
        int stride,
        int sourceTopY,
        float scaleY,
        int targetWidth,
        SKPaint paint)
    {
        SKImageInfo srcInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? stripImage = SKImage.FromPixelCopy(srcInfo, bgraPixels, stride);
        if (stripImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image for scroll preview strip.");
        }

        float dstTop = sourceTopY * scaleY;
        float dstBottom = (sourceTopY + height) * scaleY;
        canvas.DrawImage(stripImage, new SKRect(0, dstTop, targetWidth, dstBottom), paint);
    }
}
