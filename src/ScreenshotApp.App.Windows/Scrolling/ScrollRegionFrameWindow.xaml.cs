using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Scrolling;

/// <summary>
/// 滚动长截图镂空穿透高亮框窗：
/// - 强制应用 WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE，滚轮、拖拽滚动条与点击 100% 穿透至下层应用；
/// - 外框严格绘制在目标物理选区 selectionRect 之外（外扩 3px 且外缘描边 2px，留 1px 透明缓冲带防抗锯齿渗入，绝不污染抓帧）。
/// </summary>
public sealed partial class ScrollRegionFrameWindow : Window
{
    private static readonly SolidColorBrush ManualBrush = CreateFrozenBrush(Color.FromRgb(0, 168, 255));
    private static readonly SolidColorBrush AutoBrush = CreateFrozenBrush(Color.FromRgb(20, 184, 166));
    private static readonly SolidColorBrush NoticeBrush = CreateFrozenBrush(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush PausedBrush = CreateFrozenBrush(Color.FromRgb(148, 163, 184));

    private readonly Func<nint, bool> _tryExcludeFromCapture;
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _clickThroughStyleApplied;
    private bool _allowClose;

    public ScrollRegionFrameWindow(
        PixelRect selectionRect,
        MonitorInfo ownerMonitor,
        int borderPhysicalPixels = ScrollOverlayPlacementMath.DefaultFrameBorderPhysicalPixels,
        Func<nint, bool>? tryExcludeFromCapture = null)
    {
        ArgumentNullException.ThrowIfNull(ownerMonitor);

        _tryExcludeFromCapture = tryExcludeFromCapture ?? Win32WindowHelper.TrySetExcludeFromCapture;
        SelectionPhysicalBounds = selectionRect;
        BorderPhysicalPixels = Math.Max(2, borderPhysicalPixels);
        OuterPhysicalBounds = ScrollOverlayPlacementMath.ComputeOuterFrameBounds(selectionRect, BorderPhysicalPixels);

        InitializeComponent();
        ApplyPhysicalGeometry(ownerMonitor);

        SourceInitialized += OnSourceInitialized;
    }

    internal nint WindowHandle => _hwnd;

    internal PixelRect SelectionPhysicalBounds { get; }

    internal PixelRect OuterPhysicalBounds { get; }

    internal int BorderPhysicalPixels { get; }

    internal bool HasClickThroughExtendedStyle => Win32WindowHelper.HasClickThroughLayeredNoActivateToolWindowStyle(_hwnd);

    internal bool IsExcludedFromCapture { get; private set; }

    public void PresentNonActivating()
    {
        EnsureClickThroughHandle();

        if (!IsVisible)
        {
            _ = Win32WindowHelper.PositionWindowHidden(_hwnd, OuterPhysicalBounds);
            Show();
        }

        if (!IsExcludedFromCapture && _hwnd != nint.Zero)
        {
            IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd);
        }

        _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, OuterPhysicalBounds, activate: false);
    }

    public void UpdateStateVisual(ScrollingCaptureState state)
    {
        OuterHighlightBorder.BorderBrush = state switch
        {
            ScrollingCaptureState.AutoScrolling => AutoBrush,
            ScrollingCaptureState.BottomReached or ScrollingCaptureState.LimitReached => NoticeBrush,
            ScrollingCaptureState.PausedByUserMouseMove => PausedBrush,
            _ => ManualBrush
        };
    }

    internal void CloseForDisposal()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);
    }

    private void ApplyPhysicalGeometry(MonitorInfo ownerMonitor)
    {
        double scaleX = ownerMonitor.ScaleX > 0 ? ownerMonitor.ScaleX : 1.0;
        double scaleY = ownerMonitor.ScaleY > 0 ? ownerMonitor.ScaleY : 1.0;

        double logicalWidth = DpiScaleMath.ToLogicalLength(OuterPhysicalBounds.Width, scaleX);
        double logicalHeight = DpiScaleMath.ToLogicalLength(OuterPhysicalBounds.Height, scaleY);
        Width = logicalWidth;
        Height = logicalHeight;

        // 外扩 BorderPhysicalPixels（默认 3px）中仅外缘绘制 strokePhysical（默认 2px），
        // 紧贴 selectionRect 外侧留出 1px 透明防渗缓冲，确保任意混合 DPI 下绝不污染选区像素。
        int strokePhysical = Math.Max(1, BorderPhysicalPixels - 1);
        double strokeLogicalX = strokePhysical / scaleX;
        double strokeLogicalY = strokePhysical / scaleY;
        OuterHighlightBorder.BorderThickness = new Thickness(strokeLogicalX, strokeLogicalY, strokeLogicalX, strokeLogicalY);
    }

    private void EnsureClickThroughHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_clickThroughStyleApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyClickThroughLayeredNoActivateToolWindowStyle(_hwnd);
            IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd);
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
            _clickThroughStyleApplied = true;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureClickThroughHandle();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (Win32WindowHelper.TryHandleClickThroughMessage(msg, out nint result))
        {
            handled = true;
            return result;
        }

        return nint.Zero;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
