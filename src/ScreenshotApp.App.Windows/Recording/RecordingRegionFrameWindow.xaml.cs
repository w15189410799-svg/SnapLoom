using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 区域录屏镂空穿透高亮框窗：
/// - 强制应用 WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE，100% 鼠标/滚轮穿透下层应用；
/// - 强制调用 Win32WindowHelper.TrySetExcludeFromCapture(hwnd, true)，在 WGC 录制画面中彻底隐身；
/// - 外框严格画在偶数对齐后的录制物理选区外侧（外扩 3px 透明缓冲带，2px 外缘描边 + 1px 隔离间隙）。
/// </summary>
public sealed partial class RecordingRegionFrameWindow : Window
{
    private static readonly SolidColorBrush ReadyBrush = CreateFrozenBrush(Color.FromRgb(0, 168, 255));
    private static readonly SolidColorBrush RecordingBrush = CreateFrozenBrush(Color.FromRgb(239, 68, 68));

    private readonly Func<nint, bool, bool> _tryExcludeFromCapture;
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _clickThroughStyleApplied;
    private bool _allowClose;
    private RecordingSessionState _visualState = RecordingSessionState.Ready;

    public RecordingRegionFrameWindow(
        PixelRect selectionRect,
        MonitorInfo ownerMonitor,
        int borderPhysicalPixels = ScrollOverlayPlacementMath.DefaultFrameBorderPhysicalPixels,
        Func<nint, bool, bool>? tryExcludeFromCapture = null)
    {
        ArgumentNullException.ThrowIfNull(ownerMonitor);

        _tryExcludeFromCapture = tryExcludeFromCapture ?? Win32WindowHelper.TrySetExcludeFromCapture;
        SelectionPhysicalBounds = selectionRect;
        BorderPhysicalPixels = Math.Max(2, borderPhysicalPixels);
        OuterPhysicalBounds = ScrollOverlayPlacementMath.ComputeOuterFrameBounds(selectionRect, BorderPhysicalPixels);

        InitializeComponent();
        ApplyPhysicalGeometry(ownerMonitor);
        UpdateStateVisual(RecordingSessionState.Ready);

        SourceInitialized += OnSourceInitialized;
    }

    internal nint WindowHandle => _hwnd;

    internal PixelRect SelectionPhysicalBounds { get; }

    internal PixelRect OuterPhysicalBounds { get; }

    internal int BorderPhysicalPixels { get; }

    internal bool HasClickThroughExtendedStyle => Win32WindowHelper.HasClickThroughLayeredNoActivateToolWindowStyle(_hwnd);

    internal bool HasNoActivateToolWindowStyle => Win32WindowHelper.HasNoActivateToolWindowStyle(_hwnd);

    internal bool IsExcludedFromCapture { get; private set; }

    internal int ExcludeFromCaptureCallCount { get; private set; }

    internal RecordingSessionState CurrentVisualState => _visualState;

    internal Brush CurrentBorderBrush => OuterHighlightBorder.BorderBrush;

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
            ExcludeFromCaptureCallCount++;
            IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd, true);
        }

        _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, OuterPhysicalBounds, activate: false);
    }

    public void UpdateStateVisual(RecordingSessionState state)
    {
        _visualState = state;
        OuterHighlightBorder.BorderBrush = state == RecordingSessionState.Recording
            ? RecordingBrush
            : ReadyBrush;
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
        SourceInitialized -= OnSourceInitialized;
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

        Width = DpiScaleMath.ToLogicalLength(OuterPhysicalBounds.Width, scaleX);
        Height = DpiScaleMath.ToLogicalLength(OuterPhysicalBounds.Height, scaleY);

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
            ExcludeFromCaptureCallCount++;
            IsExcludedFromCapture = _tryExcludeFromCapture(_hwnd, true);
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
