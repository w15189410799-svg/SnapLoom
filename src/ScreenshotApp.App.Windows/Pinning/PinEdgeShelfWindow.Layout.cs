using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳窗对外回调契约，保持窗口本身与 PinWindowManager 集合编排解耦。
/// </summary>
internal sealed class PinEdgeShelfCallbacks
{
    public required Func<PinEdgeShelfWindow, MonitorInfo> ResolveTargetMonitor { get; init; }

    public required Action<PinEdgeShelfWindow, PinWindow> RequestUndockPin { get; init; }

    public required Action<PinEdgeShelfWindow> RequestUndockAll { get; init; }

    public required Action<PinEdgeShelfWindow, PinWindow> RequestClosePin { get; init; }

    public required Action<PinEdgeShelfWindow> RequestCloseAll { get; init; }

    public required Action<PinEdgeShelfWindow, PixelRect> HandleBoundsUpdated { get; init; }
}

/// <summary>
/// 聚合贴边收纳窗的抽屉展开/收起、批量显隐、物理定位呈现与视觉徽章刷新（partial class）。
/// </summary>
public sealed partial class PinEdgeShelfWindow
{
    internal void ExpandDrawer()
    {
        if (_isClosed || _isClosing || _isBatchHidden || _items.Count == 0)
        {
            return;
        }

        _isExpanded = true;
        _isHovered = false;
        HandleRoot.Visibility = Visibility.Collapsed;
        DrawerRoot.Visibility = Visibility.Visible;
        UpdateVisualDirectionAndBadge();
        RebuildDrawerCards();

        MonitorInfo monitor = _callbacks.ResolveTargetMonitor(this);
        _dpiScaleX = monitor.ScaleX > 0d ? monitor.ScaleX : _dpiScaleX;
        _dpiScaleY = monitor.ScaleY > 0d ? monitor.ScaleY : _dpiScaleY;
        _currentPhysicalBounds = PinEdgeShelfMath.ComputeShelfDrawerBounds(_dockEdge, _preferredCenterY, _items.Count, monitor);

        _suppressDeactivateCollapse = true;
        try
        {
            PresentAtCurrentBounds(activate: true);
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }

    internal void CollapseDrawer()
    {
        ClosePreviewWindow(returnFocusToShelf: false);
        _isCardContextMenuOpen = false;

        if (!_isExpanded)
        {
            return;
        }

        _isExpanded = false;
        ClearDrawerCards();
        DrawerRoot.Visibility = Visibility.Collapsed;
        HandleRoot.Visibility = Visibility.Visible;
        UpdateVisualDirectionAndBadge();

        if (_isClosed || _isClosing)
        {
            return;
        }

        MonitorInfo monitor = _callbacks.ResolveTargetMonitor(this);
        _dpiScaleX = monitor.ScaleX > 0d ? monitor.ScaleX : _dpiScaleX;
        _dpiScaleY = monitor.ScaleY > 0d ? monitor.ScaleY : _dpiScaleY;
        _currentPhysicalBounds = PinEdgeShelfMath.ComputeShelfHandleBounds(_dockEdge, _preferredCenterY, monitor);

        if (!_isBatchHidden)
        {
            PresentAtCurrentBounds(activate: false);
        }
        else
        {
            ApplyLogicalSizingForCurrentDpi();
        }
    }

    internal void HideForBatchVisibility()
    {
        if (_isClosed || _isClosing || _isBatchHidden)
        {
            return;
        }

        if (_isExpanded)
        {
            CollapseDrawer();
        }
        else
        {
            ClosePreviewWindow(returnFocusToShelf: false);
        }

        _isBatchHidden = true;
        if (IsVisible)
        {
            Hide();
        }
    }

    internal void RestoreFromBatchVisibility()
    {
        if (_isClosed || _isClosing || !_isBatchHidden)
        {
            return;
        }

        _isBatchHidden = false;
        if (_items.Count > 0)
        {
            RefreshVisualsAndLayout(activate: false);
        }
    }

    internal void CloseForDisposal()
    {
        _allowClose = true;
        if (_isClosing || _isClosed)
        {
            return;
        }

        ClosePreviewWindow(returnFocusToShelf: false);
        ClearDrawerCards();
        if (IsLoaded || _hwnd != nint.Zero)
        {
            Close();
        }
        else
        {
            _isClosed = true;
        }
    }

    private void RefreshVisualsAndLayout(bool activate)
    {
        if (_isClosed || _isClosing || _items.Count == 0)
        {
            return;
        }

        UpdateVisualDirectionAndBadge();
        MonitorInfo monitor = _callbacks.ResolveTargetMonitor(this);
        _dpiScaleX = monitor.ScaleX > 0d ? monitor.ScaleX : _dpiScaleX;
        _dpiScaleY = monitor.ScaleY > 0d ? monitor.ScaleY : _dpiScaleY;
        _preferredCenterY = PinEdgeShelfMath.ClampHandleCenterY(_preferredCenterY, monitor);

        if (_isExpanded)
        {
            RebuildDrawerCards();
            _currentPhysicalBounds = PinEdgeShelfMath.ComputeShelfDrawerBounds(_dockEdge, _preferredCenterY, _items.Count, monitor);
        }
        else
        {
            _currentPhysicalBounds = PinEdgeShelfMath.ComputeShelfHandleBounds(_dockEdge, _preferredCenterY, monitor);
        }

        if (_isBatchHidden)
        {
            ApplyLogicalSizingForCurrentDpi();
            return;
        }

        PresentAtCurrentBounds(activate);
        if (_isExpanded)
        {
            RefreshPreviewIfOpen();
        }
        else
        {
            _callbacks.HandleBoundsUpdated(this, _currentPhysicalBounds);
        }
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
        ApplyShelfOpacity();
        _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, _currentPhysicalBounds, activate);

        if (activate)
        {
            Activate();
            _ = Focus();
        }
    }

