using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图内像素测距标尺与实时取色模式生命周期、鼠标拖拽测量与键盘快捷键（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    internal static readonly Color RulerModeBorderColor = Color.FromRgb(0x06, 0xB6, 0xD4);
    private static readonly SolidColorBrush RulerModeBorderBrush = CreateFrozenBrush(RulerModeBorderColor);

    private bool _isRulerMode;
    private PinRulerCanvasElement? _rulerCanvas;
    private CapturedImage? _rulerSampleSource;
    private ColorFormatMode _rulerColorFormat = ColorFormatMode.Hex;
    private PixelPoint? _rulerCursorPixel;
    private PinPixelSample? _rulerCurrentSample;
    private bool _isDraggingRuler;
    private bool _capturedForRuler;
    private PixelPoint _rulerDragStartPixel;
    private PinRulerMeasurement? _rulerMeasurement;

    public bool IsRulerMode => _isRulerMode;

    public ColorFormatMode RulerColorFormat => _rulerColorFormat;

    public PinPixelSample? CurrentRulerSample => _rulerCurrentSample;

    public PinRulerMeasurement? CurrentRulerMeasurement => _rulerMeasurement;

    internal PinRulerCanvasElement? RulerCanvasControl => _rulerCanvas;

    internal MenuItem RulerMenuItemControl => RulerMenuItem;

    public bool EnterRulerMode()
    {
        if (_isClosed || _isBatchHidden)
        {
            return false;
        }

        if (_isRulerMode)
        {
            return true;
        }

        CloseMarkerEditor(commit: true);
        DismissComparePrompt();

        if (_isAnnotationEditMode)
        {
            ExitAnnotationEditMode(commitPending: true);
        }

        if (IsDocked)
        {
            _callbacks?.RequestUndock?.Invoke(this, null);
            if (IsDocked)
            {
                return false;
            }
        }

        if (_isThumbnailCollapsed)
        {
            ExpandFromThumbnail();
        }

        if (_isClickThrough)
        {
            SetClickThrough(false, showBadge: false);
        }

        CancelPendingLeftDrag();

        _rulerSampleSource = GetCompositeImageForOutput();
        _rulerCursorPixel = null;
        _rulerCurrentSample = null;
        _rulerMeasurement = null;
        _isDraggingRuler = false;

        PinRulerCanvasElement canvas = new()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        (double contentW, double contentH) = ComputeExpectedContentLogicalSize();
        canvas.UpdateGeometry(contentW, contentH, _rulerSampleSource.Width, _rulerSampleSource.Height, _dpiScaleX);
        _rulerCanvas = canvas;

        RulerOverlayHost.Children.Clear();
        RulerOverlayHost.Children.Add(canvas);
        RulerOverlayHost.Visibility = Visibility.Visible;
        _isRulerMode = true;

        Cursor = Cursors.Cross;
        UpdateHoverControlsVisibility(isPointerInside: false);
        UpdateBorderVisual();
        UpdateMarkerBadgeVisual();
        if (IsVisible)
        {
            Activate();
            _ = Focus();
        }

        return true;
    }

    public void ExitRulerMode()
    {
        if (!_isRulerMode)
        {
            return;
        }

        ReleaseRulerMouseCaptureSilently();
        _isRulerMode = false;
        _isDraggingRuler = false;
        _rulerMeasurement = null;
        _rulerCursorPixel = null;
        _rulerCurrentSample = null;
        _rulerSampleSource = null;
        _rulerCanvas = null;

        RulerOverlayHost.Children.Clear();
        RulerOverlayHost.Visibility = Visibility.Collapsed;

        if (!_isClosed)
        {
            Cursor = IsDocked ? Cursors.Hand : Cursors.SizeAll;
            UpdateBorderVisual();
            UpdateMarkerBadgeVisual();
            UpdateHoverControlsVisibility(IsMouseOver);
        }
    }

    public void ToggleRulerMode()
    {
        if (_isRulerMode)
        {
            ExitRulerMode();
        }
        else
        {
            _ = EnterRulerMode();
        }
    }

    public bool CopyCurrentRulerColor()
    {
        if (!_isRulerMode || _rulerCurrentSample is not { } sample || _callbacks?.CopyText is null)
        {
            return false;
        }

        string colorText = PinRulerMath.FormatColorValue(sample, _rulerColorFormat);
        bool copied = false;
        ExecuteCallbackSafely(() => copied = _callbacks.CopyText(colorText));
        if (copied)
        {
            ShowStatusBadge($"已复制 {colorText}");
        }

        return copied;
    }

    private void SyncRulerVisualsAfterGeometryChange()
    {
        if (!_isRulerMode || _rulerCanvas is null || _rulerSampleSource is null)
        {
            return;
        }

        (double contentW, double contentH) = ComputeExpectedContentLogicalSize();
        _rulerCanvas.UpdateGeometry(contentW, contentH, _rulerSampleSource.Width, _rulerSampleSource.Height, _dpiScaleX);
        PushRulerStateToCanvas();
    }

    private void SyncRulerMenuState()
    {
        RulerMenuItem.Header = _isRulerMode ? "退出测距" : "像素测距 / 取色";
    }

    private void OnRulerMenuItemClick(object sender, RoutedEventArgs e)
    {
        ToggleRulerMode();
    }
}
