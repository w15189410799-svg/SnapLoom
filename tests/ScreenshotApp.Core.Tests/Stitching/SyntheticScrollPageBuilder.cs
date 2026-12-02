using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Stitching;

/// <summary>
/// 离线合成逼真纵向页面图像（文字块、卡片、色条、吸顶 Header、固定 Footer、动态右侧滚动条、闪烁光标等），
/// 用于精确 1:1 逐像素验证滚动长截图拼接引擎。
/// </summary>
internal static class SyntheticScrollPageBuilder
{
    public static CapturedImage CreateRichDocument(int width, int totalHeight, int seed = 42, int topBlankRows = 0)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * totalHeight];
        FillRect(pixels, stride, 0, 0, width, totalHeight, b: 250, g: 249, r: 248);

        Random rng = new(seed);
        int y = Math.Max(0, topBlankRows);
        int blockIndex = 0;

        while (y < totalHeight)
        {
            if (blockIndex % 5 == 0 && y + 36 <= totalHeight)
            {
                // 彩色标题横幅 + 左侧色块
                byte cb = (byte)rng.Next(40, 210);
                byte cg = (byte)rng.Next(40, 210);
                byte cr = (byte)rng.Next(40, 210);
                FillRect(pixels, stride, 12, y + 4, Math.Max(16, width - 36), 26, cb, cg, cr);

                int badgeWidth = rng.Next(24, Math.Max(28, width / 3));
                FillRect(pixels, stride, 18, y + 9, Math.Min(badgeWidth, Math.Max(4, width - 48)), 16, 255, 255, 255);
                y += 38;
            }
            else if (y + 22 <= totalHeight)
            {
                // 模拟正文文字行（非均匀分布的词块 + 唯一彩色行标记）
                int cursorX = 16 + rng.Next(0, 24);
                int maxRight = Math.Max(cursorX + 10, width - 32);
                int lineHeight = rng.Next(9, 14);
                byte inkB = (byte)rng.Next(20, 75);
                byte inkG = (byte)rng.Next(20, 75);
                byte inkR = (byte)rng.Next(20, 75);

                // 左侧唯一小图标
                FillRect(
                    pixels,
                    stride,
                    6,
                    y + 3,
                    6,
                    Math.Min(8, totalHeight - y - 3),
                    (byte)rng.Next(30, 230),
                    (byte)rng.Next(30, 230),
                    (byte)rng.Next(30, 230));

                int words = rng.Next(3, 9);
                for (int w = 0; w < words && cursorX < maxRight; w++)
                {
                    int wordW = rng.Next(12, 48);
                    int actualW = Math.Min(wordW, maxRight - cursorX);
                    if (actualW > 0)
                    {
                        FillRect(pixels, stride, cursorX, y + 4, actualW, lineHeight, inkB, inkG, inkR);
                    }

                    cursorX += wordW + rng.Next(6, 18);
                }

                // 偶发细分隔线
                if (blockIndex % 3 == 2 && y + 20 < totalHeight)
                {
                    FillRect(pixels, stride, 10, y + 20, Math.Max(1, width - 28), 1, 200, 200, 205);
                }

                y += 22 + rng.Next(2, 8);
            }
            else
            {
                break;
            }

            blockIndex++;
        }

        return new CapturedImage(new PixelRect(100, 200, width, totalHeight), width, totalHeight, stride, pixels);
    }

    public static CapturedImage SliceViewport(
        CapturedImage sourceDocument,
        int scrollY,
        int viewportHeight,
        int extraStridePaddingBytes = 0)
    {
        int width = sourceDocument.Width;
        int compactStride = width * 4;
        int stride = compactStride + extraStridePaddingBytes;
        byte[] pixels = new byte[stride * viewportHeight];
        ReadOnlySpan<byte> src = sourceDocument.GetPixelBytes();

        for (int r = 0; r < viewportHeight; r++)
        {
            src.Slice((scrollY + r) * sourceDocument.Stride, compactStride)
                .CopyTo(pixels.AsSpan(r * stride, compactStride));
        }

        return new CapturedImage(new PixelRect(100, 200, width, viewportHeight), width, viewportHeight, stride, pixels);
    }

    public static CapturedImage SliceViewportWithChrome(
        CapturedImage contentDocument,
        int scrollY,
        int viewportHeight,
        int headerHeight,
        int footerHeight,
        int scrollbarWidth,
        double scrollProgress)
    {
        int width = contentDocument.Width;
        int stride = width * 4;
        byte[] pixels = new byte[stride * viewportHeight];
        int dynamicHeight = viewportHeight - headerHeight - footerHeight;
        ReadOnlySpan<byte> src = contentDocument.GetPixelBytes();

        // 1) 中间动态内容带
        for (int r = 0; r < dynamicHeight; r++)
        {
            src.Slice((scrollY + r) * contentDocument.Stride, stride)
                .CopyTo(pixels.AsSpan((headerHeight + r) * stride, stride));
        }

        // 2) 固定顶部吸顶 Header（深海军蓝背景 + 亮青色标题块 + 底边分隔线）
        if (headerHeight > 0)
        {
            FillRect(pixels, stride, 0, 0, width, headerHeight, b: 92, g: 54, r: 28);
            FillRect(pixels, stride, 16, Math.Max(2, headerHeight / 4), Math.Min(110, width / 3), Math.Max(6, headerHeight / 2), b: 245, g: 210, r: 90);
            FillRect(pixels, stride, 0, headerHeight - 2, width, 2, b: 140, g: 110, r: 80);
        }

        // 3) 固定底部 Footer（深灰背景 + 绿色状态标签）
        if (footerHeight > 0)
        {
            int footerTop = viewportHeight - footerHeight;
            FillRect(pixels, stride, 0, footerTop, width, footerHeight, b: 52, g: 48, r: 46);
            FillRect(pixels, stride, 0, footerTop, width, 2, b: 110, g: 110, r: 110);
            FillRect(pixels, stride, width - 110, footerTop + Math.Max(2, footerHeight / 4), 72, Math.Max(6, footerHeight / 2), b: 95, g: 195, r: 80);
        }

        // 4) 右侧动态滚动条（轨道 + 随 scrollProgress 下移的滑块）
        if (scrollbarWidth > 0 && scrollbarWidth < width)
        {
            int trackX = width - scrollbarWidth;
            int trackTop = headerHeight;
            int trackHeight = dynamicHeight;
            FillRect(pixels, stride, trackX, trackTop, scrollbarWidth, trackHeight, b: 232, g: 232, r: 232);

            int thumbHeight = Math.Max(24, trackHeight / 4);
            int maxThumbOffset = Math.Max(0, trackHeight - thumbHeight);
            int thumbY = trackTop + (int)Math.Round(Math.Clamp(scrollProgress, 0.0, 1.0) * maxThumbOffset);
            FillRect(pixels, stride, trackX + 2, thumbY, Math.Max(2, scrollbarWidth - 4), thumbHeight, b: 130, g: 130, r: 135);
        }

        return new CapturedImage(new PixelRect(10, 20, width, viewportHeight), width, viewportHeight, stride, pixels);
    }

    public static CapturedImage CloneWithBlinkingCursor(
        CapturedImage frame,
        int cursorX,
        int cursorY,
        int cursorWidth,
        int cursorHeight,
        byte b = 10,
        byte g = 10,
        byte r = 240)
    {
        byte[] copy = frame.GetPixelBytes().ToArray();
        FillRect(copy, frame.Stride, cursorX, cursorY, cursorWidth, cursorHeight, b, g, r);
        return new CapturedImage(frame.SourceBounds, frame.Width, frame.Height, frame.Stride, copy);
    }

    public static CapturedImage CreateSolidImage(int width, int height, byte b, byte g, byte r, int microNoiseAmplitude = 0)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        Random rng = new(1234);

        for (int y = 0; y < height; y++)
        {
            int rowBase = y * stride;
            for (int x = 0; x < width; x++)
            {
                int delta = microNoiseAmplitude > 0 ? rng.Next(-microNoiseAmplitude, microNoiseAmplitude + 1) : 0;
                int idx = rowBase + (x * 4);
                pixels[idx] = (byte)Math.Clamp(b + delta, 0, 255);
                pixels[idx + 1] = (byte)Math.Clamp(g + delta, 0, 255);
                pixels[idx + 2] = (byte)Math.Clamp(r + delta, 0, 255);
                pixels[idx + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    public static CapturedImage CreateVerticalStripesImage(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];

        for (int y = 0; y < height; y++)
        {
            int rowBase = y * stride;
            for (int x = 0; x < width; x++)
            {
                bool dark = (x / 16) % 2 == 0;
                byte val = dark ? (byte)30 : (byte)240;
                int idx = rowBase + (x * 4);
                pixels[idx] = val;
                pixels[idx + 1] = val;
                pixels[idx + 2] = val;
                pixels[idx + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    public static void AssertImagesPixelEqual(CapturedImage expected, CapturedImage actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        AssertRegionPixelEqual(expected, actual, 0, expected.Width, 0, expected.Height);
    }

    public static void AssertRegionPixelEqual(
        CapturedImage expected,
        CapturedImage actual,
        int left,
        int right,
        int top,
        int bottom)
    {
        ReadOnlySpan<byte> exp = expected.GetPixelBytes();
        ReadOnlySpan<byte> act = actual.GetPixelBytes();

        for (int y = top; y < bottom; y++)
        {
            int expRow = y * expected.Stride;
            int actRow = y * actual.Stride;
            for (int x = left; x < right; x++)
            {
                int ei = expRow + (x * 4);
                int ai = actRow + (x * 4);
                if (exp[ei] != act[ai]
                    || exp[ei + 1] != act[ai + 1]
                    || exp[ei + 2] != act[ai + 2]
                    || exp[ei + 3] != act[ai + 3])
                {
                    Assert.Fail(
                        $"Pixel mismatch at ({x}, {y}): expected BGRA=({exp[ei]},{exp[ei + 1]},{exp[ei + 2]},{exp[ei + 3]}), " +
                        $"actual BGRA=({act[ai]},{act[ai + 1]},{act[ai + 2]},{act[ai + 3]}).");
                }
            }
        }
    }

    private static void FillRect(byte[] pixels, int stride, int x, int y, int w, int h, byte b, byte g, byte r)
    {
        for (int row = y; row < y + h; row++)
        {
            int rowBase = row * stride;
            for (int col = x; col < x + w; col++)
            {
                int idx = rowBase + (col * 4);
                pixels[idx] = b;
                pixels[idx + 1] = g;
                pixels[idx + 2] = r;
                pixels[idx + 3] = 255;
            }
        }
    }
}
