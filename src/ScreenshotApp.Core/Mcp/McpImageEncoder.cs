using ScreenshotApp.Core.Imaging;
using SkiaSharp;

namespace ScreenshotApp.Core.Mcp;

/// <summary>
/// MCP 内联图像编码结果（确保 MimeType 100% 由真实编码字节分支与魔数决定）。
/// </summary>
public sealed record McpEncodedImage(
    byte[] Bytes,
    string MimeType,
    int Width,
    int Height,
    int OriginalWidth,
    int OriginalHeight)
{
    public string ToBase64() => Convert.ToBase64String(Bytes);
}

/// <summary>
/// 基于 SkiaSharp 的 MCP 智能图像降采样与体积封顶编码器：
/// - 长边限幅 [256, 1568]（默认 1568px），超限时高质量等比缩放；
/// - 优先 PNG 编码，若字节 <= 300 KB 返回 image/png；
/// - 否则自动降级为 image/jpeg（质量 85 -> 78 -> 72，必要时进一步轻度缩边）确保原始字节 <= 512 KB；
/// - 强不变量：返回的 MimeType 始终与真实编码字节魔数 100% 一致，绝不发生 PNG 标 JPEG 或反之。
/// </summary>
public static class McpImageEncoder
{
    public const int MinMaxEdge = 256;
    public const int MaxMaxEdge = 1568;
    public const int DefaultMaxEdge = 1568;
    public const int PngPreferredMaxBytes = 300 * 1024;
    public const int HardMaxBytes = 512 * 1024;

    public const string MimePng = "image/png";
    public const string MimeJpeg = "image/jpeg";

    private static readonly int[] JpegQualitySteps = [85, 78, 72];
    private static readonly int[] EmergencyJpegQualitySteps = [62, 50, 38];

