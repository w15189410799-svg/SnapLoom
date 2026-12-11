using System.Windows;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Annotations;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态按需懒创建的 WPF 实时矢量画布（IsHitTestVisible=False）：
/// - 按真实显示比例 (displayScaleX, displayScaleY) 将图像本地坐标系 (0..W, 0..H) 下的全部 13 种图元 1:1 实时渲染；
/// - 完整支持活跃标注 8 向/顶点控制手柄、橡皮擦底图还原与光标环、自动脱敏块悬停标签及 Alt 原文透视；
/// - 退出编辑模式即卸载释放，非编辑态零常驻 UI 内存开销。
/// </summary>
public sealed partial class PinAnnotationCanvasElement : FrameworkElement
{
    private static readonly SolidColorBrush AnnotationShadowBrush = CreateFrozenBrush(Color.FromArgb(110, 0, 0, 0));
    private static readonly SolidColorBrush ActiveHandleOuterHaloBrush = CreateFrozenBrush(Color.FromArgb(195, 15, 23, 42));
    private static readonly SolidColorBrush ActiveHandleAccentBrush = CreateFrozenBrush(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush ActiveHandleFillBrush = CreateFrozenBrush(Colors.White);
    private static readonly SolidColorBrush ActiveDashUnderlayBrush = CreateFrozenBrush(Color.FromArgb(150, 15, 23, 42));
    private static readonly SolidColorBrush ActiveDashForegroundBrush = CreateFrozenBrush(Color.FromArgb(240, 52, 211, 153));
    private static readonly SolidColorBrush EraserRingOuterBrush = CreateFrozenBrush(Color.FromArgb(190, 15, 23, 42));
    private static readonly SolidColorBrush EraserRingInnerBrush = CreateFrozenBrush(Color.FromArgb(235, 255, 255, 255));
    private static readonly SolidColorBrush AutoRedactionHoverOuterBrush = CreateFrozenBrush(Color.FromArgb(185, 12, 16, 22));
    private static readonly SolidColorBrush AutoRedactionHoverInnerBrush = CreateFrozenBrush(Color.FromArgb(242, 56, 189, 248));
    private static readonly SolidColorBrush AutoRedactionPeekFillBrush = CreateFrozenBrush(Color.FromArgb(34, 245, 158, 11));
    private static readonly SolidColorBrush AutoRedactionPeekOuterBrush = CreateFrozenBrush(Color.FromArgb(190, 15, 23, 42));
    private static readonly SolidColorBrush AutoRedactionPeekInnerBrush = CreateFrozenBrush(Color.FromArgb(242, 251, 191, 36));
    private static readonly SolidColorBrush AutoRedactionPillBackgroundBrush = CreateFrozenBrush(Color.FromArgb(228, 18, 22, 28));
    private static readonly SolidColorBrush AutoRedactionPillBorderBrush = CreateFrozenBrush(Color.FromArgb(155, 56, 189, 248));
    private static readonly SolidColorBrush AutoRedactionPillPeekBorderBrush = CreateFrozenBrush(Color.FromArgb(190, 251, 191, 36));
    private static readonly SolidColorBrush TextPrimaryBrush = CreateFrozenBrush(Colors.White);
    private static readonly DashStyle ActiveFrameDashStyle = CreateFrozenDashStyle(4.0, 3.0);
    private static readonly DashStyle RegionMarqueeDashStyle = CreateFrozenDashStyle(4.0, 3.0);
    private static readonly DashStyle AutoRedactionDashStyle = CreateFrozenDashStyle(4.0, 2.5);
    private static readonly Typeface UiTypeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface AnnotationTextTypeface = new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly Dictionary<(int BlockSize, PixelRect SampleBounds), AnnotationColor> _mosaicColorCache = [];
    private readonly SpotlightEraserBrushCache _spotlightEraserCache = new();
    private readonly LoupeSafeSampleCache _loupeSampleCache = new();

    private CapturedImage? _baseImage;
    private ImageSource? _baseBitmap;
    private ImageBrush? _eraserBackgroundBrush;
    private AnnotationSessionState? _session;
    private double _canvasWidth;
    private double _canvasHeight;
    private double _displayScaleX = 1.0;
    private double _displayScaleY = 1.0;
    private double _monitorDpiScaleX = 1.0;
    private BitmapScalingMode _scalingMode = BitmapScalingMode.NearestNeighbor;
    private PixelPoint? _cursorImagePoint;
    private int _hoveredAutoRedactedIndex = -1;
    private bool _isAutoRedactionPeekActive;

    public PinAnnotationCanvasElement()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
    }

