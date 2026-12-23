using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图窗双击缩略图折叠/展开、顺时针旋转 90° / 水平翻转变换及单张一键入队（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private bool _isThumbnailCollapsed;
    private PixelRect _preCollapseBounds;
    private double _preCollapseScale = 1.0;

    public bool IsThumbnailCollapsed => _isThumbnailCollapsed;

    internal PixelRect PreCollapseBounds => _preCollapseBounds;

    internal double PreCollapseScale => _preCollapseScale;

    internal MenuItem PushToQueueMenuItemControl => PushToQueueMenuItem;

    internal MenuItem ToggleThumbnailMenuItemControl => ToggleThumbnailMenuItem;

    internal MenuItem Rotate90MenuItemControl => Rotate90MenuItem;

    internal MenuItem FlipHorizontalMenuItemControl => FlipHorizontalMenuItem;

    public void ToggleThumbnailCollapse()
    {
        if (_isThumbnailCollapsed)
        {
            ExpandFromThumbnail();
        }
        else
        {
            CollapseToThumbnail();
        }
    }

    public void CollapseToThumbnail()
    {
        if (_isClosed || _isThumbnailCollapsed || IsDocked || _isAnnotationEditMode)
        {
            return;
        }

        CloseMarkerEditor(commit: true);
        ExitRulerMode();
        DismissComparePrompt();

        SyncPhysicalBoundsFromHwnd();
        _preCollapseBounds = _currentPhysicalBounds;
        _preCollapseScale = _currentScale;

        MonitorInfo? monitor = ResolveMonitorForBounds(_currentPhysicalBounds);
        PixelRect collapsedBounds = PinWindowMath.ComputeCollapsedThumbnailBounds(
            _currentPhysicalBounds,
            _baseImage.Width,
            _baseImage.Height,
            _dpiScaleX,
            _dpiScaleY,
            monitor,
            BorderPhysicalPixels);

        _isThumbnailCollapsed = true;
        _currentPhysicalBounds = collapsedBounds;
        UpdateMarkerBadgeVisual();
        ApplyScaleVisualAndBounds();
    }

    public void ExpandFromThumbnail()
    {
        if (_isClosed || !_isThumbnailCollapsed || IsDocked)
        {
            return;
        }

        PixelRect anchorBounds = _preCollapseBounds.IsEmpty ? _currentPhysicalBounds : _preCollapseBounds;
        MonitorInfo? monitor = ResolveMonitorForBounds(anchorBounds);
        PinPlacementResult expanded = PinWindowMath.ComputeExpandedBounds(
            anchorBounds,
            _baseImage.Width,
            _baseImage.Height,
            _preCollapseScale,
            monitor,
            BorderPhysicalPixels,
            _minScale);

        _isThumbnailCollapsed = false;
        _currentPhysicalBounds = expanded.WindowPhysicalBounds;
        _currentScale = expanded.Scale;
        UpdateMarkerBadgeVisual();
        ApplyScaleVisualAndBounds();
    }

    public void Rotate90Clockwise()
    {
        if (_isClosed || IsDocked || _isAnnotationEditMode)
        {
            return;
        }

        CloseMarkerEditor(commit: true);
        ExitRulerMode();
        DismissComparePrompt();

        CancelInFlightOcrForImageChange();
        SyncPhysicalBoundsFromHwnd();

        bool bakedAnnotations = BakeAnnotationsIntoBaseImageIfPresent();
        _baseImage = PinImageTransformer.Rotate90Clockwise(_baseImage);
        _renderedImage = _baseImage;
        RefreshPinImageBitmap();

        if (_isThumbnailCollapsed)
        {
            MonitorInfo? monitor = ResolveMonitorForBounds(_currentPhysicalBounds);
            _currentPhysicalBounds = PinWindowMath.ComputeCollapsedThumbnailBounds(
                _currentPhysicalBounds,
                _baseImage.Width,
                _baseImage.Height,
                _dpiScaleX,
                _dpiScaleY,
                monitor,
                BorderPhysicalPixels);
            ApplyScaleVisualAndBounds();
            return;
        }

        MonitorInfo? targetMonitor = ResolveMonitorForBounds(_currentPhysicalBounds);
        PinPlacementResult rotated = PinWindowMath.ComputeRotated90Bounds(
            _currentPhysicalBounds,
            _baseImage.Width,
            _baseImage.Height,
            _currentScale,
            targetMonitor,
            BorderPhysicalPixels,
            _minScale);

        _currentPhysicalBounds = rotated.WindowPhysicalBounds;
        _currentScale = rotated.Scale;
        ApplyScaleVisualAndBounds();
        ShowStatusBadge(bakedAnnotations ? "已烘焙标注并顺时针旋转 90°" : "已顺时针旋转 90°");
    }

    public void FlipHorizontal()
    {
        if (_isClosed || IsDocked || _isAnnotationEditMode)
        {
            return;
        }

        CloseMarkerEditor(commit: true);
        ExitRulerMode();
        DismissComparePrompt();

        CancelInFlightOcrForImageChange();
        bool bakedAnnotations = BakeAnnotationsIntoBaseImageIfPresent();
        _baseImage = PinImageTransformer.FlipHorizontal(_baseImage);
        _renderedImage = _baseImage;
        RefreshPinImageBitmap();

        if (!_isThumbnailCollapsed)
        {
            ShowStatusBadge(bakedAnnotations ? "已烘焙标注并水平翻转" : "已水平翻转");
        }
    }

    public bool PushToQueue()
    {
        if (_isClosed || (_callbacks?.PushToQueueWithContext is null && _callbacks?.PushToQueue is null))
        {
            return false;
        }

        CapturedImage output = GetCompositeImageForOutput();
        int redactionCount = CountCurrentRedactions();
        bool enqueued = false;
        bool succeeded = _callbacks.PushToQueueWithContext is not null
            ? ExecuteCallbackSafely(() => enqueued = _callbacks.PushToQueueWithContext(
                output,
                new PinQueueEnqueueContext(SourceWindowTitle, SourceProcessName, HistoryBinding, redactionCount)))
            : ExecuteCallbackSafely(() => enqueued = _callbacks.PushToQueue!(output));
        if (!succeeded)
        {
            return false;
        }

        ShowStatusBadge(enqueued ? "已加入队列" : "队列已满");
        if (enqueued)
        {
            ExecuteCallbackSafely(() =>
                _callbacks.PinDelivered?.Invoke(this, output, HistoryDeliveryKind.Queue, redactionCount));
        }

        return enqueued;
    }

    private void SyncPhysicalBoundsFromHwnd()
    {
        if (_hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actual))
        {
            _currentPhysicalBounds = actual;
        }
    }

    private MonitorInfo? ResolveMonitorForBounds(PixelRect bounds)
    {
        return _callbacks?.ResolveMonitorForBounds?.Invoke(bounds);
    }

    private void RefreshPinImageBitmap()
    {
        CapturedImage displayImage = _isAnnotationEditMode ? _baseImage : _renderedImage;
        PinImage.Source = CreateBitmap(displayImage, _dpiScaleX * 96.0, _dpiScaleY * 96.0);
    }

    private void SyncThumbnailAndQueueMenuState()
    {
        PushToQueueMenuItem.IsEnabled = _callbacks?.PushToQueueWithContext is not null || _callbacks?.PushToQueue is not null;
        ToggleThumbnailMenuItem.Header = _isThumbnailCollapsed ? "展开贴图" : "折叠为缩略图";
        ToggleThumbnailMenuItem.IsEnabled = !IsDocked && !_isAnnotationEditMode;
        Rotate90MenuItem.IsEnabled = !IsDocked && !_isAnnotationEditMode;
        FlipHorizontalMenuItem.IsEnabled = !IsDocked && !_isAnnotationEditMode;
    }

    private void OnPushToQueueMenuItemClick(object sender, RoutedEventArgs e)
    {
        _ = PushToQueue();
    }

    private void OnToggleThumbnailMenuItemClick(object sender, RoutedEventArgs e)
    {
        ToggleThumbnailCollapse();
    }

    private void OnRotate90MenuItemClick(object sender, RoutedEventArgs e)
    {
        Rotate90Clockwise();
    }

    private void OnFlipHorizontalMenuItemClick(object sender, RoutedEventArgs e)
    {
        FlipHorizontal();
    }
}
