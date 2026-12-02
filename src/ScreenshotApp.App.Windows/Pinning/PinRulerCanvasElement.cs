using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图内按需懒创建的像素测距与实时取色覆盖层（IsHitTestVisible=False）：
/// - 绘制贯穿画布的极细十字准星与高倍率像素格高亮框；
/// - 绘制左键拖拽测距包围盒、斜线、直角辅助线与起止端点；
/// - 跟随光标绘制自动边缘避让的紧凑深色取色与测距浮标；
/// - 退出测距模式即从视觉树卸载释放，非测距态零常驻 UI 开销。
/// </summary>
public sealed class PinRulerCanvasElement : FrameworkElement
{
    private static readonly SolidColorBrush MeasureFillBrush = CreateFrozenBrush(Color.FromArgb(36, 6, 182, 212));
    private static readonly SolidColorBrush EndpointFillBrush = CreateFrozenBrush(Colors.White);
    private static readonly SolidColorBrush BadgeBgBrush = CreateFrozenBrush(Color.FromArgb(232, 15, 20, 28));
    private static readonly SolidColorBrush PrimaryTextBrush = CreateFrozenBrush(Color.FromRgb(241, 245, 249));
    private static readonly SolidColorBrush MeasureTextBrush = CreateFrozenBrush(Color.FromRgb(103, 232, 249));
    private static readonly SolidColorBrush HintTextBrush = CreateFrozenBrush(Color.FromRgb(148, 163, 184));

