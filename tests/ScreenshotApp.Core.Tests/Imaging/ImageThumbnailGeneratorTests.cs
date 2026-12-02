using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Imaging;

public sealed class ImageThumbnailGeneratorTests
{
    [Theory]
    [InlineData(1600, 800, 160, 160, 80)]
    [InlineData(600, 1200, 160, 80, 160)]
    [InlineData(120, 90, 160, 120, 90)]
    [InlineData(160, 160, 160, 160, 160)]
    [InlineData(4000, 10, 160, 160, 1)]
    public void ComputeTargetSize_PreservesAspectRatioWithoutUpscaling(
        int srcWidth,
        int srcHeight,
        int maxEdge,
        int expectedWidth,
        int expectedHeight)
    {
        (int width, int height) = ImageThumbnailGenerator.ComputeTargetSize(srcWidth, srcHeight, maxEdge);

        Assert.Equal(expectedWidth, width);
        Assert.Equal(expectedHeight, height);
    }

    [Fact]
    public void GeneratePng_DownscalesLargeImageAndProducesValidDecodablePng()
    {
        CapturedImage source = CreateSolidImage(400, 200, b: 30, g: 120, r: 210);

        ThumbnailData thumbnail = ImageThumbnailGenerator.GeneratePng(source, maxEdge: 100);

        Assert.Equal(100, thumbnail.Width);
        Assert.Equal(50, thumbnail.Height);
        Assert.False(thumbnail.PngBytes.IsEmpty);

        CapturedImage? decoded = ImageCodec.DecodePng(thumbnail.PngBytes.Span);
        Assert.NotNull(decoded);
        Assert.Equal(100, decoded.Width);
        Assert.Equal(50, decoded.Height);

        ReadOnlySpan<byte> px = decoded.GetPixelBytes();
        int center = ((25 * decoded.Stride) + (50 * 4));
        Assert.InRange(px[center], 28, 32);
        Assert.InRange(px[center + 1], 118, 122);
        Assert.InRange(px[center + 2], 208, 212);
        Assert.Equal(255, px[center + 3]);
    }

    [Fact]
    public void GeneratePng_WhenImageAlreadyFitsWithinMaxEdge_DoesNotUpscale()
    {
        CapturedImage source = CreateSolidImage(48, 32, b: 200, g: 50, r: 10);

        ThumbnailData thumbnail = ImageThumbnailGenerator.GeneratePng(source, maxEdge: 160);

        Assert.Equal(48, thumbnail.Width);
        Assert.Equal(32, thumbnail.Height);

        CapturedImage? decoded = ImageCodec.DecodePng(thumbnail.PngBytes.Span);
        Assert.NotNull(decoded);
        Assert.Equal(48, decoded.Width);
        Assert.Equal(32, decoded.Height);

        ReadOnlySpan<byte> px = decoded.GetPixelBytes();
        AssertPixelNear(px, decoded.Stride, 0, 0, b: 200, g: 50, r: 10, tolerance: 0);
        AssertPixelNear(px, decoded.Stride, 24, 16, b: 200, g: 50, r: 10, tolerance: 0);
        AssertPixelNear(px, decoded.Stride, 47, 31, b: 200, g: 50, r: 10, tolerance: 0);
    }

    [Fact]
    public void Resize_ProducesExactTargetDimensionsWithOpaqueAlphaAndAccuratePixels()
    {
        CapturedImage source = CreateSolidImage(80, 40, b: 90, g: 140, r: 45);

        CapturedImage resized = ImageThumbnailGenerator.Resize(source, 20, 10);

        Assert.Equal(20, resized.Width);
        Assert.Equal(10, resized.Height);
        Assert.Equal(80, resized.Stride);

        ReadOnlySpan<byte> px = resized.GetPixelBytes();
        for (int i = 3; i < px.Length; i += 4)
        {
            Assert.Equal(255, px[i]);
        }

        AssertPixelNear(px, resized.Stride, 0, 0, b: 90, g: 140, r: 45, tolerance: 2);
        AssertPixelNear(px, resized.Stride, 10, 5, b: 90, g: 140, r: 45, tolerance: 2);
        AssertPixelNear(px, resized.Stride, 19, 9, b: 90, g: 140, r: 45, tolerance: 2);
    }

    [Fact]
    public void InvalidArguments_ThrowArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageThumbnailGenerator.ComputeTargetSize(0, 10, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageThumbnailGenerator.ComputeTargetSize(10, 0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageThumbnailGenerator.ComputeTargetSize(10, 10, 0));

        CapturedImage valid = CreateSolidImage(10, 10, 10, 20, 30);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageThumbnailGenerator.Resize(valid, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageThumbnailGenerator.Resize(valid, 10, -1));
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte b, byte g, byte r)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static void AssertPixelNear(
        ReadOnlySpan<byte> pixels,
        int stride,
        int x,
        int y,
        byte b,
        byte g,
        byte r,
        int tolerance)
    {
        int idx = (y * stride) + (x * 4);
        Assert.InRange(pixels[idx], Math.Max(0, b - tolerance), Math.Min(255, b + tolerance));
        Assert.InRange(pixels[idx + 1], Math.Max(0, g - tolerance), Math.Min(255, g + tolerance));
        Assert.InRange(pixels[idx + 2], Math.Max(0, r - tolerance), Math.Min(255, r + tolerance));
        Assert.Equal(255, pixels[idx + 3]);
    }
}
