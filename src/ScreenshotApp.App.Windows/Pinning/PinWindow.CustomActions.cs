using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 活贴图右键零噪音自定义 CLI 动作入口（partial class）：
/// - 未配置任何匹配 Single/Both 的已启用动作时，菜单项完全隐藏（Visibility.Collapsed），0 视觉噪音；
/// - 触发时通过 GetCompositeImageForOutput(commitPendingIfEditing: true) 烘焙贴图最新非破坏性标注后执行。
/// </summary>
public sealed partial class PinWindow
{
    private int _customActionMenuGeneration;

    internal bool IsCustomActionMenuEntryVisible =>
        CustomActionSingleMenuItem.Visibility == Visibility.Visible ||
        CustomActionsSubMenuItem.Visibility == Visibility.Visible;

    internal MenuItem CustomActionSingleMenuItemControl => CustomActionSingleMenuItem;

    internal MenuItem CustomActionsSubMenuItemControl => CustomActionsSubMenuItem;

    internal void ExecuteCustomAction(CustomActionConfig action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (_isClosed || _callbacks?.RequestRunCustomAction is null)
        {
            return;
        }

        CapturedImage composite = GetCompositeImageForOutput(commitPendingIfEditing: true);
        ShowStatusBadge("正在执行...");
        ExecuteCallbackSafely(() => _callbacks.RequestRunCustomAction(this, action, composite));
    }

    internal void NotifyCustomActionFeedback(string message)
    {
        if (_isClosed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        void Apply()
        {
            if (!_isClosed)
            {
                ShowStatusBadge(message);
            }
        }

        if (Dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(Apply);
        }
    }

    private void SyncCustomActionsMenuState()
    {
        _customActionMenuGeneration++;
        ClearCustomActionSubMenuItems();

        IReadOnlyList<CustomActionConfig> raw = _callbacks?.GetSingleCustomActions?.Invoke() ?? [];
        List<CustomActionConfig> available = [];
        for (int i = 0; i < raw.Count; i++)
        {
            CustomActionConfig? action = raw[i];
            if (action is not null && action.Enabled && action.SupportsSingle)
            {
                available.Add(action);
            }
        }

        if (available.Count == 0 || _callbacks?.RequestRunCustomAction is null)
        {
            CustomActionSingleMenuItem.Visibility = Visibility.Collapsed;
            CustomActionSingleMenuItem.Tag = null;
            CustomActionsSubMenuItem.Visibility = Visibility.Collapsed;
            return;
        }

        if (available.Count == 1)
        {
            CustomActionConfig single = available[0];
            CustomActionSingleMenuItem.Header = $"自定义动作：{FormatCustomActionMenuLabel(single)}";
            CustomActionSingleMenuItem.Tag = single;
            CustomActionSingleMenuItem.IsEnabled = !_isClosed;
            CustomActionSingleMenuItem.Visibility = Visibility.Visible;
            CustomActionsSubMenuItem.Visibility = Visibility.Collapsed;
            return;
        }

        CustomActionSingleMenuItem.Visibility = Visibility.Collapsed;
        CustomActionSingleMenuItem.Tag = null;
        CustomActionsSubMenuItem.Header = "自定义动作";
        CustomActionsSubMenuItem.IsEnabled = !_isClosed;
        CustomActionsSubMenuItem.Visibility = Visibility.Visible;

        Style? itemStyle = TryFindResource("PinMenuItemStyle") as Style;
        for (int i = 0; i < available.Count; i++)
        {
            CustomActionConfig action = available[i];
            MenuItem subItem = new()
            {
                Header = FormatCustomActionMenuLabel(action),
                Tag = action
            };
            if (itemStyle is not null)
            {
                subItem.Style = itemStyle;
            }

            subItem.Click += OnCustomActionSubMenuItemClick;
            _ = CustomActionsSubMenuItem.Items.Add(subItem);
        }
    }

    private void ScheduleClearCustomActionSubMenuItems()
    {
        int generation = _customActionMenuGeneration;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (!_isClosed && !PinContextMenu.IsOpen && _customActionMenuGeneration == generation)
                {
                    ClearCustomActionSubMenuItems();
                }
            }));
    }

    private void ClearCustomActionSubMenuItems()
    {
        for (int i = 0; i < CustomActionsSubMenuItem.Items.Count; i++)
        {
            if (CustomActionsSubMenuItem.Items[i] is MenuItem item)
            {
                item.Click -= OnCustomActionSubMenuItemClick;
                item.Tag = null;
            }
        }

        CustomActionsSubMenuItem.Items.Clear();
        CustomActionSingleMenuItem.Tag = null;
    }

    private void OnCustomActionSingleMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (CustomActionSingleMenuItem.Tag is CustomActionConfig action)
        {
            ExecuteCustomAction(action);
        }
    }

    private void OnCustomActionSubMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: CustomActionConfig action })
        {
            ExecuteCustomAction(action);
        }
    }

    private static string FormatCustomActionMenuLabel(CustomActionConfig action)
    {
        return string.IsNullOrWhiteSpace(action.Name) ? action.Executable : action.Name.Trim();
    }
}
