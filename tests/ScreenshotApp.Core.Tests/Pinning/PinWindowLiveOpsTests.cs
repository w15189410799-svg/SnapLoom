using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinWindowLiveOpsTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo NegativeSecondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1920, 0, 1920, 1080),
        new PixelRect(-1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void ComputeNextOpacity_AndAlphaByte_StepSnapAndClampAccurately()
    {
        Assert.Equal(0.9, PinWindowMath.ComputeNextOpacity(1.0, -1), precision: 4);
        Assert.Equal(0.8, PinWindowMath.ComputeNextOpacity(0.9, -1), precision: 4);
        Assert.Equal(1.0, PinWindowMath.ComputeNextOpacity(0.9, +1));
        Assert.Equal(1.0, PinWindowMath.ComputeNextOpacity(0.9995, 0));
        Assert.Equal(1.0, PinWindowMath.ComputeNextOpacity(0.95, +1));
        Assert.Equal(PinWindowMath.MinOpacity, PinWindowMath.ComputeNextOpacity(0.25, -5));
        Assert.Equal(PinWindowMath.MaxOpacity, PinWindowMath.ComputeNextOpacity(0.85, +10));

        // 连续向下步进 8 步到 0.20 再向上 8 步回精确 1.00，不得浮点漂移
        double current = 1.0;
        for (int i = 0; i < 8; i++)
        {
            current = PinWindowMath.ComputeNextOpacity(current, -1);
        }

        Assert.Equal(0.20, current);
        Assert.Equal((byte)51, PinWindowMath.OpacityToAlphaByte(current));

        for (int i = 0; i < 8; i++)
        {
            current = PinWindowMath.ComputeNextOpacity(current, +1);
        }

        Assert.Equal(1.00, current);
        Assert.Equal((byte)255, PinWindowMath.OpacityToAlphaByte(current));

        Assert.Equal((byte)191, PinWindowMath.OpacityToAlphaByte(PinWindowMath.ClickThroughAutoDimOpacity));
        Assert.Equal((byte)204, PinWindowMath.OpacityToAlphaByte(0.80));
        Assert.Equal((byte)153, PinWindowMath.OpacityToAlphaByte(0.60));
        Assert.Equal((byte)102, PinWindowMath.OpacityToAlphaByte(0.40));
    }

    [Fact]
    public void ComputeCollapsedThumbnailBounds_AdaptsToAspectRatioDpiAndClampsToMonitorWorkArea()
    {
        // 1:1 方图 @ 100% DPI -> 72x72 内容 + 2px 边框 = 74x74，锚定原左上角
        PixelRect squareCollapsed = PinWindowMath.ComputeCollapsedThumbnailBounds(
            new PixelRect(-1200, 300, 402, 402),
            sourceWidth: 400,
            sourceHeight: 400,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0,
            NegativeSecondary100,
            borderPhysicalPixels: 1);
        Assert.Equal(new PixelRect(-1200, 300, 74, 74), squareCollapsed);

        // 16:9 宽图 @ 150% DPI -> max=144, min=48, 折算为 144x81 内容 + 2px 边框 = 146x83
        PixelRect wide150Collapsed = PinWindowMath.ComputeCollapsedThumbnailBounds(
            new PixelRect(200, 180, 1602, 902),
            sourceWidth: 1600,
            sourceHeight: 900,
            dpiScaleX: 1.5,
            dpiScaleY: 1.5,
            Primary150,
            borderPhysicalPixels: 1);
        Assert.Equal(200, wide150Collapsed.Left);
        Assert.Equal(180, wide150Collapsed.Top);
        Assert.Equal(146, wide150Collapsed.Width);
        Assert.Equal(83, wide150Collapsed.Height);

        // 超长滚动图 1:10 @ 100% DPI -> 短边不小于 32，长边不超过 96
        PixelRect ultraTallCollapsed = PinWindowMath.ComputeCollapsedThumbnailBounds(
            new PixelRect(-50, 1020, 122, 900),
            sourceWidth: 100,
            sourceHeight: 1000,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0,
            NegativeSecondary100,
            borderPhysicalPixels: 1);
        Assert.Equal(34, ultraTallCollapsed.Width);
        Assert.Equal(98, ultraTallCollapsed.Height);
        // 越过底边工作区时夹紧到负坐标副屏工作区内
        Assert.True(ultraTallCollapsed.Right <= NegativeSecondary100.WorkAreaBounds.Right);
        Assert.True(ultraTallCollapsed.Bottom <= NegativeSecondary100.WorkAreaBounds.Bottom);
        Assert.True(ultraTallCollapsed.Left >= NegativeSecondary100.WorkAreaBounds.Left);

        // 极小原图 20x20 @ 100% DPI -> 不低于 32*dpi
        PixelRect tinyCollapsed = PinWindowMath.ComputeCollapsedThumbnailBounds(
            new PixelRect(100, 100, 22, 22),
            sourceWidth: 20,
            sourceHeight: 20,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0,
            Primary150,
            borderPhysicalPixels: 1);
        Assert.Equal(34, tinyCollapsed.Width);
        Assert.Equal(34, tinyCollapsed.Height);
    }

    [Fact]
    public void ComputeExpandedBounds_RestoresOriginalPositionAndScaleWithWorkAreaClamping()
    {
        PixelRect preCollapse = new(-1800, 120, 362, 242);
        PinPlacementResult expanded = PinWindowMath.ComputeExpandedBounds(
            preCollapse,
            sourceWidth: 300,
            sourceHeight: 200,
            restoredScale: 1.2,
            NegativeSecondary100,
            borderPhysicalPixels: 1);

        Assert.Equal(1.2, expanded.Scale, precision: 4);
        Assert.Equal(new PixelRect(-1800, 120, 362, 242), expanded.WindowPhysicalBounds);

        // 若原位置靠右下角且折叠期间旋转导致高出工作区，展开必须夹紧在工作区内
        PixelRect nearBottomRight = new(-200, 900, 202, 102);
        PinPlacementResult clampedExpanded = PinWindowMath.ComputeExpandedBounds(
            nearBottomRight,
            sourceWidth: 100,
            sourceHeight: 300,
            restoredScale: 1.0,
            NegativeSecondary100,
            borderPhysicalPixels: 1);

        Assert.Equal(1.0, clampedExpanded.Scale);
        Assert.Equal(102, clampedExpanded.WindowPhysicalBounds.Width);
        Assert.Equal(302, clampedExpanded.WindowPhysicalBounds.Height);
        Assert.True(clampedExpanded.WindowPhysicalBounds.Bottom <= NegativeSecondary100.WorkAreaBounds.Bottom);
        Assert.True(clampedExpanded.WindowPhysicalBounds.Right <= NegativeSecondary100.WorkAreaBounds.Right);
    }

    [Fact]
    public void ComputeRotated90Bounds_PreservesCenterSwapsDimensionsAndClampsToWorkArea()
    {
        // 原窗口 302x152（内容 300x150 @ 1.0x），中心 (551, 376)
        PixelRect current = new(400, 300, 302, 152);
        PinPlacementResult rotated = PinWindowMath.ComputeRotated90Bounds(
            current,
            rotatedSourceWidth: 150,
            rotatedSourceHeight: 300,
            currentScale: 1.0,
            Primary150,
            borderPhysicalPixels: 1);

        Assert.Equal(1.0, rotated.Scale);
        Assert.Equal(152, rotated.WindowPhysicalBounds.Width);
        Assert.Equal(302, rotated.WindowPhysicalBounds.Height);
        Assert.Equal(551, rotated.WindowPhysicalBounds.Left + (rotated.WindowPhysicalBounds.Width / 2));
        Assert.Equal(376, rotated.WindowPhysicalBounds.Top + (rotated.WindowPhysicalBounds.Height / 2));

        // 紧贴顶边的宽图旋转变竖图时，不能伸出工作区顶部
        PixelRect topEdge = new(100, 0, 402, 102);
        PinPlacementResult clampedRotated = PinWindowMath.ComputeRotated90Bounds(
            topEdge,
            rotatedSourceWidth: 100,
            rotatedSourceHeight: 400,
            currentScale: 1.0,
            Primary150,
            borderPhysicalPixels: 1);

        Assert.Equal(0, clampedRotated.WindowPhysicalBounds.Top);
        Assert.Equal(102, clampedRotated.WindowPhysicalBounds.Width);
        Assert.Equal(402, clampedRotated.WindowPhysicalBounds.Height);
    }

    [Fact]
    public void PinImageTransformer_Rotate90Clockwise_MapsEveryPixelAccuratelyAndFourRotationsRestoreOriginal()
    {
        // 构造带尾部行填充字节（padded stride）的 3x2 非对称彩色图
        const int w = 3;
        const int h = 2;
        int paddedStride = (w * 4) + 8;
        byte[] pixels = new byte[paddedStride * h];

        void SetPixel(int x, int y, byte b, byte g, byte r)
        {
            int offset = (y * paddedStride) + (x * 4);
            pixels[offset] = b;
            pixels[offset + 1] = g;
            pixels[offset + 2] = r;
            pixels[offset + 3] = 255;
        }

        // Row 0: (0,0)=R10 (1,0)=R20 (2,0)=R30
        // Row 1: (0,1)=R40 (1,1)=R50 (2,1)=R60
        SetPixel(0, 0, 1, 11, 10);
        SetPixel(1, 0, 2, 22, 20);
        SetPixel(2, 0, 3, 33, 30);
        SetPixel(0, 1, 4, 44, 40);
        SetPixel(1, 1, 5, 55, 50);
        SetPixel(2, 1, 6, 66, 60);

        CapturedImage original = new(new PixelRect(10, 20, w, h), w, h, paddedStride, pixels);
        CapturedImage r1 = PinImageTransformer.Rotate90Clockwise(original);

        Assert.Equal(2, r1.Width);
        Assert.Equal(3, r1.Height);
        Assert.Equal(8, r1.Stride);
        Assert.Equal(new PixelRect(10, 20, 2, 3), r1.SourceBounds);

        // 顺时针 90°: (x, y) -> (h - 1 - y, x)
        AssertPixel(r1, 0, 0, 4, 44, 40); // 原 (0,1)
        AssertPixel(r1, 1, 0, 1, 11, 10); // 原 (0,0)
        AssertPixel(r1, 0, 1, 5, 55, 50); // 原 (1,1)
        AssertPixel(r1, 1, 1, 2, 22, 20); // 原 (1,0)
        AssertPixel(r1, 0, 2, 6, 66, 60); // 原 (2,1)
        AssertPixel(r1, 1, 2, 3, 33, 30); // 原 (2,0)

        // 连续旋转 4 次完整还原原图每一像素
        CapturedImage r4 = PinImageTransformer.Rotate90Clockwise(
            PinImageTransformer.Rotate90Clockwise(
                PinImageTransformer.Rotate90Clockwise(r1)));

        Assert.Equal(w, r4.Width);
        Assert.Equal(h, r4.Height);
        AssertPixel(r4, 0, 0, 1, 11, 10);
        AssertPixel(r4, 1, 0, 2, 22, 20);
        AssertPixel(r4, 2, 0, 3, 33, 30);
        AssertPixel(r4, 0, 1, 4, 44, 40);
        AssertPixel(r4, 1, 1, 5, 55, 50);
        AssertPixel(r4, 2, 1, 6, 66, 60);
    }

    [Fact]
    public void PinImageTransformer_FlipHorizontal_MirrorsEveryPixelAndTwiceRestoresOriginal()
    {
        const int w = 4;
        const int h = 2;
        byte[] pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int offset = ((y * w) + x) * 4;
                pixels[offset] = (byte)(10 + x);
                pixels[offset + 1] = (byte)(50 + y);
                pixels[offset + 2] = (byte)(100 + (y * w) + x);
                pixels[offset + 3] = 255;
            }
        }

        CapturedImage original = new(new PixelRect(-300, 40, w, h), w, h, w * 4, pixels);
        CapturedImage flipped = PinImageTransformer.FlipHorizontal(original);

        Assert.Equal(w, flipped.Width);
        Assert.Equal(h, flipped.Height);
        Assert.Equal(original.SourceBounds, flipped.SourceBounds);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int srcX = w - 1 - x;
                AssertPixel(flipped, x, y, (byte)(10 + srcX), (byte)(50 + y), (byte)(100 + (y * w) + srcX));
            }
        }

        CapturedImage restored = PinImageTransformer.FlipHorizontal(flipped);
        Assert.Equal(original.GetPixelBytes().ToArray(), restored.GetPixelBytes().ToArray());
    }

    private static void AssertPixel(CapturedImage image, int x, int y, byte expectedB, byte expectedG, byte expectedR)
    {
        ReadOnlySpan<byte> span = image.GetPixelBytes();
        int offset = (y * image.Stride) + (x * 4);
        Assert.Equal(expectedB, span[offset]);
        Assert.Equal(expectedG, span[offset + 1]);
        Assert.Equal(expectedR, span[offset + 2]);
        Assert.Equal((byte)255, span[offset + 3]);
    }
}