    internal int HoveredAutoRedactedIndex => _hoveredAutoRedactedIndex;

    internal bool IsAutoRedactionPeekActive => _isAutoRedactionPeekActive;

    internal double DisplayScaleX => _displayScaleX;

    internal double DisplayScaleY => _displayScaleY;

    internal double BoundCanvasWidth => _canvasWidth;

    internal double BoundCanvasHeight => _canvasHeight;

    internal int LastRenderedPeekBlockCount { get; private set; }

    internal int LastRenderedSolidMosaicBlockCount { get; private set; }

    internal string LastAutoRedactionHoverPillText { get; private set; } = string.Empty;

    internal bool HasCachedSpotlightEraserSnapshot => _spotlightEraserCache.HasAnySnapshot;

    internal int SpotlightEraserSnapshotBuildCount => _spotlightEraserCache.BuildCount;

    internal bool HasCachedLoupeSafeSample => _loupeSampleCache.HasCachedSnapshot;

    internal int LoupeSafeSampleBuildCount => _loupeSampleCache.BuildCount;

    public void BindState(
        CapturedImage baseImage,
        ImageSource baseBitmap,
        AnnotationSessionState session,
        double contentLogicalWidth,
        double contentLogicalHeight,
        double monitorDpiScaleX,
        BitmapScalingMode scalingMode)
    {
        _baseImage = baseImage;
        _baseBitmap = baseBitmap;
        _session = session;
        _mosaicColorCache.Clear();
        _spotlightEraserCache.Clear();
        _loupeSampleCache.Clear();
        UpdateGeometry(contentLogicalWidth, contentLogicalHeight, monitorDpiScaleX, scalingMode);
    }

    public void UpdateGeometry(
        double contentLogicalWidth,
        double contentLogicalHeight,
        double monitorDpiScaleX,
        BitmapScalingMode scalingMode)
    {
        if (_baseImage is null)
        {
            return;
        }

        _canvasWidth = Math.Max(1.0, contentLogicalWidth);
        _canvasHeight = Math.Max(1.0, contentLogicalHeight);
        _monitorDpiScaleX = double.IsFinite(monitorDpiScaleX) && monitorDpiScaleX > 0d ? monitorDpiScaleX : 1.0;
        _scalingMode = scalingMode;
        (_displayScaleX, _displayScaleY) = PinAnnotationMath.ComputeDisplayScale(
            _canvasWidth,
            _canvasHeight,
            _baseImage.Width,
            _baseImage.Height);

        if (_baseBitmap is not null)
        {
            ImageBrush brush = new(_baseBitmap)
            {
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, _canvasWidth, _canvasHeight),
                TileMode = TileMode.None,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(brush, scalingMode);
            brush.Freeze();
            _eraserBackgroundBrush = brush;
        }
        else
        {
            _eraserBackgroundBrush = null;
        }

        InvalidateVisual();
    }

    public void SetInteractionState(
        PixelPoint? cursorImagePoint,
        int hoveredAutoRedactedIndex,
        bool isAutoRedactionPeekActive)
    {
        _cursorImagePoint = cursorImagePoint;
        _hoveredAutoRedactedIndex = hoveredAutoRedactedIndex;
        _isAutoRedactionPeekActive = isAutoRedactionPeekActive;
        InvalidateVisual();
    }

