using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图窗透明度调节（Ctrl+滚轮 / 右键档位）、原生 Win32 鼠标穿透模式与批量显隐生命周期恢复（partial class）。
/// 严禁使用 AllowsTransparency="True" 或全局低级鼠标钩子（WH_MOUSE_LL）。
/// </summary>
public sealed partial class PinWindow
{
    internal static readonly Color ClickThroughBorderColor = Color.FromRgb(0x14, 0xB8, 0xA6);
    private static readonly SolidColorBrush ClickThroughBorderBrush = CreateFrozenBrush(ClickThroughBorderColor);
    private static readonly TimeSpan ClickThroughEnabledBadgeDuration = TimeSpan.FromMilliseconds(2200);
    private static readonly TimeSpan ClickThroughDisabledBadgeDuration = TimeSpan.FromMilliseconds(1200);

    private HwndSource? _layeredStyleHwndSource;
    private double _currentOpacity = PinWindowMath.MaxOpacity;
    private double? _opacityBeforeClickThrough;
    private bool _isClickThrough;
    private bool _isBatchHidden;

    public double CurrentOpacity => _currentOpacity;

    public bool IsClickThrough => _isClickThrough;

    internal bool IsBatchHidden => _isBatchHidden;

    internal byte CurrentAlphaByte => PinWindowMath.OpacityToAlphaByte(_currentOpacity);

    internal bool EffectiveWin32ClickThrough => _isClickThrough && !IsDocked;

    internal byte EffectiveAlphaByte => IsDocked
        ? (_isEdgeTabHovered ? EdgeTabHoverAlphaByte : EdgeTabIdleAlphaByte)
        : CurrentAlphaByte;

    internal SolidColorBrush CurrentBorderBrush => (SolidColorBrush)FrameBorder.BorderBrush;

    internal MenuItem OpacitySubMenuItemControl => OpacitySubMenuItem;

    internal MenuItem Opacity100MenuItemControl => Opacity100MenuItem;

    internal MenuItem Opacity80MenuItemControl => Opacity80MenuItem;

    internal MenuItem Opacity60MenuItemControl => Opacity60MenuItem;

    internal MenuItem Opacity40MenuItemControl => Opacity40MenuItem;

    internal MenuItem Opacity20MenuItemControl => Opacity20MenuItem;

    internal MenuItem ClickThroughMenuItemControl => ClickThroughMenuItem;

    public void SetOpacity(double opacity, bool showBadge = true)
    {
        if (_isClosed)
        {
            return;
        }

        double clamped = PinWindowMath.ClampOpacity(opacity);
        _currentOpacity = clamped;
        if (_isClickThrough)
        {
            // 用户在穿透态主动覆盖透明度时，不再于退出穿透时拉回旧值。
            _opacityBeforeClickThrough = null;
        }

        ApplyWin32OpacityAndClickThrough();

        if (showBadge)
        {
            int percent = (int)Math.Round(_currentOpacity * 100.0, MidpointRounding.AwayFromZero);
            ShowStatusBadge(string.Format(CultureInfo.InvariantCulture, "透明度 {0}%", percent));
        }
    }

    internal void AdjustOpacityByWheel(int wheelSteps)
    {
        if (wheelSteps == 0 || _isClosed)
        {
            return;
        }

        double nextOpacity = PinWindowMath.ComputeNextOpacity(_currentOpacity, wheelSteps);
        SetOpacity(nextOpacity, showBadge: true);
    }

    public void ToggleClickThrough()
    {
        SetClickThrough(!_isClickThrough);
    }

    public void SetClickThrough(bool enabled, bool showBadge = true, string? customBadgeText = null)
    {
        if (_isClosed || _isClickThrough == enabled)
        {
            return;
        }

        if (enabled && _isAnnotationEditMode)
        {
            ExitAnnotationEditMode(commitPending: true);
        }

        if (enabled)
        {
            CloseMarkerEditor(commit: true);
            ExitRulerMode();
            DismissComparePrompt();
        }

        _isClickThrough = enabled;

        if (enabled)
        {
            if (_currentOpacity >= PinWindowMath.ClickThroughAutoDimThreshold)
            {
                _opacityBeforeClickThrough = _currentOpacity;
                _currentOpacity = PinWindowMath.ClickThroughAutoDimOpacity;
            }
            else
            {
                _opacityBeforeClickThrough = null;
            }

            UpdateHoverControlsVisibility(isPointerInside: false);
        }
        else
        {
            if (_opacityBeforeClickThrough is { } restored)
            {
                _currentOpacity = PinWindowMath.ClampOpacity(restored);
                _opacityBeforeClickThrough = null;
            }
        }

        UpdateBorderVisual();
        if (IsDocked)
        {
            UpdateEdgeTabVisual();
        }

        ApplyWin32OpacityAndClickThrough();

        if (showBadge)
        {
            if (enabled)
            {
                ShowStatusBadge(
                    customBadgeText ?? "鼠标穿透已开启 · Alt+F3 或托盘解除",
                    ClickThroughEnabledBadgeDuration);
            }
            else
            {
                ShowStatusBadge(
                    customBadgeText ?? "已解除穿透",
                    ClickThroughDisabledBadgeDuration);
            }
        }

        _callbacks?.ClickThroughStateChanged?.Invoke(this, enabled);
    }