    private void EnsureHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_toolWindowStyleApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyOverlayToolWindowStyle(_hwnd);
            _ = Win32WindowHelper.TryApplyImmersiveDarkMode(_hwnd, enabled: true);
            _ = Win32WindowHelper.TryApplyRoundedCorners(_hwnd, smallRadius: false);
            EnsureLayeredStyleHook();
            _toolWindowStyleApplied = true;
        }
    }

    private void ApplyShelfOpacity()
    {
        if (_hwnd == nint.Zero || _isClosed || _isClosing)
        {
            return;
        }

        EnsureLayeredStyleHook();
        _ = Win32WindowHelper.ApplyPinOpacityAndClickThrough(_hwnd, EffectiveAlphaByte, clickThrough: false);
    }

    private void EnsureLayeredStyleHook()
    {
        if (_layeredStyleHwndSource is not null || _hwnd == nint.Zero)
        {
            return;
        }

        HwndSource? source = HwndSource.FromHwnd(_hwnd);
        if (source is not null)
        {
            source.AddHook(OnLayeredStyleWndProc);
            _layeredStyleHwndSource = source;
        }
    }

    private nint OnLayeredStyleWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        bool requireLayered = EffectiveAlphaByte < 255;
        if (Win32WindowHelper.TryHandlePinLayeredStyleMessage(msg, wParam, lParam, requireLayered, clickThrough: false, out nint result))
        {
            handled = true;
            return result;
        }

        return nint.Zero;
    }

    private void DetachLayeredStyleHook()
    {
        if (_layeredStyleHwndSource is not null)
        {
            _layeredStyleHwndSource.RemoveHook(OnLayeredStyleWndProc);
            _layeredStyleHwndSource = null;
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
        OuterBorder.BorderThickness = new Thickness(borderX, borderY, borderX, borderY);
    }

    private void UpdateVisualDirectionAndBadge()
    {
        int count = _items.Count;
        CountBadgeText.Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
        DrawerTitleText.Text = string.Format(CultureInfo.InvariantCulture, "已收纳 · {0}", count);

        bool isLeft = _dockEdge == PinDockEdge.Left;
        HandleAccentBar.HorizontalAlignment = isLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        HandleChevron.Data = isLeft ? ExpandRightChevron : ExpandLeftChevron;
        DrawerCollapseChevron.Data = isLeft ? ExpandLeftChevron : ExpandRightChevron;

        HandleRoot.Background = _isHovered ? HandleHoverBackgroundBrush : HandleIdleBackgroundBrush;
        HandleAccentBar.Background = _isHovered ? HandleHoverAccentBrush : HandleIdleAccentBrush;
        HandleChevron.Stroke = _isHovered ? HandleHoverChevronBrush : HandleIdleChevronBrush;
        OuterBorder.BorderBrush = _isExpanded
            ? DrawerOuterBorderBrush
            : (_isHovered ? HandleHoverOuterBorderBrush : HandleIdleOuterBorderBrush);

        UpdateHandleColorDots();

        string sideLabel = isLeft ? "左侧" : "右侧";
        HandleRoot.ToolTip = count <= 1
            ? $"{sideLabel}收纳 1 张贴图 · 单击直接展开 · 右键预览 · 上下拖动调位置"
            : string.Format(CultureInfo.InvariantCulture, "{0}收纳 {1} 张贴图 · 单击预览选择 · 上下拖动调位置", sideLabel, count);
    }

    private void UpdateHandleColorDots()
    {
        HandleColorDotsPanel.Children.Clear();
        List<PinMarkerColor> seen = [];

        for (int i = 0; i < _items.Count && seen.Count < 3; i++)
        {
            PinMarkerColor color = _items[i].Marker.Color;
            if (color == PinMarkerColor.None || seen.Contains(color))
            {
                continue;
            }

            seen.Add(color);
            HandleColorDotsPanel.Children.Add(new Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = PinMarkerVisuals.GetAccentBrush(color),
                Margin = new Thickness(1, 0, 1, 0)
            });
        }

        HandleColorDotsPanel.Visibility = seen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        Geometry geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
