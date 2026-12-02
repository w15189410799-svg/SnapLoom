using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 双贴图对比窗的物理像素定位、DPI 缩放适配与对齐位图生成辅助（partial class）。
/// </summary>
public sealed partial class PinCompareWindow
{
    private void ComputeInitialPlacement(MonitorInfo monitor, int anchorX, int anchorY, out PixelRect bounds, out double scale)
    {
        PixelRect workArea = PinEdgeDockingMath.GetEffectiveWorkArea(monitor);
        int headerPx = (int)Math.Round(HeaderLogicalHeight * _dpiScaleY, MidpointRounding.AwayFromZero);
        int availHeight = Math.Max(64, workArea.Height - headerPx);
        MonitorInfo reducedMonitor = new(
            monitor.DeviceName,
            monitor.PhysicalBounds,
            new PixelRect(workArea.Left, workArea.Top, workArea.Width, availHeight),
            monitor.DpiX,
            monitor.DpiY,
            monitor.IsPrimary);

        PinPlacementResult fitted = PinWindowMath.ComputeFittedPinBounds(
            CanvasWidth,
            CanvasHeight,
            anchorX,
            anchorY,
            reducedMonitor,
            BorderPhysicalPixels);

        scale = fitted.Scale;
        bounds = ComputeWindowPhysicalBoundsForScale(scale, anchorX, anchorY, workArea);
    }

    private (int Width, int Height) ComputeWindowPhysicalSizeForScale(double scale, int? maxWorkAreaWidth)
    {
        int contentW = Math.Max(PinWindowMath.MinContentPixels, (int)Math.Round(CanvasWidth * scale, MidpointRounding.AwayFromZero));
        int contentH = Math.Max(PinWindowMath.MinContentPixels, (int)Math.Round(CanvasHeight * scale, MidpointRounding.AwayFromZero));
        int minWinW = (int)Math.Round(MinWindowLogicalWidth * _dpiScaleX, MidpointRounding.AwayFromZero);
        if (maxWorkAreaWidth is { } maxW && maxW > 0)
        {
            minWinW = Math.Min(minWinW, maxW);
        }

        int headerPx = (int)Math.Round(HeaderLogicalHeight * _dpiScaleY, MidpointRounding.AwayFromZero);
        int winW = Math.Max(minWinW, contentW + (BorderPhysicalPixels * 2));
        int winH = headerPx + contentH + (BorderPhysicalPixels * 2);
        return (winW, winH);
    }

