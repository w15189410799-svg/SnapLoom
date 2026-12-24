using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Tray;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Tray;

public sealed partial class TrayContextMenuWindow
{
    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        _parentMenu?.CancelPendingSubMenuClose();
    }

    internal Action? FlushDwmCompositionOverrideForTesting { get; set; }

    internal bool InvokeRowForTesting(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _rows.Count)
        {
            return false;
        }

        ActivateRow(rowIndex);
        return true;
    }

    internal TrayContextMenuWindow? OpenSubMenuAtIndexForTesting(int rowIndex, bool activateChild = false)
    {
        OpenSubMenuForRow(rowIndex, activateChild);
        return _activeSubMenu;
    }

    internal void CloseActiveSubMenuForTesting() => CloseActiveSubMenu();

    internal void SetHighlightedIndexForTesting(int index) => SetHighlightedIndex(index);

    internal bool IsFocusWithinMenuTreeForTesting() => IsFocusWithinMenuTree();

    internal void CloseEntireMenuTree()
    {
        if (_isClosingTree)
        {
            return;
        }

        _isClosingTree = true;
        _subMenuOpenTimer.Stop();
        _subMenuCloseTimer.Stop();
        CloseActiveSubMenu();

        if (!_isClosed)
        {
            try
            {
                Close();
            }
            catch
            {
            }
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape:
                e.Handled = true;
                GetRootMenu().CloseEntireMenuTree();
                break;

            case Key.Down:
                e.Handled = true;
                MoveHighlight(delta: 1);
                break;

            case Key.Up:
                e.Handled = true;
                MoveHighlight(delta: -1);
                break;

            case Key.Right:
                if (_highlightedIndex >= 0 &&
                    _highlightedIndex < _rows.Count &&
                    _rows[_highlightedIndex].HasSubMenu &&
                    _rows[_highlightedIndex].Item.IsEnabled)
                {
                    e.Handled = true;
                    OpenSubMenuForRow(_highlightedIndex, activateChild: true);
                }

                break;

            case Key.Left:
                if (_parentMenu is not null)
                {
                    e.Handled = true;
                    ReturnFocusToParent();
                }

                break;

            case Key.Enter:
            case Key.Space:
                if (_highlightedIndex >= 0 && _highlightedIndex < _rows.Count)
                {
                    e.Handled = true;
                    ActivateRow(_highlightedIndex);
                }

                break;
        }
    }

    private void OnRowMouseEnter(object sender, MouseEventArgs e)
    {
        if (_isClosed || sender is not Border { Tag: int rowIndex } || rowIndex < 0 || rowIndex >= _rows.Count)
        {
            return;
        }

        _parentMenu?.CancelPendingSubMenuClose();
        MenuRowEntry entry = _rows[rowIndex];
        if (!entry.Item.IsEnabled)
        {
            return;
        }

        SetHighlightedIndex(rowIndex);

        if (entry.HasSubMenu)
        {
            _subMenuCloseTimer.Stop();
            if (_activeSubMenu is not null && _activeSubMenuRowIndex == rowIndex)
            {
                return;
            }

            _pendingSubMenuRowIndex = rowIndex;
            _subMenuOpenTimer.Stop();
            _subMenuOpenTimer.Start();
        }
        else
        {
            _pendingSubMenuRowIndex = -1;
            _subMenuOpenTimer.Stop();
            if (_activeSubMenu is not null)
            {
                _subMenuCloseTimer.Stop();
                _subMenuCloseTimer.Start();
            }
        }
    }

    private void OnRowMouseLeave(object sender, MouseEventArgs e)
    {
        if (_isClosed || sender is not Border { Tag: int rowIndex })
        {
            return;
        }

        if (_pendingSubMenuRowIndex == rowIndex)
        {
            _pendingSubMenuRowIndex = -1;
            _subMenuOpenTimer.Stop();
        }

        if (_highlightedIndex == rowIndex && _activeSubMenuRowIndex != rowIndex)
        {
            SetHighlightedIndex(-1);
        }
    }

    private void OnRowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isClosed || sender is not Border { Tag: int rowIndex } || rowIndex < 0 || rowIndex >= _rows.Count)
        {
            return;
        }

        e.Handled = true;
        ActivateRow(rowIndex);
    }

    private void ActivateRow(int rowIndex)
    {
        if (_isClosed || rowIndex < 0 || rowIndex >= _rows.Count)
        {
            return;
        }

        MenuRowEntry entry = _rows[rowIndex];
        if (!entry.Item.IsEnabled)
        {
            return;
        }

        if (entry.HasSubMenu)
        {
            OpenSubMenuForRow(rowIndex, activateChild: true);
            return;
        }

        Action? action = entry.Item.OnClick;
        bool requiresDwmFlush = entry.Item.RequiresDwmFlushBeforeInvoke;
        TrayContextMenuWindow root = GetRootMenu();
        Action? flushDwm = requiresDwmFlush
            ? (root.FlushDwmCompositionOverrideForTesting ?? Win32WindowHelper.FlushDwmComposition)
            : null;
        root.CloseEntireMenuTree();

        if (action is not null)
        {
            flushDwm?.Invoke();
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _callbackExceptionHandler?.Invoke(ex);
            }
        }
    }

    private void MoveHighlight(int delta)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        int start = _highlightedIndex;
        for (int step = 0; step < _rows.Count; step++)
        {
            int next = start < 0
                ? (delta > 0 ? step : _rows.Count - 1 - step)
                : (start + (delta * (step + 1)) % _rows.Count + _rows.Count) % _rows.Count;

            if (_rows[next].Item.IsEnabled)
            {
                SetHighlightedIndex(next);
                return;
            }
        }
    }

    private void SetHighlightedIndex(int index)
    {
        if (_highlightedIndex == index)
        {
            return;
        }

        if (_highlightedIndex >= 0 && _highlightedIndex < _rows.Count)
        {
            ApplyRowVisualState(_rows[_highlightedIndex], isHighlighted: false);
        }

        _highlightedIndex = index;

        if (_highlightedIndex >= 0 && _highlightedIndex < _rows.Count)
        {
            ApplyRowVisualState(_rows[_highlightedIndex], isHighlighted: true);
        }
    }

    private static void ApplyRowVisualState(MenuRowEntry entry, bool isHighlighted)
    {
        if (isHighlighted)
        {
            entry.Container.Background = entry.Item.IsDanger ? DangerHoverRowBrush : HoverRowBrush;
            entry.TitleText.Foreground = entry.Item.IsDanger ? DangerHoverTextBrush : HoverTextBrush;
            if (entry.IconPath is not null && !entry.Item.IsChecked)
            {
                entry.IconPath.Stroke = entry.Item.IsDanger ? DangerHoverTextBrush : HoverIconBrush;
            }

            return;
        }

        entry.Container.Background = Brushes.Transparent;
        entry.TitleText.Foreground = entry.Item.IsDanger ? DangerIdleTextBrush : DefaultTextBrush;
        if (entry.IconPath is not null && !entry.Item.IsChecked)
        {
            entry.IconPath.Stroke = entry.Item.IsDanger ? DangerIdleIconBrush : DefaultIconBrush;
        }
    }

    private void OnSubMenuOpenTimerTick(object? sender, EventArgs e)
    {
        _subMenuOpenTimer.Stop();
        if (_isClosed || _pendingSubMenuRowIndex < 0 || _pendingSubMenuRowIndex >= _rows.Count)
        {
            return;
        }

        OpenSubMenuForRow(_pendingSubMenuRowIndex, activateChild: false);
    }

    private void OnSubMenuCloseTimerTick(object? sender, EventArgs e)
    {
        _subMenuCloseTimer.Stop();
        if (_isClosed || _activeSubMenu is null)
        {
            return;
        }

        if (!_activeSubMenu.IsMouseOverTree())
        {
            CloseActiveSubMenu();
        }
    }

    private void OpenSubMenuForRow(int rowIndex, bool activateChild)
    {
        if (_isClosed || _targetMonitor is null || rowIndex < 0 || rowIndex >= _rows.Count)
        {
            return;
        }

        MenuRowEntry entry = _rows[rowIndex];
        if (!entry.HasSubMenu || !entry.Item.IsEnabled)
        {
            return;
        }

        if (_activeSubMenu is not null && _activeSubMenuRowIndex == rowIndex)
        {
            if (activateChild)
            {
                _ = _activeSubMenu.Activate();
                _ = _activeSubMenu.Focus();
                if (_activeSubMenu.HighlightedIndex < 0)
                {
                    _activeSubMenu.MoveHighlight(delta: 1);
                }
            }

            return;
        }

        CloseActiveSubMenu();
        SetHighlightedIndex(rowIndex);

        (int anchorTop, int anchorBottom) = ResolveRowPhysicalVerticalBounds(entry);
        TrayContextMenuWindow child = new(entry.Item.Children, _callbackExceptionHandler, parentMenu: this);
        if (IsVisible)
        {
            child.Owner = this;
        }

        child.Closed += OnActiveSubMenuClosed;
        _activeSubMenu = child;
        _activeSubMenuRowIndex = rowIndex;

        PixelRect parentBounds = _lastPhysicalBounds;
        child.ShowAtMonitorCore(
            _targetMonitor,
            computeBounds: (physW, physH, monitor) =>
                TrayMenuPlacementMath.ComputeSubMenuBounds(
                    parentBounds,
                    anchorTop,
                    anchorBottom,
                    physW,
                    physH,
                    monitor),
            activate: activateChild);

        if (activateChild)
        {
            child.MoveHighlight(delta: 1);
        }
    }

    private (int Top, int Bottom) ResolveRowPhysicalVerticalBounds(MenuRowEntry entry)
    {
        if (PresentationSource.FromVisual(entry.Container) is not null)
        {
            try
            {
                Point topLeft = entry.Container.PointToScreen(new Point(0, 0));
                Point bottomRight = entry.Container.PointToScreen(new Point(0, entry.Container.ActualHeight > 0 ? entry.Container.ActualHeight : RowHeightDip));
                return ((int)Math.Round(topLeft.Y), (int)Math.Round(bottomRight.Y));
            }
            catch
            {
            }
        }

        double scaleY = _targetMonitor?.ScaleY ?? 1.0;
        int rowHeightPhys = Math.Max(1, DpiScaleMath.ToPhysicalPixel(RowHeightDip, scaleY));
        int top = _lastPhysicalBounds.Top + DpiScaleMath.ToPhysicalPixel(OuterPaddingDip, scaleY) + (entry.Index * rowHeightPhys);
        return (top, top + rowHeightPhys);
    }

    private void CloseActiveSubMenu()
    {
        TrayContextMenuWindow? sub = _activeSubMenu;
        _activeSubMenu = null;
        _activeSubMenuRowIndex = -1;
        if (sub is null)
        {
            return;
        }

        bool shouldRestoreFocus = !_isClosed && !_isClosingTree && sub.IsFocusWithinMenuTree();
        sub.Closed -= OnActiveSubMenuClosed;

        // 趁本进程仍持有前台锁先将焦点归还给父菜单，再销毁子菜单，防止前台权流回外部进程导致父菜单沦为僵尸置顶窗。
        if (shouldRestoreFocus)
        {
            RestoreFocusToSelf();
        }

        sub.CloseEntireMenuTree();
    }

    private void RestoreFocusToSelf()
    {
        if (_isClosed || _isClosingTree)
        {
            return;
        }

        nint myHwnd = new WindowInteropHelper(this).Handle;
        if (myHwnd != nint.Zero)
        {
            _ = Win32WindowHelper.TryRestoreForegroundWindow(myHwnd);
        }

        _ = Activate();
        _ = Focus();
    }

    private void OnActiveSubMenuClosed(object? sender, EventArgs e)
    {
        if (sender is TrayContextMenuWindow closed && ReferenceEquals(closed, _activeSubMenu))
        {
            closed.Closed -= OnActiveSubMenuClosed;
            _activeSubMenu = null;
            _activeSubMenuRowIndex = -1;
        }
    }

    private void CancelPendingSubMenuClose()
    {
        _subMenuCloseTimer.Stop();
        _parentMenu?.CancelPendingSubMenuClose();
    }

    private void ReturnFocusToParent()
    {
        TrayContextMenuWindow? parent = _parentMenu;
        if (parent is null || parent._isClosed)
        {
            CloseEntireMenuTree();
            return;
        }

        parent.CloseActiveSubMenu();
        parent.RestoreFocusToSelf();
    }

    private TrayContextMenuWindow GetRootMenu()
    {
        TrayContextMenuWindow current = this;
        while (current._parentMenu is not null)
        {
            current = current._parentMenu;
        }

        return current;
    }

    private bool IsMouseOverTree()
    {
        return IsMouseOver || (_activeSubMenu is not null && _activeSubMenu.IsMouseOverTree());
    }

    private bool IsFocusWithinMenuTree()
    {
        if (_isClosed)
        {
            return false;
        }

        if (IsActive)
        {
            return true;
        }

        nint fg = Win32WindowHelper.GetForegroundWindowHandle();
        nint myHwnd = new WindowInteropHelper(this).Handle;
        if (fg != nint.Zero && fg == myHwnd)
        {
            return true;
        }

        return _activeSubMenu is not null && _activeSubMenu.IsFocusWithinMenuTree();
    }
}
