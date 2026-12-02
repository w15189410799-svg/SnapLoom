using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 贴图原地非破坏性编辑的纯几何换算与伴生浮动工具条停靠定位算法（零 WPF/Win32 依赖）：
/// - 支持任意贴图缩放倍率（0.15x ~ 4.0x）与混合 DPI 下的逻辑坐标 <-> 图像像素坐标双向换算；
/// - 贴图缩小时动态放宽选择/手柄命中容差；
/// - 浮动工具条优先贴图正下方、空间不足翻转上方、上下均不足时安全内缩在工作区底部内侧偏上（完整支持负坐标副屏）。
/// </summary>
public static class PinAnnotationMath
{
    public const double MinEffectiveHitPinScale = 0.25;
    public const double MaxEffectiveHitPinScale = 1.0;
    public const int DefaultToolbarGapPhysicalPixels = 6;

    public static PixelPoint LogicalToImagePixel(
        double logicalX,
        double logicalY,
        double contentLogicalWidth,
        double contentLogicalHeight,
        int imageWidth,
        int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 ||
            !double.IsFinite(contentLogicalWidth) || contentLogicalWidth <= 0d ||
            !double.IsFinite(contentLogicalHeight) || contentLogicalHeight <= 0d)
        {
            return new PixelPoint(0, 0);
        }

        int px = ConvertAxisToImagePixel(logicalX, contentLogicalWidth, imageWidth);
        int py = ConvertAxisToImagePixel(logicalY, contentLogicalHeight, imageHeight);
        return new PixelPoint(px, py);
    }

    public static (double ScaleX, double ScaleY) ComputeDisplayScale(
        double contentLogicalWidth,
        double contentLogicalHeight,
        int imageWidth,
        int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 ||
            !double.IsFinite(contentLogicalWidth) || contentLogicalWidth <= 0d ||
            !double.IsFinite(contentLogicalHeight) || contentLogicalHeight <= 0d)
        {
            return (1.0, 1.0);
        }

        return (contentLogicalWidth / imageWidth, contentLogicalHeight / imageHeight);
    }

    public static (double LogicalX, double LogicalY) ImagePixelToLogical(
        double imagePixelX,
        double imagePixelY,
        double displayScaleX,
        double displayScaleY)
    {
        double safeScaleX = double.IsFinite(displayScaleX) && displayScaleX > 0d ? displayScaleX : 1.0;
        double safeScaleY = double.IsFinite(displayScaleY) && displayScaleY > 0d ? displayScaleY : 1.0;
        double safeX = double.IsFinite(imagePixelX) ? imagePixelX : 0d;
        double safeY = double.IsFinite(imagePixelY) ? imagePixelY : 0d;
        return (safeX * safeScaleX, safeY * safeScaleY);
    }

    public static double ComputeSelectHitDpiScale(double monitorDpiScale, double pinScale)
    {
        double safeDpi = double.IsFinite(monitorDpiScale) && monitorDpiScale > 0d
            ? Math.Clamp(monitorDpiScale, 0.75, 4.0)
            : 1.0;
        double safePinScale = double.IsFinite(pinScale) && pinScale > 0d
            ? pinScale
            : 1.0;

        double clampedPinScale = Math.Clamp(safePinScale, MinEffectiveHitPinScale, MaxEffectiveHitPinScale);
        return safeDpi / clampedPinScale;
    }

    public static PixelRect ComputeToolbarBounds(
        PixelRect pinWindowBounds,
        int toolbarPhysicalWidth,
        int toolbarPhysicalHeight,
        MonitorInfo targetMonitor,
        int gapPhysicalPixels = DefaultToolbarGapPhysicalPixels)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);

        int width = Math.Max(1, toolbarPhysicalWidth);
        int height = Math.Max(1, toolbarPhysicalHeight);
        int gap = Math.Max(0, gapPhysicalPixels);
        PixelRect workArea = PinEdgeDockingMath.GetEffectiveWorkArea(targetMonitor);

        if (workArea.IsEmpty)
        {
            int fallbackX = pinWindowBounds.IsEmpty ? 0 : pinWindowBounds.Left;
            int fallbackY = pinWindowBounds.IsEmpty ? 0 : pinWindowBounds.Bottom + gap;
            return new PixelRect(fallbackX, fallbackY, width, height);
        }

        int maxLeft = Math.Max(workArea.Left, workArea.Right - width);
        int desiredLeft = pinWindowBounds.IsEmpty
            ? workArea.Left + ((workArea.Width - width) / 2)
            : pinWindowBounds.Left;
        int resolvedLeft = Math.Clamp(desiredLeft, workArea.Left, maxLeft);

        int maxTop = Math.Max(workArea.Top, workArea.Bottom - height);
        int resolvedTop;

        if (pinWindowBounds.IsEmpty)
        {
            int insetBottomTop = workArea.Bottom - height - Math.Max(gap, 8);
            resolvedTop = Math.Clamp(insetBottomTop, workArea.Top, maxTop);
        }
        else
        {
            int belowTop = pinWindowBounds.Bottom + gap;
            int aboveTop = pinWindowBounds.Top - gap - height;

            if (belowTop >= workArea.Top && belowTop + height <= workArea.Bottom)
            {
                resolvedTop = belowTop;
            }
            else if (aboveTop >= workArea.Top && aboveTop + height <= workArea.Bottom)
            {
                resolvedTop = aboveTop;
            }
            else
            {
                int insetBottomTop = workArea.Bottom - height - Math.Max(gap, 8);
                resolvedTop = Math.Clamp(insetBottomTop, workArea.Top, maxTop);
            }
        }

        return new PixelRect(resolvedLeft, resolvedTop, width, height);
    }

    private static int ConvertAxisToImagePixel(double logicalCoord, double contentLogicalLength, int imageLength)
    {
        int maxIndex = imageLength - 1;
        if (double.IsNaN(logicalCoord) || double.IsNegativeInfinity(logicalCoord))
        {
            return 0;
        }

        if (double.IsPositiveInfinity(logicalCoord))
        {
            return maxIndex;
        }

        double scaled = (logicalCoord / contentLogicalLength) * imageLength;
        if (scaled <= 0d)
        {
            return 0;
        }

        if (scaled >= maxIndex)
        {
            return maxIndex;
        }

        int rounded = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, 0, maxIndex);
    }
}
