using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using SkiaSharp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Imaging;

public sealed class CapturedImageAndCodecTests
{
    [Fact]
    public void Crop_SingleMonitorSubRegion_CopiesExactPixels()
    {
        FakeFrame frame = CreateSolidFrame(new PixelRect(0, 0, 10, 10), b: 10, g: 20, r: 30, a: 255);
        frame.SetPixel(4, 5, b: 111, g: 222, r: 55, a: 255);

        PixelRect selection = new(3, 4, 4, 3);
        CapturedImage cropped = ImageCropper.Crop(selection, [frame]);

        Assert.Equal(selection, cropped.SourceBounds);
        Assert.Equal(4, cropped.Width);
        Assert.Equal(3, cropped.Height);
        Assert.Equal(16, cropped.Stride);

        ReadOnlySpan<byte> pixels = cropped.GetPixelBytes();
        // (4, 5) 映射到裁剪图像中的 (1, 1)
        int targetIdx = (1 * cropped.Stride) + (1 * 4);
        Assert.Equal(111, pixels[targetIdx]);
        Assert.Equal(222, pixels[targetIdx + 1]);
        Assert.Equal(55, pixels[targetIdx + 2]);
        Assert.Equal(255, pixels[targetIdx + 3]);

        // 其余像素应保持原背景色 (10, 20, 30, 255)
        Assert.Equal(10, pixels[0]);
        Assert.Equal(20, pixels[1]);
        Assert.Equal(30, pixels[2]);
        Assert.Equal(255, pixels[3]);
    }

    [Fact]
    public void Crop_CrossMonitorNegativeCoordinatesAndLShapedVoid_FillsVoidOpaqueBlack()
    {
        // 主屏 (0,0,10,10) 红色；左下方负坐标副屏 (-10,4,10,6) 蓝色；(-10,0,10,4) 为 L 形虚空
        FakeFrame primary = CreateSolidFrame(new PixelRect(0, 0, 10, 10), b: 0, g: 0, r: 240, a: 255);
        FakeFrame leftLower = CreateSolidFrame(new PixelRect(-10, 4, 10, 6), b: 230, g: 10, r: 5, a: 255);

        PixelRect selection = new(-4, 2, 8, 6);
        CapturedImage cropped = ImageCropper.Crop(selection, [primary, leftLower]);

        Assert.Equal(8, cropped.Width);
        Assert.Equal(6, cropped.Height);

        ReadOnlySpan<byte> pixels = cropped.GetPixelBytes();

        // (-4, 2) -> (0, 0) 落在 L 形虚空区，必须是不透明黑 (0,0,0,255)
        AssertPixel(pixels, cropped.Stride, 0, 0, expectedB: 0, expectedG: 0, expectedR: 0, expectedA: 255);

        // (-2, 5) -> (2, 3) 落在左侧负坐标副屏，必须为蓝色 (230,10,5,255)
        AssertPixel(pixels, cropped.Stride, 2, 3, expectedB: 230, expectedG: 10, expectedR: 5, expectedA: 255);

        // (2, 3) -> (6, 1) 落在主屏，必须为红色 (0,0,240,255)
        AssertPixel(pixels, cropped.Stride, 6, 1, expectedB: 0, expectedG: 0, expectedR: 240, expectedA: 255);
    }

    [Fact]
    public void EncodeAndDecodePng_RoundTripsLosslesslyPixelForPixel()
    {
        byte[] bgra = new byte[4 * 3 * 4];
        for (int y = 0; y < 3; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int idx = ((y * 4) + x) * 4;
                bgra[idx] = (byte)(20 + (x * 50));
                bgra[idx + 1] = (byte)(40 + (y * 60));
                bgra[idx + 2] = (byte)(255 - (x * 40) - (y * 20));
                bgra[idx + 3] = 255;
            }
        }

        CapturedImage original = new(new PixelRect(10, 20, 4, 3), 4, 3, 16, bgra);
        byte[] png = ImageCodec.EncodePng(original);

        // PNG 魔数校验: 89 50 4E 47 0D 0A 1A 0A
        Assert.True(png.Length > 8);
        Assert.Equal(0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);