    private static readonly Pen CrosshairShadowPen = CreateFrozenPen(Color.FromArgb(140, 10, 14, 20), 2.2);
    private static readonly Pen CrosshairLinePen = CreateFrozenPen(Color.FromArgb(205, 6, 182, 212), 1.0);
    private static readonly Pen PixelCellPen = CreateFrozenPen(Color.FromArgb(235, 255, 255, 255), 1.0);
    private static readonly Pen MeasureBoxPen = CreateFrozenPen(Color.FromRgb(34, 211, 238), 1.2, 4.0, 3.0);
    private static readonly Pen MeasureAuxPen = CreateFrozenPen(Color.FromArgb(180, 148, 163, 184), 1.0, 2.5, 2.5);
    private static readonly Pen MeasureShadowPen = CreateFrozenPen(Color.FromArgb(140, 10, 14, 20), 3.0);
    private static readonly Pen MeasureMainPen = CreateFrozenPen(Color.FromRgb(34, 211, 238), 1.6);
    private static readonly Pen EndpointPen = CreateFrozenPen(Color.FromRgb(34, 211, 238), 1.4);
    private static readonly Pen BadgeBorderPen = CreateFrozenPen(Color.FromArgb(185, 34, 211, 238), 1.0);
    private static readonly Pen SwatchBorderPen = CreateFrozenPen(Color.FromArgb(190, 255, 255, 255), 1.0);
    private static readonly Typeface MonoTypeface = new(new FontFamily("Consolas, Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface HintTypeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private double _canvasWidth = 1.0;
    private double _canvasHeight = 1.0;
    private int _imageWidth = 1;
    private int _imageHeight = 1;
    private double _displayScaleX = 1.0;
    private double _displayScaleY = 1.0;
    private double _dpiScaleX = 1.0;

    private PixelPoint? _cursorPixel;
    private PinPixelSample? _sample;
    private ColorFormatMode _colorFormat = ColorFormatMode.Hex;
    private PinRulerMeasurement? _measurement;

    public PinRulerCanvasElement()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    internal PixelPoint? LastCursorPixel => _cursorPixel;

    internal PinPixelSample? LastSample => _sample;

    internal ColorFormatMode ColorFormat => _colorFormat;

    internal PinRulerMeasurement? LastMeasurement => _measurement;

    internal string LastColorLineText { get; private set; } = string.Empty;

    internal string LastMeasurementLineText { get; private set; } = string.Empty;

    public void UpdateGeometry(double contentLogicalWidth, double contentLogicalHeight, int imageWidth, int imageHeight, double dpiScaleX)
    {
        _canvasWidth = Math.Max(1.0, contentLogicalWidth);
        _canvasHeight = Math.Max(1.0, contentLogicalHeight);
        _imageWidth = Math.Max(1, imageWidth);
        _imageHeight = Math.Max(1, imageHeight);
        _dpiScaleX = double.IsFinite(dpiScaleX) && dpiScaleX > 0d ? dpiScaleX : 1.0;
        (_displayScaleX, _displayScaleY) = PinAnnotationMath.ComputeDisplayScale(_canvasWidth, _canvasHeight, _imageWidth, _imageHeight);
        InvalidateVisual();
    }

    public void UpdateState(PixelPoint? cursorPixel, PinPixelSample? sample, ColorFormatMode colorFormat, PinRulerMeasurement? measurement)
    {
        _cursorPixel = cursorPixel;
        _sample = sample;
        _colorFormat = colorFormat;
        _measurement = measurement;
        LastColorLineText = sample is { } s
            ? string.Format(CultureInfo.InvariantCulture, "({0}, {1})  {2}", s.PixelX, s.PixelY, PinRulerMath.FormatColorValue(s, colorFormat))
            : string.Empty;
        LastMeasurementLineText = measurement is { } m ? PinRulerMath.FormatMeasurementBadge(m) : string.Empty;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double w = ActualWidth > 0 ? ActualWidth : _canvasWidth;
        double h = ActualHeight > 0 ? ActualHeight : _canvasHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        if (_measurement is { } m)
        {
            DrawMeasurement(drawingContext, m);
        }

        if (_cursorPixel is { } cp)
        {
            double cx = (cp.X + 0.5) * _displayScaleX;
            double cy = (cp.Y + 0.5) * _displayScaleY;
            DrawCrosshair(drawingContext, cx, cy, cp, w, h);

            if (_sample is { } sample)
            {
                DrawCursorBadge(drawingContext, cx, cy, sample, w, h);
            }
        }
        else if (_measurement is { } frozenMeasure)
        {
            double fx = (frozenMeasure.End.X + 0.5) * _displayScaleX;
            double fy = (frozenMeasure.End.Y + 0.5) * _displayScaleY;
            DrawMeasurementOnlyBadge(drawingContext, fx, fy, frozenMeasure, w, h);
        }
    }

    private void DrawCrosshair(DrawingContext dc, double cx, double cy, PixelPoint pixel, double width, double height)
    {
        dc.DrawLine(CrosshairShadowPen, new Point(0, cy), new Point(width, cy));
        dc.DrawLine(CrosshairShadowPen, new Point(cx, 0), new Point(cx, height));
        dc.DrawLine(CrosshairLinePen, new Point(0, cy), new Point(width, cy));
        dc.DrawLine(CrosshairLinePen, new Point(cx, 0), new Point(cx, height));

        if (_displayScaleX >= 3.0 && _displayScaleY >= 3.0)
        {
            dc.DrawRectangle(null, PixelCellPen, new Rect(pixel.X * _displayScaleX, pixel.Y * _displayScaleY, _displayScaleX, _displayScaleY));
        }
    }

    private void DrawMeasurement(DrawingContext dc, PinRulerMeasurement m)
    {
        int minX = Math.Min(m.Start.X, m.End.X);
        int minY = Math.Min(m.Start.Y, m.End.Y);
        Rect spanRect = new(minX * _displayScaleX, minY * _displayScaleY, Math.Max(1.0, m.SpanWidth * _displayScaleX), Math.Max(1.0, m.SpanHeight * _displayScaleY));
        dc.DrawRectangle(MeasureFillBrush, MeasureBoxPen, spanRect);

        Point startPt = new((m.Start.X + 0.5) * _displayScaleX, (m.Start.Y + 0.5) * _displayScaleY);
        Point endPt = new((m.End.X + 0.5) * _displayScaleX, (m.End.Y + 0.5) * _displayScaleY);
        if (m.DeltaX > 0 && m.DeltaY > 0)
        {
            Point cornerPt = new(endPt.X, startPt.Y);
            dc.DrawLine(MeasureAuxPen, startPt, cornerPt);
            dc.DrawLine(MeasureAuxPen, cornerPt, endPt);
        }

        dc.DrawLine(MeasureShadowPen, startPt, endPt);
        dc.DrawLine(MeasureMainPen, startPt, endPt);
        dc.DrawEllipse(EndpointFillBrush, EndpointPen, startPt, 3.2, 3.2);
        dc.DrawEllipse(EndpointFillBrush, EndpointPen, endPt, 3.2, 3.2);
    }

    private void DrawCursorBadge(DrawingContext dc, double cx, double cy, PinPixelSample sample, double width, double height)
    {
        double ppd = _dpiScaleX;
        FormattedText colorText = CreateFormattedText(LastColorLineText, MonoTypeface, 11.5, PrimaryTextBrush, ppd);
        FormattedText? measureText = !string.IsNullOrEmpty(LastMeasurementLineText)
            ? CreateFormattedText(LastMeasurementLineText, MonoTypeface, 11.0, MeasureTextBrush, ppd)
            : null;
        FormattedText hintText = CreateFormattedText("C 复制色值 · Shift 切换 · Esc 退出", HintTypeface, 10.0, HintTextBrush, ppd);

        const double padX = 8.0;
        const double padY = 6.0;
        const double swatchSize = 12.0;
        const double swatchGap = 6.0;
        const double lineGap = 3.0;

        double row1W = swatchSize + swatchGap + colorText.Width;
        double contentW = Math.Max(row1W, hintText.Width);
        if (measureText is not null)
        {
            contentW = Math.Max(contentW, measureText.Width);
        }

        double contentH = Math.Max(swatchSize, colorText.Height) + lineGap + hintText.Height;
        if (measureText is not null)
        {
            contentH += lineGap + measureText.Height;
        }

        double badgeW = contentW + (padX * 2.0);
        double badgeH = contentH + (padY * 2.0);
        Point origin = ComputeAvoidanceOrigin(cx, cy, badgeW, badgeH, width, height);

        dc.DrawRoundedRectangle(BadgeBgBrush, BadgeBorderPen, new Rect(origin.X, origin.Y, badgeW, badgeH), 5.0, 5.0);

        double cursorY = origin.Y + padY;
        double swatchY = cursorY + Math.Max(0.0, (colorText.Height - swatchSize) * 0.5);
        SolidColorBrush swatchFill = CreateFrozenBrush(Color.FromRgb(sample.R, sample.G, sample.B));
        dc.DrawRoundedRectangle(swatchFill, SwatchBorderPen, new Rect(origin.X + padX, swatchY, swatchSize, swatchSize), 2.0, 2.0);
        dc.DrawText(colorText, new Point(origin.X + padX + swatchSize + swatchGap, cursorY));
        cursorY += Math.Max(swatchSize, colorText.Height) + lineGap;

        if (measureText is not null)
        {
            dc.DrawText(measureText, new Point(origin.X + padX, cursorY));
            cursorY += measureText.Height + lineGap;
        }

        dc.DrawText(hintText, new Point(origin.X + padX, cursorY));
    }

    private void DrawMeasurementOnlyBadge(DrawingContext dc, double fx, double fy, PinRulerMeasurement measurement, double width, double height)
    {
        FormattedText measureText = CreateFormattedText(PinRulerMath.FormatMeasurementBadge(measurement), MonoTypeface, 11.0, MeasureTextBrush, _dpiScaleX);
        double badgeW = measureText.Width + 16.0;
        double badgeH = measureText.Height + 10.0;
        Point origin = ComputeAvoidanceOrigin(fx, fy, badgeW, badgeH, width, height);
        dc.DrawRoundedRectangle(BadgeBgBrush, BadgeBorderPen, new Rect(origin.X, origin.Y, badgeW, badgeH), 5.0, 5.0);
        dc.DrawText(measureText, new Point(origin.X + 8.0, origin.Y + 5.0));
    }

    private static Point ComputeAvoidanceOrigin(double anchorX, double anchorY, double badgeW, double badgeH, double canvasW, double canvasH)
    {
        double x = anchorX + 14.0;
        if (x + badgeW > canvasW - 4.0)
        {
            x = anchorX - 14.0 - badgeW;
        }

        double y = anchorY + 14.0;
        if (y + badgeH > canvasH - 4.0)
        {
            y = anchorY - 14.0 - badgeH;
        }

        return new Point(
            Math.Clamp(x, 4.0, Math.Max(4.0, canvasW - badgeW - 4.0)),
            Math.Clamp(y, 4.0, Math.Max(4.0, canvasH - badgeH - 4.0)));
    }

    private static FormattedText CreateFormattedText(string text, Typeface typeface, double fontSize, Brush brush, double pixelsPerDip) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, brush, pixelsPerDip);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Color color, double thickness, double dash = 0.0, double gap = 0.0)
    {
        Pen pen = new(CreateFrozenBrush(color), thickness);
        if (dash > 0.0 && gap > 0.0)
        {
            DashStyle style = new([dash, gap], 0.0);
            style.Freeze();
            pen.DashStyle = style;
        }

        pen.Freeze();
        return pen;
    }
}
