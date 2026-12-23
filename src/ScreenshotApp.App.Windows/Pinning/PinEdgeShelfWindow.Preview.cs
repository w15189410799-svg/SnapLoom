using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳抽屉的侧边大图预览窗（PinShelfPreviewWindow）按需生命周期与焦点联动（partial class）：
/// - 仅在点击预览按钮/右键预览时懒创建，收起/关闭/归零即彻底销毁，静默 0.00 MB；
/// - 焦点判定复用 DispatcherPriority.Input 焦点树机制，在抽屉与预览窗间切换绝不误收起抽屉。
/// </summary>
public sealed partial class PinEdgeShelfWindow
{
    private PinShelfPreviewWindow? _previewWindow;
    private PinWindow? _previewedPin;
    private bool _isCardContextMenuOpen;
    private bool _deactivateCheckScheduled;

    internal PinShelfPreviewWindow? ActivePreviewWindow => _previewWindow;

    internal PinWindow? PreviewedPin => _previewedPin;

    internal bool HasActivePreview => _previewWindow is { IsClosed: false };

    internal void ShowPreviewForPin(PinWindow pin, int? anchorCenterYOverride = null, bool activatePreview = true)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (_isClosed || _isClosing || !_isExpanded || _isBatchHidden || !_items.Contains(pin))
        {
            return;
        }

        MonitorInfo monitor = _callbacks.ResolveTargetMonitor(this);
        int anchorCenterY = anchorCenterYOverride
            ?? (_currentPhysicalBounds.Top + (_currentPhysicalBounds.Height / 2));

        PixelRect previewBounds = PinEdgeShelfMath.ComputeShelfPreviewBounds(
            _dockEdge,
            _currentPhysicalBounds,
            pin.SourceWidth,
            pin.SourceHeight,
            anchorCenterY,
            monitor);

        _suppressDeactivateCollapse = true;
        try
        {
            if (_previewWindow is null || _previewWindow.IsClosed)
            {
                _previewWindow = new PinShelfPreviewWindow(
                    requestUndockPin: HandlePreviewUndockRequested,
                    requestClosePreview: returnFocus => ClosePreviewWindow(returnFocusToShelf: returnFocus),
                    notifyExternalClosing: HandlePreviewExternalClosing,
                    notifyDeactivated: ScheduleDeactivateCollapseCheck);
            }

            _previewedPin = pin;
            _previewWindow.ShowPin(pin, previewBounds, monitor.ScaleX, monitor.ScaleY, activate: activatePreview);
            UpdateCardPreviewSelectionVisuals();
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }

    internal void ClosePreviewWindow(bool returnFocusToShelf = false)
    {
        PinShelfPreviewWindow? preview = _previewWindow;
        _previewWindow = null;
        _previewedPin = null;

        if (preview is null)
        {
            return;
        }

        _suppressDeactivateCollapse = true;
        try
        {
            if (returnFocusToShelf && _isExpanded && !_isClosed && !_isClosing && IsVisible)
            {
                RestoreFocusToSelf();
            }

            preview.CloseForDisposal();
            if (!_isClosed && !_isClosing && _isExpanded)
            {
                UpdateCardPreviewSelectionVisuals();
            }
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }

    private void HandlePreviewExternalClosing(PinShelfPreviewWindow closingPreview)
    {
        if (!ReferenceEquals(_previewWindow, closingPreview))
        {
            return;
        }

        _previewWindow = null;
        _previewedPin = null;

        _suppressDeactivateCollapse = true;
        try
        {
            if (_isExpanded && !_isClosed && !_isClosing)
            {
                if (IsVisible)
                {
                    RestoreFocusToSelf();
                }

                UpdateCardPreviewSelectionVisuals();
            }
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }

    internal bool IsFocusWithinShelfTree()
    {
        if (_isClosed || _isClosing)
        {
            return false;
        }

        if (_isCardContextMenuOpen || (HandleContextMenu?.IsOpen ?? false))
        {
            return true;
        }

        if (IsActive)
        {
            return true;
        }

        nint fg = Win32WindowHelper.GetForegroundWindowHandle();
        if (fg != nint.Zero)
        {
            if (_hwnd != nint.Zero && fg == _hwnd)
            {
                return true;
            }

            if (_previewWindow is { IsClosed: false } activePreview &&
                activePreview.Handle != nint.Zero &&
                fg == activePreview.Handle)
            {
                return true;
            }
        }

        return _previewWindow is { IsClosed: false, IsActive: true };
    }

    private void RefreshPreviewIfOpen()
    {
        if (_previewWindow is not { IsClosed: false } || _previewedPin is null)
        {
            return;
        }

        if (!_isExpanded || _isBatchHidden || !_items.Contains(_previewedPin))
        {
            ClosePreviewWindow(returnFocusToShelf: false);
            return;
        }

        ShowPreviewForPin(_previewedPin, anchorCenterYOverride: null, activatePreview: false);
    }

    private void ScheduleDeactivateCollapseCheck()
    {
        if (_deactivateCheckScheduled || _isClosed || _isClosing || !_isExpanded)
        {
            return;
        }

        _deactivateCheckScheduled = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _deactivateCheckScheduled = false;
            if (_isExpanded && !_suppressDeactivateCollapse && !_isClosed && !_isClosing && !IsFocusWithinShelfTree())
            {
                CollapseDrawer();
            }
        });
    }

    private void RestoreFocusToSelf()
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        nint myHwnd = _hwnd != nint.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
        if (myHwnd != nint.Zero)
        {
            _ = Win32WindowHelper.TryRestoreForegroundWindow(myHwnd);
        }

        _ = Activate();
        _ = Focus();
    }

    private void HandlePreviewUndockRequested(PinWindow pin)
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        _suppressDeactivateCollapse = true;
        try
        {
            CollapseDrawer();
            _callbacks.RequestUndockPin(this, pin);
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }
}