        CapturedImage? decoded = ImageCodec.DecodePng(png);
        Assert.NotNull(decoded);
        Assert.Equal(4, decoded.Width);
        Assert.Equal(3, decoded.Height);
        Assert.Equal(bgra, decoded.GetPixelBytes().ToArray());
    }

    [Fact]
    public void DecodePng_SemiTransparentPng_FlattensOverWhiteAndReturnsOpaque()
    {
        SKImageInfo info = new(4, 1, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using SKBitmap bmp = new(info);
        bmp.SetPixel(0, 0, new SKColor(255, 0, 0, 0));     // 全透明 -> 白底 (B=255,G=255,R=255,A=255)
        bmp.SetPixel(1, 0, new SKColor(0, 0, 255, 255));   // 纯蓝不透明 -> (B=255,G=0,R=0,A=255)
        bmp.SetPixel(2, 0, new SKColor(200, 100, 40, 128)); // 半透明 -> round(c*128/255 + 127) => R≈227, G≈177, B≈147
        bmp.SetPixel(3, 0, new SKColor(0, 0, 0, 128));     // 半透明黑 -> 中灰 (127,127,127,255)

        using SKImage skImg = SKImage.FromBitmap(bmp);
        using SKData data = skImg.Encode(SKEncodedImageFormat.Png, 100);
        byte[] pngBytes = data.ToArray();

        CapturedImage? decoded = ImageCodec.DecodePng(pngBytes);
        Assert.NotNull(decoded);
        ReadOnlySpan<byte> px = decoded.GetPixelBytes();

        AssertPixel(px, decoded.Stride, 0, 0, expectedB: 255, expectedG: 255, expectedR: 255, expectedA: 255);
        AssertPixel(px, decoded.Stride, 1, 0, expectedB: 255, expectedG: 0, expectedR: 0, expectedA: 255);

        // 验证中间 Alpha=128 白底合成公式（允许 ±1 整数舍入公差）
        AssertPixelNear(px, decoded.Stride, 2, 0, expectedB: 147, expectedG: 177, expectedR: 227, expectedA: 255, tolerance: 1);
        AssertPixelNear(px, decoded.Stride, 3, 0, expectedB: 127, expectedG: 127, expectedR: 127, expectedA: 255, tolerance: 1);
    }

    [Fact]
    public void TryFromClipboard_PrefersPngAndFallsBackToBitmap()
    {
        byte[] fallbackBgra = [10, 20, 30, 255];
        ClipboardBitmapData fallbackBitmap = new(1, 1, 4, fallbackBgra);

        CapturedImage? fromFallbackOnly = ImageCodec.TryFromClipboard(new ClipboardImageData(ReadOnlyMemory<byte>.Empty, fallbackBitmap));
        Assert.NotNull(fromFallbackOnly);
        Assert.Equal(fallbackBgra, fromFallbackOnly.GetPixelBytes().ToArray());

        // PNG 合法时优先采用 PNG
        byte[] pngBgra = [99, 88, 77, 255];
        byte[] pngBytes = ImageCodec.EncodePng(new CapturedImage(new PixelRect(0, 0, 1, 1), 1, 1, 4, pngBgra));
        CapturedImage? fromPng = ImageCodec.TryFromClipboard(new ClipboardImageData(pngBytes, fallbackBitmap));
        Assert.NotNull(fromPng);
        Assert.Equal(pngBgra, fromPng.GetPixelBytes().ToArray());

        // 非法 PNG 时优雅回退到 Bitmap
        CapturedImage? invalidPngWithFallback = ImageCodec.TryFromClipboard(new ClipboardImageData(new byte[] { 1, 2, 3, 4 }, fallbackBitmap));
        Assert.NotNull(invalidPngWithFallback);
        Assert.Equal(fallbackBgra, invalidPngWithFallback.GetPixelBytes().ToArray());

        Assert.Null(ImageCodec.TryFromClipboard(null));
        Assert.Null(ImageCodec.DecodePng(ReadOnlySpan<byte>.Empty));
        Assert.Null(ImageCodec.DecodePng([1, 2, 3, 4]));
    }

    [Fact]
    public void TryFromClipboard_DecodesEncodedJpegFlattensTransparentDibBitmapAndReportsFailureReason()
    {
        // 1. 通用 EncodedImageBytes（模拟 CF_HDROP 单张 JPEG 文件或 JFIF 剪贴板来源）
        SKImageInfo info = new(4, 2, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKBitmap bmp = new(info);
        bmp.Erase(new SKColor(40, 120, 220, 255));
        using SKImage skImg = SKImage.FromBitmap(bmp);
        using SKData jpegData = skImg.Encode(SKEncodedImageFormat.Jpeg, 95);
        byte[] jpegBytes = jpegData.ToArray();

        ClipboardImageData fromEncodedPayload = new(
            ReadOnlyMemory<byte>.Empty,
            Bitmap: null,
            EncodedImageBytes: jpegBytes,
            SourceFormat: "CF_HDROP(photo.jpg)");

        CapturedImage? decodedJpeg = ImageCodec.TryFromClipboard(fromEncodedPayload, out string? jpegError);
        Assert.NotNull(decodedJpeg);
        Assert.Null(jpegError);
        Assert.Equal(4, decodedJpeg.Width);
        Assert.Equal(2, decodedJpeg.Height);

        // 2. 带透明 Alpha 的非预乘 CF_DIBV5 位图 -> 应自动合成至白底并全不透明，避免在贴图窗露出黑底
        byte[] transparentBgra =
        [
            0, 0, 255, 0,     // 全透明红 -> 纯白 (255,255,255,255)
            0, 0, 0, 128      // 半透明黑 -> 中灰 (~127,127,127,255)
        ];
        ClipboardImageData fromTransparentDib = new(
            ReadOnlyMemory<byte>.Empty,
            new ClipboardBitmapData(2, 1, 8, transparentBgra),
            SourceFormat: "CF_DIBV5");

        CapturedImage? flattened = ImageCodec.TryFromClipboard(fromTransparentDib, out string? dibError);
        Assert.NotNull(flattened);
        Assert.Null(dibError);
        ReadOnlySpan<byte> px = flattened.GetPixelBytes();
        AssertPixel(px, flattened.Stride, 0, 0, expectedB: 255, expectedG: 255, expectedR: 255, expectedA: 255);
        AssertPixelNear(px, flattened.Stride, 1, 0, expectedB: 127, expectedG: 127, expectedR: 127, expectedA: 255, tolerance: 1);

        // 3. 损坏流且无后备位图 -> 返回 null 并带非空诊断原因
        ClipboardImageData badPayload = new(new byte[] { 1, 2, 3, 4 }, Bitmap: null, SourceFormat: "PNG");
        Assert.Null(ImageCodec.TryFromClipboard(badPayload, out string? badReason));
        Assert.False(string.IsNullOrWhiteSpace(badReason));
    }

    [Fact]
    public void TryFromClipboard_TransparentBitmapWithPaddedStrideAndUnalignedTrailingBytes_FlattensOnlyValidPixelsSafely()
    {
        // 宽度 2（有效 8 字节/行），故意使用非 4 倍数 Stride=10（每行 2 字节填充）且数组末尾多出 1 字节非对齐尾随填充
        const int width = 2;
        const int height = 2;
        const int stride = 10;
        byte[] buffer = new byte[(stride * height) + 1];

        // 行 0：(0,0) 全透明红 -> 纯白；(1,0) 不透明蓝 -> 原值保留；行尾填充 [0xAA, 0xBB] 保持原样
        buffer[0] = 0;
        buffer[1] = 0;
        buffer[2] = 255;
        buffer[3] = 0;
        buffer[4] = 200;
        buffer[5] = 40;
        buffer[6] = 10;
        buffer[7] = 255;
        buffer[8] = 0xAA;
        buffer[9] = 0xBB;

        // 行 1（起始偏移 10，非 4 倍数）：(0,1) 半透明黑 -> 中灰；(1,1) 不透明绿 -> 原值保留；行尾填充 + 末尾 1 字节尾随
        buffer[10] = 0;
        buffer[11] = 0;
        buffer[12] = 0;
        buffer[13] = 128;
        buffer[14] = 20;
        buffer[15] = 220;
        buffer[16] = 30;
        buffer[17] = 255;
        buffer[18] = 0xCC;
        buffer[19] = 0xDD;
        buffer[20] = 0xEE;

        ClipboardImageData payload = new(
            ReadOnlyMemory<byte>.Empty,
            new ClipboardBitmapData(width, height, stride, buffer),
            SourceFormat: "CF_DIBV5");

        CapturedImage? result = ImageCodec.TryFromClipboard(payload, out string? error);
        Assert.NotNull(result);
        Assert.Null(error);

        ReadOnlySpan<byte> px = result.GetPixelBytes();
        AssertPixel(px, stride, 0, 0, expectedB: 255, expectedG: 255, expectedR: 255, expectedA: 255);
        AssertPixel(px, stride, 1, 0, expectedB: 200, expectedG: 40, expectedR: 10, expectedA: 255);
        AssertPixelNear(px, stride, 0, 1, expectedB: 127, expectedG: 127, expectedR: 127, expectedA: 255, tolerance: 1);
        AssertPixel(px, stride, 1, 1, expectedB: 20, expectedG: 220, expectedR: 30, expectedA: 255);

        // 行尾填充与非 4 倍数尾随字节不得被越界访问或错误改写
        Assert.Equal(0xAA, px[8]);
        Assert.Equal(0xBB, px[9]);
        Assert.Equal(0xCC, px[18]);
        Assert.Equal(0xDD, px[19]);
        Assert.Equal(0xEE, px[20]);
    }

    [Fact]
    public void ImageFileNaming_FormatsTimestampConsistently()
    {
        DateTimeOffset ts = new(2026, 11, 25, 9, 5, 42, TimeSpan.FromHours(8));
        Assert.Equal("Screenshot_20261125_090542.png", ImageFileNaming.CreateDefaultPngFileName(ts));
    }

    private static void AssertPixel(
        ReadOnlySpan<byte> pixels,
        int stride,
        int x,
        int y,
        byte expectedB,
        byte expectedG,
        byte expectedR,
        byte expectedA)
    {
        int idx = (y * stride) + (x * 4);
        Assert.Equal(expectedB, pixels[idx]);
        Assert.Equal(expectedG, pixels[idx + 1]);
        Assert.Equal(expectedR, pixels[idx + 2]);
        Assert.Equal(expectedA, pixels[idx + 3]);
    }

    private static void AssertPixelNear(
        ReadOnlySpan<byte> pixels,
        int stride,
        int x,
        int y,
        byte expectedB,
        byte expectedG,
        byte expectedR,
        byte expectedA,
        int tolerance)
    {
        int idx = (y * stride) + (x * 4);
        Assert.InRange(pixels[idx], expectedB - tolerance, expectedB + tolerance);
        Assert.InRange(pixels[idx + 1], expectedG - tolerance, expectedG + tolerance);
        Assert.InRange(pixels[idx + 2], expectedR - tolerance, expectedR + tolerance);
        Assert.Equal(expectedA, pixels[idx + 3]);
    }

    private static FakeFrame CreateSolidFrame(PixelRect bounds, byte b, byte g, byte r, byte a)
    {
        byte[] pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = a;
        }

        return new FakeFrame(bounds, pixels);
    }

    private sealed class FakeFrame(PixelRect bounds, byte[] pixels) : ICapturedFrame
    {
        public PixelRect Bounds { get; } = bounds;

        public int Width => Bounds.Width;

        public int Height => Bounds.Height;

        public int Stride => Bounds.Width * 4;

        public void SetPixel(int physicalX, int physicalY, byte b, byte g, byte r, byte a)
        {
            int localX = physicalX - Bounds.Left;
            int localY = physicalY - Bounds.Top;
            int idx = (localY * Stride) + (localX * 4);
            pixels[idx] = b;
            pixels[idx + 1] = g;
            pixels[idx + 2] = r;
            pixels[idx + 3] = a;
        }

        public ReadOnlySpan<byte> GetPixelBytes() => pixels;

        public void Dispose()
        {
        }
    }
}
