using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.App.Windows.Queue;

/// <summary>
/// 悬浮队列胶囊的零噪音自定义 CLI 动作入口（partial class）：
/// - 未配置任何匹配 Queue/Both 作用域的已启用动作时完全隐藏，0 视觉噪音；
/// - 全部动作按钮严格设置 Focusable=False，保持悬浮胶囊 WS_EX_NOACTIVATE 非抢焦点手感。
/// </summary>
public sealed partial class QueueDockWindow
{
    private readonly List<Button> _customActionButtons = [];

    internal bool IsCustomActionsRowVisible => CustomActionsRow.Visibility == Visibility.Visible;

    internal IReadOnlyList<Button> CustomActionButtons => _customActionButtons;

    public void SyncCustomActionButtons()
    {
        ClearCustomActionButtons();

        IReadOnlyList<CustomActionConfig> actions = _manager.GetAvailableQueueCustomActions();
        if (actions.Count == 0)
        {
            CustomActionsRow.Visibility = Visibility.Collapsed;
            return;
        }

        Style chipStyle = (Style)FindResource("DockChipButtonStyle");
        Geometry iconGeometry = (Geometry)FindResource("IconCustomActionGeometry");
        Style iconStyle = (Style)FindResource("VectorStrokeIcon16Style");

        for (int i = 0; i < actions.Count; i++)
        {
            CustomActionConfig action = actions[i];
            string displayLabel = string.IsNullOrWhiteSpace(action.Name) ? action.Executable : action.Name.Trim();

            System.Windows.Shapes.Path iconPath = new()
            {
                Data = iconGeometry,
                Style = iconStyle
            };
            Viewbox iconBox = new()
            {
                Width = 12,
                Height = 12,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false,
                Child = iconPath
            };
            TextBlock text = new()
            {
                Text = displayLabel,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 136,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            StackPanel contentPanel = new()
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            contentPanel.Children.Add(iconBox);
            contentPanel.Children.Add(text);

            Button button = new()
            {
                Style = chipStyle,
                Focusable = false,
                Margin = i + 1 < actions.Count ? new Thickness(0, 0, 5, 0) : new Thickness(0),
                ToolTip = $"自定义动作：{displayLabel}（按当前队列顺序执行）",
                Tag = action,
                Content = contentPanel
            };
            button.Click += OnCustomActionButtonClick;

            _customActionButtons.Add(button);
            CustomActionsPanel.Children.Add(button);
        }

        CustomActionsRow.Visibility = Visibility.Visible;
    }

    private void ClearCustomActionButtons()
    {
        for (int i = 0; i < _customActionButtons.Count; i++)
        {
            Button button = _customActionButtons[i];
            button.Click -= OnCustomActionButtonClick;
            button.Tag = null;
        }

        _customActionButtons.Clear();
        CustomActionsPanel.Children.Clear();
    }

    private void OnCustomActionButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CustomActionConfig action })
        {
            e.Handled = true;
            _manager.RequestRunCustomAction(action);
        }
    }

    private void OnCustomActionsScrollPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta != 0)
        {
            CustomActionsScrollViewer.ScrollToHorizontalOffset(
                CustomActionsScrollViewer.HorizontalOffset - (e.Delta * 0.5));
            e.Handled = true;
        }
    }
}
