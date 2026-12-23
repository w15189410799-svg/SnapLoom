using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Queue;

/// <summary>
/// 屏幕边缘悬浮队列胶囊窗口：
/// - 严格附带 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW 与 WM_MOUSEACTIVATE => MA_NOACTIVATE 拦截，绝不抢占前台窗口焦点；
/// - 展示缩略图队列（支持拖拽重排、单张删除、一键清空）与 3 种一键交付入口（多图复制 / 智能拼图 / 复制路径）；
/// - 拖拽标题栏使用原生 Win32 物理像素坐标移动，避免 WPF DragMove 激活窗口。
/// </summary>
public sealed partial class QueueDockWindow : Window
{
    private const double ThumbnailTileWidth = 74.0;
    private const double ThumbnailTileHeight = 58.0;
    private const double ThumbnailTileGap = 6.0;
    private const double ReorderDragThresholdDip = 6.0;

    private static readonly SolidColorBrush TileNormalBorderBrush = CreateFrozenBrush(Color.FromArgb(34, 255, 255, 255));
    private static readonly SolidColorBrush TileDropTargetBorderBrush = CreateFrozenBrush(Color.FromRgb(75, 123, 245));
    private static readonly SolidColorBrush TileDraggingBorderBrush = CreateFrozenBrush(Color.FromRgb(20, 184, 166));
    private static readonly SolidColorBrush TileBackgroundBrush = CreateFrozenBrush(Color.FromRgb(20, 20, 23));
    private static readonly SolidColorBrush StepBadgeBrush = CreateFrozenBrush(Color.FromArgb(224, 14, 14, 17));
    private static readonly SolidColorBrush SuccessBannerBg = CreateFrozenBrush(Color.FromArgb(40, 20, 184, 166));
    private static readonly SolidColorBrush SuccessBannerBorder = CreateFrozenBrush(Color.FromArgb(110, 20, 184, 166));
    private static readonly SolidColorBrush SuccessBannerText = CreateFrozenBrush(Color.FromRgb(153, 246, 228));
    private static readonly SolidColorBrush ErrorBannerBg = CreateFrozenBrush(Color.FromArgb(48, 239, 68, 68));
    private static readonly SolidColorBrush ErrorBannerBorder = CreateFrozenBrush(Color.FromArgb(130, 239, 68, 68));
    private static readonly SolidColorBrush ErrorBannerText = CreateFrozenBrush(Color.FromRgb(254, 202, 202));

    private readonly QueueDockManager _manager;
    private readonly DispatcherTimer _feedbackTimer;
    private readonly List<Border> _tileBorders = [];
    private readonly List<Button> _tileRemoveButtons = [];

    private IReadOnlyList<StagingQueueItem> _items = [];
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _noActivateStyleApplied;
    private bool _allowClose;

    private bool _isDraggingWindow;
    private int _windowDragStartCursorX;
    private int _windowDragStartCursorY;
    private PixelRect _windowDragStartRect;

    private Guid? _draggingTileId;
    private int _draggingSourceIndex = -1;
    private int _draggingTargetIndex = -1;
    private Point _tileDragStartInStrip;
    private bool _isReorderingTile;

    public QueueDockWindow(QueueDockManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);

        _manager = manager;
        InitializeComponent();

