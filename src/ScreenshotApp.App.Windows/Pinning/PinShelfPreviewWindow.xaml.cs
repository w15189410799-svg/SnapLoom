using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴边收纳抽屉侧边清晰大图预览窗（AllowsTransparency="False"，按需懒创建、关闭即销毁释放）：
/// 始终通过 PinWindow.GetCompositeImageForOutput 实时合成高清晰图像，严禁泄露未脱敏底图。
/// </summary>
public sealed partial class PinShelfPreviewWindow : Window
{
    private readonly Action<PinWindow> _requestUndockPin;
    private readonly Action<bool> _requestClosePreview;
    private readonly Action<PinShelfPreviewWindow> _notifyExternalClosing;
    private readonly Action _notifyDeactivated;

    private nint _hwnd;
    private bool _windowChromeApplied;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;
    private PixelRect _currentPhysicalBounds;
    private PinWindow? _currentPin;
    private CapturedImage? _renderedPreviewImage;
    private bool _allowClose;
    private bool _isClosing;
    private bool _isClosed;

    internal PinShelfPreviewWindow(
        Action<PinWindow> requestUndockPin,
        Action<bool> requestClosePreview,
        Action<PinShelfPreviewWindow> notifyExternalClosing,
        Action notifyDeactivated)
    {
        ArgumentNullException.ThrowIfNull(requestUndockPin);
        ArgumentNullException.ThrowIfNull(requestClosePreview);
        ArgumentNullException.ThrowIfNull(notifyExternalClosing);
        ArgumentNullException.ThrowIfNull(notifyDeactivated);

        _requestUndockPin = requestUndockPin;
        _requestClosePreview = requestClosePreview;
        _notifyExternalClosing = notifyExternalClosing;
        _notifyDeactivated = notifyDeactivated;

        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnPreviewDeactivated;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    internal nint Handle => _hwnd;

    internal bool IsClosed => _isClosed;

    internal PinWindow? CurrentPin => _currentPin;

    internal PixelRect CurrentPhysicalBounds => _currentPhysicalBounds;

    internal CapturedImage? RenderedPreviewImageForTesting => _renderedPreviewImage;

    internal Button UndockButtonControl => PreviewUndockButton;

    internal Button CloseButtonControl => PreviewCloseButton;

    internal Button CloseActionButtonControl => PreviewCloseActionButton;

    internal string MarkerTextForTesting => PreviewMarkerText.Text;

    internal string ResolutionTextForTesting => PreviewResolutionText.Text;

    internal void ShowPin(
        PinWindow pin,
        PixelRect previewPhysicalBounds,
        double dpiScaleX,
        double dpiScaleY,
        bool activate = true)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (_isClosed || _isClosing || previewPhysicalBounds.IsEmpty)
        {
            return;
        }

        _currentPin = pin;
        _dpiScaleX = dpiScaleX > 0d ? dpiScaleX : 1.0;
        _dpiScaleY = dpiScaleY > 0d ? dpiScaleY : 1.0;
        _currentPhysicalBounds = previewPhysicalBounds;

        UpdateHeaderVisuals(pin);
        RenderCompositePreviewImage(pin, previewPhysicalBounds);
        PresentAtCurrentBounds(activate);
    }