    internal void HideForBatchVisibility()
    {
        if (_isClosed || _isBatchHidden)
        {
            return;
        }

        if (_isAnnotationEditMode)
        {
            ExitAnnotationEditMode(commitPending: true);
        }

        CloseMarkerEditor(commit: true);
        ExitRulerMode();
        DismissComparePrompt();

        if (!IsDocked && _hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actual))
        {
            _currentPhysicalBounds = actual;
        }

        _isBatchHidden = true;
        if (IsVisible)
        {
            Hide();
        }
    }

    internal void RestoreFromBatchVisibility()
    {
        if (_isClosed || !_isBatchHidden)
        {
            return;
        }

        _isBatchHidden = false;
        if (!IsDocked)
        {
            Present(activate: false);
        }
    }

    private void ApplyWin32OpacityAndClickThrough()
    {
        if (_hwnd == nint.Zero)
        {
            return;
        }

        EnsureLayeredStyleHook();
        _ = Win32WindowHelper.ApplyPinOpacityAndClickThrough(_hwnd, EffectiveAlphaByte, EffectiveWin32ClickThrough);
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
        bool effectiveClickThrough = EffectiveWin32ClickThrough;
        bool requireLayered = EffectiveAlphaByte < 255 || effectiveClickThrough;
        if (Win32WindowHelper.TryHandlePinLayeredStyleMessage(msg, wParam, lParam, requireLayered, effectiveClickThrough, out nint result))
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

    private void UpdateBorderVisual()
    {
        if (IsDocked)
        {
            FrameBorder.BorderBrush = _isClickThrough ? ClickThroughBorderBrush : EdgeTabBorderBrush;
            return;
        }

        if (_isAnnotationEditMode)
        {
            FrameBorder.BorderBrush = EditModeBorderBrush;
            return;
        }

        if (_isRulerMode)
        {
            FrameBorder.BorderBrush = RulerModeBorderBrush;
            return;
        }

        if (_isClickThrough)
        {
            FrameBorder.BorderBrush = ClickThroughBorderBrush;
            return;
        }

        if (_marker.Color != PinMarkerColor.None)
        {
            FrameBorder.BorderBrush = PinMarkerVisuals.GetAccentBrush(_marker.Color);
            return;
        }

        FrameBorder.BorderBrush = IsActive ? ActiveBorderBrush : InactiveBorderBrush;
    }

    private void SyncOpacityAndClickThroughMenuState()
    {
        Opacity100MenuItem.IsChecked = Math.Abs(_currentOpacity - 1.00) < 0.01;
        Opacity80MenuItem.IsChecked = Math.Abs(_currentOpacity - 0.80) < 0.01;
        Opacity60MenuItem.IsChecked = Math.Abs(_currentOpacity - 0.60) < 0.01;
        Opacity40MenuItem.IsChecked = Math.Abs(_currentOpacity - 0.40) < 0.01;
        Opacity20MenuItem.IsChecked = Math.Abs(_currentOpacity - 0.20) < 0.01;

        ClickThroughMenuItem.Header = _isClickThrough ? "关闭鼠标穿透" : "鼠标穿透";
        ClickThroughMenuItem.IsEnabled = !_isAnnotationEditMode;
    }

    private void CleanupClickThroughOnClose()
    {
        DetachLayeredStyleHook();

        if (_isClickThrough)
        {
            _isClickThrough = false;
            _opacityBeforeClickThrough = null;
            _callbacks?.ClickThroughStateChanged?.Invoke(this, false);
        }
    }

    private void OnOpacityPresetMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string raw } &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double level))
        {
            SetOpacity(level, showBadge: true);
        }
    }

    private void OnClickThroughMenuItemClick(object sender, RoutedEventArgs e)
    {
        ToggleClickThrough();
    }
}
