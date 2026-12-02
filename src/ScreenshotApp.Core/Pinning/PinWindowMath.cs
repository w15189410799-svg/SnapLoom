using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

public readonly record struct PinPlacementResult(PixelRect WindowPhysicalBounds, double Scale);

/// <summary>
/// 基础静态贴图窗（PinWindow）的纯物理像素定位与滚轮缩放几何计算。
/// 全程基于物理像素坐标，完整支持多屏负坐标与混合 DPI。
/// </summary>
public static partial class PinWindowMath
{
    public const double MinScale = 0.20;
    public const double AbsoluteMinScale = 0.02;
    public const double MaxScale = 5.00;
    public const double DefaultZoomStep = 0.10;
    public const int MinContentPixels = 16;
    public const double MaxInitialWorkAreaFillRatio = 0.85;

    /// <summary>
    /// 从截屏选区原位创建贴图窗：将 1px/Npx 物理边框向外扩张，确保内部图像像素与原屏幕像素 1:1 零偏移完全重合。
    /// </summary>
    public static PinPlacementResult ComputeInPlacePinBounds(PixelRect selectionPhysicalBounds, int borderPhysicalPixels)
    {
        if (selectionPhysicalBounds.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(selectionPhysicalBounds), selectionPhysicalBounds, "Selection bounds must not be empty.");
        }

