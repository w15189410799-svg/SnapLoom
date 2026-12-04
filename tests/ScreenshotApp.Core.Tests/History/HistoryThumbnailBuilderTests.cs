using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.History;

public sealed class HistoryThumbnailBuilderTests
{
    [Fact]
    public void BuildFromCapturedImage_StandardLandscape_Outputs320pxJpegMagic()
    {
        CapturedImage source = CreateSolidImage(1280, 720, r: 30, g: 140, b: 220);

        HistoryThumbnailResult result = HistoryThumbnailBuilder.BuildFromCapturedImage(source);

        Assert.Equal(320, result.Width);
        Assert.Equal(180, result.Height);
        Assert.True(result.JpegBytes.Length > 4);
        Assert.Equal(0xFF, result.JpegBytes[0]);
        Assert.Equal(0xD8, result.JpegBytes[1]);
        Assert.Equal(0xFF, result.JpegBytes[2]);

        CapturedImage? decoded = ImageCodec.DecodeImage(result.JpegBytes);
        Assert.NotNull(decoded);
        Assert.Equal(320, decoded.Width);
        Assert.Equal(180, decoded.Height);
    }

    [Fact]
    public void BuildFromCapturedImage_SmallImage_DoesNotUpscaleAndEncodesJpeg()
    {
        CapturedImage source = CreateSolidImage(120, 80, r: 200, g: 50, b: 60);

        HistoryThumbnailResult result = HistoryThumbnailBuilder.BuildFromCapturedImage(source);

        Assert.Equal(120, result.Width);
        Assert.Equal(80, result.Height);
        Assert.Equal(0xFF, result.JpegBytes[0]);
        Assert.Equal(0xD8, result.JpegBytes[1]);
    }

    [Fact]
    public void BuildFromPngBytes_UltraTallScrollingImage_CropsTop1Point5RatioBeforeScaling()
    {
        // 400 x 2000 (aspect ratio = 5.0 > 2.5): 顶部 600px 为纯红，底部 1400px 为纯蓝。
        // 应先裁取顶部 400 x 600 再缩至长边 320px -> 213 x 320，且缩略图全区域均为红色。
        CapturedImage tallImage = CreateTwoToneVerticalImage(
            width: 400,
            height: 2000,
            splitY: 600,
            topRgb: (230, 30, 30),
            bottomRgb: (20, 40, 235));
        byte[] pngBytes = ImageCodec.EncodePng(tallImage);

        HistoryThumbnailResult thumb = HistoryThumbnailBuilder.BuildFromPngBytes(pngBytes);

        Assert.Equal(213, thumb.Width);
        Assert.Equal(320, thumb.Height);
        Assert.Equal(0xFF, thumb.JpegBytes[0]);
        Assert.Equal(0xD8, thumb.JpegBytes[1]);

        CapturedImage? decoded = ImageCodec.DecodeImage(thumb.JpegBytes);
        Assert.NotNull(decoded);
        ReadOnlySpan<byte> pixels = decoded.GetPixelBytes();

        // 采样底部像素（若未裁剪而是整图压缩，此处必为蓝色；裁剪顶部后此处仍应为红色）。
        int bottomOffset = ((decoded.Height - 4) * decoded.Stride) + ((decoded.Width / 2) * 4);
        byte b = pixels[bottomOffset];
        byte r = pixels[bottomOffset + 2];
        Assert.True(r > 180, $"Expected red top-cropped thumbnail bottom pixel, got R={r}, B={b}.");
        Assert.True(b < 80, $"Expected non-blue top-cropped thumbnail bottom pixel, got R={r}, B={b}.");
    }

    [Fact]
    public void ComputePlan_BoundaryAspectRatio2Point5_DoesNotCrop()
    {
        (int cropW, int cropH, int targetW, int targetH) = HistoryThumbnailBuilder.ComputePlan(400, 1000, 320);

        Assert.Equal(400, cropW);
        Assert.Equal(1000, cropH);
        Assert.Equal(128, targetW);
        Assert.Equal(320, targetH);
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte r, byte g, byte b)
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

    private static CapturedImage CreateTwoToneVerticalImage(
        int width,
        int height,
        int splitY,
        (byte R, byte G, byte B) topRgb,
        (byte R, byte G, byte B) bottomRgb)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            (byte r, byte g, byte b) = y < splitY ? topRgb : bottomRgb;
            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                int offset = rowStart + (x * 4);
                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }
}
