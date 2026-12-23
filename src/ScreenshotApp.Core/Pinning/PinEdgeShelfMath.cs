using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 纯 Core 聚合贴边收纳把手与缩略预览抽屉几何布局算法（零 WPF/Win32 依赖）：
/// - 复用 PinEdgeDockingMath 的多屏外侧物理边检测，完整支持负坐标副屏与混合 DPI；
/// - 计算紧凑竖条聚合把手（收起态）与向屏内展开的缩略预览抽屉（展开态）的物理像素边界；
/// - 严格夹紧在目标显示器工作区内，绝不溢出任务栏或副屏边界。
/// </summary>
public static class PinEdgeShelfMath
{
    public const int DefaultHandleWidthLogicalPixels = 24;
    public const int DefaultHandleHeightLogicalPixels = 76;
    public const int DefaultMarginLogicalPixels = 8;

    public const int DefaultDrawerWidthLogicalPixels = 276;
    public const int DefaultDrawerHeaderHeightLogicalPixels = 36;
    public const int DefaultDrawerCardHeightLogicalPixels = 138;
    public const int DefaultDrawerCardSpacingLogicalPixels = 6;
    public const int DefaultDrawerPaddingLogicalPixels = 8;
    public const double MaxDrawerWorkAreaHeightRatio = 0.75;

    public const int DefaultPreviewGapLogicalPixels = 8;
    public const int DefaultPreviewHeaderHeightLogicalPixels = 36;
    public const int DefaultPreviewFooterHeightLogicalPixels = 44;
    public const int DefaultPreviewCanvasPaddingLogicalPixels = 12;
    public const int MinPreviewWidthLogicalPixels = 280;
    public const int MinPreviewHeightLogicalPixels = 200;
    public const double MaxPreviewRemainingWidthRatio = 0.85;
    public const double MaxPreviewWorkAreaWidthRatio = 0.58;
    public const double MaxPreviewWorkAreaHeightRatio = 0.72;

