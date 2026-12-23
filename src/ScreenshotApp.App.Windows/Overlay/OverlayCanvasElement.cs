using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.App.Windows.Annotations;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 单块显示器的硬件加速前景交互覆盖层：
/// 绘制半透明暗幕、1:1 对齐的选区亮框、8 个缩放控制点、物理像素尺寸浮标以及 11x11 实时像素级放大镜。
/// </summary>
public sealed partial class OverlayCanvasElement : FrameworkElement
{
    private const int MagnifierSampleGrid = 11;
    private const int MagnifierSampleRadius = MagnifierSampleGrid / 2;

    private static readonly SolidColorBrush DimMaskBrush = CreateFrozenBrush(Color.FromArgb(ActiveSelectionDimAlpha, 0, 0, 0));
    private static readonly SolidColorBrush SelectionAccentBrush = CreateFrozenBrush(Color.FromRgb(0, 168, 255));
    private static readonly SolidColorBrush SnapAccentBrush = CreateFrozenBrush(Color.FromRgb(45, 212, 191));
    private static readonly SolidColorBrush HandleFillBrush = CreateFrozenBrush(Colors.White);
    private static readonly SolidColorBrush BadgeBackgroundBrush = CreateFrozenBrush(Color.FromArgb(220, 18, 22, 28));
    private static readonly SolidColorBrush BadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(140, 255, 255, 255));
    private static readonly SolidColorBrush TextPrimaryBrush = CreateFrozenBrush(Colors.White);
    private static readonly SolidColorBrush TextMutedBrush = CreateFrozenBrush(Color.FromRgb(186, 198, 212));
    private static readonly SolidColorBrush MagnifierGridLineBrush = CreateFrozenBrush(Color.FromArgb(55, 255, 255, 255));
    private static readonly SolidColorBrush CrosshairBrush = CreateFrozenBrush(Color.FromArgb(230, 0, 212, 255));
    private static readonly SolidColorBrush AnnotationShadowBrush = CreateFrozenBrush(Color.FromArgb(110, 0, 0, 0));
    private static readonly Typeface UiTypeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface AnnotationTextTypeface = new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface MonoTypeface = new(new FontFamily("Consolas, Cascadia Mono, Courier New"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    private readonly WriteableBitmap _magnifierBitmap = new(MagnifierSampleGrid, MagnifierSampleGrid, 96, 96, PixelFormats.Bgra32, null);
    private readonly byte[] _magnifierBuffer = new byte[MagnifierSampleGrid * MagnifierSampleGrid * 4];
    private readonly Dictionary<(int BlockSize, PixelRect SampleBounds), AnnotationColor> _mosaicColorCache = [];
    private readonly SpotlightEraserBrushCache _spotlightEraserCache = new();
    private readonly LoupeSafeSampleCache _loupeSampleCache = new();

    private MonitorInfo? _monitor;
    private SelectionSessionState? _session;
    private AnnotationSessionState? _annotations;
    private Func<PixelRect, AnnotationColor>? _mosaicColorSampler;
    private ICapturedFrame? _frame;
    private ImageSource? _backgroundBitmap;
    private ImageBrush? _eraserBackgroundBrush;
    private bool _showSizeBadge;

    public OverlayCanvasElement()
    {
        IsHitTestVisible = false;
        // 矢量画笔与贝塞尔路径依赖标准亚像素抗锯齿，严禁对整个前景矢量画布强开 SnapsToDevicePixels 引发毛边锯齿；
        // 选区亮框与暗幕已通过 DpiScaleMath 手动对齐真实物理像素，放大镜通过 NearestNeighbor 保持硬边像素锐利。
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    internal bool ShowSizeBadge => _showSizeBadge;

    internal string CurrentSizeBadgeText =>
        _showSizeBadge && _session is not null && !_session.ActiveHighlightRect.IsEmpty
            ? FormatSizeBadgeText(_session, _session.ActiveHighlightRect)
            : string.Empty;

    internal bool HasCachedSpotlightEraserSnapshot => _spotlightEraserCache.HasAnySnapshot;

    internal int SpotlightEraserSnapshotBuildCount => _spotlightEraserCache.BuildCount;

    internal bool HasCachedLoupeSafeSample => _loupeSampleCache.HasCachedSnapshot;

    internal int LoupeSafeSampleBuildCount => _loupeSampleCache.BuildCount;

    public void BindState(
        MonitorInfo monitor,
        SelectionSessionState? session,
        AnnotationSessionState? annotations,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler,
        ICapturedFrame? frame,
        bool showSizeBadge,
        ImageSource? backgroundBitmap = null,
        bool showEntryShortcutHint = false)
    {
        _monitor = monitor;
        _session = session;
        _annotations = annotations;
        _mosaicColorSampler = mosaicColorSampler;
        _frame = frame;
        _backgroundBitmap = backgroundBitmap;
        _showSizeBadge = showSizeBadge;
        _showEntryShortcutHint = showEntryShortcutHint;
        _mosaicColorCache.Clear();
        _spotlightEraserCache.Clear();
        _loupeSampleCache.Clear();

        if (backgroundBitmap is not null)
        {
            double canvasWidth = DpiScaleMath.ToLogicalLength(monitor.PhysicalBounds.Width, monitor.ScaleX);
            double canvasHeight = DpiScaleMath.ToLogicalLength(monitor.PhysicalBounds.Height, monitor.ScaleY);
            ImageBrush brush = new(backgroundBitmap)
            {
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, canvasWidth, canvasHeight),
                TileMode = TileMode.None,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
            brush.Freeze();
            _eraserBackgroundBrush = brush;
        }
        else
        {
            _eraserBackgroundBrush = null;
        }

        InvalidateVisual();
    }

    public void SetShowSizeBadge(bool showSizeBadge, bool showEntryShortcutHint = false)
    {
        _showSizeBadge = showSizeBadge;
        _showEntryShortcutHint = showEntryShortcutHint;
        InvalidateVisual();
    }

    public void ClearState()
    {
        _session = null;
        _annotations = null;
        _mosaicColorSampler = null;
        _frame = null;
        _backgroundBitmap = null;
        _eraserBackgroundBrush = null;
        _showSizeBadge = false;
        _showEntryShortcutHint = false;
        LastMagnifierLogicalBounds = Rect.Empty;
        LastEntryHintLogicalBounds = Rect.Empty;
        ClearAutoRedactionUxState();
        _mosaicColorCache.Clear();
        _spotlightEraserCache.Clear();
        _loupeSampleCache.Clear();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_monitor is null || _session is null)
        {
            return;
        }

        MonitorInfo monitor = _monitor;
        SelectionSessionState session = _session;
        AnnotationSessionState? annotations = _annotations;
        bool annotationModeActive = annotations is { IsAnnotationModeActive: true };
        double scaleX = monitor.ScaleX;
        double scaleY = monitor.ScaleY;
        double canvasWidth = DpiScaleMath.ToLogicalLength(monitor.PhysicalBounds.Width, scaleX);
        double canvasHeight = DpiScaleMath.ToLogicalLength(monitor.PhysicalBounds.Height, scaleY);

        PixelRect highlight = session.ActiveHighlightRect;
        PixelRect clippedHighlight = SelectionMath.Clamp(highlight, monitor.PhysicalBounds);
        LastMagnifierLogicalBounds = Rect.Empty;
        LastEntryHintLogicalBounds = Rect.Empty;
        ResetAutoRedactionRenderMetrics();

        if (clippedHighlight.IsEmpty)
        {
            _spotlightEraserCache.Clear();
            _loupeSampleCache.Clear();
            // 进入截屏态且全局无吸附/选区亮框时呈现柔和均匀轻暗幕，避免压抑全黑又确保一眼感知已进入截屏态。
            SolidColorBrush fullMaskBrush = session.Phase == SelectionPhase.HoverDetect && highlight.IsEmpty
                ? EntryIdleDimMaskBrush
                : DimMaskBrush;
            drawingContext.DrawRectangle(fullMaskBrush, null, new Rect(0, 0, canvasWidth, canvasHeight));
        }
        else
        {
            LogicalRect localRect = DpiScaleMath.ToLocalLogicalRect(clippedHighlight, monitor.PhysicalBounds, scaleX, scaleY);
            DrawDimMaskAroundHole(drawingContext, canvasWidth, canvasHeight, localRect);

            if (annotations is not null &&
                session.Phase is SelectionPhase.Selected or SelectionPhase.MovingSelection or SelectionPhase.ResizingSelection &&
                (annotations.CommittedItems.Count > 0 || annotations.InProgressItem is not null))
            {
                DrawAnnotations(drawingContext, monitor, annotations, session.Selection, localRect, scaleX, scaleY);
            }
            else
            {
                _spotlightEraserCache.Clear();
                _loupeSampleCache.Clear();
            }

            DrawSelectionBorderAndHandles(
                drawingContext,
                monitor,
                session,
                highlight,
                localRect,
                scaleX,
                scaleY,
                showResizeHandles: !annotationModeActive);

            if (annotations is not null &&
                session.Phase == SelectionPhase.Selected &&
                (annotations.HasActiveAnnotation || annotations.IsClickPlacingLine))
            {
                DrawActiveAnnotationOverlay(drawingContext, monitor, annotations, scaleX, scaleY);
            }

            if (annotations is { ActiveTool: AnnotationTool.Eraser, EraserMode: AnnotationEraserMode.Brush } &&
                session.Phase == SelectionPhase.Selected &&
                session.HasCursorPosition &&
                ContainsPoint(session.Selection, session.CursorX, session.CursorY) &&
                ContainsPoint(monitor.PhysicalBounds, session.CursorX, session.CursorY))
            {
                DrawEraserCursorPreview(drawingContext, monitor, session, annotations, localRect, scaleX, scaleY);
            }
        }

        if (_showSizeBadge && !highlight.IsEmpty)
        {
            DrawSizeBadge(drawingContext, monitor, session, highlight, canvasWidth, canvasHeight, scaleX, scaleY);
        }

        Rect magnifierBounds = Rect.Empty;
        if (!annotationModeActive &&
            session.HasCursorPosition &&
            _frame is not null &&
            session.Phase != SelectionPhase.MovingSelection &&
            ContainsPoint(monitor.PhysicalBounds, session.CursorX, session.CursorY))
        {
            magnifierBounds = DrawMagnifier(drawingContext, monitor, session, _frame, canvasWidth, canvasHeight, scaleX, scaleY);
            LastMagnifierLogicalBounds = magnifierBounds;
        }

        if (annotations is not null &&
            session.Phase == SelectionPhase.Selected &&
            _hoveredAutoRedactedIndex >= 0)
        {
            DrawAutoRedactionHoverOverlay(
                drawingContext,
                monitor,
                session,
                annotations,
                canvasWidth,
                canvasHeight,
                scaleX,
                scaleY,
                magnifierBounds);
        }

        if (!annotationModeActive &&
            _showEntryShortcutHint &&
            session.Phase == SelectionPhase.HoverDetect)
        {
            DrawEntryShortcutHint(drawingContext, canvasWidth, canvasHeight, scaleX, magnifierBounds);
        }
    }

    private static void DrawDimMaskAroundHole(DrawingContext dc, double canvasWidth, double canvasHeight, LogicalRect hole)
    {
        double left = Math.Max(0, hole.Left);
        double top = Math.Max(0, hole.Top);
        double right = Math.Min(canvasWidth, hole.Right);
        double bottom = Math.Min(canvasHeight, hole.Bottom);

        if (top > 0)
        {
            dc.DrawRectangle(DimMaskBrush, null, new Rect(0, 0, canvasWidth, top));
        }

        if (bottom < canvasHeight)
        {
            dc.DrawRectangle(DimMaskBrush, null, new Rect(0, bottom, canvasWidth, canvasHeight - bottom));
        }

        double middleHeight = Math.Max(0, bottom - top);
        if (middleHeight > 0)
        {
            if (left > 0)
            {
                dc.DrawRectangle(DimMaskBrush, null, new Rect(0, top, left, middleHeight));
            }

            if (right < canvasWidth)
            {
                dc.DrawRectangle(DimMaskBrush, null, new Rect(right, top, canvasWidth - right, middleHeight));
            }
        }
    }

    private static void DrawSelectionBorderAndHandles(
        DrawingContext dc,
        MonitorInfo monitor,
        SelectionSessionState session,
        PixelRect fullHighlight,
        LogicalRect localRect,
        double scaleX,
        double scaleY,
        bool showResizeHandles)
    {
        bool isSnapPreview = session.Phase == SelectionPhase.HoverDetect;
        SolidColorBrush accentBrush = isSnapPreview ? SnapAccentBrush : SelectionAccentBrush;
        double borderThickness = 2.0 / scaleX;
        Pen borderPen = new(accentBrush, borderThickness);
        borderPen.Freeze();

        // 仅绘制落在本显示器边界内的边，保证跨屏选区无缝衔接。
        PixelRect monBounds = monitor.PhysicalBounds;
        double half = borderThickness / 2.0;
        double leftX = localRect.Left + half;
        double rightX = localRect.Right - half;
        double topY = localRect.Top + half;
        double bottomY = localRect.Bottom - half;

        if (fullHighlight.Top >= monBounds.Top && fullHighlight.Top < monBounds.Bottom)
        {
            dc.DrawLine(borderPen, new Point(localRect.Left, topY), new Point(localRect.Right, topY));
        }

        if (fullHighlight.Bottom > monBounds.Top && fullHighlight.Bottom <= monBounds.Bottom)
        {
            dc.DrawLine(borderPen, new Point(localRect.Left, bottomY), new Point(localRect.Right, bottomY));
        }

        if (fullHighlight.Left >= monBounds.Left && fullHighlight.Left < monBounds.Right)
        {
            dc.DrawLine(borderPen, new Point(leftX, localRect.Top), new Point(leftX, localRect.Bottom));
        }

        if (fullHighlight.Right > monBounds.Left && fullHighlight.Right <= monBounds.Right)
        {
            dc.DrawLine(borderPen, new Point(rightX, localRect.Top), new Point(rightX, localRect.Bottom));
        }

        if (showResizeHandles &&
            session.Phase is SelectionPhase.Selected or SelectionPhase.MovingSelection or SelectionPhase.ResizingSelection)
        {
            double handleSizeX = 7.0 / scaleX;
            double handleSizeY = 7.0 / scaleY;
            Pen handlePen = new(SelectionAccentBrush, 1.5 / scaleX);
            handlePen.Freeze();

            int midX = fullHighlight.Left + (fullHighlight.Width / 2);
            int midY = fullHighlight.Top + (fullHighlight.Height / 2);

            Span<(int X, int Y)> points =
            [
                (fullHighlight.Left, fullHighlight.Top),
                (midX, fullHighlight.Top),
                (fullHighlight.Right, fullHighlight.Top),
                (fullHighlight.Right, midY),
                (fullHighlight.Right, fullHighlight.Bottom),
                (midX, fullHighlight.Bottom),
                (fullHighlight.Left, fullHighlight.Bottom),
                (fullHighlight.Left, midY)
            ];

            foreach ((int px, int py) in points)
            {
                if (px < monBounds.Left - 8 || px > monBounds.Right + 8 ||
                    py < monBounds.Top - 8 || py > monBounds.Bottom + 8)
                {
                    continue;
                }

                double lx = (px - monBounds.Left) / scaleX;
                double ly = (py - monBounds.Top) / scaleY;
                Rect handleRect = new(lx - (handleSizeX / 2.0), ly - (handleSizeY / 2.0), handleSizeX, handleSizeY);
                dc.DrawRectangle(HandleFillBrush, handlePen, handleRect);
            }
        }
    }

    internal static string FormatSizeBadgeText(SelectionSessionState session, PixelRect highlight)
    {
        if (session.Phase == SelectionPhase.HoverDetect)
        {
            if (session.SnapHierarchyCount > 1)
            {
                int currentLayer = Math.Clamp(session.SnapHierarchyIndex + 1, 1, session.SnapHierarchyCount);
                return $"{highlight.Width} × {highlight.Height} · 滚轮/Tab 切层 ({currentLayer}/{session.SnapHierarchyCount})";
            }

            return $"{highlight.Width} × {highlight.Height}  (单击锁定)";
        }

        return $"{highlight.Width} × {highlight.Height}";
    }

    private static void DrawSizeBadge(
        DrawingContext dc,
        MonitorInfo monitor,
        SelectionSessionState session,
        PixelRect highlight,
        double canvasWidth,
        double canvasHeight,
        double scaleX,
        double scaleY)
    {
        string text = FormatSizeBadgeText(session, highlight);

        FormattedText formatted = new(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            12.0,
            TextPrimaryBrush,
            scaleX);

        double padX = 8.0;
        double padY = 4.0;
        double badgeW = formatted.Width + (padX * 2);
        double badgeH = formatted.Height + (padY * 2);

        PixelRect clipped = SelectionMath.Clamp(highlight, monitor.PhysicalBounds);
        LogicalRect local = DpiScaleMath.ToLocalLogicalRect(clipped, monitor.PhysicalBounds, scaleX, scaleY);

        double x = Math.Clamp(local.Left, 6.0, Math.Max(6.0, canvasWidth - badgeW - 6.0));
        double y = local.Top - badgeH - 6.0;
        if (y < 6.0)
        {
            y = Math.Min(local.Top + 6.0, Math.Max(6.0, canvasHeight - badgeH - 6.0));
        }

        Pen borderPen = new(BadgeBorderBrush, 1.0 / scaleX);
        borderPen.Freeze();

        dc.DrawRoundedRectangle(BadgeBackgroundBrush, borderPen, new Rect(x, y, badgeW, badgeH), 4.0, 4.0);
        dc.DrawText(formatted, new Point(x + padX, y + padY));
    }

    private Rect DrawMagnifier(
        DrawingContext dc,
        MonitorInfo monitor,
        SelectionSessionState session,
        ICapturedFrame frame,
        double canvasWidth,
        double canvasHeight,
        double scaleX,
        double scaleY)
    {
        SampleMagnifierPixels(frame, session.CursorX, session.CursorY, out byte centerR, out byte centerG, out byte centerB);

        const double previewLogicalSize = 132.0;
        const double infoPanelHeight = 56.0;
        const double totalWidth = previewLogicalSize;
        const double totalHeight = previewLogicalSize + infoPanelHeight;
        const double cursorOffsetX = 18.0;
        const double cursorOffsetY = 22.0;
        const double edgeMargin = 10.0;

        double cursorLocalX = (session.CursorX - monitor.PhysicalBounds.Left) / scaleX;
        double cursorLocalY = (session.CursorY - monitor.PhysicalBounds.Top) / scaleY;

        double boxX = cursorLocalX + cursorOffsetX;
        if (boxX + totalWidth + edgeMargin > canvasWidth)
        {
            boxX = cursorLocalX - totalWidth - cursorOffsetX;
        }

        double boxY = cursorLocalY + cursorOffsetY;
        if (boxY + totalHeight + edgeMargin > canvasHeight)
        {
            boxY = cursorLocalY - totalHeight - cursorOffsetY;
        }

        boxX = Math.Clamp(boxX, edgeMargin, Math.Max(edgeMargin, canvasWidth - totalWidth - edgeMargin));
        boxY = Math.Clamp(boxY, edgeMargin, Math.Max(edgeMargin, canvasHeight - totalHeight - edgeMargin));

        Rect outerRect = new(boxX, boxY, totalWidth, totalHeight);
        Rect previewRect = new(boxX, boxY, previewLogicalSize, previewLogicalSize);

        Pen borderPen = new(BadgeBorderBrush, 1.0 / scaleX);
        borderPen.Freeze();

        dc.DrawRoundedRectangle(BadgeBackgroundBrush, borderPen, outerRect, 4.0, 4.0);

        // 1:1 像素硬边放大预览（NearestNeighbor，避免模糊插值）
        dc.PushClip(new RectangleGeometry(previewRect));
        dc.DrawImage(_magnifierBitmap, previewRect);

        double cellSize = previewLogicalSize / MagnifierSampleGrid;
        Pen gridPen = new(MagnifierGridLineBrush, 1.0 / scaleX);
        gridPen.Freeze();
        for (int i = 1; i < MagnifierSampleGrid; i++)
        {
            double gx = boxX + (i * cellSize);
            double gy = boxY + (i * cellSize);
            dc.DrawLine(gridPen, new Point(gx, boxY), new Point(gx, boxY + previewLogicalSize));
            dc.DrawLine(gridPen, new Point(boxX, gy), new Point(boxX + previewLogicalSize, gy));
        }

        // 中心像素高亮十字与单像素框
        double centerCellX = boxX + (MagnifierSampleRadius * cellSize);
        double centerCellY = boxY + (MagnifierSampleRadius * cellSize);
        double centerMidX = centerCellX + (cellSize / 2.0);
        double centerMidY = centerCellY + (cellSize / 2.0);

        Pen crossPen = new(CrosshairBrush, 1.5 / scaleX);
        crossPen.Freeze();
        dc.DrawLine(crossPen, new Point(boxX, centerMidY), new Point(centerCellX, centerMidY));
        dc.DrawLine(crossPen, new Point(centerCellX + cellSize, centerMidY), new Point(boxX + previewLogicalSize, centerMidY));
        dc.DrawLine(crossPen, new Point(centerMidX, boxY), new Point(centerMidX, centerCellY));
        dc.DrawLine(crossPen, new Point(centerMidX, centerCellY + cellSize), new Point(centerMidX, boxY + previewLogicalSize));
        dc.DrawRectangle(null, crossPen, new Rect(centerCellX, centerCellY, cellSize, cellSize));
        dc.Pop();

        dc.DrawRectangle(null, borderPen, previewRect);

        // 底部坐标与色值信息区
        double infoTop = boxY + previewLogicalSize + 6.0;
        double infoLeft = boxX + 8.0;

        string posText = $"POS ({session.CursorX}, {session.CursorY})";
        FormattedText posFt = new(posText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoTypeface, 11.0, TextPrimaryBrush, scaleX);
        dc.DrawText(posFt, new Point(infoLeft, infoTop));

        string colorText = SelectionSessionState.FormatColor(centerR, centerG, centerB, session.ColorFormat);
        SolidColorBrush swatchBrush = new(Color.FromRgb(centerR, centerG, centerB));
        swatchBrush.Freeze();
        double colorRowY = infoTop + 16.0;
        dc.DrawRoundedRectangle(swatchBrush, borderPen, new Rect(infoLeft, colorRowY + 2.0, 10.0, 10.0), 2.0, 2.0);

        FormattedText colorFt = new(colorText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoTypeface, 11.0, TextPrimaryBrush, scaleX);
        dc.DrawText(colorFt, new Point(infoLeft + 14.0, colorRowY));

        FormattedText hintFt = new("Shift 切色 · C 取色", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 10.0, TextMutedBrush, scaleX);
        dc.DrawText(hintFt, new Point(infoLeft, colorRowY + 17.0));
        return outerRect;
    }

    private void SampleMagnifierPixels(
        ICapturedFrame frame,
        int cursorPhysicalX,
        int cursorPhysicalY,
        out byte centerR,
        out byte centerG,
        out byte centerB)
    {
        centerR = 0;
        centerG = 0;
        centerB = 0;

        ReadOnlySpan<byte> sourcePixels = frame.GetPixelBytes();
        PixelRect bounds = frame.Bounds;
        int stride = frame.Stride;

        int dstOffset = 0;
        for (int dy = -MagnifierSampleRadius; dy <= MagnifierSampleRadius; dy++)
        {
            int py = cursorPhysicalY + dy;
            int localY = py - bounds.Top;
            bool rowInBounds = localY >= 0 && localY < frame.Height;

            for (int dx = -MagnifierSampleRadius; dx <= MagnifierSampleRadius; dx++)
            {
                int px = cursorPhysicalX + dx;
                int localX = px - bounds.Left;

                if (rowInBounds && localX >= 0 && localX < frame.Width)
                {
                    int srcIndex = (localY * stride) + (localX * 4);
                    byte b = sourcePixels[srcIndex];
                    byte g = sourcePixels[srcIndex + 1];
                    byte r = sourcePixels[srcIndex + 2];

                    _magnifierBuffer[dstOffset] = b;
                    _magnifierBuffer[dstOffset + 1] = g;
                    _magnifierBuffer[dstOffset + 2] = r;
                    _magnifierBuffer[dstOffset + 3] = 255;

                    if (dx == 0 && dy == 0)
                    {
                        centerR = r;
                        centerG = g;
                        centerB = b;
                    }
                }
                else
                {
                    _magnifierBuffer[dstOffset] = 36;
                    _magnifierBuffer[dstOffset + 1] = 36;
                    _magnifierBuffer[dstOffset + 2] = 36;
                    _magnifierBuffer[dstOffset + 3] = 255;
                }

                dstOffset += 4;
            }
        }

        _magnifierBitmap.WritePixels(
            new Int32Rect(0, 0, MagnifierSampleGrid, MagnifierSampleGrid),
            _magnifierBuffer,
            MagnifierSampleGrid * 4,
            0);
    }

    private void DrawAnnotations(
        DrawingContext dc,
        MonitorInfo monitor,
        AnnotationSessionState annotations,
        PixelRect selectionBounds,
        LogicalRect localClipRect,
        double scaleX,
        double scaleY)
    {
        dc.PushClip(new RectangleGeometry(new Rect(localClipRect.X, localClipRect.Y, localClipRect.Width, localClipRect.Height)));
        try
        {
            if (!AnnotationLoupeMath.HasAnyLoupe(annotations.CommittedItems, annotations.InProgressItem))
            {
                _loupeSampleCache.Clear();
            }

            if (AnnotationExplainerMath.HasAnySpotlight(annotations.CommittedItems, annotations.InProgressItem))
            {
                DrawAnnotationsWithSpotlights(dc, monitor, annotations, selectionBounds, localClipRect, scaleX, scaleY);
                return;
            }

            _spotlightEraserCache.Clear();

            int hiddenReeditIndex = annotations.HiddenReeditTextIndex;
            IReadOnlyList<AnnotationItem> committed = annotations.CommittedItems;
            for (int i = 0; i < committed.Count; i++)
            {
                if (i == hiddenReeditIndex)
                {
                    continue;
                }

                DrawSingleAnnotation(dc, monitor, committed[i], selectionBounds, scaleX, scaleY, isInProgress: false);
            }

            if (annotations.InProgressItem is not null)
            {
                DrawSingleAnnotation(dc, monitor, annotations.InProgressItem, selectionBounds, scaleX, scaleY, isInProgress: true);
            }
        }
        finally
        {
            dc.Pop();
        }
    }

    private void DrawSingleAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        AnnotationItem item,
        PixelRect selectionBounds,
        double scaleX,
        double scaleY,
        bool isInProgress)
    {
        switch (item)
        {
            case MosaicAnnotation mosaic:
                DrawMosaicAnnotation(dc, monitor, mosaic, selectionBounds, scaleX, scaleY);
                break;

            case MosaicRectAnnotation mosaicRect:
                DrawMosaicRectAnnotation(dc, monitor, mosaicRect, selectionBounds, scaleX, scaleY, isInProgress);
                break;

            case ShapeAnnotation shape:
                DrawShapeAnnotation(dc, monitor, shape, scaleX, scaleY);
                break;

            case ArrowAnnotation arrow:
                DrawPolylineArrowAnnotation(dc, monitor, arrow, scaleX, scaleY);
                break;

            case TextAnnotation text:
                DrawTextAnnotation(dc, monitor, text, scaleX, scaleY);
                break;

            case LineAnnotation line:
                DrawPolylineAnnotation(dc, monitor, line, scaleX, scaleY);
                break;

            case PenAnnotation pen:
                DrawPenAnnotation(dc, monitor, pen, scaleX, scaleY);
                break;

            case HighlighterAnnotation highlighter:
                DrawHighlighterAnnotation(dc, monitor, highlighter, scaleX, scaleY);
                break;

            case HighlighterRectAnnotation highlighterRect:
                DrawHighlighterRectAnnotation(dc, monitor, highlighterRect, scaleX, scaleY, isInProgress);
                break;

            case EraserAnnotation eraser:
                DrawEraserAnnotation(dc, monitor, eraser, scaleX, scaleY);
                break;

            case EraserRectAnnotation eraserRect:
                DrawEraserRectAnnotation(dc, monitor, eraserRect, scaleX, scaleY, isInProgress);
                break;

            case StepAnnotation step:
                DrawStepAnnotation(dc, monitor, step, scaleX, scaleY);
                break;

            case LoupeAnnotation loupe:
                DrawLoupeAnnotation(dc, monitor, loupe, selectionBounds, scaleX, scaleY);
                break;
        }
    }

    private void DrawMosaicAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        MosaicAnnotation mosaic,
        PixelRect selectionBounds,
        double scaleX,
        double scaleY)
    {
        // 按完整选区边界计算并采样每格马赛克，与 AnnotationRenderer 烘焙采样范围 1:1 严格一致（绝不混入选区外像素）。
        IReadOnlyList<MosaicCell> cells = AnnotationGeometryMath.ComputeMosaicCells(
            mosaic.Points,
            mosaic.BrushRadius,
            mosaic.BlockSize,
            selectionBounds);
        DrawMosaicCells(dc, monitor, cells, mosaic.BlockSize, scaleX, scaleY);
    }

    private void DrawMosaicCells(
        DrawingContext dc,
        MonitorInfo monitor,
        IReadOnlyList<MosaicCell> cells,
        int blockSize,
        double scaleX,
        double scaleY)
    {
        foreach (MosaicCell cell in cells)
        {
            PixelRect visibleOnMonitor = SelectionMath.Clamp(cell.PhysicalBounds, monitor.PhysicalBounds);
            if (visibleOnMonitor.IsEmpty)
            {
                continue;
            }

            AnnotationColor avg = ResolveMosaicCellColor(blockSize, cell.PhysicalBounds);
            SolidColorBrush brush = CreateFrozenBrush(Color.FromArgb(255, avg.R, avg.G, avg.B));
            LogicalRect local = DpiScaleMath.ToLocalLogicalRect(visibleOnMonitor, monitor.PhysicalBounds, scaleX, scaleY);
            dc.DrawRectangle(brush, null, new Rect(local.X, local.Y, local.Width, local.Height));
        }
    }

    private AnnotationColor ResolveMosaicCellColor(int blockSize, PixelRect clippedCellBounds)
    {
        (int BlockSize, PixelRect SampleBounds) key = (blockSize, clippedCellBounds);
        if (_mosaicColorCache.TryGetValue(key, out AnnotationColor cached))
        {
            return cached;
        }

        AnnotationColor sampled = _mosaicColorSampler is not null
            ? _mosaicColorSampler(clippedCellBounds)
            : AnnotationColor.Black;

        _mosaicColorCache[key] = sampled;
        return sampled;
    }

    private static void DrawTextAnnotation(
        DrawingContext dc,
        MonitorInfo monitor,
        TextAnnotation textAnnotation,
        double scaleX,
        double scaleY)
    {
        if (string.IsNullOrEmpty(textAnnotation.Text))
        {
            return;
        }

        double logicalFontSize = Math.Max(10.0, textAnnotation.FontSize) / scaleY;
        double logicalLineHeight = AnnotationStyleMetrics.GetLineHeight(textAnnotation.FontSize) / scaleY;
        double startX = (textAnnotation.Anchor.X - monitor.PhysicalBounds.Left) / scaleX;
        double startY = (textAnnotation.Anchor.Y - monitor.PhysicalBounds.Top) / scaleY;
        double shadowOffsetX = 1.0 / scaleX;
        double shadowOffsetY = 1.0 / scaleY;

        SolidColorBrush brush = CreateFrozenBrush(ToWpfColor(textAnnotation.Color));
        string[] lines = textAnnotation.Text.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            double y = startY + (i * logicalLineHeight);
            FormattedText shadowFt = new(
                line,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                AnnotationTextTypeface,
                logicalFontSize,
                AnnotationShadowBrush,
                scaleX);
            dc.DrawText(shadowFt, new Point(startX + shadowOffsetX, y + shadowOffsetY));

            FormattedText textFt = new(
                line,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                AnnotationTextTypeface,
                logicalFontSize,
                brush,
                scaleX);
            dc.DrawText(textFt, new Point(startX, y));
        }
    }

    private static Color ToWpfColor(AnnotationColor color)
    {
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
