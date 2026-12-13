using ScreenshotApp.Core.Recording.Gif;
using SkiaSharp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording;

public sealed class GifCodecComponentsTests
{
    [Fact]
    public void WuColorQuantizer_SingleSolidColor_ProducesExactPaletteEntry()
    {
        WuColorQuantizer quantizer = new();
        byte[] rgb = new byte[16 * 16 * 3];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = 30;
            rgb[i + 1] = 30;
            rgb[i + 2] = 30;
        }

        quantizer.AddRgb24Frame(rgb);
        GifQuantizedPalette palette = quantizer.BuildPalette();

        Assert.Equal(1, palette.ActiveColorCount);
        Assert.Equal((byte)30, palette.PaletteRgb768[0]);
        Assert.Equal((byte)30, palette.PaletteRgb768[1]);
        Assert.Equal((byte)30, palette.PaletteRgb768[2]);
    }

    [Fact]
    public void GifPaletteLookup_AdaptiveBayer_ZeroDitherWithinThresholdAndDithersAboveThreshold()
    {
        byte[] paletteRgb = new byte[256 * 3];
        // 索引 0 = (30, 30, 30)，索引 1 = (48, 48, 48)
        paletteRgb[0] = 30;
        paletteRgb[1] = 30;
        paletteRgb[2] = 30;
        paletteRgb[3] = 48;
        paletteRgb[4] = 48;
        paletteRgb[5] = 48;

        GifPaletteLookup lookup = new(new GifQuantizedPalette(paletteRgb, ActiveColorCount: 2));

        // 1. 色差 = |32-30|*3 = 6 <= 9 => 全 4×4 网格严格零抖动，恒输出索引 0
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                Assert.Equal((byte)0, lookup.MapPixelWithAdaptiveBayer(32, 32, 32, x, y));
            }
        }

        // 2. 中间色 (39, 39, 39) 距两端各 9*3 = 27 > 9 => 半幅 Bayer 4×4 产生 0 与 1 交替分布
        int count0 = 0;
        int count1 = 0;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                byte index = lookup.MapPixelWithAdaptiveBayer(39, 39, 39, x, y);
                if (index == 0)
                {
                    count0++;
                }
                else if (index == 1)
                {
                    count1++;
                }
            }
        }

        Assert.True(count0 > 0 && count1 > 0, $"Expected adaptive Bayer dithering to mix both colors, got count0={count0}, count1={count1}.");
        Assert.Equal(16, count0 + count1);
    }

    [Fact]
    public void StreamingGifEncoder_HighEntropyFrameTriggeringLzwDictionaryClear_DecodesWithoutError()
    {
        // 128×128 高熵伪随机色彩帧必然填满 4096 槽 12-bit LZW 字典并多次触发 ClearCode 代际清空
        const int width = 128;
        const int height = 128;
        const int stride = width * 4;
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_GifLzw_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            byte[] frame = new byte[height * stride];
            uint state = 0x12345678u;
            for (int i = 0; i < frame.Length; i += 4)
            {
                state = (state * 1664525u) + 1013904223u;
                frame[i] = (byte)(state & 0xFF);
                frame[i + 1] = (byte)((state >> 8) & 0xFF);
                frame[i + 2] = (byte)((state >> 16) & 0xFF);
                frame[i + 3] = 255;
            }

            byte[] gifBytes;
            using (StreamingGifEncoderSession session = new(width, height, tempDir))
            {
                session.AddFrame(frame, stride, delayCentiseconds: 10);
                using MemoryStream ms = new();
                session.Finish(ms);
                gifBytes = ms.ToArray();
            }

            Assert.Empty(Directory.GetFiles(tempDir));

            using SKData data = SKData.CreateCopy(gifBytes);
            using SKCodec? codec = SKCodec.Create(data);
            Assert.NotNull(codec);
            Assert.Equal(1, codec.FrameCount);

            SKImageInfo info = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using SKBitmap decoded = new(info);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, decoded.GetPixels(), new SKCodecOptions(0)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