    internal void CloseForDisposal()
    {
        _allowClose = true;
        if (_isClosing || _isClosed)
        {
            return;
        }

        ReleaseImageResources();
        if (IsLoaded || _hwnd != nint.Zero)
        {
            Close();
        }
        else
        {
            _isClosed = true;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (newDpi.DpiScaleX > 0d && newDpi.DpiScaleY > 0d)
        {
            _dpiScaleX = newDpi.DpiScaleX;
            _dpiScaleY = newDpi.DpiScaleY;
            ApplyLogicalSizingForCurrentDpi();
            if (IsVisible && _hwnd != nint.Zero)
            {
                _ = Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(_hwnd, _currentPhysicalBounds);
            }
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _isClosing = true;
        if (!_allowClose)
        {
            _allowClose = true;
            _notifyExternalClosing(this);
        }

        ReleaseImageResources();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _isClosing = false;
        ReleaseImageResources();
        SourceInitialized -= OnSourceInitialized;
        Deactivated -= OnPreviewDeactivated;
        PreviewKeyDown -= OnPreviewKeyDown;
        _hwnd = nint.Zero;
        base.OnClosed(e);
    }

    private void UpdateHeaderVisuals(PinWindow pin)
    {
        PinMarker marker = pin.Marker;
        bool hasColor = marker.Color != PinMarkerColor.None;
        string compactLabel = marker.FormatCompactLabel();

        if (hasColor)
        {
            PreviewMarkerDot.Fill = PinMarkerVisuals.GetAccentBrush(marker.Color);
            PreviewMarkerDot.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewMarkerDot.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrEmpty(compactLabel))
        {
            PreviewMarkerText.Text = compactLabel;
            PreviewMarkerText.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewMarkerText.Text = string.Empty;
            PreviewMarkerText.Visibility = Visibility.Collapsed;
        }

        PreviewResolutionText.Text = string.Format(
            CultureInfo.InvariantCulture,
            "{0} × {1}",
            pin.SourceWidth,
            pin.SourceHeight);

        PreviewStatusBadgesPanel.Children.Clear();
        PinEdgeShelfWindow.AppendStatusMicroBadges(PreviewStatusBadgesPanel, pin);
    }

    private void RenderCompositePreviewImage(PinWindow pin, PixelRect physicalBounds)
    {
        CapturedImage composite = pin.GetCompositeImageForOutput(commitPendingIfEditing: true);

        int headerPx = Math.Max(1, (int)Math.Round(PinEdgeShelfMath.DefaultPreviewHeaderHeightLogicalPixels * _dpiScaleY, MidpointRounding.AwayFromZero));
        int footerPx = Math.Max(1, (int)Math.Round(PinEdgeShelfMath.DefaultPreviewFooterHeightLogicalPixels * _dpiScaleY, MidpointRounding.AwayFromZero));
        int padX = Math.Max(1, (int)Math.Round(PinEdgeShelfMath.DefaultPreviewCanvasPaddingLogicalPixels * _dpiScaleX, MidpointRounding.AwayFromZero));
        int padY = Math.Max(1, (int)Math.Round(PinEdgeShelfMath.DefaultPreviewCanvasPaddingLogicalPixels * _dpiScaleY, MidpointRounding.AwayFromZero));

        int maxCanvasPxW = Math.Max(64, physicalBounds.Width - (padX * 2) - 4);
        int maxCanvasPxH = Math.Max(64, physicalBounds.Height - headerPx - footerPx - (padY * 2) - 4);

        CapturedImage displayImage = composite.Width <= maxCanvasPxW && composite.Height <= maxCanvasPxH
            ? composite
            : PinImageTransformer.CreateThumbnail(composite, maxCanvasPxW, maxCanvasPxH);

        _renderedPreviewImage = displayImage;
        PreviewImage.Source = PinEdgeShelfWindow.CreateBitmapFromCapturedImage(
            displayImage,
            _dpiScaleX * 96.0,
            _dpiScaleY * 96.0);
    }

    private void PresentAtCurrentBounds(bool activate)
    {
        EnsureHandle();

        if (!IsVisible)
        {
            ShowActivated = activate;
            _ = Win32WindowHelper.PositionWindowHidden(_hwnd, _currentPhysicalBounds);
            SyncDpiFromVisual();
            ApplyLogicalSizingForCurrentDpi();
            Show();
        }

        SyncDpiFromVisual();
        ApplyLogicalSizingForCurrentDpi();
        _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, _currentPhysicalBounds, activate);

        if (activate)
        {
            _ = Activate();
            _ = Focus();
        }
    }

    private void EnsureHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_windowChromeApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyOverlayToolWindowStyle(_hwnd);
            _ = Win32WindowHelper.TryApplyImmersiveDarkMode(_hwnd, enabled: true);
            _ = Win32WindowHelper.TryApplyRoundedCorners(_hwnd, smallRadius: false);
            _windowChromeApplied = true;
        }
    }

    private void SyncDpiFromVisual()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (dpi.DpiScaleX > 0d && dpi.DpiScaleY > 0d)
        {
            _dpiScaleX = dpi.DpiScaleX;
            _dpiScaleY = dpi.DpiScaleY;
        }
    }

    private void ApplyLogicalSizingForCurrentDpi()
    {
        Width = DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Width, _dpiScaleX);
        Height = DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Height, _dpiScaleY);

        double borderX = 1.0 / _dpiScaleX;
        double borderY = 1.0 / _dpiScaleY;
        PreviewOuterBorder.BorderThickness = new Thickness(borderX, borderY, borderX, borderY);
    }

    private void ReleaseImageResources()
    {
        PreviewImage.Source = null;
        _renderedPreviewImage = null;
        _currentPin = null;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureHandle();
    }

    private void OnPreviewDeactivated(object? sender, EventArgs e)
    {
        if (!_isClosed && !_isClosing)
        {
            _notifyDeactivated();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _requestClosePreview(true);
        }
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _requestClosePreview(true);
    }

    private void OnUndockButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_currentPin is { } pin)
        {
            _requestUndockPin(pin);
        }
    }
}
