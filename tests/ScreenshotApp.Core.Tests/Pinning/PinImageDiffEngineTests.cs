using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinImageDiffEngineTests
{
    [Fact]
    public void ComputeDiff_IdenticalImages_ReturnsZeroDiffAndEmptyChangedBounds()
    {
        CapturedImage a = CreateSolidImage(10, 8, r: 100, g: 150, b: 200);
        CapturedImage b = CreateSolidImage(10, 8, r: 100, g: 150, b: 200);

        PinImageDiffResult result = PinImageDiffEngine.ComputeDiff(a, b, tolerance: 0);

        Assert.Equal(80, result.TotalPixels);
        Assert.Equal(0, result.ChangedPixels);
        Assert.Equal(0.0, result.DiffPercentage, precision: 6);
        Assert.Equal(PixelRect.Empty, result.ChangedBounds);
        Assert.True(result.SameDimensions);
        Assert.Equal(0, result.Tolerance);
        Assert.Equal(10, result.HeatmapImage.Width);
        Assert.Equal(8, result.HeatmapImage.Height);

        // 一致像素应柔和降亮并混入深灰底色，保持不透明
        (byte r, byte g, byte bVal, byte alpha) = ReadPixel(result.HeatmapImage, 3, 4);
        Assert.Equal((byte)255, alpha);
        Assert.True(r < 100 && g < 150 && bVal < 200);
    }

    [Fact]
    public void ComputeDiff_KnownChangedBlockAndTolerance_CountsAndFiltersAccurately()
    {
        CapturedImage a = CreateSolidImage(10, 10, r: 80, g: 80, b: 80);
        CapturedImage b = CreateSolidImage(10, 10, r: 80, g: 80, b: 80);

        // 在 (2..4, 3..5) 放入 3x3 = 9 个轻度差异像素（差值 = 10）
        PaintRect(b, new PixelRect(2, 3, 3, 3), r: 90, g: 80, b: 80);
        // 在 (7, 8) 放入 1 个强差异像素（差值 = 175）
        PaintRect(b, new PixelRect(7, 8, 1, 1), r: 255, g: 80, b: 80);

        PinImageDiffResult exact = PinImageDiffEngine.ComputeDiff(a, b, tolerance: 0);
        Assert.Equal(100, exact.TotalPixels);
        Assert.Equal(10, exact.ChangedPixels);
        Assert.Equal(10.0, exact.DiffPercentage, precision: 6);
        Assert.Equal(new PixelRect(2, 3, 6, 6), exact.ChangedBounds);

        // 轻差异（10）与强差异（175）均被渲染为高饱和热力色而非灰底
        (byte mildR, byte mildG, _, byte mildA) = ReadPixel(exact.HeatmapImage, 2, 3);
        (byte strongR, _, byte strongB, byte strongA) = ReadPixel(exact.HeatmapImage, 7, 8);
        Assert.Equal((byte)255, mildA);
        Assert.Equal((byte)255, strongA);
        Assert.True(mildR > 220 && mildG > 150);
        Assert.True(strongR > 220 && strongB > 80);

        // 容差 = 10 过滤 3x3 微抖块，仅保留 (7, 8) 1 个差异像素
        PinImageDiffResult filtered = PinImageDiffEngine.ComputeDiff(a, b, tolerance: 10);
        Assert.Equal(1, filtered.ChangedPixels);
        Assert.Equal(1.0, filtered.DiffPercentage, precision: 6);
        Assert.Equal(new PixelRect(7, 8, 1, 1), filtered.ChangedBounds);
        Assert.Equal(10, filtered.Tolerance);
    }

    [Fact]
    public void ComputeDiff_DifferentDimensions_CountsSingleSidedOverflowAndLeavesMutualVoidUnchanged()
    {
        // A: 6x4，B: 4x6 => 合并画布 6x6 = 36 像素
        // 重叠区 4x4=16（完全一致）；仅 A 覆盖 2x4=8；仅 B 覆盖 4x2=8；右下角 2x2=4 双方均无像素
        CapturedImage a = CreateSolidImage(6, 4, r: 50, g: 120, b: 180);
        CapturedImage b = CreateSolidImage(4, 6, r: 50, g: 120, b: 180);

        PinImageDiffResult result = PinImageDiffEngine.ComputeDiff(a, b, tolerance: 0);

        Assert.False(result.SameDimensions);
        Assert.Equal(6, result.HeatmapImage.Width);
        Assert.Equal(6, result.HeatmapImage.Height);
        Assert.Equal(36, result.TotalPixels);
        Assert.Equal(16, result.ChangedPixels);
        Assert.Equal(16.0 * 100.0 / 36.0, result.DiffPercentage, precision: 6);
        Assert.Equal(new PixelRect(0, 0, 6, 6), result.ChangedBounds);

        // 右下角 (5, 5) 双方均未覆盖，填充深灰底色 #12161C
        (byte voidR, byte voidG, byte voidB, byte voidA) = ReadPixel(result.HeatmapImage, 5, 5);
        Assert.Equal((byte)0x12, voidR);
        Assert.Equal((byte)0x16, voidG);
        Assert.Equal((byte)0x1C, voidB);
        Assert.Equal((byte)255, voidA);
    }

    [Fact]
    public void RenderSplitCurtain_SupportsVerticalHorizontalDividerAndDifferentDimensions()
    {
        CapturedImage a = CreateSolidImage(8, 4, r: 220, g: 40, b: 40);
        CapturedImage b = CreateSolidImage(8, 6, r: 40, g: 80, b: 230);

        CapturedImage verticalNoLine = PinImageDiffEngine.RenderSplitCurtain(
            a, b, splitRatio: 0.5, PinCurtainOrientation.Vertical, drawDividerLine: false);
        Assert.Equal(8, verticalNoLine.Width);
        Assert.Equal(6, verticalNoLine.Height);

        // 左半 x<4 取 A（y<4 为红色，y>=4 为深灰底色），右半 x>=4 取 B（全为蓝色）
        AssertRgb(verticalNoLine, 1, 1, 220, 40, 40);
        AssertRgb(verticalNoLine, 1, 5, 0x12, 0x16, 0x1C);
        AssertRgb(verticalNoLine, 6, 5, 40, 80, 230);

        // 开启分割线时，x=4 处应渲染高对比度青色线 #38BDF8
        CapturedImage verticalWithLine = PinImageDiffEngine.RenderSplitCurtain(
            a, b, splitRatio: 0.5, PinCurtainOrientation.Vertical, drawDividerLine: true);
        AssertRgb(verticalWithLine, 4, 2, 0x38, 0xBD, 0xF8);

        // 水平卷帘：上 y<3 取 A，下 y>=3 取 B
        CapturedImage horizontal = PinImageDiffEngine.RenderSplitCurtain(
            a, b, splitRatio: 0.5, PinCurtainOrientation.Horizontal, drawDividerLine: false);
        AssertRgb(horizontal, 2, 1, 220, 40, 40);
        AssertRgb(horizontal, 2, 4, 40, 80, 230);
    }

    [Fact]
    public void RenderOnionSkin_BlendsPixelsLinearlyAcrossEqualAndDifferentSizes()
    {
        CapturedImage a = CreateSolidImage(4, 4, r: 200, g: 100, b: 0);
        CapturedImage b = CreateSolidImage(6, 4, r: 0, g: 200, b: 100);

        CapturedImage half = PinImageDiffEngine.RenderOnionSkin(a, b, blendAlpha: 0.5);
        Assert.Equal(6, half.Width);
        Assert.Equal(4, half.Height);

        // 共有区域精确 50% 线性插值：(100, 150, 50)
        AssertRgb(half, 1, 1, 100, 150, 50);

        // 仅 B 存在区域 (5, 1)：A 侧按底色 #12161C (18, 22, 28) 与 B (0, 200, 100) 50% 混合 => (9, 111, 64)
        AssertRgb(half, 5, 1, 9, 111, 64);

        // alpha=0 全显 A；alpha=1 全显 B
        CapturedImage pureA = PinImageDiffEngine.RenderOnionSkin(a, b, blendAlpha: 0.0);
        AssertRgb(pureA, 1, 1, 200, 100, 0);
        CapturedImage pureB = PinImageDiffEngine.RenderOnionSkin(a, b, blendAlpha: 1.0);
        AssertRgb(pureB, 1, 1, 0, 200, 100);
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

    private static void PaintRect(CapturedImage image, PixelRect rect, byte r, byte g, byte b)
    {
        byte[] mutable = image.Pixels.ToArray();
        for (int y = rect.Top; y < rect.Bottom; y++)
        {
            for (int x = rect.Left; x < rect.Right; x++)
            {
                int off = (y * image.Stride) + (x * 4);
                mutable[off] = b;
                mutable[off + 1] = g;
                mutable[off + 2] = r;
                mutable[off + 3] = 255;
            }
        }

        // CapturedImage 包装外部数组，但本测试通过反射或构造副本更安全——直接改为返回新对象更好
        Buffer.BlockCopy(mutable, 0, GetBackingArray(image), 0, mutable.Length);
    }

    private static byte[] GetBackingArray(CapturedImage image)
    {
        bool ok = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(image.Pixels, out ArraySegment<byte> seg);
        Assert.True(ok);
        return seg.Array!;
    }

    private static (byte R, byte G, byte B, byte A) ReadPixel(CapturedImage image, int x, int y)
    {
        ReadOnlySpan<byte> span = image.GetPixelBytes();
        int off = (y * image.Stride) + (x * 4);
        return (span[off + 2], span[off + 1], span[off], span[off + 3]);
    }

    private static void AssertRgb(CapturedImage image, int x, int y, byte r, byte g, byte b)
    {
        (byte actualR, byte actualG, byte actualB, byte actualA) = ReadPixel(image, x, y);
        Assert.Equal(r, actualR);
        Assert.Equal(g, actualG);
        Assert.Equal(b, actualB);
        Assert.Equal((byte)255, actualA);
    }
}
