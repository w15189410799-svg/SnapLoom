using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层主工具条的零噪音自定义 CLI 动作入口（partial class）：
/// - 未配置任何匹配单图作用域的已启用动作时，入口完全隐藏（Visibility.Collapsed），对默认用户 0 视觉噪音；
/// - 仅配置 1 个动作时点击直接执行；配置多个动作时弹出深色紧凑选择菜单。
/// </summary>
public sealed partial class OverlayWindow
{
    private ContextMenu? _customActionsPopupMenu;
    private int _customActionsMenuGeneration;

    internal bool IsCustomActionEntryVisible => CustomActionsExtensionHost.Visibility == Visibility.Visible;

    internal Button CustomActionsButtonControl => CustomActionsButton;

    internal ContextMenu? CustomActionsPopupMenuForTesting => _customActionsPopupMenu;

    private void SyncCustomActionsToolbarState()
    {
        IReadOnlyList<CustomActionConfig> actions = _coordinator.GetAvailableSingleCustomActions();
        if (actions.Count == 0)
        {
            CloseCustomActionsPopupMenu();
            CustomActionsExtensionHost.Visibility = Visibility.Collapsed;
            UpdateToolbarGroupDividerVisibility();
            return;
        }

        CustomActionsExtensionHost.Visibility = Visibility.Visible;
        UpdateToolbarGroupDividerVisibility();
        CustomActionsButton.ToolTip = actions.Count == 1
            ? $"自定义动作：{FormatActionLabel(actions[0])}"
            : string.Create(CultureInfo.InvariantCulture, $"自定义动作 ({actions.Count})");
    }

    private void OnCustomActionsButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ExecuteUiActionSafely(() =>
        {
            IReadOnlyList<CustomActionConfig> actions = _coordinator.GetAvailableSingleCustomActions();
            if (actions.Count == 0)
            {
                CustomActionsExtensionHost.Visibility = Visibility.Collapsed;
                UpdateToolbarGroupDividerVisibility();
                return;
            }

            if (actions.Count == 1)
            {
                _coordinator.HandleRunCustomAction(actions[0]);
                return;
            }

            OpenCustomActionsPopupMenu(actions);
        });
    }

    private void OpenCustomActionsPopupMenu(IReadOnlyList<CustomActionConfig> actions)
    {
        CloseCustomActionsPopupMenu();
        _customActionsMenuGeneration++;

        ContextMenu menu = new()
        {
            PlacementTarget = CustomActionsButton,
            Placement = PlacementMode.Bottom,
            Background = new SolidColorBrush(Color.FromArgb(0xF4, 0x18, 0x1C, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4)
        };

        if (TryFindResource("OverlayDarkContextMenuStyle") is Style menuStyle)
        {
            menu.Style = menuStyle;
        }

        Style? itemStyle = TryFindResource("OverlayDarkMenuItemStyle") as Style;
        for (int i = 0; i < actions.Count; i++)
        {
            CustomActionConfig action = actions[i];
            MenuItem item = new()
            {
                Header = FormatActionLabel(action),
                Tag = action
            };
            if (itemStyle is not null)
            {
                item.Style = itemStyle;
            }

            item.Click += OnCustomActionMenuItemClick;
            _ = menu.Items.Add(item);
        }

        menu.Closed += OnCustomActionsPopupMenuClosed;
        _customActionsPopupMenu = menu;
        menu.IsOpen = true;
    }

    private void OnCustomActionMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: CustomActionConfig action })
        {
            CloseCustomActionsPopupMenu();
            ExecuteUiActionSafely(() => _coordinator.HandleRunCustomAction(action));
        }
    }

    private void OnCustomActionsPopupMenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu closedMenu && ReferenceEquals(closedMenu, _customActionsPopupMenu))
        {
            // WPF 点击 ContextMenu 子项时 Closed 先于 DispatcherPriority.Render 的 MenuItem.Click 触发，
            // 必须延后至 Background 优先级再解绑与清空，避免在 Click 执行前销毁 Tag/事件处理器。
            int generation = _customActionsMenuGeneration;
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    if (ReferenceEquals(_customActionsPopupMenu, closedMenu) &&
                        !closedMenu.IsOpen &&
                        _customActionsMenuGeneration == generation)
                    {
                        DetachCustomActionsPopupMenu();
                    }
                }));
        }
    }

    private void CloseCustomActionsPopupMenu()
    {
        _customActionsMenuGeneration++;
        if (_customActionsPopupMenu is null)
        {
            return;
        }

        _customActionsPopupMenu.IsOpen = false;
        DetachCustomActionsPopupMenu();
    }

    private void DetachCustomActionsPopupMenu()
    {
        if (_customActionsPopupMenu is null)
        {
            return;
        }

        _customActionsPopupMenu.Closed -= OnCustomActionsPopupMenuClosed;
        for (int i = 0; i < _customActionsPopupMenu.Items.Count; i++)
        {
            if (_customActionsPopupMenu.Items[i] is MenuItem item)
            {
                item.Click -= OnCustomActionMenuItemClick;
                item.Tag = null;
            }
        }

        _customActionsPopupMenu.Items.Clear();
        _customActionsPopupMenu = null;
    }

    private static string FormatActionLabel(CustomActionConfig action)
    {
        return string.IsNullOrWhiteSpace(action.Name) ? action.Executable : action.Name.Trim();
    }
}
