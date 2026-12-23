using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Tray;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Tray;

/// <summary>
/// 按需懒创建、失焦或点选即彻底销毁的 Win11 现代深色带图标托盘右键浮窗（0 第三方依赖，静默常驻 0.00 MB）。
/// </summary>
public sealed partial class TrayContextMenuWindow : Window
{
    internal const double RowHeightDip = 28.0;
    internal const double OuterPaddingDip = 4.0;
    internal const double MaxMenuWidthDip = 248.0;
    internal const double SubMenuMaxMenuWidthDip = 360.0;

    internal static readonly SolidColorBrush HoverRowBrush = CreateFrozenBrush(0x14, 0xFF, 0xFF, 0xFF);
    internal static readonly SolidColorBrush DangerHoverRowBrush = CreateFrozenBrush(0x22, 0xEF, 0x44, 0x44);
    internal static readonly SolidColorBrush DefaultTextBrush = CreateFrozenBrush(0xFF, 0xEC, 0xEC, 0xF0);
    internal static readonly SolidColorBrush HoverTextBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF, 0xFF);
    internal static readonly SolidColorBrush DangerIdleTextBrush = CreateFrozenBrush(0xFF, 0xD4, 0xD4, 0xDC);
    internal static readonly SolidColorBrush DangerHoverTextBrush = CreateFrozenBrush(0xFF, 0xFC, 0xA5, 0xA5);
    internal static readonly SolidColorBrush DefaultIconBrush = CreateFrozenBrush(0xFF, 0xA1, 0xA1, 0xAA);
    internal static readonly SolidColorBrush HoverIconBrush = CreateFrozenBrush(0xFF, 0xF4, 0xF4, 0xF6);
    internal static readonly SolidColorBrush CheckedIconBrush = CreateFrozenBrush(0xFF, 0x64, 0x90, 0xF8);
    internal static readonly SolidColorBrush DangerIdleIconBrush = CreateFrozenBrush(0xFF, 0xA1, 0xA1, 0xAA);
    private static readonly SolidColorBrush ShortcutTextBrush = CreateFrozenBrush(0xFF, 0x67, 0x67, 0x73);
    private static readonly SolidColorBrush ChevronBrush = CreateFrozenBrush(0xFF, 0x85, 0x85, 0x93);
    private static readonly SolidColorBrush SeparatorBrush = CreateFrozenBrush(0x0E, 0xFF, 0xFF, 0xFF);

    private static readonly TimeSpan SubMenuHoverDelay = TimeSpan.FromMilliseconds(140);

    private readonly IReadOnlyList<TrayMenuItem> _items;
    private readonly Action<Exception>? _callbackExceptionHandler;
    private readonly TrayContextMenuWindow? _parentMenu;
    private readonly double _maxMenuWidthDip;
    private readonly List<MenuRowEntry> _rows = [];
    private readonly DispatcherTimer _subMenuOpenTimer;
    private readonly DispatcherTimer _subMenuCloseTimer;

    private MonitorInfo? _targetMonitor;
    private TrayContextMenuWindow? _activeSubMenu;
    private int _activeSubMenuRowIndex = -1;
    private int _pendingSubMenuRowIndex = -1;
    private int _highlightedIndex = -1;
    private int _separatorCount;
    private PixelRect _lastPhysicalBounds;
    private bool _isClosingTree;
    private bool _isClosed;

    public TrayContextMenuWindow(
        IReadOnlyList<TrayMenuItem> items,
        Action<Exception>? callbackExceptionHandler = null)
        : this(items, callbackExceptionHandler, parentMenu: null)
    {
    }

    private TrayContextMenuWindow(
        IReadOnlyList<TrayMenuItem> items,
        Action<Exception>? callbackExceptionHandler,
        TrayContextMenuWindow? parentMenu)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items;
        _callbackExceptionHandler = callbackExceptionHandler;
        _parentMenu = parentMenu;
        _maxMenuWidthDip = parentMenu is null ? MaxMenuWidthDip : SubMenuMaxMenuWidthDip;

        _subMenuOpenTimer = new DispatcherTimer { Interval = SubMenuHoverDelay };
        _subMenuOpenTimer.Tick += OnSubMenuOpenTimerTick;

        _subMenuCloseTimer = new DispatcherTimer { Interval = SubMenuHoverDelay };
        _subMenuCloseTimer.Tick += OnSubMenuCloseTimerTick;

        InitializeComponent();
        MenuFrameBorder.MaxWidth = _maxMenuWidthDip;
        BuildMenuRows();
    }

    internal int RowCount => _rows.Count;

    internal int SeparatorCount => _separatorCount;

    internal int HighlightedIndex => _highlightedIndex;

    internal TrayContextMenuWindow? ActiveSubMenu => _activeSubMenu;

    internal PixelRect LastPhysicalBounds => _lastPhysicalBounds;

    internal bool IsClosed => _isClosed;

    internal IReadOnlyList<MenuRowEntry> Rows => _rows;

    public void ShowAtPhysicalPoint(int cursorPhysicalX, int cursorPhysicalY, IMonitorService monitorService)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        if (_isClosed)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = monitorService.GetMonitors();
        MonitorInfo targetMonitor = TrayMenuPlacementMath.ResolveTargetMonitor(cursorPhysicalX, cursorPhysicalY, monitors);
        ShowAtMonitorCore(
            targetMonitor,
            computeBounds: (physW, physH, monitor) =>
                TrayMenuPlacementMath.ComputeRootMenuBounds(cursorPhysicalX, cursorPhysicalY, physW, physH, monitor),
            activate: true);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == nint.Zero)
        {
            return;
        }

        Win32WindowHelper.ApplyOverlayToolWindowStyle(hwnd);
        _ = Win32WindowHelper.TryApplyImmersiveDarkMode(hwnd, enabled: true);
        _ = Win32WindowHelper.TryApplyRoundedCorners(hwnd, smallRadius: false);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_isClosed || _isClosingTree)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            TrayContextMenuWindow root = GetRootMenu();
            if (!root._isClosed && !root._isClosingTree && !root.IsFocusWithinMenuTree())
            {
                root.CloseEntireMenuTree();
            }
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _subMenuOpenTimer.Stop();
        _subMenuOpenTimer.Tick -= OnSubMenuOpenTimerTick;
        _subMenuCloseTimer.Stop();
        _subMenuCloseTimer.Tick -= OnSubMenuCloseTimerTick;

        CloseActiveSubMenu();

        for (int i = 0; i < _rows.Count; i++)
        {
            Border rowBorder = _rows[i].Container;
            rowBorder.MouseEnter -= OnRowMouseEnter;
            rowBorder.MouseLeave -= OnRowMouseLeave;
            rowBorder.MouseLeftButtonUp -= OnRowMouseLeftButtonUp;
        }

        _rows.Clear();
        ItemsStackPanel.Children.Clear();
        Content = null;
        base.OnClosed(e);
    }

    private void ShowAtMonitorCore(
        MonitorInfo targetMonitor,
        Func<int, int, MonitorInfo, PixelRect> computeBounds,
        bool activate)
    {
        _targetMonitor = targetMonitor;

        MenuFrameBorder.Measure(new Size(_maxMenuWidthDip, 1200));
        Size measured = MenuFrameBorder.DesiredSize;
        int initialPhysW = Math.Max(1, DpiScaleMath.ToPhysicalPixel(measured.Width, targetMonitor.ScaleX));
        int initialPhysH = Math.Max(1, DpiScaleMath.ToPhysicalPixel(measured.Height, targetMonitor.ScaleY));
        PixelRect initialBounds = computeBounds(initialPhysW, initialPhysH, targetMonitor);

        WindowInteropHelper helper = new(this);
        nint hwnd = helper.EnsureHandle();
        _ = Win32WindowHelper.PositionWindowHidden(hwnd, initialBounds);

        ShowActivated = activate;
        Show();
        UpdateLayout();

        double actualW = ActualWidth > 0 ? ActualWidth : measured.Width;
        double actualH = ActualHeight > 0 ? ActualHeight : measured.Height;
        int finalPhysW = Math.Max(1, DpiScaleMath.ToPhysicalPixel(actualW, targetMonitor.ScaleX));
        int finalPhysH = Math.Max(1, DpiScaleMath.ToPhysicalPixel(actualH, targetMonitor.ScaleY));
        PixelRect finalBounds = computeBounds(finalPhysW, finalPhysH, targetMonitor);
        _lastPhysicalBounds = finalBounds;

        _ = Win32WindowHelper.SetTopmostPhysicalBounds(hwnd, finalBounds, activate: activate);
        if (activate)
        {
            _ = Activate();
            _ = Focus();
        }
    }

    private void BuildMenuRows()
    {
        bool previousWasSeparator = true;

        for (int i = 0; i < _items.Count; i++)
        {
            TrayMenuItem item = _items[i];
            if (item.IsSeparator)
            {
                if (previousWasSeparator)
                {
                    continue;
                }

                ItemsStackPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = SeparatorBrush,
                    Margin = new Thickness(8, 3, 8, 3),
                    IsHitTestVisible = false
                });
                _separatorCount++;
                previousWasSeparator = true;
                continue;
            }

            previousWasSeparator = false;
            int rowIndex = _rows.Count;
            bool hasSubMenu = item.Children.Count > 0;
            MenuRowEntry entry = CreateRowEntry(item, rowIndex, hasSubMenu);
            _rows.Add(entry);
            ItemsStackPanel.Children.Add(entry.Container);
        }

        // 移除尾部多余分隔线
        if (ItemsStackPanel.Children.Count > 0 && previousWasSeparator && _separatorCount > 0)
        {
            ItemsStackPanel.Children.RemoveAt(ItemsStackPanel.Children.Count - 1);
            _separatorCount--;
        }
    }

    private MenuRowEntry CreateRowEntry(TrayMenuItem item, int rowIndex, bool hasSubMenu)
    {
        Grid grid = new();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(21) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Path? iconPath = CreateRowIconPath(item);
        if (iconPath is not null)
        {
            Grid.SetColumn(iconPath, 0);
            grid.Children.Add(iconPath);
        }

        TextBlock titleText = new()
        {
            Text = item.Text,
            FontSize = 12,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = item.IsDanger ? DangerIdleTextBrush : DefaultTextBrush,
            IsHitTestVisible = false
        };
        Grid.SetColumn(titleText, 1);
        grid.Children.Add(titleText);

        if (hasSubMenu)
        {
            if (TryFindResource("IconChevronRightGeometry") is Geometry chevronGeo)
            {
                Path chevron = new()
                {
                    Data = chevronGeo,
                    Width = 10,
                    Height = 10,
                    Stretch = Stretch.Uniform,
                    Stroke = ChevronBrush,
                    StrokeThickness = 1.35,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Margin = new Thickness(12, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false
                };
                Grid.SetColumn(chevron, 2);
                grid.Children.Add(chevron);
            }
        }
        else if (!string.IsNullOrEmpty(item.ShortcutText))
        {
            TextBlock shortcutText = new()
            {
                Text = item.ShortcutText,
                FontSize = 11,
                Foreground = ShortcutTextBrush,
                Margin = new Thickness(14, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            Grid.SetColumn(shortcutText, 2);
            grid.Children.Add(shortcutText);
        }

        Border container = new()
        {
            Height = RowHeightDip,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 0, 8, 0),
            Background = Brushes.Transparent,
            Cursor = item.IsEnabled ? Cursors.Hand : Cursors.Arrow,
            Opacity = item.IsEnabled ? 1.0 : 0.42,
            SnapsToDevicePixels = true,
            Tag = rowIndex,
            Child = grid
        };

        container.MouseEnter += OnRowMouseEnter;
        container.MouseLeave += OnRowMouseLeave;
        container.MouseLeftButtonUp += OnRowMouseLeftButtonUp;
        return new MenuRowEntry(rowIndex, item, container, titleText, iconPath, hasSubMenu);
    }

    private Path? CreateRowIconPath(TrayMenuItem item)
    {
        string? resolvedKey = item.IsChecked ? "IconCheckmarkGeometry" : item.IconKey;
        if (string.IsNullOrEmpty(resolvedKey) || TryFindResource(resolvedKey) is not Geometry geometry)
        {
            return null;
        }

        Brush stroke = item.IsChecked
            ? CheckedIconBrush
            : item.IsDanger ? DangerIdleIconBrush : DefaultIconBrush;

        return new Path
        {
            Data = geometry,
            Width = 13.5,
            Height = 13.5,
            Stretch = Stretch.Uniform,
            Stroke = stroke,
            StrokeThickness = item.IsChecked ? 1.65 : 1.35,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false
        };
    }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    internal sealed record MenuRowEntry(
        int Index,
        TrayMenuItem Item,
        Border Container,
        TextBlock TitleText,
        Path? IconPath,
        bool HasSubMenu);
}