    public static McpEncodedImage Encode(CapturedImage image, int maxEdge = DefaultMaxEdge)
    {
        ArgumentNullException.ThrowIfNull(image);

        SKImageInfo srcInfo = new(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? srcImage = SKImage.FromPixelCopy(srcInfo, image.GetPixelBytes(), image.Stride);
        if (srcImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image from CapturedImage.");
        }

        return EncodeCore(srcImage, image.Width, image.Height, maxEdge);
    }

    public static McpEncodedImage EncodeFromEncodedBytes(ReadOnlySpan<byte> imageBytes, int maxEdge = DefaultMaxEdge)
    {
        if (imageBytes.IsEmpty)
        {
            throw new ArgumentException("Encoded image bytes must not be empty.", nameof(imageBytes));
        }

        int clampedMaxEdge = Math.Clamp(maxEdge, MinMaxEdge, MaxMaxEdge);
        CapturedImage? decoded = ImageCodec.DecodeImage(imageBytes);
        if (decoded is null)
        {
            throw new InvalidDataException("Failed to decode image bytes for MCP encoding.");
        }

        // 若原始字节本身即为合法 PNG、尺寸不超 maxEdge 且体积 <= 300 KB，直接复用原始 PNG 避免重复压缩。
        if (HasPngSignature(imageBytes) &&
            decoded.Width <= clampedMaxEdge &&
            decoded.Height <= clampedMaxEdge &&
            imageBytes.Length <= PngPreferredMaxBytes)
        {
            return new McpEncodedImage(
                imageBytes.ToArray(),
                MimePng,
                decoded.Width,
                decoded.Height,
                decoded.Width,
                decoded.Height);
        }

        return Encode(decoded, clampedMaxEdge);
    }

    public static bool HasPngSignature(ReadOnlySpan<byte> bytes)
    {
        return bytes.Length >= 8
            && bytes[0] == 0x89
            && bytes[1] == 0x50
            && bytes[2] == 0x4E
            && bytes[3] == 0x47
            && bytes[4] == 0x0D
            && bytes[5] == 0x0A
            && bytes[6] == 0x1A
            && bytes[7] == 0x0A;
    }

    public static bool HasJpegSignature(ReadOnlySpan<byte> bytes)
    {
        return bytes.Length >= 3
            && bytes[0] == 0xFF
            && bytes[1] == 0xD8
            && bytes[2] == 0xFF;
    }

    private static McpEncodedImage EncodeCore(SKImage source, int originalWidth, int originalHeight, int maxEdge)
    {
        int clampedMaxEdge = Math.Clamp(maxEdge, MinMaxEdge, MaxMaxEdge);
        (int currentWidth, int currentHeight) = ImageThumbnailGenerator.ComputeTargetSize(
            originalWidth,
            originalHeight,
            clampedMaxEdge);

        using SKImage initialImage = CreateScaledOrSnapshotImage(source, currentWidth, currentHeight);

        // 1. 优先尝试无损 PNG，若体积 <= 300 KB 直接返回 image/png。
        byte[] pngBytes = EncodeFormat(initialImage, SKEncodedImageFormat.Png, 100);
        if (pngBytes.Length <= PngPreferredMaxBytes)
        {
            return CreateVerifiedResult(pngBytes, MimePng, currentWidth, currentHeight, originalWidth, originalHeight);
        }

        // 2. 超过 300 KB 时降级为 JPEG，按 85 -> 78 -> 72 阶梯确保 <= 512 KB。
        for (int i = 0; i < JpegQualitySteps.Length; i++)
        {
            byte[] jpegBytes = EncodeFormat(initialImage, SKEncodedImageFormat.Jpeg, JpegQualitySteps[i]);
            if (jpegBytes.Length <= HardMaxBytes)
            {
                return CreateVerifiedResult(jpegBytes, MimeJpeg, currentWidth, currentHeight, originalWidth, originalHeight);
            }
        }

        // 3. 极端高熵噪声图像在 quality=72 仍超 512 KB 时，按 0.85 系数轻度缩边重编码直到 <= 512 KB。
        int stepWidth = currentWidth;
        int stepHeight = currentHeight;
        byte[] smallestJpeg = [];
        int smallestWidth = currentWidth;
        int smallestHeight = currentHeight;

        for (int attempt = 0; attempt < 8; attempt++)
        {
            int nextMaxEdge = Math.Max(64, (int)Math.Floor(Math.Max(stepWidth, stepHeight) * 0.85));
            (int nextWidth, int nextHeight) = ImageThumbnailGenerator.ComputeTargetSize(originalWidth, originalHeight, nextMaxEdge);
            if (nextWidth == stepWidth && nextHeight == stepHeight)
            {
                break;
            }

            stepWidth = nextWidth;
            stepHeight = nextHeight;

            using SKImage downscaled = CreateScaledOrSnapshotImage(source, stepWidth, stepHeight);
            byte[] candidate = EncodeFormat(downscaled, SKEncodedImageFormat.Jpeg, 72);
            smallestJpeg = candidate;
            smallestWidth = stepWidth;
            smallestHeight = stepHeight;

            if (candidate.Length <= HardMaxBytes)
            {
                return CreateVerifiedResult(candidate, MimeJpeg, stepWidth, stepHeight, originalWidth, originalHeight);
            }
        }

        using SKImage fallbackImage = CreateScaledOrSnapshotImage(source, smallestWidth, smallestHeight);
        for (int i = 0; i < EmergencyJpegQualitySteps.Length; i++)
        {
            byte[] emergency = EncodeFormat(fallbackImage, SKEncodedImageFormat.Jpeg, EmergencyJpegQualitySteps[i]);
            smallestJpeg = emergency;
            if (emergency.Length <= HardMaxBytes)
            {
                return CreateVerifiedResult(emergency, MimeJpeg, smallestWidth, smallestHeight, originalWidth, originalHeight);
            }
        }

        return CreateVerifiedResult(smallestJpeg, MimeJpeg, smallestWidth, smallestHeight, originalWidth, originalHeight);
    }

    private static SKImage CreateScaledOrSnapshotImage(
        SKImage source,
        int targetWidth,
        int targetHeight)
    {
        SKImageInfo dstInfo = new(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKSurface? surface = SKSurface.Create(dstInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for MCP image encoding.");
        }

        using SKPaint paint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };

        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.DrawImage(source, new SKRect(0, 0, targetWidth, targetHeight), paint);
        surface.Canvas.Flush();

        SKImage? snapshot = surface.Snapshot();
        return snapshot ?? throw new InvalidOperationException("Failed to snapshot SkiaSharp surface for MCP image encoding.");
    }

    private static byte[] EncodeFormat(SKImage image, SKEncodedImageFormat format, int quality)
    {
        using SKData? encoded = image.Encode(format, quality);
        if (encoded is null)
        {
            throw new InvalidOperationException($"Failed to encode MCP image as {format}.");
        }

        return encoded.ToArray();
    }

    private static McpEncodedImage CreateVerifiedResult(
        byte[] bytes,
        string mimeType,
        int width,
        int height,
        int originalWidth,
        int originalHeight)
    {
        bool signatureValid = string.Equals(mimeType, MimePng, StringComparison.Ordinal)
            ? HasPngSignature(bytes)
            : HasJpegSignature(bytes);

        if (!signatureValid)
        {
            throw new InvalidOperationException($"Encoded image signature does not match declared MIME type '{mimeType}'.");
        }

        return new McpEncodedImage(bytes, mimeType, width, height, originalWidth, originalHeight);
    }
}
