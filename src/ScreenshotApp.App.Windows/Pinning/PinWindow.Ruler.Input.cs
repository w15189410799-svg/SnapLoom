using System.Windows;
using System.Windows.Input;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图内像素测距与取色模式的鼠标拖拽、键盘快捷键及原图坐标采样逻辑（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private bool TryHandleRulerLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!_isRulerMode || _rulerSampleSource is null)
        {
            return false;
        }

        Activate();
        _ = Focus();
        PixelPoint px = ReadRulerImagePixel(e);
        _rulerDragStartPixel = px;
        _isDraggingRuler = true;
        _rulerMeasurement = PinRulerMath.ComputeMeasurement(px, px);
        UpdateRulerCursorSample(px);
        _capturedForRuler = CaptureMouseOverrideForTesting is not null
            ? CaptureMouseOverrideForTesting()
            : CaptureMouse();
        e.Handled = true;
        return true;
    }

    private bool TryHandleRulerMouseMove(MouseEventArgs e)
    {
        if (!_isRulerMode || _rulerSampleSource is null)
        {
            return false;
        }

        PixelPoint px = ReadRulerImagePixel(e);
        if (_isDraggingRuler)
        {
            MouseButtonState leftState = LeftButtonStateResolverForTesting is not null
                ? LeftButtonStateResolverForTesting(e)
                : e.LeftButton;
            if (leftState == MouseButtonState.Pressed)
            {
                _rulerMeasurement = PinRulerMath.ComputeMeasurement(_rulerDragStartPixel, px);
            }
            else
            {
                _isDraggingRuler = false;
                ReleaseRulerMouseCaptureSilently();
            }
        }

        UpdateRulerCursorSample(px);
        return true;
    }

    private bool TryHandleRulerLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_isRulerMode || _rulerSampleSource is null)
        {
            return false;
        }

        if (_isDraggingRuler)
        {
            PixelPoint px = ReadRulerImagePixel(e);
            _rulerMeasurement = PinRulerMath.ComputeMeasurement(_rulerDragStartPixel, px);
            _isDraggingRuler = false;
            ReleaseRulerMouseCaptureSilently();
            UpdateRulerCursorSample(px);
        }

        e.Handled = true;
        return true;
    }

    private bool TryHandleRulerKeyDown(KeyEventArgs e)
    {
        if (!_isRulerMode)
        {
            return false;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        switch (key)
        {
            case Key.Escape:
                if (_isDraggingRuler)
                {
                    _isDraggingRuler = false;
                    ReleaseRulerMouseCaptureSilently();
                    _rulerMeasurement = null;
                    PushRulerStateToCanvas();
                }
                else if (_rulerMeasurement is not null)
                {
                    _rulerMeasurement = null;
                    PushRulerStateToCanvas();
                }
                else
                {
                    ExitRulerMode();
                }

                e.Handled = true;
                return true;

            case Key.M when !ctrl && !alt && !shift:
                ExitRulerMode();
                e.Handled = true;
                return true;

            case Key.LeftShift:
            case Key.RightShift:
                if (!e.IsRepeat)
                {
                    _rulerColorFormat = _rulerColorFormat == ColorFormatMode.Hex
                        ? ColorFormatMode.Rgb
                        : ColorFormatMode.Hex;
                    PushRulerStateToCanvas();
                }

                e.Handled = true;
                return true;

            case Key.C when !ctrl && !alt && !shift:
                _ = CopyCurrentRulerColor();
                e.Handled = true;
                return true;

            default:
                return false;
        }
    }

    private void HandleRulerMouseLeave()
    {
        if (!_isRulerMode || _isDraggingRuler)
        {
            return;
        }

        _rulerCursorPixel = null;
        _rulerCurrentSample = null;
        PushRulerStateToCanvas();
    }

    private void HandleRulerLostMouseCapture()
    {
        _capturedForRuler = false;
        _isDraggingRuler = false;
    }

    private PixelPoint ReadRulerImagePixel(MouseEventArgs e)
    {
        CapturedImage source = _rulerSampleSource ?? _renderedImage;
        Point localPos = LocalMousePositionResolverForTesting is not null
            ? LocalMousePositionResolverForTesting(e)
            : e.GetPosition(RulerOverlayHost);
        (double contentW, double contentH) = RulerOverlayHost.ActualWidth > 0 && RulerOverlayHost.ActualHeight > 0
            ? (RulerOverlayHost.ActualWidth, RulerOverlayHost.ActualHeight)
            : ComputeExpectedContentLogicalSize();
        return PinRulerMath.LogicalToPixelCell(
            localPos.X,
            localPos.Y,
            contentW,
            contentH,
            source.Width,
            source.Height);
    }

    private void UpdateRulerCursorSample(PixelPoint pixel)
    {
        _rulerCursorPixel = pixel;
        _rulerCurrentSample = PinRulerMath.TrySamplePixel(_rulerSampleSource, pixel.X, pixel.Y, out PinPixelSample sample)
            ? sample
            : null;
        PushRulerStateToCanvas();
    }

    private void PushRulerStateToCanvas()
    {
        _rulerCanvas?.UpdateState(_rulerCursorPixel, _rulerCurrentSample, _rulerColorFormat, _rulerMeasurement);
    }

    private void ReleaseRulerMouseCaptureSilently()
    {
        if (!_capturedForRuler)
        {
            return;
        }

        _capturedForRuler = false;
        if (ReleaseMouseCaptureOverrideForTesting is null && !IsMouseCaptured)
        {
            return;
        }

        _suppressLostMouseCapture = true;
        try
        {
            if (ReleaseMouseCaptureOverrideForTesting is not null)
            {
                ReleaseMouseCaptureOverrideForTesting();
            }
            else
            {
                ReleaseMouseCapture();
            }
        }
        finally
        {
            _suppressLostMouseCapture = false;
        }
    }
}