        if (borderPhysicalPixels < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(borderPhysicalPixels), borderPhysicalPixels, "Border pixels must be non-negative.");
        }

        PixelRect windowBounds = new(
            selectionPhysicalBounds.X - borderPhysicalPixels,
            selectionPhysicalBounds.Y - borderPhysicalPixels,
            selectionPhysicalBounds.Width + (borderPhysicalPixels * 2),
            selectionPhysicalBounds.Height + (borderPhysicalPixels * 2));

        return new PinPlacementResult(windowBounds, 1.0);
    }

    /// <summary>
    /// 全局热键 F3 粘贴剪贴板图片时计算贴图初始位置与缩放：
    /// 优先以光标位置为中心，夹紧在目标显示器工作区内；若原图大于工作区的 85% 则自动按比例缩小，避免盖死整个屏幕。
    /// </summary>
    public static PinPlacementResult ComputeClipboardPinBounds(
        int sourceWidth,
        int sourceHeight,
        int cursorPhysicalX,
        int cursorPhysicalY,
        MonitorInfo targetMonitor,
        int borderPhysicalPixels,
        double minScale = MinScale)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);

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

        double effectiveMinScale = ValidateMinScale(minScale);

        PixelRect workArea = targetMonitor.WorkAreaBounds.IsEmpty
            ? targetMonitor.PhysicalBounds
            : targetMonitor.WorkAreaBounds;

        int maxContentWidth = Math.Max(MinContentPixels, (int)Math.Floor(workArea.Width * MaxInitialWorkAreaFillRatio) - (borderPhysicalPixels * 2));
        int maxContentHeight = Math.Max(MinContentPixels, (int)Math.Floor(workArea.Height * MaxInitialWorkAreaFillRatio) - (borderPhysicalPixels * 2));

        double scale = 1.0;
        if (sourceWidth > maxContentWidth || sourceHeight > maxContentHeight)
        {
            double fitX = (double)maxContentWidth / sourceWidth;
            double fitY = (double)maxContentHeight / sourceHeight;
            scale = Math.Clamp(Math.Min(fitX, fitY), effectiveMinScale, 1.0);
        }

        int contentW = Math.Max(MinContentPixels, (int)Math.Round(sourceWidth * scale, MidpointRounding.AwayFromZero));
        int contentH = Math.Max(MinContentPixels, (int)Math.Round(sourceHeight * scale, MidpointRounding.AwayFromZero));
        int windowW = contentW + (borderPhysicalPixels * 2);
        int windowH = contentH + (borderPhysicalPixels * 2);

        int rawLeft = cursorPhysicalX - (windowW / 2);
        int rawTop = cursorPhysicalY - (windowH / 2);

        int maxLeft = Math.Max(workArea.Left, workArea.Right - windowW);
        int maxTop = Math.Max(workArea.Top, workArea.Bottom - windowH);

        int clampedLeft = Math.Clamp(rawLeft, workArea.Left, maxLeft);
        int clampedTop = Math.Clamp(rawTop, workArea.Top, maxTop);

        return new PinPlacementResult(new PixelRect(clampedLeft, clampedTop, windowW, windowH), scale);
    }

    /// <summary>
    /// 贴图超长/超大滚动长截图时计算适配目标显示器工作区的初始位置与缩放（允许低至 AbsoluteMinScale 以避免超长图撑出工作区）。
    /// </summary>
    public static PinPlacementResult ComputeFittedPinBounds(
        int sourceWidth,
        int sourceHeight,
        int anchorPhysicalX,
        int anchorPhysicalY,
        MonitorInfo targetMonitor,
        int borderPhysicalPixels)
    {
        return ComputeClipboardPinBounds(
            sourceWidth,
            sourceHeight,
            anchorPhysicalX,
            anchorPhysicalY,
            targetMonitor,
            borderPhysicalPixels,
            minScale: AbsoluteMinScale);
    }

    /// <summary>
    /// 计算滚轮缩放后的新缩放倍率（在 1.0 附近自动吸附回精确 1.0 避免浮点漂移）。
    /// </summary>
    public static double ComputeNextScale(
        double currentScale,
        int wheelSteps,
        double step = DefaultZoomStep,
        double minScale = MinScale)
    {
        if (double.IsNaN(currentScale) || double.IsInfinity(currentScale) || currentScale <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(currentScale), currentScale, "Current scale must be positive and finite.");
        }

        if (step <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(step), step, "Zoom step must be positive.");
        }

        double effectiveMinScale = ValidateMinScale(minScale);

        if (wheelSteps == 0)
        {
            return Math.Clamp(currentScale, effectiveMinScale, MaxScale);
        }

        double candidate = Math.Round(currentScale + (wheelSteps * step), 4, MidpointRounding.AwayFromZero);

        // 跨越或非常接近 1.0 时精准吸附回 100%，保障 1:1 像素锐利显示。
        if ((currentScale < 1.0 && candidate > 1.0) ||
            (currentScale > 1.0 && candidate < 1.0) ||
            Math.Abs(candidate - 1.0) < 0.001)
        {
            return 1.0;
        }

        return Math.Clamp(candidate, effectiveMinScale, MaxScale);
    }

    /// <summary>
    /// 以指定物理光标锚点进行等比缩放，保持锚点在窗口内的相对比例稳定。
    /// </summary>
    public static PinPlacementResult ComputeZoomedBounds(
        PixelRect currentWindowBounds,
        int sourceWidth,
        int sourceHeight,
        double currentScale,
        int wheelSteps,
        int anchorPhysicalX,
        int anchorPhysicalY,
        int borderPhysicalPixels,
        double minScale = MinScale)
    {
        double nextScale = ComputeNextScale(currentScale, wheelSteps, DefaultZoomStep, minScale);
        return ComputeBoundsAtScale(
            currentWindowBounds,
            sourceWidth,
            sourceHeight,
            nextScale,
            anchorPhysicalX,
            anchorPhysicalY,
            borderPhysicalPixels,
            minScale);
    }

    /// <summary>
    /// 以指定物理锚点将贴图窗直接缩放到目标倍率（例如一键恢复 100% 原始尺寸），保持锚点在窗口内的相对比例稳定。
    /// </summary>
    public static PinPlacementResult ComputeBoundsAtScale(
        PixelRect currentWindowBounds,
        int sourceWidth,
        int sourceHeight,
        double targetScale,
        int anchorPhysicalX,
        int anchorPhysicalY,
        int borderPhysicalPixels,
        double minScale = MinScale)
    {
        if (currentWindowBounds.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(currentWindowBounds), currentWindowBounds, "Current bounds must not be empty.");
        }

        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), "Source dimensions must be positive.");
        }

        if (double.IsNaN(targetScale) || double.IsInfinity(targetScale) || targetScale <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(targetScale), targetScale, "Target scale must be positive and finite.");
        }

        if (borderPhysicalPixels < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(borderPhysicalPixels), borderPhysicalPixels, "Border pixels must be non-negative.");
        }

        double effectiveMinScale = ValidateMinScale(minScale);
        double clampedScale = Math.Clamp(targetScale, effectiveMinScale, MaxScale);
        if (Math.Abs(clampedScale - 1.0) < 0.001)
        {
            clampedScale = 1.0;
        }

        int nextContentWidth = Math.Max(MinContentPixels, (int)Math.Round(sourceWidth * clampedScale, MidpointRounding.AwayFromZero));
        int nextContentHeight = Math.Max(MinContentPixels, (int)Math.Round(sourceHeight * clampedScale, MidpointRounding.AwayFromZero));

        int nextWindowWidth = nextContentWidth + (borderPhysicalPixels * 2);
        int nextWindowHeight = nextContentHeight + (borderPhysicalPixels * 2);

        double relX = Math.Clamp((double)(anchorPhysicalX - currentWindowBounds.Left) / currentWindowBounds.Width, 0.0, 1.0);
        double relY = Math.Clamp((double)(anchorPhysicalY - currentWindowBounds.Top) / currentWindowBounds.Height, 0.0, 1.0);

        int nextLeft = (int)Math.Round(anchorPhysicalX - (relX * nextWindowWidth), MidpointRounding.AwayFromZero);
        int nextTop = (int)Math.Round(anchorPhysicalY - (relY * nextWindowHeight), MidpointRounding.AwayFromZero);

        return new PinPlacementResult(new PixelRect(nextLeft, nextTop, nextWindowWidth, nextWindowHeight), clampedScale);
    }

    private static double ValidateMinScale(double minScale)
    {
        if (double.IsNaN(minScale) || double.IsInfinity(minScale) || minScale <= 0d || minScale > MaxScale)
        {
            throw new ArgumentOutOfRangeException(nameof(minScale), minScale, "Minimum scale must be in (0, MaxScale].");
        }

        return minScale;
    }
}
