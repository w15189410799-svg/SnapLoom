using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 活贴图轻量标记状态管理、左上角极简徽章呈现与右键子菜单联动（partial class）：
/// - 标记纯属桌面组织元信息，绝不参与 GetCompositeImageForOutput 输出合成；
/// - 未标记时严格 Collapsed 零视觉噪音，变化时实时同步收纳抽屉与工作台状态。
/// </summary>
public sealed partial class PinWindow
{
    private PinMarker _marker = PinMarker.Empty;

    public PinMarker Marker => _marker;

    internal bool IsMarkerBadgeVisible => PinMarkerBadge.Visibility == Visibility.Visible;

    internal string MarkerBadgeText => PinMarkerBadgeText.Text;

    internal MenuItem MarkerSubMenuItemControl => MarkerSubMenuItem;

    internal MenuItem MarkerEditMenuItemControl => MarkerEditMenuItem;

    internal MenuItem MarkerAutoNumberMenuItemControl => MarkerAutoNumberMenuItem;

    internal MenuItem MarkerClearNumberMenuItemControl => MarkerClearNumberMenuItem;

    internal MenuItem MarkerClearAllMenuItemControl => MarkerClearAllMenuItem;

    public void SetMarker(PinMarker marker, bool showBadge = true)
    {
        if (_isClosed)
        {
            return;
        }

        PinMarker normalized = (marker ?? PinMarker.Empty).Normalize();
        bool changed = !Equals(_marker, normalized);
        _marker = normalized;

        UpdateBorderVisual();
        UpdateMarkerBadgeVisual();
        SyncMarkerEditorFromExternalMarker(_marker);

        if (showBadge && !IsDocked)
        {
            if (_marker.IsEmpty)
            {
                ShowStatusBadge("已清除标记");
            }
            else
            {
                string label = _marker.FormatCompactLabel();
                string message = !string.IsNullOrEmpty(label)
                    ? $"已标记 {label}"
                    : $"已设色标 · {PinMarkerVisuals.GetDisplayName(_marker.Color)}";
                ShowStatusBadge(message);
            }
        }

        if (changed)
        {
            ExecuteCallbackSafely(() => _callbacks?.MarkerChanged?.Invoke(this));
        }
    }

    internal void ClearMarker(bool showBadge = true)
    {
        SetMarker(PinMarker.Empty, showBadge);
    }

    internal int AllocateNextMarkerNumberForSelf()
    {
        if (_callbacks?.AllocateNextMarkerNumber is not null)
        {
            return Math.Clamp(_callbacks.AllocateNextMarkerNumber(), PinMarker.MinNumber, PinMarker.MaxNumber);
        }

        return PinMarkerHelper.AllocateNextNumber([_marker]);
    }

    private void ApplyRestoredMarker(PinMarker? marker)
    {
        _marker = (marker ?? PinMarker.Empty).Normalize();
        UpdateMarkerBadgeVisual();
    }

    private void UpdateMarkerBadgeVisual()
    {
        if (_marker.IsEmpty ||
            IsDocked ||
            _isAnnotationEditMode ||
            _isRulerMode ||
            _isThumbnailCollapsed)
        {
            PinMarkerBadge.Visibility = Visibility.Collapsed;
            return;
        }

        bool hasColor = _marker.Color != PinMarkerColor.None;
        string compactLabel = _marker.FormatCompactLabel();
        bool hasText = !string.IsNullOrEmpty(compactLabel);

        if (hasColor)
        {
            PinMarkerBadgeDot.Fill = PinMarkerVisuals.GetAccentBrush(_marker.Color);
            PinMarkerBadgeDot.Visibility = Visibility.Visible;
        }
        else
        {
            PinMarkerBadgeDot.Visibility = Visibility.Collapsed;
        }

        if (hasText)
        {
            PinMarkerBadgeText.Text = compactLabel;
            PinMarkerBadgeText.Visibility = Visibility.Visible;
            PinMarkerBadgeText.Margin = hasColor ? new Thickness(5, 0, 0, 0) : new Thickness(0);
            PinMarkerBadge.Padding = new Thickness(7, 2.5, 7, 2.5);
        }
        else
        {
            PinMarkerBadgeText.Text = string.Empty;
            PinMarkerBadgeText.Visibility = Visibility.Collapsed;
            PinMarkerBadge.Padding = new Thickness(5, 4, 5, 4);
        }

        PinMarkerBadge.BorderBrush = PinMarkerVisuals.GetBadgeBorderBrush(_marker.Color);
        UpdateMarkerBadgeMaxWidth();
        PinMarkerBadge.Visibility = Visibility.Visible;
    }

    private void UpdateMarkerBadgeMaxWidth()
    {
        double logicalWidth = Width > 0 ? Width : ActualWidth;
        if (logicalWidth > 0)
        {
            PinMarkerBadge.MaxWidth = Math.Max(26.0, logicalWidth - 40.0);
        }
    }

    private void SyncMarkerMenuState()
    {
        bool canOpenInlineEditor = !IsDocked && !_isAnnotationEditMode && !_isRulerMode;
        MarkerEditMenuItem.IsEnabled = canOpenInlineEditor;

        MarkerColorBlueMenuItem.IsChecked = _marker.Color == PinMarkerColor.Blue;
        MarkerColorGreenMenuItem.IsChecked = _marker.Color == PinMarkerColor.Green;
        MarkerColorAmberMenuItem.IsChecked = _marker.Color == PinMarkerColor.Amber;
        MarkerColorRedMenuItem.IsChecked = _marker.Color == PinMarkerColor.Red;
        MarkerColorPurpleMenuItem.IsChecked = _marker.Color == PinMarkerColor.Purple;
        MarkerColorCyanMenuItem.IsChecked = _marker.Color == PinMarkerColor.Cyan;
        MarkerColorNoneMenuItem.IsChecked = _marker.Color == PinMarkerColor.None;

        MarkerAutoNumberMenuItem.Header = _marker.Number.HasValue
            ? string.Format(CultureInfo.InvariantCulture, "自动分配序号 (当前 #{0})", _marker.Number.Value)
            : "自动分配序号";
        MarkerClearNumberMenuItem.IsEnabled = _marker.Number.HasValue;
        MarkerClearAllMenuItem.IsEnabled = !_marker.IsEmpty;
    }

    private void OnMarkerEditMenuItemClick(object sender, RoutedEventArgs e)
    {
        OpenMarkerEditor();
    }

    private void OnMarkerColorMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string raw } &&
            Enum.TryParse(raw, ignoreCase: true, out PinMarkerColor color))
        {
            SetMarker(_marker with { Color = color }, showBadge: true);
        }
    }

    private void OnMarkerAutoNumberMenuItemClick(object sender, RoutedEventArgs e)
    {
        int nextNumber = AllocateNextMarkerNumberForSelf();
        SetMarker(_marker with { Number = nextNumber }, showBadge: true);
    }

    private void OnMarkerClearNumberMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (_marker.Number.HasValue)
        {
            SetMarker(_marker with { Number = null }, showBadge: true);
        }
    }

    private void OnMarkerClearAllMenuItemClick(object sender, RoutedEventArgs e)
    {
        ClearMarker(showBadge: true);
    }
}