    private PixelRect ComputeWindowPhysicalBoundsForScale(double scale, int centerX, int centerY, PixelRect? clampWorkArea)
    {
        int? maxWorkWidth = clampWorkArea is { IsEmpty: false } w ? w.Width : null;
        (int winW, int winH) = ComputeWindowPhysicalSizeForScale(scale, maxWorkWidth);
        int left = centerX - (winW / 2);
        int top = centerY - (winH / 2);

        if (clampWorkArea is { IsEmpty: false } work)
        {
            left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - winW));
            top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - winH));
        }

        return new PixelRect(left, top, winW, winH);
    }

    private void RecomputePhysicalBoundsForCurrentDpi(bool preserveOrigin, int? originXOverride = null, int? originYOverride = null)
    {
        MonitorInfo? monitor = _callbacks?.ResolveMonitorForBounds?.Invoke(_currentPhysicalBounds);
        PixelRect? workArea = monitor is not null ? PinEdgeDockingMath.GetEffectiveWorkArea(monitor) : null;
        int? maxWorkWidth = workArea is { IsEmpty: false } w ? w.Width : null;

        if (preserveOrigin)
        {
            (int winW, int winH) = ComputeWindowPhysicalSizeForScale(_currentScale, maxWorkWidth);
            int originX = originXOverride ?? _currentPhysicalBounds.X;
            int originY = originYOverride ?? _currentPhysicalBounds.Y;
            _currentPhysicalBounds = new PixelRect(originX, originY, winW, winH);
            return;
        }

        int cx = _currentPhysicalBounds.Left + (_currentPhysicalBounds.Width / 2);
        int cy = _currentPhysicalBounds.Top + (_currentPhysicalBounds.Height / 2);
        _currentPhysicalBounds = ComputeWindowPhysicalBoundsForScale(_currentScale, cx, cy, workArea);
    }

    private void ApplyTargetScale(double targetScale)
    {
        if (_hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actual))
        {
            _currentPhysicalBounds = actual;
        }

        double clamped = Math.Clamp(targetScale, _minScale, PinWindowMath.MaxScale);
        if (Math.Abs(clamped - 1.0) < 0.001)
        {
            clamped = 1.0;
        }

        int cx = _currentPhysicalBounds.Left + (_currentPhysicalBounds.Width / 2);
        int cy = _currentPhysicalBounds.Top + (_currentPhysicalBounds.Height / 2);
        _currentScale = clamped;
        _currentPhysicalBounds = ComputeWindowPhysicalBoundsForScale(_currentScale, cx, cy, clampWorkArea: null);

        ApplySizingAndViewportForCurrentDpi();
        if (_hwnd != nint.Zero)
        {
            _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, _currentPhysicalBounds, activate: false);
        }

        int pct = (int)Math.Round(_currentScale * 100.0, MidpointRounding.AwayFromZero);
        ShowStatusBadge(string.Format(CultureInfo.InvariantCulture, "{0}%", pct));
    }

    private void ApplySizingAndViewportForCurrentDpi()
    {
        Width = DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Width, _dpiScaleX);
        Height = DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Height, _dpiScaleY);

        double borderX = BorderPhysicalPixels / _dpiScaleX;
        double borderY = BorderPhysicalPixels / _dpiScaleY;
        FrameBorder.BorderThickness = new Thickness(borderX, borderY, borderX, borderY);

        int contentPhysicalW = Math.Max(PinWindowMath.MinContentPixels, (int)Math.Round(CanvasWidth * _currentScale, MidpointRounding.AwayFromZero));
        int contentPhysicalH = Math.Max(PinWindowMath.MinContentPixels, (int)Math.Round(CanvasHeight * _currentScale, MidpointRounding.AwayFromZero));
        CanvasViewport.Width = DpiScaleMath.ToLogicalLength(contentPhysicalW, _dpiScaleX);
        CanvasViewport.Height = DpiScaleMath.ToLogicalLength(contentPhysicalH, _dpiScaleY);

        BitmapScalingMode scalingMode = Math.Abs(_currentScale - 1.0) < 0.001
            ? BitmapScalingMode.NearestNeighbor
            : BitmapScalingMode.HighQuality;
        RenderOptions.SetBitmapScalingMode(ImageALayer, scalingMode);
        RenderOptions.SetBitmapScalingMode(ImageBLayer, scalingMode);
        RenderOptions.SetBitmapScalingMode(DiffImageLayer, scalingMode);

        UpdateCurtainVisualGeometry();
    }

    private HwndSource? _trackSizeHwndSource;

    private void EnsureHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_toolWindowStyleApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyOverlayToolWindowStyle(_hwnd);
            _toolWindowStyleApplied = true;
        }

        if (_trackSizeHwndSource is null && _hwnd != nint.Zero)
        {
            _trackSizeHwndSource = HwndSource.FromHwnd(_hwnd);
            _trackSizeHwndSource?.AddHook(OnCompareWindowWndProc);
        }
    }

    private void DetachTrackSizeHook()
    {
        if (_trackSizeHwndSource is not null)
        {
            _trackSizeHwndSource.RemoveHook(OnCompareWindowWndProc);
            _trackSizeHwndSource = null;
        }
    }

    private static nint OnCompareWindowWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (Win32WindowHelper.TryHandleUnboundedTrackSizeMessage(msg, lParam))
        {
            handled = true;
            return nint.Zero;
        }

        return nint.Zero;
    }

    private bool SyncDpiFromVisual()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
        {
            bool changed = Math.Abs(dpi.DpiScaleX - _dpiScaleX) > 0.001 ||
                           Math.Abs(dpi.DpiScaleY - _dpiScaleY) > 0.001;
            _dpiScaleX = dpi.DpiScaleX;
            _dpiScaleY = dpi.DpiScaleY;
            return changed;
        }

        return false;
    }

    private void UpdateCurtainVisualGeometry()
    {
        double w = CanvasViewport.Width > 0 ? CanvasViewport.Width : CanvasViewport.ActualWidth;
        double h = CanvasViewport.Height > 0 ? CanvasViewport.Height : CanvasViewport.ActualHeight;
        if (!double.IsFinite(w) || w <= 0 || !double.IsFinite(h) || h <= 0)
        {
            return;
        }

        if (_curtainOrientation == PinCurtainOrientation.Vertical)
        {
            double x = Math.Clamp(w * _splitRatio, 0.0, w);
            _curtainClipB.Rect = new Rect(x, 0.0, Math.Max(0.0, w - x), h);
            CurtainShadowLine.X1 = CurtainAccentLine.X1 = x;
            CurtainShadowLine.X2 = CurtainAccentLine.X2 = x;
            CurtainShadowLine.Y1 = CurtainAccentLine.Y1 = 0.0;
            CurtainShadowLine.Y2 = CurtainAccentLine.Y2 = h;
            Canvas.SetLeft(CurtainHandleKnob, Math.Clamp(x - 11.0, 0.0, Math.Max(0.0, w - 22.0)));
            Canvas.SetTop(CurtainHandleKnob, Math.Max(0.0, (h * 0.5) - 11.0));
            CurtainHandleGlyph.Text = "↔";
            Canvas.SetLeft(BadgeB, Math.Max(8.0, w - 28.0));
            Canvas.SetTop(BadgeB, 8.0);
        }
        else
        {
            double y = Math.Clamp(h * _splitRatio, 0.0, h);
            _curtainClipB.Rect = new Rect(0.0, y, w, Math.Max(0.0, h - y));
            CurtainShadowLine.X1 = CurtainAccentLine.X1 = 0.0;
            CurtainShadowLine.X2 = CurtainAccentLine.X2 = w;
            CurtainShadowLine.Y1 = CurtainAccentLine.Y1 = y;
            CurtainShadowLine.Y2 = CurtainAccentLine.Y2 = y;
            Canvas.SetLeft(CurtainHandleKnob, Math.Max(0.0, (w * 0.5) - 11.0));
            Canvas.SetTop(CurtainHandleKnob, Math.Clamp(y - 11.0, 0.0, Math.Max(0.0, h - 22.0)));
            CurtainHandleGlyph.Text = "↕";
            Canvas.SetLeft(BadgeB, 8.0);
            Canvas.SetTop(BadgeB, Math.Max(8.0, h - 26.0));
        }
    }

    private static unsafe WriteableBitmap CreateAlignedBitmap(CapturedImage source, int targetW, int targetH, double dpiX, double dpiY)
    {
        WriteableBitmap bitmap = new(targetW, targetH, dpiX, dpiY, PixelFormats.Bgra32, null);
        bitmap.Lock();
        try
        {
            ReadOnlySpan<byte> src = source.GetPixelBytes();
            int srcStride = source.Stride;
            int dstStride = bitmap.BackBufferStride;
            byte* dstBase = (byte*)bitmap.BackBuffer;

            fixed (byte* srcBase = src)
            {
                int copyW = Math.Min(source.Width, targetW);
                int copyH = Math.Min(source.Height, targetH);
                int copyRowBytes = copyW * 4;

                for (int y = 0; y < targetH; y++)
                {
                    byte* dstRow = dstBase + ((long)y * dstStride);
                    if (y < copyH)
                    {
                        Buffer.MemoryCopy(srcBase + ((long)y * srcStride), dstRow, dstStride, copyRowBytes);
                        FillBackdropSpan(dstRow, copyW, targetW);
                    }
                    else
                    {
                        FillBackdropSpan(dstRow, 0, targetW);
                    }
                }
            }

            bitmap.AddDirtyRect(new Int32Rect(0, 0, targetW, targetH));
        }
        finally
        {
            bitmap.Unlock();
        }

        return bitmap;
    }

    private static unsafe void FillBackdropSpan(byte* dstRow, int startX, int endX)
    {
        for (int x = startX; x < endX; x++)
        {
            byte* p = dstRow + (x * 4);
            p[0] = BackdropB;
            p[1] = BackdropG;
            p[2] = BackdropR;
            p[3] = 255;
        }
    }
}