    /// <summary>
    /// 计算聚合收纳把手（收起态）在目标显示器外侧物理边上的物理像素边界。
    /// </summary>
    public static PixelRect ComputeShelfHandleBounds(
        PinDockEdge edge,
        int preferredCenterY,
        MonitorInfo targetMonitor)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);
        ValidateDockEdge(edge);

        PixelRect workArea = PinEdgeDockingMath.GetEffectiveWorkArea(targetMonitor);
        double dpiX = SanitizeDpiScale(targetMonitor.ScaleX);
        double dpiY = SanitizeDpiScale(targetMonitor.ScaleY);

        int handleWidth = Math.Clamp(
            ScaleLogical(DefaultHandleWidthLogicalPixels, dpiX),
            16,
            Math.Max(16, workArea.Width));
        int marginY = Math.Max(4, ScaleLogical(DefaultMarginLogicalPixels, dpiY));
        int maxAllowedHeight = Math.Max(24, workArea.Height - (marginY * 2));
        int handleHeight = Math.Clamp(
            ScaleLogical(DefaultHandleHeightLogicalPixels, dpiY),
            Math.Min(44, maxAllowedHeight),
            maxAllowedHeight);

        int minTop = workArea.Top + marginY;
        int maxTop = Math.Max(minTop, workArea.Bottom - marginY - handleHeight);
        int resolvedTop = Math.Clamp(preferredCenterY - (handleHeight / 2), minTop, maxTop);
        int resolvedLeft = edge == PinDockEdge.Left
            ? workArea.Left
            : workArea.Right - handleWidth;

        return new PixelRect(resolvedLeft, resolvedTop, handleWidth, handleHeight);
    }

    /// <summary>
    /// 计算缩略预览抽屉（展开态）紧贴屏幕外侧边向屏内展开的物理像素边界：
    /// 宽度约 276 逻辑像素，高度按收纳数量自适应并限制不超过工作区高度的 75%（超出支持滚轮滚动）。
    /// </summary>
    public static PixelRect ComputeShelfDrawerBounds(
        PinDockEdge edge,
        int anchorCenterY,
        int itemCount,
        MonitorInfo targetMonitor)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);
        ValidateDockEdge(edge);

        PixelRect workArea = PinEdgeDockingMath.GetEffectiveWorkArea(targetMonitor);
        double dpiX = SanitizeDpiScale(targetMonitor.ScaleX);
        double dpiY = SanitizeDpiScale(targetMonitor.ScaleY);

        int safeCount = Math.Max(1, itemCount);
        int marginY = Math.Max(4, ScaleLogical(DefaultMarginLogicalPixels, dpiY));

        int drawerWidth = Math.Clamp(
            ScaleLogical(DefaultDrawerWidthLogicalPixels, dpiX),
            Math.Min(160, Math.Max(1, workArea.Width)),
            Math.Max(1, workArea.Width));

        int headerH = ScaleLogical(DefaultDrawerHeaderHeightLogicalPixels, dpiY);
        int cardH = ScaleLogical(DefaultDrawerCardHeightLogicalPixels, dpiY);
        int cardSpacing = ScaleLogical(DefaultDrawerCardSpacingLogicalPixels, dpiY);
        int paddingY = ScaleLogical(DefaultDrawerPaddingLogicalPixels, dpiY);

        int desiredHeight = headerH + (paddingY * 2) + (safeCount * cardH) + ((safeCount - 1) * cardSpacing) + ScaleLogical(4, dpiY);
        int availableHeight = Math.Max(1, workArea.Height - (marginY * 2));
        int maxRatioHeight = Math.Max(1, (int)Math.Floor(workArea.Height * MaxDrawerWorkAreaHeightRatio));
        int maxDrawerHeight = Math.Min(availableHeight, maxRatioHeight);
        int minDrawerHeight = Math.Min(maxDrawerHeight, headerH + cardH + (paddingY * 2));

        int drawerHeight = Math.Clamp(desiredHeight, minDrawerHeight, maxDrawerHeight);

        int minTop = workArea.Top + marginY;
        int maxTop = Math.Max(minTop, workArea.Bottom - marginY - drawerHeight);
        if (workArea.Height < drawerHeight + (marginY * 2))
        {
            minTop = workArea.Top;
            maxTop = Math.Max(minTop, workArea.Bottom - drawerHeight);
        }

        int resolvedTop = Math.Clamp(anchorCenterY - (drawerHeight / 2), minTop, maxTop);
        int resolvedLeft = edge == PinDockEdge.Left
            ? workArea.Left
            : workArea.Right - drawerWidth;

        return new PixelRect(resolvedLeft, resolvedTop, drawerWidth, drawerHeight);
    }

    /// <summary>
    /// 计算紧邻抽屉向屏幕内侧展开的侧边清晰大图预览窗物理像素边界：
    /// - 右侧抽屉向左留 8 DIP 间隙展开，左侧抽屉向右留 8 DIP 间隙展开；
    /// - 宽度不超过剩余工作区宽度的 85% 且不超过工作区总宽 58%，高度不超过工作区总高 72%；
    /// - 保持图片真实宽高比并叠加顶部信息栏 + 底部操作栏固定高度，严格夹紧在工作区内支持负坐标副屏与混合 DPI。
    /// </summary>
    public static PixelRect ComputeShelfPreviewBounds(
        PinDockEdge shelfEdge,
        PixelRect drawerBounds,
        int imageWidth,
        int imageHeight,
        int anchorCenterY,
        MonitorInfo targetMonitor)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);
        ValidateDockEdge(shelfEdge);

        PixelRect workArea = PinEdgeDockingMath.GetEffectiveWorkArea(targetMonitor);
        double dpiX = SanitizeDpiScale(targetMonitor.ScaleX);
        double dpiY = SanitizeDpiScale(targetMonitor.ScaleY);

        int safeImgW = Math.Max(1, imageWidth);
        int safeImgH = Math.Max(1, imageHeight);
        int gapPx = Math.Max(4, ScaleLogical(DefaultPreviewGapLogicalPixels, dpiX));
        int marginY = Math.Max(4, ScaleLogical(DefaultMarginLogicalPixels, dpiY));

        int remainingWidth = shelfEdge == PinDockEdge.Right
            ? Math.Max(1, Math.Min(workArea.Right, drawerBounds.Left) - gapPx - workArea.Left)
            : Math.Max(1, workArea.Right - (Math.Max(workArea.Left, drawerBounds.Right) + gapPx));

        int maxByRemainingW = Math.Max(1, (int)Math.Floor(remainingWidth * MaxPreviewRemainingWidthRatio));
        int maxByTotalW = Math.Max(1, (int)Math.Floor(workArea.Width * MaxPreviewWorkAreaWidthRatio));
        int maxPreviewW = Math.Max(1, Math.Min(Math.Min(maxByRemainingW, maxByTotalW), workArea.Width));

        int availHeight = Math.Max(1, workArea.Height - (marginY * 2));
        int maxByTotalH = Math.Max(1, (int)Math.Floor(workArea.Height * MaxPreviewWorkAreaHeightRatio));
        int maxPreviewH = Math.Max(1, Math.Min(availHeight, maxByTotalH));

        int headerH = ScaleLogical(DefaultPreviewHeaderHeightLogicalPixels, dpiY);
        int footerH = ScaleLogical(DefaultPreviewFooterHeightLogicalPixels, dpiY);
        int padX = ScaleLogical(DefaultPreviewCanvasPaddingLogicalPixels, dpiX);
        int padY = ScaleLogical(DefaultPreviewCanvasPaddingLogicalPixels, dpiY);
        int borderX = Math.Max(2, ScaleLogical(2, dpiX));
        int borderY = Math.Max(2, ScaleLogical(2, dpiY));
        int chromeW = (padX * 2) + borderX;
        int chromeH = headerH + footerH + (padY * 2) + borderY;

        int maxCanvasW = Math.Max(1, maxPreviewW - chromeW);
        int maxCanvasH = Math.Max(1, maxPreviewH - chromeH);
        (int canvasW, int canvasH) = ComputeThumbnailPixelSize(safeImgW, safeImgH, maxCanvasW, maxCanvasH);

        int minPreviewW = Math.Min(maxPreviewW, ScaleLogical(MinPreviewWidthLogicalPixels, dpiX));
        int minPreviewH = Math.Min(maxPreviewH, ScaleLogical(MinPreviewHeightLogicalPixels, dpiY));

        int previewWidth = Math.Clamp(canvasW + chromeW, minPreviewW, maxPreviewW);
        int previewHeight = Math.Clamp(canvasH + chromeH, minPreviewH, maxPreviewH);

        int desiredLeft = shelfEdge == PinDockEdge.Right
            ? drawerBounds.Left - gapPx - previewWidth
            : drawerBounds.Right + gapPx;
        int resolvedLeft = Math.Clamp(
            desiredLeft,
            workArea.Left,
            Math.Max(workArea.Left, workArea.Right - previewWidth));

        int minTop = workArea.Top + marginY;
        int maxTop = Math.Max(minTop, workArea.Bottom - marginY - previewHeight);
        if (workArea.Height < previewHeight + (marginY * 2))
        {
            minTop = workArea.Top;
            maxTop = Math.Max(minTop, workArea.Bottom - previewHeight);
        }

        int resolvedTop = Math.Clamp(anchorCenterY - (previewHeight / 2), minTop, maxTop);
        return new PixelRect(resolvedLeft, resolvedTop, previewWidth, previewHeight);
    }

    /// <summary>
    /// 将拖拽调整后的把手中心 Y 坐标夹紧到目标显示器安全工作区范围内。
    /// </summary>
    public static int ClampHandleCenterY(int rawCenterY, MonitorInfo targetMonitor)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);

        PixelRect clampedHandle = ComputeShelfHandleBounds(PinDockEdge.Left, rawCenterY, targetMonitor);
        return clampedHandle.Top + (clampedHandle.Height / 2);
    }

    /// <summary>
    /// 按等比缩放计算缩略图目标物理像素尺寸（保持宽高比、绝不放大失真）。
    /// </summary>
    public static (int Width, int Height) ComputeThumbnailPixelSize(
        int sourceWidth,
        int sourceHeight,
        int maxWidthPixels,
        int maxHeightPixels)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || maxWidthPixels <= 0 || maxHeightPixels <= 0)
        {
            return (1, 1);
        }

        double scaleX = (double)maxWidthPixels / sourceWidth;
        double scaleY = (double)maxHeightPixels / sourceHeight;
        double scale = Math.Min(1.0, Math.Min(scaleX, scaleY));

        int width = Math.Clamp((int)Math.Round(sourceWidth * scale, MidpointRounding.AwayFromZero), 1, maxWidthPixels);
        int height = Math.Clamp((int)Math.Round(sourceHeight * scale, MidpointRounding.AwayFromZero), 1, maxHeightPixels);
        return (width, height);
    }

    /// <summary>
    /// 为显示器生成稳定标识键（供同显示器同侧聚合把手的唯一键复用）。
    /// </summary>
    public static string BuildMonitorIdentityKey(MonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        string device = (monitor.DeviceName ?? string.Empty).Trim().ToUpperInvariant();
        PixelRect bounds = monitor.PhysicalBounds;
        return $"{device}|{bounds.X},{bounds.Y},{bounds.Width}x{bounds.Height}";
    }

    private static void ValidateDockEdge(PinDockEdge edge)
    {
        if (edge is not (PinDockEdge.Left or PinDockEdge.Right))
        {
            throw new ArgumentOutOfRangeException(nameof(edge), edge, "Shelf dock edge must be Left or Right.");
        }
    }

    private static int ScaleLogical(int logicalPixels, double dpiScale)
    {
        return Math.Max(1, (int)Math.Round(logicalPixels * dpiScale, MidpointRounding.AwayFromZero));
    }

    private static double SanitizeDpiScale(double dpiScale)
    {
        return dpiScale > 0d && !double.IsNaN(dpiScale) && !double.IsInfinity(dpiScale) ? dpiScale : 1.0;
    }
}
