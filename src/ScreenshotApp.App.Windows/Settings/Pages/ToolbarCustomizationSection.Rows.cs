using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ScreenshotApp.Core.Configuration;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class ToolbarCustomizationSection
{
    private void RebuildItemsList()
    {
        ClearDragState();
        DetachAllRowHandlers();
        ItemsListPanel.Children.Clear();

        IReadOnlyList<OverlayToolbarItemEntry> entries = _preferences.GetGroupItems(_activeGroup);
        Style? orderButtonStyle = TryFindResource("ToolbarRowOrderButtonStyle") as Style;
        Style? toggleStyle = TryFindResource("SettingsToggleSwitchStyle") as Style;

        for (int i = 0; i < entries.Count; i++)
        {
            OverlayToolbarItemEntry entry = entries[i];
            if (!OverlayToolbarCatalog.TryGetDescriptor(entry.Id, out OverlayToolbarItemDescriptor descriptor))
            {
                continue;
            }

            ToolbarRowControls row = BuildRowControls(
                entry,
                descriptor,
                index: i,
                totalCount: entries.Count,
                orderButtonStyle,
                toggleStyle);

            _rowControls.Add(row);
            _ = ItemsListPanel.Children.Add(row.OuterHost);
        }
    }

    private ToolbarRowControls BuildRowControls(
        OverlayToolbarItemEntry entry,
        OverlayToolbarItemDescriptor descriptor,
        int index,
        int totalCount,
        Style? orderButtonStyle,
        Style? toggleStyle)
    {
        double contentOpacity = entry.Visible ? 1.0 : 0.48;

        Border topIndicator = new()
        {
            Height = 2,
            Margin = new Thickness(6, 1, 6, 1),
            CornerRadius = new CornerRadius(1),
            Background = DropIndicatorBrush,
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false
        };

        Border bottomIndicator = new()
        {
            Height = 2,
            Margin = new Thickness(6, 1, 6, 1),
            CornerRadius = new CornerRadius(1),
            Background = DropIndicatorBrush,
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false
        };

        Grid rowGrid = new();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Border gripHost = new()
        {
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeNS,
            ToolTip = "按住拖动调整顺序",
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = new Path
            {
                Data = GripDotsGeometry,
                Fill = GripBrush,
                Width = 12,
                Height = 14,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            }
        };
        Grid.SetColumn(gripHost, 0);
        _ = rowGrid.Children.Add(gripHost);

        Path iconPath = CreateVectorIconPath(entry.Id, contentOpacity);
        Grid.SetColumn(iconPath, 1);
        _ = rowGrid.Children.Add(iconPath);

        StackPanel labelPanel = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0)
        };
        _ = labelPanel.Children.Add(new TextBlock
        {
            Text = descriptor.DisplayName,
            Foreground = PrimaryTextBrush,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = contentOpacity
        });

        _ = labelPanel.Children.Add(new Border
        {
            Background = ShortcutBgBrush,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = contentOpacity,
            Child = new TextBlock
            {
                Text = descriptor.ShortcutHint,
                Foreground = ShortcutFgBrush,
                FontFamily = new FontFamily("Consolas, Segoe UI"),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        if (descriptor.IsRequired)
        {
            _ = labelPanel.Children.Add(new Border
            {
                Background = RequiredBadgeBgBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "必显",
                    Foreground = RequiredBadgeFgBrush,
                    FontSize = 10,
                    FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        Grid.SetColumn(labelPanel, 2);
        _ = rowGrid.Children.Add(labelPanel);

        Button moveUpButton = new()
        {
            Content = "↑",
            Style = orderButtonStyle,
            ToolTip = "上移一位",
            IsEnabled = index > 0,
            Tag = entry.Id
        };
        moveUpButton.Click += OnMoveUpButtonClick;

        Button moveDownButton = new()
        {
            Content = "↓",
            Style = orderButtonStyle,
            ToolTip = "下移一位",
            IsEnabled = index < totalCount - 1,
            Tag = entry.Id
        };
        moveDownButton.Click += OnMoveDownButtonClick;

        CheckBox visibilityToggle = new()
        {
            Style = toggleStyle,
            Margin = new Thickness(6, 0, 0, 0),
            IsChecked = entry.Visible,
            IsEnabled = !descriptor.IsRequired,
            ToolTip = descriptor.IsRequired
                ? "复制为核心输出项，始终保持显示（可自由调整顺序）"
                : "切换此按钮在截图浮窗工具栏中是否显示",
            Tag = entry.Id
        };
        visibilityToggle.Checked += OnVisibilityToggleChanged;
        visibilityToggle.Unchecked += OnVisibilityToggleChanged;

        StackPanel controlsPanel = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        _ = controlsPanel.Children.Add(moveUpButton);
        _ = controlsPanel.Children.Add(moveDownButton);
        _ = controlsPanel.Children.Add(visibilityToggle);
        Grid.SetColumn(controlsPanel, 3);
        _ = rowGrid.Children.Add(controlsPanel);

        Border rowBorder = new()
        {
            Height = 36,
            Background = RowBgBrush,
            BorderBrush = RowBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 0, 10, 0),
            Tag = entry.Id,
            Child = rowGrid
        };
        AttachRowDragHandlers(rowBorder);

        Grid outerHost = new();
        outerHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(topIndicator, 0);
        Grid.SetRow(rowBorder, 1);
        Grid.SetRow(bottomIndicator, 2);
        _ = outerHost.Children.Add(topIndicator);
        _ = outerHost.Children.Add(rowBorder);
        _ = outerHost.Children.Add(bottomIndicator);

        return new ToolbarRowControls
        {
            Id = entry.Id,
            RowIndex = index,
            OuterHost = outerHost,
            RowBorder = rowBorder,
            TopDropIndicator = topIndicator,
            BottomDropIndicator = bottomIndicator,
            MoveUpButton = moveUpButton,
            MoveDownButton = moveDownButton,
            VisibilityToggle = visibilityToggle
        };
    }

    private void DetachAllRowHandlers()
    {
        for (int i = 0; i < _rowControls.Count; i++)
        {
            ToolbarRowControls row = _rowControls[i];
            row.MoveUpButton.Click -= OnMoveUpButtonClick;
            row.MoveDownButton.Click -= OnMoveDownButtonClick;
            row.VisibilityToggle.Checked -= OnVisibilityToggleChanged;
            row.VisibilityToggle.Unchecked -= OnVisibilityToggleChanged;
            DetachRowDragHandlers(row.RowBorder);
        }

        _rowControls.Clear();
    }

    private void OnMoveUpButtonClick(object sender, RoutedEventArgs e)
    {
        if (_isBinding || sender is not Button { Tag: OverlayToolbarItemId id })
        {
            return;
        }

        CommitPreferences(_preferences.MoveItem(_activeGroup, id, -1));
    }

    private void OnMoveDownButtonClick(object sender, RoutedEventArgs e)
    {
        if (_isBinding || sender is not Button { Tag: OverlayToolbarItemId id })
        {
            return;
        }

        CommitPreferences(_preferences.MoveItem(_activeGroup, id, 1));
    }

    private void OnVisibilityToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding || sender is not CheckBox { Tag: OverlayToolbarItemId id } toggle)
        {
            return;
        }

        CommitPreferences(_preferences.SetItemVisible(id, toggle.IsChecked == true));
    }
}
