using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinEdgeShelfMathTests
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
        new PixelRect(-1920, -120, 1920, 1080),
        new PixelRect(-1920, -120, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void ComputeShelfHandleBounds_ScalesWithDpiAndClampsWithinWorkAreaOnNegativeMonitor()
    {
        // 主屏 150% DPI 右侧外缘：24*1.5 = 36, 76*1.5 = 114
        PixelRect rightHandle = PinEdgeShelfMath.ComputeShelfHandleBounds(PinDockEdge.Right, 500, Primary150);
        Assert.Equal(36, rightHandle.Width);
        Assert.Equal(114, rightHandle.Height);
        Assert.Equal(Primary150.WorkAreaBounds.Right, rightHandle.Right);
        Assert.InRange(rightHandle.Top, Primary150.WorkAreaBounds.Top, Primary150.WorkAreaBounds.Bottom - rightHandle.Height);

        // 负坐标左副屏 100% DPI 左侧外缘，极端越界 preferredCenterY 仍被安全边距夹紧
        PixelRect leftTopClamped = PinEdgeShelfMath.ComputeShelfHandleBounds(PinDockEdge.Left, -9999, NegativeSecondary100);
        Assert.Equal(24, leftTopClamped.Width);
        Assert.Equal(76, leftTopClamped.Height);
        Assert.Equal(NegativeSecondary100.WorkAreaBounds.Left, leftTopClamped.Left);
        Assert.True(leftTopClamped.Top >= NegativeSecondary100.WorkAreaBounds.Top);

        PixelRect leftBottomClamped = PinEdgeShelfMath.ComputeShelfHandleBounds(PinDockEdge.Left, 99999, NegativeSecondary100);
        Assert.Equal(NegativeSecondary100.WorkAreaBounds.Left, leftBottomClamped.Left);
        Assert.True(leftBottomClamped.Bottom <= NegativeSecondary100.WorkAreaBounds.Bottom);
    }

    [Fact]
    public void ComputeShelfDrawerBounds_GrowsWithItemCountAndCapsAt75PercentWorkAreaHeight()
    {
        PixelRect drawer2 = PinEdgeShelfMath.ComputeShelfDrawerBounds(PinDockEdge.Right, 700, itemCount: 2, Primary150);
        PixelRect drawer4 = PinEdgeShelfMath.ComputeShelfDrawerBounds(PinDockEdge.Right, 700, itemCount: 4, Primary150);
        PixelRect drawer20 = PinEdgeShelfMath.ComputeShelfDrawerBounds(PinDockEdge.Right, 1450, itemCount: 20, Primary150);

        Assert.Equal(Primary150.WorkAreaBounds.Right, drawer2.Right);
        Assert.Equal(324, drawer2.Width); // 216 * 1.5
        Assert.True(drawer4.Height > drawer2.Height);

        int maxAllowedHeight = (int)Math.Floor(Primary150.WorkAreaBounds.Height * 0.75);
        Assert.True(drawer20.Height <= maxAllowedHeight);
        Assert.True(drawer20.Top >= Primary150.WorkAreaBounds.Top);
        Assert.True(drawer20.Bottom <= Primary150.WorkAreaBounds.Bottom);

        // 负坐标副屏左侧展开：左缘紧贴 WorkArea.Left，绝不越界
        PixelRect negDrawer = PinEdgeShelfMath.ComputeShelfDrawerBounds(PinDockEdge.Left, -200, itemCount: 3, NegativeSecondary100);
        Assert.Equal(NegativeSecondary100.WorkAreaBounds.Left, negDrawer.Left);
        Assert.Equal(216, negDrawer.Width);
        Assert.True(negDrawer.Top >= NegativeSecondary100.WorkAreaBounds.Top);
        Assert.True(negDrawer.Bottom <= NegativeSecondary100.WorkAreaBounds.Bottom);
    }

    [Fact]
    public void CreateThumbnail_PreservesAspectRatioAndClampsToTargetBounds()
    {
        byte[] pixels = new byte[400 * 200 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 20;
            pixels[i + 1] = 180;
            pixels[i + 2] = 240;
            pixels[i + 3] = 255;
        }

        CapturedImage wide = new(new PixelRect(0, 0, 400, 200), 400, 200, 400 * 4, pixels);
        CapturedImage thumb = PinImageTransformer.CreateThumbnail(wide, maxWidth: 160, maxHeight: 68);

        Assert.Equal(136, thumb.Width);
        Assert.Equal(68, thumb.Height);
        Assert.Equal(136 * 4, thumb.Stride);

        // 中心像素保持原色彩通道
        ReadOnlySpan<byte> outBytes = thumb.GetPixelBytes();
        int centerOffset = ((thumb.Height / 2) * thumb.Stride) + ((thumb.Width / 2) * 4);
        Assert.Equal(20, outBytes[centerOffset]);
        Assert.Equal(180, outBytes[centerOffset + 1]);
        Assert.Equal(240, outBytes[centerOffset + 2]);
        Assert.Equal(255, outBytes[centerOffset + 3]);
    }
}
