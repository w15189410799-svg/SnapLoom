using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 历史画廊灯箱叠层的键鼠交互事件、左键拖拽平移与暗幕点击退出处理器。
/// </summary>
public sealed partial class HistoryGalleryWindow
{
    private bool _isLightboxPanning;
    private Point _lightboxPanStartPoint;
    private double _lightboxPanOriginX;
    private double _lightboxPanOriginY;

    internal void SetLightboxZoom(double zoomFactor, bool resetPan = false)
    {
        if (!IsLightboxOpen)
        {
            return;
        }

        double fitScale = ComputeLightboxFitScale();
        _isLightboxFitMode = false;
        _lightboxZoomFactor = Math.Clamp(zoomFactor, ComputeEffectiveMinLightboxZoom(fitScale), MaxLightboxZoom);
        if (resetPan)
        {
            LightboxTranslateTransform.X = 0.0;
            LightboxTranslateTransform.Y = 0.0;
        }

        ApplyLightboxTransform();
    }

    internal void ResetLightboxToFit()
    {
        if (!IsLightboxOpen)
        {
            return;
        }

        _isLightboxFitMode = true;
        _lightboxZoomFactor = ComputeLightboxFitScale();
        LightboxTranslateTransform.X = 0.0;
        LightboxTranslateTransform.Y = 0.0;
        ApplyLightboxTransform();
    }

    internal void ToggleLightboxFitAndActual()
    {
        if (!IsLightboxOpen)
        {
            return;
        }

        if (_isLightboxFitMode)
        {
            SetLightboxZoom(1.0, resetPan: true);
        }
        else
        {
            ResetLightboxToFit();
        }
    }

    internal void HandleLightboxWheelDelta(int delta)
    {
        if (!IsLightboxOpen || delta == 0)
        {
            return;
        }

        StepLightboxZoom(LightboxWheelZoomFactor, isZoomOut: delta < 0);
    }

    private void StepLightboxZoom(double factor, bool isZoomOut)
    {
        if (!IsLightboxOpen)
        {
            return;
        }

        double fitScale = ComputeLightboxFitScale();
        if (isZoomOut && _isLightboxFitMode && fitScale <= MinLightboxZoom)
        {
            ApplyLightboxTransform();
            return;
        }

        double current = _isLightboxFitMode ? fitScale : _lightboxZoomFactor;
        SetLightboxZoom(isZoomOut ? current / factor : current * factor);
    }

    private void HandleLightboxKeyDown(Key key, ModifierKeys modifiers, KeyEventArgs e)
    {
        if (modifiers == ModifierKeys.None && key == Key.Z)
        {
            CloseLightbox();
        }
        else if ((key == Key.Add && modifiers is ModifierKeys.None or ModifierKeys.Control) ||
                 (key == Key.OemPlus && modifiers is ModifierKeys.None or ModifierKeys.Shift or ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            StepLightboxZoom(LightboxButtonZoomFactor, isZoomOut: false);
        }
        else if (key is Key.Subtract or Key.OemMinus && modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            StepLightboxZoom(LightboxButtonZoomFactor, isZoomOut: true);
        }
        else if (key is Key.D0 or Key.NumPad0 && modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            ResetLightboxToFit();
        }
        else if (key is Key.D1 or Key.NumPad1 && modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            SetLightboxZoom(1.0, resetPan: true);
        }

        // 灯箱开启期间拦截未处理按键，防止误删或误触底层画廊操作。
        e.Handled = true;
    }

    private void CancelLightboxPanning()
    {
        _isLightboxPanning = false;
        if (LightboxViewport.IsMouseCaptured)
        {
            LightboxViewport.ReleaseMouseCapture();
        }
    }

    private void OnPreviewCanvasMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isClosed || _selectedItem is null || PreviewImage.Source is null ||
            (e.OriginalSource is DependencyObject src && IsInsideControl<Button>(src)))
        {
            return;
        }

        e.Handled = true;
        OpenLightbox();
    }

    private void OnOpenLightboxButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenLightbox();
    }

    private void OnLightboxZoomOutClick(object sender, RoutedEventArgs e) =>
        StepLightboxZoom(LightboxButtonZoomFactor, isZoomOut: true);

    private void OnLightboxZoomInClick(object sender, RoutedEventArgs e) =>
        StepLightboxZoom(LightboxButtonZoomFactor, isZoomOut: false);

    private void OnLightboxActualSizeClick(object sender, RoutedEventArgs e) =>
        SetLightboxZoom(1.0, resetPan: true);

    private void OnLightboxFitClick(object sender, RoutedEventArgs e) =>
        ResetLightboxToFit();

    private void OnLightboxCloseClick(object sender, RoutedEventArgs e) =>
        CloseLightbox();

    private void OnLightboxViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsLightboxOpen)
        {
            ApplyLightboxTransform();
        }
    }

    private void OnLightboxPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!IsLightboxOpen || e.Delta == 0)
        {
            return;
        }

        HandleLightboxWheelDelta(e.Delta);
        e.Handled = true;
    }

    private void OnLightboxViewportMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsLightboxOpen)
        {
            return;
        }

        if (e.OriginalSource is not DependencyObject dep || !IsDescendantOf(dep, LightboxImageHost))
        {
            e.Handled = true;
            CloseLightbox();
            return;
        }

        if (e.ClickCount >= 2)
        {
            e.Handled = true;
            ToggleLightboxFitAndActual();
            return;
        }

        _lightboxPanStartPoint = e.GetPosition(LightboxViewport);
        _lightboxPanOriginX = LightboxTranslateTransform.X;
        _lightboxPanOriginY = LightboxTranslateTransform.Y;
        _isLightboxPanning = true;
        _ = LightboxViewport.CaptureMouse();
        e.Handled = true;
    }

    private void OnLightboxViewportMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isLightboxPanning || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point current = e.GetPosition(LightboxViewport);
        LightboxTranslateTransform.X = _lightboxPanOriginX + (current.X - _lightboxPanStartPoint.X);
        LightboxTranslateTransform.Y = _lightboxPanOriginY + (current.Y - _lightboxPanStartPoint.Y);
    }

    private void OnLightboxViewportMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isLightboxPanning)
        {
            CancelLightboxPanning();
            e.Handled = true;
        }
    }

    private void OnLightboxViewportLostMouseCapture(object sender, MouseEventArgs e) => _isLightboxPanning = false;

    private static bool IsDescendantOf(DependencyObject source, DependencyObject ancestor)
    {
        for (DependencyObject? cur = source; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (ReferenceEquals(cur, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideControl<TControl>(DependencyObject source) where TControl : DependencyObject
    {
        for (DependencyObject? cur = source; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is TControl)
            {
                return true;
            }
        }

        return false;
    }
}