        _feedbackTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(2400)
        };
        _feedbackTimer.Tick += OnFeedbackTimerTick;

        SourceInitialized += OnSourceInitialized;
        SizeChanged += OnDockSizeChanged;
    }

    internal int RenderedItemCount => _items.Count;

    internal nint WindowHandle => _hwnd;

    internal IReadOnlyList<Button> ActionAndOptionButtons =>
    [
        ContinueCaptureButton,
        ClearQueueButton,
        DeliverMultiCopyButton,
        DeliverCollageButton,
        OpenCollageBeautifyButton,
        DeliverSaveAllButton,
        DeliverPathsButton,
        LayoutVerticalButton,
        LayoutHorizontalButton,
        LayoutGridButton,
        ToggleBadgesButton,
        ToggleCollageBeautifyButton,
        TogglePathFormatButton,
        ToggleClearAfterDeliveryButton
    ];

    internal IReadOnlyList<Button> ThumbnailRemoveButtons => _tileRemoveButtons;

    internal string PathFormatLabel => PathFormatLabelText.Text;

    internal string ClearAfterDeliveryLabel => ClearAfterDeliveryLabelText.Text;

    internal string CollageBeautifyLabel => CollageBeautifyLabelText.Text;

    internal string FeedbackBannerLabel => FeedbackBannerText.Text;

    internal Button ToggleCollageBeautifyButtonControl => ToggleCollageBeautifyButton;

    internal Button OpenCollageBeautifyButtonControl => OpenCollageBeautifyButton;

    internal Button DeliverSaveAllButtonControl => DeliverSaveAllButton;

    public void UpdateItems(IReadOnlyList<StagingQueueItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        CancelTileReorder();
        _items = items;
        QueueHeaderTitle.Text = string.Create(CultureInfo.InvariantCulture, $"连拍队列 · {items.Count} 张");

        ThumbnailStripPanel.Children.Clear();
        _tileBorders.Clear();
        _tileRemoveButtons.Clear();

        for (int i = 0; i < items.Count; i++)
        {
            Border tile = CreateThumbnailTile(items[i], i);
            _tileBorders.Add(tile);
            ThumbnailStripPanel.Children.Add(tile);
        }

        SyncOptionButtons();
        SyncCustomActionButtons();
    }

    public void SyncOptionButtons()
    {
        Style chipNormal = (Style)FindResource("DockChipButtonStyle");
        Style chipActive = (Style)FindResource("DockChipActiveButtonStyle");
        Style iconChipNormal = (Style)FindResource("DockIconChipButtonStyle");
        Style iconChipActive = (Style)FindResource("DockIconChipActiveButtonStyle");

        LayoutVerticalButton.Style = _manager.SelectedCollageLayout == CollageLayout.Vertical ? iconChipActive : iconChipNormal;
        LayoutHorizontalButton.Style = _manager.SelectedCollageLayout == CollageLayout.Horizontal ? iconChipActive : iconChipNormal;
        LayoutGridButton.Style = _manager.SelectedCollageLayout == CollageLayout.GridTwoColumn ? iconChipActive : iconChipNormal;

        ToggleBadgesButton.Style = _manager.ShowCollageStepBadges ? chipActive : chipNormal;
        ToggleBadgesButton.ToolTip = _manager.ShowCollageStepBadges
            ? "拼图叠加 ① ② ③ 步骤角标（当前：开启）"
            : "拼图叠加 ① ② ③ 步骤角标（当前：关闭）";

        CollageBeautifyLabelText.Text = _manager.ApplyBeautifyToCollage ? "美化: 开" : "美化: 关";
        ToggleCollageBeautifyButton.Style = _manager.ApplyBeautifyToCollage ? chipActive : chipNormal;
        ToggleCollageBeautifyButton.ToolTip = _manager.ApplyBeautifyToCollage
            ? "智能拼图默认套用美化外壳（当前：开启）"
            : "智能拼图默认套用美化外壳（当前：关闭）";
        DeliverCollageButton.ToolTip = _manager.ApplyBeautifyToCollage
            ? "将队列合成为一张高清美化拼图并写入剪贴板（已开启美化外壳）"
            : "将队列合成为一张高清拼图并写入剪贴板";

        bool isAtMention = _manager.SelectedPathFormatMode == AiPathFormatMode.AtMention;
        PathFormatLabelText.Text = isAtMention ? "@path" : "换行";
        PathFormatIconPath.Data = (Geometry)FindResource(isAtMention ? "IconAtMentionGeometry" : "IconPathListGeometry");
        TogglePathFormatButton.Style = isAtMention ? chipActive : chipNormal;
        TogglePathFormatButton.ToolTip = isAtMention
            ? "路径格式：@path1 @path2（点击切换为换行列表）"
            : "路径格式：换行列表（点击切换为 @path1 @path2）";

        ClearAfterDeliveryLabelText.Text = _manager.ClearQueueAfterDelivery ? "交付清空: 开" : "交付清空: 关";
        ToggleClearAfterDeliveryButton.Style = _manager.ClearQueueAfterDelivery ? chipActive : chipNormal;
        ToggleClearAfterDeliveryButton.ToolTip = _manager.ClearQueueAfterDelivery
            ? "交付成功后自动清空队列并收起胶囊（当前：开启）"
            : "交付成功后保留队列便于连续走多种交付（当前：关闭）";
    }

    public void ShowFeedback(string message, bool isError)
    {
        _feedbackTimer.Stop();
        FeedbackBannerText.Text = message;
        FeedbackBanner.Background = isError ? ErrorBannerBg : SuccessBannerBg;
        FeedbackBanner.BorderBrush = isError ? ErrorBannerBorder : SuccessBannerBorder;
        FeedbackBannerText.Foreground = isError ? ErrorBannerText : SuccessBannerText;
        FeedbackBanner.Visibility = Visibility.Visible;
        _feedbackTimer.Start();
    }

    public (double LogicalWidth, double LogicalHeight) MeasureDesiredLogicalSize()
    {
        DockRootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = DockRootBorder.DesiredSize.Width > 0 ? DockRootBorder.DesiredSize.Width : 404.0;
        double height = DockRootBorder.DesiredSize.Height > 0 ? DockRootBorder.DesiredSize.Height : 186.0;
        return (width, height);
    }

    public void PresentNoActivate(PixelRect physicalBounds)
    {
        EnsureNoActivateHandle();

        if (!IsVisible)
        {
            _ = Win32WindowHelper.PositionWindowHidden(_hwnd, physicalBounds);
            Show();
        }

        _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, physicalBounds.X, physicalBounds.Y, showWindow: true);

        // SizeToContent 首帧排版完成后以真实 HWND 物理尺寸再次对齐目标工作区，确保任意 DPI 下不越界也不压任务栏。
        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actualRect))
        {
            _manager.AlignVisibleBoundsAfterLayout(actualRect);
        }
    }

    public void HideDock()
    {
        CancelWindowDrag();
        CancelTileReorder();
        _feedbackTimer.Stop();
        FeedbackBanner.Visibility = Visibility.Collapsed;

        if (IsVisible)
        {
            Hide();
        }
    }

    internal void CloseForDisposal()
    {
        _allowClose = true;
        _feedbackTimer.Stop();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideDock();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _feedbackTimer.Stop();
        _feedbackTimer.Tick -= OnFeedbackTimerTick;
        ClearCustomActionButtons();

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);
    }

    private void EnsureNoActivateHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_noActivateStyleApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyNoActivateToolWindowStyle(_hwnd);
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
            _noActivateStyleApplied = true;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureNoActivateHandle();
    }

    private void OnDockSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsVisible || _isDraggingWindow || _hwnd == nint.Zero)
        {
            return;
        }

        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actualRect))
        {
            _manager.EnsureVisibleBoundsWithinWorkArea(actualRect);
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (Win32WindowHelper.TryHandleNoActivateMessage(msg, out nint result))
        {
            handled = true;
            return result;
        }

        return nint.Zero;
    }

    private Border CreateThumbnailTile(StagingQueueItem item, int index)
    {
        Grid grid = new()
        {
            Width = ThumbnailTileWidth,
            Height = ThumbnailTileHeight,
            Background = TileBackgroundBrush,
            ClipToBounds = true
        };

        BitmapImage? thumbImage = TryDecodeThumbnail(item.ThumbnailPngBytes);
        if (thumbImage is not null)
        {
            Image imageControl = new()
            {
                Source = thumbImage,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(imageControl, BitmapScalingMode.HighQuality);
            grid.Children.Add(imageControl);
        }

        Border stepBadge = new()
        {
            Background = StepBadgeBrush,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1, 4, 1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(3),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = (index + 1).ToString(CultureInfo.InvariantCulture),
                Foreground = Brushes.White,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10,
                FontWeight = FontWeights.Bold
            }
        };
        grid.Children.Add(stepBadge);

        Guid capturedId = item.Id;
        System.Windows.Shapes.Path removeIconPath = new()
        {
            Data = (Geometry)FindResource("IconCancelGeometry"),
            Style = (Style)FindResource("VectorStrokeIcon16Style"),
            StrokeThickness = 2.0
        };
        Viewbox removeIconHost = new()
        {
            Width = 9,
            Height = 9,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
            Child = removeIconPath
        };
        Button removeBtn = new()
        {
            Style = (Style)FindResource("DockTileRemoveButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "移除此图",
            Content = removeIconHost
        };
        removeBtn.PreviewMouseLeftButtonDown += (_, args) => args.Handled = false;
        removeBtn.Click += (_, args) =>
        {
            args.Handled = true;
            _manager.RemoveItem(capturedId);
        };
        _tileRemoveButtons.Add(removeBtn);
        grid.Children.Add(removeBtn);

        Border tileBorder = new()
        {
            Width = ThumbnailTileWidth,
            Height = ThumbnailTileHeight,
            Margin = new Thickness(0, 0, ThumbnailTileGap, 0),
            BorderBrush = TileNormalBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            ToolTip = string.Create(CultureInfo.InvariantCulture, $"#{index + 1} · {item.Width} × {item.Height}（拖动可调整顺序）"),
            Child = grid
        };

        int capturedIndex = index;
        tileBorder.MouseLeftButtonDown += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject dep && IsInsideButton(dep))
            {
                return;
            }

            if (!ThumbnailStripPanel.CaptureMouse())
            {
                return;
            }

            _draggingTileId = capturedId;
            _draggingSourceIndex = capturedIndex;
            _draggingTargetIndex = capturedIndex;
            _isReorderingTile = false;
            _tileDragStartInStrip = args.GetPosition(ThumbnailStripPanel);
            args.Handled = true;
        };

        return tileBorder;
    }

    private void OnThumbnailStripMouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingTileId is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point currentPos = e.GetPosition(ThumbnailStripPanel);
        if (!_isReorderingTile && Math.Abs(currentPos.X - _tileDragStartInStrip.X) < ReorderDragThresholdDip)
        {
            return;
        }

        _isReorderingTile = true;
        int targetIndex = QueueDockPlacementMath.ComputeReorderTargetIndex(
            _items.Count,
            currentPos.X,
            ThumbnailTileWidth,
            ThumbnailTileGap);

        if (targetIndex != _draggingTargetIndex)
        {
            _draggingTargetIndex = targetIndex;
            UpdateReorderVisualHighlights();
        }
    }

    private void OnThumbnailStripMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingTileId is null)
        {
            return;
        }

        Guid draggedId = _draggingTileId.Value;
        int sourceIndex = _draggingSourceIndex;
        int targetIndex = _draggingTargetIndex;
        bool wasReordering = _isReorderingTile;

        CancelTileReorder();

        if (wasReordering && targetIndex >= 0 && targetIndex != sourceIndex)
        {
            _manager.MoveItem(draggedId, targetIndex);
        }

        e.Handled = true;
    }

    private void OnThumbnailStripLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_draggingTileId is not null)
        {
            CancelTileReorder();
        }
    }

    private void UpdateReorderVisualHighlights()
    {
        for (int i = 0; i < _tileBorders.Count; i++)
        {
            if (i == _draggingTargetIndex)
            {
                _tileBorders[i].BorderBrush = TileDropTargetBorderBrush;
                _tileBorders[i].BorderThickness = new Thickness(2);
            }
            else if (i == _draggingSourceIndex)
            {
                _tileBorders[i].BorderBrush = TileDraggingBorderBrush;
                _tileBorders[i].BorderThickness = new Thickness(1.5);
            }
            else
            {
                _tileBorders[i].BorderBrush = TileNormalBorderBrush;
                _tileBorders[i].BorderThickness = new Thickness(1);
            }
        }
    }

    private void CancelTileReorder()
    {
        if (ThumbnailStripPanel.IsMouseCaptured)
        {
            ThumbnailStripPanel.ReleaseMouseCapture();
        }

        _draggingTileId = null;
        _draggingSourceIndex = -1;
        _draggingTargetIndex = -1;
        _isReorderingTile = false;

        foreach (Border border in _tileBorders)
        {
            border.BorderBrush = TileNormalBorderBrush;
            border.BorderThickness = new Thickness(1);
        }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep))
        {
            return;
        }

        EnsureNoActivateHandle();
        if (!Win32WindowHelper.TryGetPhysicalCursorPosition(out int cx, out int cy) ||
            !Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect currentRect))
        {
            return;
        }

        if (!DockHeaderBar.CaptureMouse())
        {
            return;
        }

        _isDraggingWindow = true;
        _windowDragStartCursorX = cx;
        _windowDragStartCursorY = cy;
        _windowDragStartRect = currentRect;
        e.Handled = true;
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingWindow || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        if (!Win32WindowHelper.TryGetPhysicalCursorPosition(out int cx, out int cy))
        {
            return;
        }

        int newX = _windowDragStartRect.X + (cx - _windowDragStartCursorX);
        int newY = _windowDragStartRect.Y + (cy - _windowDragStartCursorY);
        _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, newX, newY);
    }

    private void OnHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingWindow)
        {
            return;
        }

        CancelWindowDrag();
        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect finalRect))
        {
            _manager.CommitUserDragPosition(finalRect);
        }

        e.Handled = true;
    }

    private void OnHeaderLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingWindow)
        {
            return;
        }

        CancelWindowDrag();
        if (IsVisible && _hwnd != nint.Zero && Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect currentRect))
        {
            _manager.EnsureVisibleBoundsWithinWorkArea(currentRect);
        }
    }

    private void CancelWindowDrag()
    {
        _isDraggingWindow = false;
        if (DockHeaderBar.IsMouseCaptured)
        {
            DockHeaderBar.ReleaseMouseCapture();
        }
    }

    private void OnThumbnailScrollPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta != 0)
        {
            ThumbnailScrollViewer.ScrollToHorizontalOffset(ThumbnailScrollViewer.HorizontalOffset - (e.Delta * 0.5));
            e.Handled = true;
        }
    }

    private void OnContinueCaptureClick(object sender, RoutedEventArgs e) => _manager.RequestContinueCapture();

    private void OnClearQueueClick(object sender, RoutedEventArgs e) => _manager.ClearQueue();

    private void OnDeliverMultiCopyClick(object sender, RoutedEventArgs e) => _ = _manager.DeliverFileDropList();

    private void OnDeliverCollageClick(object sender, RoutedEventArgs e) => _ = _manager.DeliverSmartCollage();

    private void OnOpenCollageBeautifyClick(object sender, RoutedEventArgs e) => _ = _manager.RequestOpenSmartCollageBeautifyPreview();

    private void OnDeliverSaveAllClick(object sender, RoutedEventArgs e) => _ = _manager.DeliverBatchSaveToFixedDirectory();

    private void OnDeliverPathsClick(object sender, RoutedEventArgs e) => _ = _manager.DeliverFormattedPaths();

    private void OnLayoutVerticalClick(object sender, RoutedEventArgs e) => _manager.SetCollageLayout(CollageLayout.Vertical);

    private void OnLayoutHorizontalClick(object sender, RoutedEventArgs e) => _manager.SetCollageLayout(CollageLayout.Horizontal);

    private void OnLayoutGridClick(object sender, RoutedEventArgs e) => _manager.SetCollageLayout(CollageLayout.GridTwoColumn);

    private void OnToggleBadgesClick(object sender, RoutedEventArgs e) => _manager.ToggleCollageStepBadges();

    private void OnToggleCollageBeautifyClick(object sender, RoutedEventArgs e) => _manager.ToggleApplyBeautifyToCollage();

    private void OnTogglePathFormatClick(object sender, RoutedEventArgs e) => _manager.TogglePathFormatMode();

    private void OnToggleClearAfterDeliveryClick(object sender, RoutedEventArgs e) => _manager.ToggleClearQueueAfterDelivery();

    private void OnFeedbackTimerTick(object? sender, EventArgs e)
    {
        _feedbackTimer.Stop();
        FeedbackBanner.Visibility = Visibility.Collapsed;
    }

    private static BitmapImage? TryDecodeThumbnail(ReadOnlyMemory<byte> pngBytes)
    {
        if (pngBytes.IsEmpty)
        {
            return null;
        }

        try
        {
            using MemoryStream ms = new(pngBytes.ToArray(), writable: false);
            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsInsideButton(DependencyObject source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is Button)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
