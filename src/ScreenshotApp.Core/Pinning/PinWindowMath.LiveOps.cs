using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// V1.4 活贴图生命力相关的纯物理像素几何与透明度步进计算（与平台/UI 零耦合）。
/// </summary>
public static partial class PinWindowMath
{
    public const double MinOpacity = 0.20;
    public const double MaxOpacity = 1.00;
    public const double DefaultOpacityStep = 0.10;
    public const double ClickThroughAutoDimThreshold = 0.95;
    public const double ClickThroughAutoDimOpacity = 0.75;
    public const double OpacitySnapThreshold = 0.001;

    public const int DefaultThumbnailBaseLogicalPixels = 72;
    public const int DefaultThumbnailMaxLogicalPixels = 96;
    public const int DefaultThumbnailMinLogicalPixels = 32;

    /// <summary>
    /// 夹紧不透明度至 [MinOpacity, MaxOpacity]，并在接近 1.00 / 0.20 时精准吸附避免浮点漂移。
    /// </summary>
    public static double ClampOpacity(double opacity)
    {
        if (double.IsNaN(opacity) || double.IsInfinity(opacity))
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "Opacity must be finite.");
        }

        double clamped = Math.Clamp(opacity, MinOpacity, MaxOpacity);
        if (clamped >= MaxOpacity - OpacitySnapThreshold)
        {
            return MaxOpacity;
        }

        if (clamped <= MinOpacity + OpacitySnapThreshold)
        {
            return MinOpacity;
        }

        return Math.Round(clamped, 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 计算 Ctrl + 滚轮调节后的新不透明度（每格 ±0.10，范围 0.20~1.00，向 1.00 精准吸附避免浮点漂移）。
    /// </summary>
    public static double ComputeNextOpacity(
        double currentOpacity,
        int wheelSteps,
        double step = DefaultOpacityStep)
    {
        if (double.IsNaN(currentOpacity) || double.IsInfinity(currentOpacity) || currentOpacity < 0d || currentOpacity > 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(currentOpacity), currentOpacity, "Current opacity must be in [0, 1].");
        }

        if (double.IsNaN(step) || double.IsInfinity(step) || step <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(step), step, "Opacity step must be positive and finite.");
        }

        double clampedCurrent = ClampOpacity(currentOpacity);
        if (wheelSteps == 0)
        {
            return clampedCurrent;
        }

        double candidate = Math.Round(clampedCurrent + (wheelSteps * step), 4, MidpointRounding.AwayFromZero);
        if (candidate >= MaxOpacity - OpacitySnapThreshold)
        {
            return MaxOpacity;
        }

        if (candidate <= MinOpacity + OpacitySnapThreshold)
        {
            return MinOpacity;
        }

        return Math.Clamp(candidate, MinOpacity, MaxOpacity);
    }

    /// <summary>
    /// 将逻辑不透明度（0.20..1.00）转换为 Win32 SetLayeredWindowAttributes 使用的字节 alpha（51..255）。
    /// </summary>
    public static byte OpacityToAlphaByte(double opacity)
    {
        double clamped = ClampOpacity(opacity);
        if (clamped >= MaxOpacity - OpacitySnapThreshold)
        {
            return 255;
        }

        int scaled = (int)Math.Round(clamped * 255.0, MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(scaled, 51, 255);
    }

    /// <summary>
    /// 计算双击折叠为缩略卡后的物理窗口边界：
    /// 按原图宽高比与当前 DPI 缩放折算紧凑缩略边长（基准 72*dpi，夹紧在 [32*dpi, 96*dpi]），
    /// 折叠时锚定原左上角并夹紧在所在显示器工作区内。
    /// </summary>
    public static PixelRect ComputeCollapsedThumbnailBounds(
        PixelRect currentWindowBounds,
        int sourceWidth,
        int sourceHeight,
        double dpiScaleX,
        double dpiScaleY,
        MonitorInfo? targetMonitor,
        int borderPhysicalPixels)
    {
        ValidateBoundsAndSource(currentWindowBounds, sourceWidth, sourceHeight, borderPhysicalPixels);

        double effectiveDpiX = dpiScaleX > 0d && !double.IsNaN(dpiScaleX) && !double.IsInfinity(dpiScaleX) ? dpiScaleX : 1.0;
        double effectiveDpiY = dpiScaleY > 0d && !double.IsNaN(dpiScaleY) && !double.IsInfinity(dpiScaleY) ? dpiScaleY : 1.0;

        int baseW = Math.Max(MinContentPixels, (int)Math.Round(DefaultThumbnailBaseLogicalPixels * effectiveDpiX, MidpointRounding.AwayFromZero));
        int baseH = Math.Max(MinContentPixels, (int)Math.Round(DefaultThumbnailBaseLogicalPixels * effectiveDpiY, MidpointRounding.AwayFromZero));
        int maxW = Math.Max(baseW, (int)Math.Round(DefaultThumbnailMaxLogicalPixels * effectiveDpiX, MidpointRounding.AwayFromZero));
        int maxH = Math.Max(baseH, (int)Math.Round(DefaultThumbnailMaxLogicalPixels * effectiveDpiY, MidpointRounding.AwayFromZero));
        int minW = Math.Max(MinContentPixels, (int)Math.Round(DefaultThumbnailMinLogicalPixels * effectiveDpiX, MidpointRounding.AwayFromZero));
        int minH = Math.Max(MinContentPixels, (int)Math.Round(DefaultThumbnailMinLogicalPixels * effectiveDpiY, MidpointRounding.AwayFromZero));

        double targetW;
        double targetH;

        if (sourceWidth <= maxW && sourceHeight <= maxH && (sourceWidth <= baseW || sourceHeight <= baseH))
        {
            targetW = sourceWidth;
            targetH = sourceHeight;
        }
        else
        {
            double factor = Math.Sqrt(((double)baseW * baseH) / ((double)sourceWidth * sourceHeight));
            targetW = sourceWidth * factor;
            targetH = sourceHeight * factor;

            if (targetW > maxW || targetH > maxH)
            {
                double shrink = Math.Min(maxW / targetW, maxH / targetH);
                targetW *= shrink;
                targetH *= shrink;
            }
        }

        int contentW = Math.Clamp((int)Math.Round(targetW, MidpointRounding.AwayFromZero), minW, maxW);
        int contentH = Math.Clamp((int)Math.Round(targetH, MidpointRounding.AwayFromZero), minH, maxH);

        int windowW = contentW + (borderPhysicalPixels * 2);
        int windowH = contentH + (borderPhysicalPixels * 2);

        return ClampWindowRectToMonitorWorkArea(
            currentWindowBounds.Left,
            currentWindowBounds.Top,
            windowW,
            windowH,
            targetMonitor);
    }

    /// <summary>
    /// 从缩略图展开为完整态：恢复折叠前物理左上角与缩放倍率，并按最新原图尺寸夹紧在目标显示器工作区内。
    /// </summary>
    public static PinPlacementResult ComputeExpandedBounds(
        PixelRect preCollapseBounds,
        int sourceWidth,
        int sourceHeight,
        double restoredScale,
        MonitorInfo? targetMonitor,
        int borderPhysicalPixels,
        double minScale = MinScale)
    {
        ValidateBoundsAndSource(preCollapseBounds, sourceWidth, sourceHeight, borderPhysicalPixels);

        if (double.IsNaN(restoredScale) || double.IsInfinity(restoredScale) || restoredScale <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(restoredScale), restoredScale, "Restored scale must be positive and finite.");
        }

        double effectiveMinScale = ValidateMinScale(minScale);
        double clampedScale = Math.Clamp(restoredScale, effectiveMinScale, MaxScale);
        if (Math.Abs(clampedScale - 1.0) < 0.001)
        {
            clampedScale = 1.0;
        }

        int contentW = Math.Max(MinContentPixels, (int)Math.Round(sourceWidth * clampedScale, MidpointRounding.AwayFromZero));
        int contentH = Math.Max(MinContentPixels, (int)Math.Round(sourceHeight * clampedScale, MidpointRounding.AwayFromZero));
        int windowW = contentW + (borderPhysicalPixels * 2);
        int windowH = contentH + (borderPhysicalPixels * 2);

        PixelRect clampedBounds = ClampWindowRectToMonitorWorkArea(
            preCollapseBounds.Left,
            preCollapseBounds.Top,
            windowW,
            windowH,
            targetMonitor);

        return new PinPlacementResult(clampedBounds, clampedScale);
    }

    /// <summary>
    /// 计算顺时针旋转 90° 后的新物理窗口边界：保持当前中心点不变，交换宽高并按当前倍率计算，夹紧在目标显示器工作区内。
    /// </summary>
    public static PinPlacementResult ComputeRotated90Bounds(
        PixelRect currentWindowBounds,
        int rotatedSourceWidth,
        int rotatedSourceHeight,
        double currentScale,
        MonitorInfo? targetMonitor,
        int borderPhysicalPixels,
        double minScale = MinScale)
    {
        ValidateBoundsAndSource(currentWindowBounds, rotatedSourceWidth, rotatedSourceHeight, borderPhysicalPixels);

        if (double.IsNaN(currentScale) || double.IsInfinity(currentScale) || currentScale <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(currentScale), currentScale, "Current scale must be positive and finite.");
        }

        double effectiveMinScale = ValidateMinScale(minScale);
        double clampedScale = Math.Clamp(currentScale, effectiveMinScale, MaxScale);
        if (Math.Abs(clampedScale - 1.0) < 0.001)
        {
            clampedScale = 1.0;
        }

        int contentW = Math.Max(MinContentPixels, (int)Math.Round(rotatedSourceWidth * clampedScale, MidpointRounding.AwayFromZero));
        int contentH = Math.Max(MinContentPixels, (int)Math.Round(rotatedSourceHeight * clampedScale, MidpointRounding.AwayFromZero));
        int windowW = contentW + (borderPhysicalPixels * 2);
        int windowH = contentH + (borderPhysicalPixels * 2);

        int centerX = currentWindowBounds.Left + (currentWindowBounds.Width / 2);
        int centerY = currentWindowBounds.Top + (currentWindowBounds.Height / 2);
        int rawLeft = centerX - (windowW / 2);
        int rawTop = centerY - (windowH / 2);

        PixelRect clampedBounds = ClampWindowRectToMonitorWorkArea(rawLeft, rawTop, windowW, windowH, targetMonitor);
        return new PinPlacementResult(clampedBounds, clampedScale);
    }

    private static PixelRect ClampWindowRectToMonitorWorkArea(
        int rawLeft,
        int rawTop,
        int windowWidth,
        int windowHeight,
        MonitorInfo? targetMonitor)
    {
        if (targetMonitor is null)
        {
            return new PixelRect(rawLeft, rawTop, windowWidth, windowHeight);
        }

        PixelRect workArea = targetMonitor.WorkAreaBounds.IsEmpty
            ? targetMonitor.PhysicalBounds
            : targetMonitor.WorkAreaBounds;

        if (workArea.IsEmpty)
        {
            return new PixelRect(rawLeft, rawTop, windowWidth, windowHeight);
        }

        int maxLeft = Math.Max(workArea.Left, workArea.Right - windowWidth);
        int maxTop = Math.Max(workArea.Top, workArea.Bottom - windowHeight);
        int clampedLeft = Math.Clamp(rawLeft, workArea.Left, maxLeft);
        int clampedTop = Math.Clamp(rawTop, workArea.Top, maxTop);

        return new PixelRect(clampedLeft, clampedTop, windowWidth, windowHeight);
    }

    private static void ValidateBoundsAndSource(
        PixelRect bounds,
        int sourceWidth,
        int sourceHeight,
        int borderPhysicalPixels)
    {
        if (bounds.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), bounds, "Window bounds must not be empty.");
        }

        if (sourceWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), sourceWidth, "Source width must be positive.");
        }

        if (sourceHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceHeight), sourceHeight, "Source height must be positive.");
        }

        if (borderPhysicalPixels < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(borderPhysicalPixels), borderPhysicalPixels, "Border pixels must be non-negative.");
        }
    }
}
