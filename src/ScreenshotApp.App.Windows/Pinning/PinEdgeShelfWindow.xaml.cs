using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 同显示器同侧外缘的唯一聚合贴边收纳窗（AllowsTransparency="False"、零常驻内存、归零即销毁）：
/// - 收起态：紧凑深色把手 + 方向箭头 + 数字徽章；仅 1 张时左键单击直接放出，≥ 2 张时左键单击展开缩略预览抽屉；
/// - 展开态：真实合成缩略图卡片列表（实时包含脱敏与矢量标注）、单击精准放出、悬停 × 单张关闭、全部展开、失焦/Esc 自动收起。
/// </summary>
public sealed partial class PinEdgeShelfWindow : Window
{
    private const int HandleDragThresholdPhysicalPixels = 4;
    internal const byte HandleIdleAlphaByte = 224;

    private static readonly SolidColorBrush HandleIdleBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x18, 0x18, 0x1B));
    private static readonly SolidColorBrush HandleHoverBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x23, 0x23, 0x29));
    private static readonly SolidColorBrush HandleIdleAccentBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush HandleHoverAccentBrush = CreateFrozenBrush(Color.FromRgb(0x4B, 0x7B, 0xF5));
    private static readonly SolidColorBrush HandleIdleChevronBrush = CreateFrozenBrush(Color.FromRgb(0xA1, 0xA1, 0xAA));
    private static readonly SolidColorBrush HandleHoverChevronBrush = CreateFrozenBrush(Color.FromRgb(0xF4, 0xF4, 0xF6));
    private static readonly SolidColorBrush HandleIdleOuterBorderBrush = CreateFrozenBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush HandleHoverOuterBorderBrush = CreateFrozenBrush(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DrawerOuterBorderBrush = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private static readonly Geometry ExpandRightChevron = CreateFrozenGeometry("M 1.5,1.5 L 6.5,6 L 1.5,10.5");
    private static readonly Geometry ExpandLeftChevron = CreateFrozenGeometry("M 6.5,1.5 L 1.5,6 L 6.5,10.5");

    private readonly List<PinWindow> _items = [];
    private readonly PinEdgeShelfCallbacks _callbacks;

    private nint _hwnd;
    private HwndSource? _layeredStyleHwndSource;
    private bool _toolWindowStyleApplied;
    private PinDockEdge _dockEdge;
    private int _preferredCenterY;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;
    private PixelRect _currentPhysicalBounds;
    private bool _isExpanded;
    private bool _isHovered;
    private bool _isBatchHidden;
    private bool _isHandleLeftDown;
    private bool _isDraggingHandle;
    private bool _capturedForDrag;
    private int _dragStartCursorY;
    private int _dragStartCenterY;
    private bool _suppressDeactivateCollapse;
    private bool _allowClose;
    private bool _isClosing;
    private bool _isClosed;

    internal PinEdgeShelfWindow(
        PinDockEdge dockEdge,
        MonitorInfo initialMonitor,
        int preferredCenterY,
        PinEdgeShelfCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(initialMonitor);
        ArgumentNullException.ThrowIfNull(callbacks);

        _dockEdge = dockEdge;
        _callbacks = callbacks;
        _dpiScaleX = initialMonitor.ScaleX > 0d ? initialMonitor.ScaleX : 1.0;
        _dpiScaleY = initialMonitor.ScaleY > 0d ? initialMonitor.ScaleY : 1.0;
        _preferredCenterY = PinEdgeShelfMath.ClampHandleCenterY(preferredCenterY, initialMonitor);
        _currentPhysicalBounds = PinEdgeShelfMath.ComputeShelfHandleBounds(_dockEdge, _preferredCenterY, initialMonitor);

        InitializeComponent();

        UpdateVisualDirectionAndBadge();
        ApplyLogicalSizingForCurrentDpi();

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnShelfDeactivated;
        PreviewKeyDown += OnShelfPreviewKeyDown;
        HandleRoot.MouseEnter += OnHandleMouseEnter;
        HandleRoot.MouseLeave += OnHandleMouseLeave;
        HandleRoot.MouseLeftButtonDown += OnHandleMouseLeftButtonDown;
        HandleRoot.MouseMove += OnHandleMouseMove;
        HandleRoot.MouseLeftButtonUp += OnHandleMouseLeftButtonUp;
        HandleRoot.LostMouseCapture += OnHandleLostMouseCapture;
    }

    public PinDockEdge DockEdge => _dockEdge;

    public int ItemCount => _items.Count;

    public bool IsDrawerExpanded => _isExpanded;

    public PixelRect CurrentPhysicalBounds => _currentPhysicalBounds;

    internal int PreferredCenterY => _preferredCenterY;

    internal bool IsHandleHovered => _isHovered;

    internal bool IsBatchHidden => _isBatchHidden;

    internal bool IsClosed => _isClosed;

    internal IReadOnlyList<PinWindow> Items => _items;

    internal string BadgeText => CountBadgeText.Text;

    internal string HandleToolTipText => HandleRoot.ToolTip as string ?? string.Empty;

    internal StackPanel CardsPanelControl => CardsPanel;

    internal StackPanel HandleColorDotsPanelControl => HandleColorDotsPanel;

    internal byte EffectiveAlphaByte => (!_isExpanded && !_isHovered) ? HandleIdleAlphaByte : (byte)255;

    internal Button DrawerUndockAllButtonControl => DrawerUndockAllButton;

    internal Button DrawerCollapseButtonControl => DrawerCollapseButton;

    internal MenuItem UndockSingleMenuItemControl => UndockSingleMenuItem;

    internal MenuItem OpenDrawerMenuItemControl => OpenDrawerMenuItem;

    internal MenuItem UndockAllMenuItemControl => UndockAllMenuItem;

    internal MenuItem CloseAllMenuItemControl => CloseAllMenuItem;

    internal Func<bool>? CaptureMouseOverrideForTesting { get; set; }

    internal Action? ReleaseMouseCaptureOverrideForTesting { get; set; }

    internal Func<int>? PhysicalCursorYProviderForTesting { get; set; }

    internal void AddPin(PinWindow pin, bool insertFirst = true)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (_isClosed || _isClosing || _items.Contains(pin))
        {
            return;
        }

        if (insertFirst)
        {
            _items.Insert(0, pin);
        }
        else
        {
            _items.Add(pin);
        }

        RefreshVisualsAndLayout(activate: false);
    }

    internal bool RemovePin(PinWindow pin)
    {
        if (!_items.Remove(pin))
        {
            return false;
        }

        if (_items.Count == 0)
        {
            ClosePreviewWindow(returnFocusToShelf: false);
            ClearDrawerCards();
            return true;
        }

        if (ReferenceEquals(_previewedPin, pin))
        {
            ClosePreviewWindow(returnFocusToShelf: _isExpanded && IsFocusWithinShelfTree());
        }

        RefreshVisualsAndLayout(activate: false);
        return true;
    }

    internal void UpdateDockPlacement(PinDockEdge edge, MonitorInfo monitor, int preferredCenterY)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (_isClosed || _isClosing)
        {
            return;
        }

        _dockEdge = edge;
        _dpiScaleX = monitor.ScaleX > 0d ? monitor.ScaleX : 1.0;
        _dpiScaleY = monitor.ScaleY > 0d ? monitor.ScaleY : 1.0;
        _preferredCenterY = PinEdgeShelfMath.ClampHandleCenterY(preferredCenterY, monitor);
        RefreshVisualsAndLayout(activate: false);
    }

    internal void RefreshDisplay()
    {
        if (_isClosed || _isClosing || _items.Count == 0)
        {
            return;
        }

        UpdateVisualDirectionAndBadge();
        if (_isExpanded)
        {
            RebuildDrawerCards();
            RefreshPreviewIfOpen();
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (newDpi.DpiScaleX > 0d && newDpi.DpiScaleY > 0d)
        {
            _dpiScaleX = newDpi.DpiScaleX;
            _dpiScaleY = newDpi.DpiScaleY;
            ApplyLogicalSizingForCurrentDpi();
            if (IsVisible && _hwnd != nint.Zero)
            {
                _ = Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(_hwnd, _currentPhysicalBounds);
            }
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            CollapseDrawer();
            return;
        }

        _isClosing = true;
        _isCardContextMenuOpen = false;
        ClosePreviewWindow(returnFocusToShelf: false);
        ClearDrawerCards();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _isClosing = false;
        _isCardContextMenuOpen = false;
        ClosePreviewWindow(returnFocusToShelf: false);
        ClearDrawerCards();
        DetachLayeredStyleHook();
        SourceInitialized -= OnSourceInitialized;
        Deactivated -= OnShelfDeactivated;
        PreviewKeyDown -= OnShelfPreviewKeyDown;
        HandleRoot.MouseEnter -= OnHandleMouseEnter;
        HandleRoot.MouseLeave -= OnHandleMouseLeave;
        HandleRoot.MouseLeftButtonDown -= OnHandleMouseLeftButtonDown;
        HandleRoot.MouseMove -= OnHandleMouseMove;
        HandleRoot.MouseLeftButtonUp -= OnHandleMouseLeftButtonUp;
        HandleRoot.LostMouseCapture -= OnHandleLostMouseCapture;
        _hwnd = nint.Zero;
        base.OnClosed(e);
    }
}
