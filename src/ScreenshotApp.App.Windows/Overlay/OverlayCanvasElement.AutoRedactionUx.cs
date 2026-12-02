using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 自动智能脱敏马赛克块的 WPF 实时预览微交互渲染（partial class）：
/// - Alt 透视开启时跳过自动脱敏块的像素填充，仅绘制克制半透明底纹与醒目虚线框，便于核对底层原文（手动马赛克不受影响）；
/// - 鼠标悬停可取消自动脱敏块时，绘制细虚线高亮外框与紧邻上/下方的半透明深色微胶囊标签（严格钳位在所在显示器边界内）；
/// - 全部视觉仅存在于 WPF 交互预览层，严禁且不会进入 SkiaSharp 导出烘焙。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    private static readonly SolidColorBrush AutoRedactionHoverOuterBrush = CreateFrozenBrush(Color.FromArgb(185, 12, 16, 22));
    private static readonly SolidColorBrush AutoRedactionHoverInnerBrush = CreateFrozenBrush(Color.FromArgb(242, 56, 189, 248));
    private static readonly SolidColorBrush AutoRedactionPeekFillBrush = CreateFrozenBrush(Color.FromArgb(34, 245, 158, 11));
    private static readonly SolidColorBrush AutoRedactionPeekOuterBrush = CreateFrozenBrush(Color.FromArgb(190, 15, 23, 42));
    private static readonly SolidColorBrush AutoRedactionPeekInnerBrush = CreateFrozenBrush(Color.FromArgb(242, 251, 191, 36));
    private static readonly SolidColorBrush AutoRedactionPillBackgroundBrush = CreateFrozenBrush(Color.FromArgb(228, 18, 22, 28));
    private static readonly SolidColorBrush AutoRedactionPillBorderBrush = CreateFrozenBrush(Color.FromArgb(155, 56, 189, 248));
    private static readonly SolidColorBrush AutoRedactionPillPeekBorderBrush = CreateFrozenBrush(Color.FromArgb(190, 251, 191, 36));
    private static readonly DashStyle AutoRedactionDashStyle = CreateFrozenDashStyle(4.0, 2.5);

    private int _hoveredAutoRedactedIndex = -1;
    private bool _isAutoRedactionPeekActive;

    internal int HoveredAutoRedactedIndex => _hoveredAutoRedactedIndex;

    internal bool IsAutoRedactionPeekActive => _isAutoRedactionPeekActive;

    internal Rect LastAutoRedactionHoverOutlineLogicalBounds { get; private set; } = Rect.Empty;

    internal Rect LastAutoRedactionHoverPillLogicalBounds { get; private set; } = Rect.Empty;

    internal string LastAutoRedactionHoverPillText { get; private set; } = string.Empty;

    internal Rect LastRenderedPeekBlockLogicalBounds { get; private set; } = Rect.Empty;

    internal int LastRenderedPeekBlockCount { get; private set; }

    internal int LastRenderedSolidMosaicBlockCount { get; private set; }

    internal void SetAutoRedactionUxState(int hoveredIndex, bool isPeekActive)
    {
        _hoveredAutoRedactedIndex = hoveredIndex;
        _isAutoRedactionPeekActive = isPeekActive;
    }

    private void ResetAutoRedactionRenderMetrics()
    {
        LastAutoRedactionHoverOutlineLogicalBounds = Rect.Empty;
        LastAutoRedactionHoverPillLogicalBounds = Rect.Empty;
        LastAutoRedactionHoverPillText = string.Empty;
        LastRenderedPeekBlockLogicalBounds = Rect.Empty;
        LastRenderedPeekBlockCount = 0;
        LastRenderedSolidMosaicBlockCount = 0;
    }

    private void ClearAutoRedactionUxState()
    {
        _hoveredAutoRedactedIndex = -1;
        _isAutoRedactionPeekActive = false;
        ResetAutoRedactionRenderMetrics();
    }

    internal static Rect ComputeAutoRedactionHoverPillRect(
        Rect blockLocalRect,
        double canvasWidth,
        double canvasHeight,
        double pillWidth,
        double pillHeight,
        Rect magnifierBounds)
    {
        const double gap = 5.0;
        const double edgeMargin = 6.0;

        double maxX = Math.Max(edgeMargin, canvasWidth - pillWidth - edgeMargin);
        double preferredX = blockLocalRect.X + ((blockLocalRect.Width - pillWidth) * 0.5);
        double x = Math.Clamp(preferredX, edgeMargin, maxX);

        double aboveY = blockLocalRect.Top - pillHeight - gap;
        double belowY = blockLocalRect.Bottom + gap;
        bool fitsAbove = aboveY >= edgeMargin;
        bool fitsBelow = belowY + pillHeight + edgeMargin <= canvasHeight;

        Rect aboveRect = new(x, aboveY, pillWidth, pillHeight);
        Rect belowRect = new(x, belowY, pillWidth, pillHeight);

        if (fitsAbove && fitsBelow)
        {
            if (!magnifierBounds.IsEmpty)
            {
                Rect paddedMagnifier = Rect.Inflate(magnifierBounds, 6.0, 6.0);
                if (aboveRect.IntersectsWith(paddedMagnifier) && !belowRect.IntersectsWith(paddedMagnifier))
                {
                    return belowRect;
                }
            }

            return aboveRect;
        }

        if (fitsAbove)
        {
            return aboveRect;
        }

        if (fitsBelow)
        {
            return belowRect;
        }

        double maxY = Math.Max(edgeMargin, canvasHeight - pillHeight - edgeMargin);
        double clampedY = Math.Clamp(aboveY, edgeMargin, maxY);
        return new Rect(x, clampedY, pillWidth, pillHeight);
    }

    private void DrawAutoRedactedPeekPlaceholder(
        DrawingContext dc,
        MonitorInfo monitor,
        PixelRect bounds,
        PixelRect selectionBounds,
        double scaleX,
        double scaleY)
    {
        PixelRect clippedToSelection = SelectionMath.Clamp(bounds, selectionBounds);
        PixelRect visible = SelectionMath.Clamp(clippedToSelection, monitor.PhysicalBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        LogicalRect local = DpiScaleMath.ToLocalLogicalRect(visible, monitor.PhysicalBounds, scaleX, scaleY);
        Rect blockRect = new(local.X, local.Y, local.Width, local.Height);

        dc.DrawRectangle(AutoRedactionPeekFillBrush, null, blockRect);
        DrawDashedOutline(
            dc,
            blockRect,
            AutoRedactionPeekOuterBrush,
            AutoRedactionPeekInnerBrush,
            scaleX,
            scaleY);
        LastRenderedPeekBlockLogicalBounds = blockRect;
        LastRenderedPeekBlockCount++;
    }

    private void DrawAutoRedactionHoverOverlay(
        DrawingContext dc,
        MonitorInfo monitor,
        SelectionSessionState session,
        AnnotationSessionState annotations,
        double canvasWidth,
        double canvasHeight,
        double scaleX,
        double scaleY,
        Rect magnifierBounds)
    {
        if (session.Phase != SelectionPhase.Selected ||
            _hoveredAutoRedactedIndex < 0 ||
            _hoveredAutoRedactedIndex >= annotations.CommittedItems.Count ||
            annotations.CommittedItems[_hoveredAutoRedactedIndex] is not MosaicRectAnnotation { IsAutoRedacted: true } hoveredMosaic ||
            hoveredMosaic.Bounds.IsEmpty)
        {
            return;
        }

        PixelRect clippedToSelection = SelectionMath.Clamp(hoveredMosaic.Bounds, session.Selection);
        PixelRect visible = SelectionMath.Clamp(clippedToSelection, monitor.PhysicalBounds);
        if (visible.IsEmpty)
        {
            return;
        }

        LogicalRect local = DpiScaleMath.ToLocalLogicalRect(visible, monitor.PhysicalBounds, scaleX, scaleY);
        Rect blockRect = new(local.X, local.Y, local.Width, local.Height);
        LastAutoRedactionHoverOutlineLogicalBounds = blockRect;

        DrawDashedOutline(
            dc,
            blockRect,
            AutoRedactionHoverOuterBrush,
            AutoRedactionHoverInnerBrush,
            scaleX,
            scaleY);

        if (!session.HasCursorPosition || !ContainsPoint(monitor.PhysicalBounds, session.CursorX, session.CursorY))
        {
            return;
        }

        string hintText = SensitiveRedactionSummaryFormatter.FormatAutoRedactionHoverHint(hoveredMosaic.AutoRedactionLabel);
        FormattedText formatted = new(
            hintText,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            10.5,
            TextPrimaryBrush,
            scaleX);

        const double padX = 7.0;
        const double padY = 3.0;
        double pillWidth = formatted.Width + (padX * 2.0);
        double pillHeight = formatted.Height + (padY * 2.0);

        Rect pillRect = ComputeAutoRedactionHoverPillRect(
            blockRect,
            canvasWidth,
            canvasHeight,
            pillWidth,
            pillHeight,
            magnifierBounds);

        LastAutoRedactionHoverPillLogicalBounds = pillRect;
        LastAutoRedactionHoverPillText = hintText;

        SolidColorBrush borderBrush = _isAutoRedactionPeekActive
            ? AutoRedactionPillPeekBorderBrush
            : AutoRedactionPillBorderBrush;
        Pen pillBorderPen = new(borderBrush, 1.0 / scaleX);
        pillBorderPen.Freeze();

        dc.DrawRoundedRectangle(AutoRedactionPillBackgroundBrush, pillBorderPen, pillRect, 4.0, 4.0);
        dc.DrawText(formatted, new Point(pillRect.X + padX, pillRect.Y + padY));
    }

    private static void DrawDashedOutline(
        DrawingContext dc,
        Rect bounds,
        SolidColorBrush outerBrush,
        SolidColorBrush innerBrush,
        double scaleX,
        double scaleY)
    {
        double insetX = 0.75 / scaleX;
        double insetY = 0.75 / scaleY;
        Rect rect = bounds.Width > insetX * 2.0 && bounds.Height > insetY * 2.0
            ? new Rect(
                bounds.X + insetX,
                bounds.Y + insetY,
                bounds.Width - (insetX * 2.0),
                bounds.Height - (insetY * 2.0))
            : bounds;

        Pen outerPen = new(outerBrush, 2.0 / scaleX);
        outerPen.Freeze();
        Pen innerPen = new(innerBrush, 1.2 / scaleX)
        {
            DashStyle = AutoRedactionDashStyle
        };
        innerPen.Freeze();

        dc.DrawRectangle(null, outerPen, rect);
        dc.DrawRectangle(null, innerPen, rect);
    }
}
