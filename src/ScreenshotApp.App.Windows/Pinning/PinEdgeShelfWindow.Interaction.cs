using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳窗的把手悬停/拖拽/单击/右键菜单交互与物理定位同步（partial class）。
/// </summary>
public sealed partial class PinEdgeShelfWindow
{
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureHandle();
    }

    private void OnShelfDeactivated(object? sender, EventArgs e)
    {
        if (_isExpanded && !_suppressDeactivateCollapse && !_isClosed && !_isClosing)
        {
            ScheduleDeactivateCollapseCheck();
        }
    }

    private void OnShelfPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isExpanded)
        {
            if (HasActivePreview)
            {
                ClosePreviewWindow(returnFocusToShelf: true);
                e.Handled = true;
                return;
            }

            CollapseDrawer();
            e.Handled = true;
        }
    }

    private void OnHandleMouseEnter(object sender, MouseEventArgs e)
    {
        if (!_isExpanded && !_isHovered)
        {
            _isHovered = true;
            UpdateVisualDirectionAndBadge();
            ApplyShelfOpacity();
        }
    }

    private void OnHandleMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isDraggingHandle && _isHovered)
        {
            _isHovered = false;
            UpdateVisualDirectionAndBadge();
            ApplyShelfOpacity();
        }
    }

    private void OnHandleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isExpanded || _items.Count == 0 || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _isHandleLeftDown = true;
        _isDraggingHandle = false;
        _dragStartCursorY = ReadPhysicalCursorY();
        _dragStartCenterY = _preferredCenterY;
        _capturedForDrag = CaptureMouseOverrideForTesting is not null
            ? CaptureMouseOverrideForTesting()
            : HandleRoot.CaptureMouse();
        e.Handled = true;
    }

    private void OnHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isHandleLeftDown || _isExpanded)
        {
            return;
        }

        int currentCursorY = ReadPhysicalCursorY();
        int deltaY = currentCursorY - _dragStartCursorY;

        if (!_isDraggingHandle && Math.Abs(deltaY) < HandleDragThresholdPhysicalPixels)
        {
            return;
        }

        _isDraggingHandle = true;
        MonitorInfo monitor = _callbacks.ResolveTargetMonitor(this);
        int clampedCenterY = PinEdgeShelfMath.ClampHandleCenterY(_dragStartCenterY + deltaY, monitor);
        if (clampedCenterY == _preferredCenterY)
        {
            return;
        }

        _preferredCenterY = clampedCenterY;
        _currentPhysicalBounds = PinEdgeShelfMath.ComputeShelfHandleBounds(_dockEdge, _preferredCenterY, monitor);
        if (_hwnd != nint.Zero && !_isBatchHidden)
        {
            _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, _currentPhysicalBounds, activate: false);
        }
        else
        {
            ApplyLogicalSizingForCurrentDpi();
        }
    }

    private void OnHandleMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isHandleLeftDown || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        bool wasDragging = _isDraggingHandle;
        _isHandleLeftDown = false;
        _isDraggingHandle = false;
        ReleaseDragCaptureSilently();
        e.Handled = true;

        if (wasDragging)
        {
            SyncHandleHoverStateAfterDrag();
            _callbacks.HandleBoundsUpdated(this, _currentPhysicalBounds);
            return;
        }

        SyncHandleHoverStateAfterDrag();
        HandleShortClickOnHandle();
    }

    private void OnHandleLostMouseCapture(object sender, MouseEventArgs e)
    {
        bool wasDragging = _isDraggingHandle;
        _isHandleLeftDown = false;
        _isDraggingHandle = false;
        _capturedForDrag = false;
        SyncHandleHoverStateAfterDrag();
        if (wasDragging && !_isExpanded)
        {
            _callbacks.HandleBoundsUpdated(this, _currentPhysicalBounds);
        }
    }

    private void SyncHandleHoverStateAfterDrag()
    {
        if (_isExpanded || _isClosed || _isClosing)
        {
            return;
        }

        bool isOver = HandleRoot.IsMouseOver;
        if (_isHovered != isOver)
        {
            _isHovered = isOver;
            UpdateVisualDirectionAndBadge();
            ApplyShelfOpacity();
        }
    }

    private void HandleShortClickOnHandle()
    {
        if (_items.Count == 0)
        {
            return;
        }

        if (_items.Count == 1)
        {
            PinWindow solePin = _items[0];
            _callbacks.RequestUndockPin(this, solePin);
            return;
        }

        ExpandDrawer();
    }

    private void ReleaseDragCaptureSilently()
    {
        if (!_capturedForDrag)
        {
            return;
        }

        _capturedForDrag = false;
        if (ReleaseMouseCaptureOverrideForTesting is not null)
        {
            ReleaseMouseCaptureOverrideForTesting();
        }
        else if (HandleRoot.IsMouseCaptured)
        {
            HandleRoot.ReleaseMouseCapture();
        }
    }

    private int ReadPhysicalCursorY()
    {
        if (PhysicalCursorYProviderForTesting is not null)
        {
            return PhysicalCursorYProviderForTesting();
        }

        if (Win32WindowHelper.TryGetPhysicalCursorPosition(out _, out int py))
        {
            return py;
        }

        return _preferredCenterY;
    }

    private void OnHandleContextMenuOpened(object sender, RoutedEventArgs e)
    {
        int count = _items.Count;
        UndockSingleMenuItem.Visibility = count == 1 ? Visibility.Visible : Visibility.Collapsed;
        OpenDrawerMenuItem.Visibility = count >= 1 ? Visibility.Visible : Visibility.Collapsed;
        UndockAllMenuItem.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        UndockAllMenuItem.Header = string.Format(CultureInfo.InvariantCulture, "全部展开 ({0})", count);
        CloseAllMenuItem.Header = count > 1
            ? string.Format(CultureInfo.InvariantCulture, "关闭已收纳贴图 ({0})", count)
            : "关闭已收纳贴图";
    }

    private void OnUndockSingleMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (_items.Count > 0)
        {
            _callbacks.RequestUndockPin(this, _items[0]);
        }
    }

    private void OnOpenDrawerMenuItemClick(object sender, RoutedEventArgs e)
    {
        ExpandDrawer();
    }

    private void OnUndockAllMenuItemClick(object sender, RoutedEventArgs e)
    {
        _suppressDeactivateCollapse = true;
        try
        {
            ClosePreviewWindow(returnFocusToShelf: false);
            _callbacks.RequestUndockAll(this);
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }

    private void OnCloseAllMenuItemClick(object sender, RoutedEventArgs e)
    {
        _suppressDeactivateCollapse = true;
        try
        {
            ClosePreviewWindow(returnFocusToShelf: false);
            _callbacks.RequestCloseAll(this);
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }

    private void OnDrawerCollapseButtonClick(object sender, RoutedEventArgs e)
    {
        CollapseDrawer();
    }
}