    public void ClearState()
    {
        _baseImage = null;
        _baseBitmap = null;
        _eraserBackgroundBrush = null;
        _session = null;
        _cursorImagePoint = null;
        _hoveredAutoRedactedIndex = -1;
        _isAutoRedactionPeekActive = false;
        _mosaicColorCache.Clear();
        _spotlightEraserCache.Clear();
        _loupeSampleCache.Clear();
        ResetRenderMetrics();
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_baseImage is not null && sizeInfo.NewSize.Width > 0 && sizeInfo.NewSize.Height > 0 &&
            (Math.Abs(sizeInfo.NewSize.Width - _canvasWidth) > 0.01 || Math.Abs(sizeInfo.NewSize.Height - _canvasHeight) > 0.01))
        {
            UpdateGeometry(sizeInfo.NewSize.Width, sizeInfo.NewSize.Height, _monitorDpiScaleX, _scalingMode);
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ResetRenderMetrics();
        if (_baseImage is null || _session is null)
        {
            _spotlightEraserCache.Clear();
            _loupeSampleCache.Clear();
            return;
        }

        double renderW = ActualWidth > 0 ? ActualWidth : _canvasWidth;
        double renderH = ActualHeight > 0 ? ActualHeight : _canvasHeight;
        if (renderW <= 0 || renderH <= 0)
        {
            return;
        }

        PixelRect imageBounds = new(0, 0, _baseImage.Width, _baseImage.Height);

        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, renderW, renderH)));
        try
        {
            if (!AnnotationLoupeMath.HasAnyLoupe(_session.CommittedItems, _session.InProgressItem))
            {
                _loupeSampleCache.Clear();
            }

            if (AnnotationExplainerMath.HasAnySpotlight(_session.CommittedItems, _session.InProgressItem))
            {
                DrawAnnotationsWithSpotlights(drawingContext, _session, imageBounds, renderW, renderH);
            }
            else
            {
                _spotlightEraserCache.Clear();
                int hiddenReeditIndex = _session.HiddenReeditTextIndex;
                IReadOnlyList<AnnotationItem> committed = _session.CommittedItems;
                for (int i = 0; i < committed.Count; i++)
                {
                    if (i == hiddenReeditIndex)
                    {
                        continue;
                    }

                    DrawSingleAnnotation(drawingContext, committed[i], imageBounds, isInProgress: false);
                }

                if (_session.InProgressItem is not null)
                {
                    DrawSingleAnnotation(drawingContext, _session.InProgressItem, imageBounds, isInProgress: true);
                }
            }

            if (_session.HasActiveAnnotation || _session.IsClickPlacingLine)
            {
                DrawActiveAnnotationOverlay(drawingContext, _session);
            }

            if (_session is { ActiveTool: AnnotationTool.Eraser, EraserMode: AnnotationEraserMode.Brush } &&
                _cursorImagePoint is { } cursorPt)
            {
                DrawEraserCursorPreview(drawingContext, _session, cursorPt);
            }

            if (_hoveredAutoRedactedIndex >= 0)
            {
                DrawAutoRedactionHoverOverlay(drawingContext, _session, imageBounds, renderW, renderH);
            }
        }
        finally
        {
            drawingContext.Pop();
        }
    }

    private void ResetRenderMetrics()
    {
        LastRenderedPeekBlockCount = 0;
        LastRenderedSolidMosaicBlockCount = 0;
        LastAutoRedactionHoverPillText = string.Empty;
    }

    private AnnotationColor ResolveMosaicCellColor(int blockSize, PixelRect cellBounds)
    {
        (int BlockSize, PixelRect SampleBounds) key = (blockSize, cellBounds);
        if (_mosaicColorCache.TryGetValue(key, out AnnotationColor cached))
        {
            return cached;
        }

        AnnotationColor sampled = _baseImage is not null
            ? AnnotationGeometryMath.SampleAverageBgra(
                _baseImage.GetPixelBytes(),
                _baseImage.Width,
                _baseImage.Height,
                _baseImage.Stride,
                cellBounds)
            : AnnotationColor.Black;

        _mosaicColorCache[key] = sampled;
        return sampled;
    }

    private Point ToCanvasPoint(double px, double py) => new(px * _displayScaleX, py * _displayScaleY);

    private Rect ToCanvasRect(PixelRect rect) => new(
        rect.Left * _displayScaleX,
        rect.Top * _displayScaleY,
        rect.Width * _displayScaleX,
        rect.Height * _displayScaleY);

    private double UniformDisplayScale => (_displayScaleX + _displayScaleY) * 0.5;

    private static Color ToWpfColor(AnnotationColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static DashStyle CreateFrozenDashStyle(double dash, double gap)
    {
        DashStyle style = new([dash, gap], 0.0);
        style.Freeze();
        return style;
    }
}
