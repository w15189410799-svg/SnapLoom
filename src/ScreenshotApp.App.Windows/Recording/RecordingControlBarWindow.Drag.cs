using System.Windows.Input;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class RecordingControlBarWindow
{
    private bool _isDraggingWindow;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private PixelRect _dragStartRect;

    private void OnDragHandleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EnsureNoActivateHandle();
        if (!Win32WindowHelper.TryGetPhysicalCursorPosition(out int cx, out int cy) ||
            !Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect currentRect))
        {
            return;
        }

        if (!DragGripHandle.CaptureMouse())
        {
            return;
        }

        _isDraggingWindow = true;
        _dragStartCursorX = cx;
        _dragStartCursorY = cy;
        _dragStartRect = currentRect;
        e.Handled = true;
    }

    private void OnDragHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingWindow || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        if (!Win32WindowHelper.TryGetPhysicalCursorPosition(out int cx, out int cy))
        {
            return;
        }

        int newX = _dragStartRect.X + (cx - _dragStartCursorX);
        int newY = _dragStartRect.Y + (cy - _dragStartCursorY);
        _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, newX, newY);
    }

    private void OnDragHandleMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingWindow)
        {
            return;
        }

        CancelWindowDrag();
        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect finalRect))
        {
            _callbacks.CommitDraggedControlBarBounds(finalRect);
        }

        e.Handled = true;
    }

    private void OnDragHandleLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingWindow)
        {
            return;
        }

        CancelWindowDrag();
        if (IsVisible && _hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect finalRect))
        {
            _callbacks.CommitDraggedControlBarBounds(finalRect);
        }
    }

    private void CancelWindowDrag()
    {
        _isDraggingWindow = false;
        if (DragGripHandle.IsMouseCaptured)
        {
            DragGripHandle.ReleaseMouseCapture();
        }
    }
}
