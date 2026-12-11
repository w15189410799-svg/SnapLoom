using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 双贴图对比窗的画布卷帘拖拽、标题栏移动、滚轮缩放与快捷键交互（partial class）。
/// </summary>
public sealed partial class PinCompareWindow
{
    private bool _isDraggingCurtain;

    private void OnHeaderBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        TryDragWindow();
        e.Handled = true;
    }

    private void OnCanvasMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        Activate();
        _ = Focus();

        if (_mode == PinCompareMode.SplitCurtain)
        {
            _isDraggingCurtain = true;
            _ = CanvasViewport.CaptureMouse();
            UpdateCurtainSplitFromPoint(e.GetPosition(CanvasViewport));
            e.Handled = true;
            return;
        }

        TryDragWindow();
        e.Handled = true;
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingCurtain || _mode != PinCompareMode.SplitCurtain)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndCurtainDrag();
            return;
        }

        UpdateCurtainSplitFromPoint(e.GetPosition(CanvasViewport));
    }

    private void OnCanvasMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingCurtain)
        {
            return;
        }

        UpdateCurtainSplitFromPoint(e.GetPosition(CanvasViewport));
        EndCurtainDrag();
        e.Handled = true;
    }

    private void OnCompareLostMouseCapture(object sender, MouseEventArgs e)
    {
        _isDraggingCurtain = false;
    }

    private void OnComparePreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        int steps = e.Delta / Mouse.MouseWheelDeltaForOneLine;
        if (steps == 0)
        {
            steps = Math.Sign(e.Delta);
        }

        ApplyWheelZoom(steps);
        e.Handled = true;
    }

    private void OnComparePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (CompareContextMenu.IsOpen)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        switch (key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;

            case Key.D1 when !ctrl && !alt && !shift:
            case Key.NumPad1 when !ctrl && !alt && !shift:
                SetMode(PinCompareMode.SplitCurtain);
                e.Handled = true;
                break;

            case Key.D2 when !ctrl && !alt && !shift:
            case Key.NumPad2 when !ctrl && !alt && !shift:
                SetMode(PinCompareMode.PixelDiff);
                e.Handled = true;
                break;

            case Key.D3 when !ctrl && !alt && !shift:
            case Key.NumPad3 when !ctrl && !alt && !shift:
                SetMode(PinCompareMode.OnionSkin);
                e.Handled = true;
                break;

            case Key.X when !ctrl && !alt && !shift:
                SwapImages();
                e.Handled = true;
                break;

            case Key.C when ctrl && !alt:
                _ = CopyCurrentView();
                e.Handled = true;
                break;

            case Key.S when ctrl && shift && !alt:
                _ = QuickSaveCurrentView();
                e.Handled = true;
                break;

            case Key.S when ctrl && !shift && !alt:
                SaveCurrentView();
                e.Handled = true;
                break;

            case Key.Space when !ctrl && !alt && !shift:
                _ = PushCurrentViewToQueue();
                e.Handled = true;
                break;

            case Key.D0 when ctrl && !alt:
            case Key.NumPad0 when ctrl && !alt:
                ResetZoomToOriginal();
                e.Handled = true;
                break;
        }
    }

    private void OnCurtainModeClick(object sender, RoutedEventArgs e) => SetMode(PinCompareMode.SplitCurtain);

    private void OnDiffModeClick(object sender, RoutedEventArgs e) => SetMode(PinCompareMode.PixelDiff);

    private void OnOnionModeClick(object sender, RoutedEventArgs e) => SetMode(PinCompareMode.OnionSkin);

    private void OnToggleOrientationClick(object sender, RoutedEventArgs e) => ToggleCurtainOrientation();

    private void OnSwapImagesClick(object sender, RoutedEventArgs e) => SwapImages();

    private void OnResetZoomClick(object sender, RoutedEventArgs e) => ResetZoomToOriginal();

    private void OnCopyClick(object sender, RoutedEventArgs e) => _ = CopyCurrentView();

    private void OnEnqueueClick(object sender, RoutedEventArgs e) => _ = PushCurrentViewToQueue();

    private void OnSaveClick(object sender, RoutedEventArgs e) => SaveCurrentView();

    private void OnQuickSaveClick(object sender, RoutedEventArgs e) => _ = QuickSaveCurrentView();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnTolerancePresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tol))
        {
            SetDiffTolerance(tol);
        }
    }

    private void OnBlendSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingBlendSlider || !IsLoaded)
        {
            return;
        }

        SetBlendAlpha(e.NewValue / 100.0);
    }

    private void UpdateCurtainSplitFromPoint(Point point)
    {
        double w = CanvasViewport.Width > 0 ? CanvasViewport.Width : CanvasViewport.ActualWidth;
        double h = CanvasViewport.Height > 0 ? CanvasViewport.Height : CanvasViewport.ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        double ratio = _curtainOrientation == PinCurtainOrientation.Vertical
            ? point.X / w
            : point.Y / h;
        SetSplitRatio(ratio);
    }

    private void EndCurtainDrag()
    {
        _isDraggingCurtain = false;
        if (CanvasViewport.IsMouseCaptured)
        {
            CanvasViewport.ReleaseMouseCapture();
        }
    }

    private void TryDragWindow()
    {
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标在进入 DragMove 前已释放时安全忽略。
        }

        if (_hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actual))
        {
            _currentPhysicalBounds = actual;
        }
    }

    private static bool IsInteractiveControl(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is ButtonBase or Slider)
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
