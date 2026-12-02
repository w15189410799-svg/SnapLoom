using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图右键“对比其他贴图”菜单状态同步与动态子菜单项清理（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private int _compareMenuGeneration;

    private void SyncCompareMenuState()
    {
        _compareMenuGeneration++;
        ClearCompareSubMenuItems();

        IReadOnlyList<PinCompareMenuOption> candidates = _callbacks?.GetCompareCandidates?.Invoke(this) ?? [];
        if (candidates.Count == 0)
        {
            ComparePinsMenuItem.Visibility = Visibility.Visible;
            ComparePinsMenuItem.Header = "对比其他贴图 (需 ≥ 2 张)";
            ComparePinsMenuItem.IsEnabled = false;
            ComparePinsMenuItem.Tag = null;
            ComparePinsSubMenuItem.Visibility = Visibility.Collapsed;
            return;
        }

        if (candidates.Count == 1)
        {
            ComparePinsMenuItem.Visibility = Visibility.Visible;
            ComparePinsMenuItem.Header = "对比其他贴图";
            ComparePinsMenuItem.IsEnabled = true;
            ComparePinsMenuItem.Tag = new WeakReference<PinWindow>(candidates[0].Target);
            ComparePinsSubMenuItem.Visibility = Visibility.Collapsed;
            return;
        }

        ComparePinsMenuItem.Visibility = Visibility.Collapsed;
        ComparePinsMenuItem.Tag = null;
        ComparePinsSubMenuItem.Visibility = Visibility.Visible;
        ComparePinsSubMenuItem.IsEnabled = true;

        Style? itemStyle = TryFindResource("PinMenuItemStyle") as Style;
        for (int i = 0; i < candidates.Count; i++)
        {
            PinCompareMenuOption option = candidates[i];
            MenuItem subItem = new()
            {
                Header = option.DisplayLabel,
                Tag = new WeakReference<PinWindow>(option.Target)
            };
            if (itemStyle is not null)
            {
                subItem.Style = itemStyle;
            }

            subItem.Click += OnCompareSubMenuCandidateClick;
            _ = ComparePinsSubMenuItem.Items.Add(subItem);
        }
    }

    private void ScheduleClearCompareSubMenuItems()
    {
        int generation = _compareMenuGeneration;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (!_isClosed && !PinContextMenu.IsOpen && _compareMenuGeneration == generation)
                {
                    ClearCompareSubMenuItems();
                }
            }));
    }

    private void ClearCompareSubMenuItems()
    {
        for (int i = 0; i < ComparePinsSubMenuItem.Items.Count; i++)
        {
            if (ComparePinsSubMenuItem.Items[i] is MenuItem item)
            {
                item.Click -= OnCompareSubMenuCandidateClick;
                item.Tag = null;
            }
        }

        ComparePinsSubMenuItem.Items.Clear();
        ComparePinsMenuItem.Tag = null;
    }

    private void OnComparePinsMenuItemClick(object sender, RoutedEventArgs e)
    {
        PinWindow? target = ComparePinsMenuItem.Tag is WeakReference<PinWindow> weak && weak.TryGetTarget(out PinWindow? resolved)
            ? resolved
            : null;
        RequestCompareWithOtherPin(target);
    }

    private void OnCompareSubMenuCandidateClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: WeakReference<PinWindow> weak } && weak.TryGetTarget(out PinWindow? target))
        {
            RequestCompareWithOtherPin(target);
        }
    }
}
