using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class ToolbarCustomizationSection
{
    private OverlayToolbarItemId? _dragCandidateId;
    private int _dragSourceIndex = -1;
    private int _dragInsertionSlot = -1;
    private Point _dragStartPoint;
    private bool _isDragging;
    private Border? _dragCapturedBorder;

    internal static int ResolveDropTargetIndex(int sourceIndex, int insertionSlot, int itemCount)
    {
        if (itemCount <= 1 || sourceIndex < 0 || sourceIndex >= itemCount)
        {
            return Math.Clamp(sourceIndex, 0, Math.Max(0, itemCount - 1));
        }

        int clampedSlot = Math.Clamp(insertionSlot, 0, itemCount);
        int targetIndex = sourceIndex < clampedSlot ? clampedSlot - 1 : clampedSlot;
        return Math.Clamp(targetIndex, 0, itemCount - 1);
    }

    internal void ApplyDropReorderForTesting(OverlayToolbarItemId id, int insertionSlot)
    {
        int sourceIndex = FindRowIndex(id);
        if (sourceIndex < 0)
        {
            return;
        }

        int targetIndex = ResolveDropTargetIndex(sourceIndex, insertionSlot, _rowControls.Count);
        if (targetIndex != sourceIndex)
        {
            CommitPreferences(_preferences.MoveItemToIndex(_activeGroup, id, targetIndex));
        }
    }

    private void AttachRowDragHandlers(Border rowBorder)
    {
        rowBorder.PreviewMouseLeftButtonDown += OnRowPreviewMouseLeftButtonDown;
        rowBorder.MouseMove += OnRowMouseMove;
        rowBorder.PreviewMouseLeftButtonUp += OnRowPreviewMouseLeftButtonUp;
        rowBorder.LostMouseCapture += OnRowLostMouseCapture;
    }

    private void DetachRowDragHandlers(Border rowBorder)
    {
        rowBorder.PreviewMouseLeftButtonDown -= OnRowPreviewMouseLeftButtonDown;
        rowBorder.MouseMove -= OnRowMouseMove;
        rowBorder.PreviewMouseLeftButtonUp -= OnRowPreviewMouseLeftButtonUp;
        rowBorder.LostMouseCapture -= OnRowLostMouseCapture;
    }

    private void OnRowPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isBinding ||
            sender is not Border { Tag: OverlayToolbarItemId id } rowBorder ||
            IsInteractiveControlSource(e.OriginalSource as DependencyObject))
        {
            return;
        }

        int rowIndex = FindRowIndex(id);
        if (rowIndex < 0)
        {
            return;
        }

        _dragCandidateId = id;
        _dragSourceIndex = rowIndex;
        _dragInsertionSlot = rowIndex;
        _dragStartPoint = e.GetPosition(ItemsListPanel);
        _dragCapturedBorder = rowBorder;
        _isDragging = false;
    }

    private void OnRowMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidateId is null || _dragCapturedBorder is null)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ClearDragState();
            return;
        }

        Point currentPoint = e.GetPosition(ItemsListPanel);
        if (!_isDragging)
        {
            if (Math.Abs(currentPoint.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            _isDragging = true;
            _ = _dragCapturedBorder.CaptureMouse();
            HighlightDraggingRow(_dragSourceIndex);
        }

        int nextSlot = ComputeInsertionSlot(currentPoint.Y);
        if (nextSlot != _dragInsertionSlot)
        {
            _dragInsertionSlot = nextSlot;
            UpdateDropIndicators(_dragSourceIndex, _dragInsertionSlot);
        }

        e.Handled = true;
    }

    private void OnRowPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragCandidateId is null)
        {
            return;
        }

        if (!_isDragging)
        {
            ClearDragState();
            return;
        }

        OverlayToolbarItemId draggedId = _dragCandidateId.Value;
        int sourceIndex = _dragSourceIndex;
        int insertionSlot = _dragInsertionSlot;
        int count = _rowControls.Count;

        ClearDragState();
        e.Handled = true;

        int targetIndex = ResolveDropTargetIndex(sourceIndex, insertionSlot, count);
        if (targetIndex != sourceIndex)
        {
            CommitPreferences(_preferences.MoveItemToIndex(_activeGroup, draggedId, targetIndex));
        }
    }

    private void OnRowLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            ClearDragState();
        }
    }

    private int ComputeInsertionSlot(double pointerYInList)
    {
        for (int i = 0; i < _rowControls.Count; i++)
        {
            Grid host = _rowControls[i].OuterHost;
            double height = host.ActualHeight;
            if (height <= 0)
            {
                continue;
            }

            Point midPoint = host.TranslatePoint(new Point(0, height * 0.5), ItemsListPanel);
            if (pointerYInList < midPoint.Y)
            {
                return i;
            }
        }

        return _rowControls.Count;
    }

    private void HighlightDraggingRow(int sourceIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= _rowControls.Count)
        {
            return;
        }

        Border border = _rowControls[sourceIndex].RowBorder;
        border.Background = RowDraggingBgBrush;
        border.BorderBrush = RowDraggingBorderBrush;
        border.Opacity = 0.68;
    }

    private void UpdateDropIndicators(int sourceIndex, int insertionSlot)
    {
        HideAllDropIndicators();

        if (_rowControls.Count == 0)
        {
            return;
        }

        int resolvedTarget = ResolveDropTargetIndex(sourceIndex, insertionSlot, _rowControls.Count);
        if (resolvedTarget == sourceIndex)
        {
            return;
        }

        if (insertionSlot < _rowControls.Count)
        {
            _rowControls[Math.Max(0, insertionSlot)].TopDropIndicator.Visibility = Visibility.Visible;
        }
        else
        {
            _rowControls[^1].BottomDropIndicator.Visibility = Visibility.Visible;
        }
    }

    private void HideAllDropIndicators()
    {
        for (int i = 0; i < _rowControls.Count; i++)
        {
            _rowControls[i].TopDropIndicator.Visibility = Visibility.Hidden;
            _rowControls[i].BottomDropIndicator.Visibility = Visibility.Hidden;
        }
    }

    private void ClearDragState()
    {
        Border? captured = _dragCapturedBorder;
        _dragCandidateId = null;
        _dragSourceIndex = -1;
        _dragInsertionSlot = -1;
        _dragCapturedBorder = null;
        _isDragging = false;

        if (captured is { IsMouseCaptured: true })
        {
            captured.ReleaseMouseCapture();
        }

        for (int i = 0; i < _rowControls.Count; i++)
        {
            Border border = _rowControls[i].RowBorder;
            border.Background = RowBgBrush;
            border.BorderBrush = RowBorderBrush;
            border.Opacity = 1.0;
        }

        HideAllDropIndicators();
    }

    private int FindRowIndex(OverlayToolbarItemId id)
    {
        for (int i = 0; i < _rowControls.Count; i++)
        {
            if (_rowControls[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsInteractiveControlSource(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is ButtonBase)
            {
                return true;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }
}
