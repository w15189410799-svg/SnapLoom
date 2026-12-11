using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 独立置顶轻量双贴图对比窗（卷帘对比 / 像素差异热力图 / 叠透对比）。
/// 严格保持 AllowsTransparency="False" 硬件加速，原两张贴图无损保留；
/// 所有复制/入队/保存交付均经由纯 Core PinImageDiffEngine 导出原分辨率高清合成图。
/// </summary>
public sealed partial class PinCompareWindow : Window
{
    public const int BorderPhysicalPixels = 1;
    private const double HeaderLogicalHeight = 36.0;
    internal const double MinWindowLogicalWidth = 608.0;

    private CapturedImage _imageA;
    private CapturedImage _imageB;
    private readonly PinWindowCallbacks? _callbacks;
    private readonly PinQueueEnqueueContext? _queueSourceContext;
    private readonly DispatcherTimer _statusBadgeTimer;

    private nint _hwnd;
    private bool _toolWindowStyleApplied;
    private bool _isClosed;
    private double _dpiScaleX;
    private double _dpiScaleY;
    private double _currentScale;
    private readonly double _minScale;
    private PixelRect _currentPhysicalBounds;

    public PinCompareWindow(
        CapturedImage imageA,
        CapturedImage imageB,
        MonitorInfo targetMonitor,
        int anchorPhysicalX,
        int anchorPhysicalY,
        PinWindowCallbacks? callbacks = null,
        PinQueueEnqueueContext? queueSourceContext = null)
    {
        ArgumentNullException.ThrowIfNull(imageA);
        ArgumentNullException.ThrowIfNull(imageB);
        ArgumentNullException.ThrowIfNull(targetMonitor);

        _imageA = imageA;
        _imageB = imageB;
        _callbacks = callbacks;
        _queueSourceContext = queueSourceContext;
        _dpiScaleX = targetMonitor.ScaleX > 0 ? targetMonitor.ScaleX : 1.0;
        _dpiScaleY = targetMonitor.ScaleY > 0 ? targetMonitor.ScaleY : 1.0;

        ComputeInitialPlacement(targetMonitor, anchorPhysicalX, anchorPhysicalY, out _currentPhysicalBounds, out _currentScale);
        _minScale = Math.Clamp(Math.Min(PinWindowMath.MinScale, _currentScale), PinWindowMath.AbsoluteMinScale, PinWindowMath.MinScale);

        InitializeComponent();

        _statusBadgeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1100)
        };
        _statusBadgeTimer.Tick += OnStatusBadgeTimerTick;

        InitializeCompareLayers();
        ApplySizingAndViewportForCurrentDpi();
        RefreshModeVisuals();

        SourceInitialized += OnSourceInitialized;
        PreviewMouseWheel += OnComparePreviewMouseWheel;
        PreviewKeyDown += OnComparePreviewKeyDown;
        LostMouseCapture += OnCompareLostMouseCapture;
    }

    public int CanvasWidth => Math.Max(_imageA.Width, _imageB.Width);

    public int CanvasHeight => Math.Max(_imageA.Height, _imageB.Height);

    public double CurrentScale => _currentScale;

    public PixelRect CurrentPhysicalBounds => _currentPhysicalBounds;

    public PinCompareMode Mode => _mode;

    public PinCurtainOrientation CurtainOrientation => _curtainOrientation;

    public double SplitRatio => _splitRatio;

    public double BlendAlpha => _blendAlpha;

    public int DiffTolerance => _diffTolerance;

    public PinImageDiffResult? LatestDiffResult => _cachedDiffResult;

    internal bool IsClosed => _isClosed;

    internal string SourceWindowTitle => _queueSourceContext?.SourceWindowTitle ?? string.Empty;

    internal string DiffSummaryLabelText => DiffSummaryText.Text;

    internal string StatusBadgeLabelText => StatusBadgeText.Text;

    internal FrameworkElement HeaderBarControl => HeaderBar;

    internal Func<ModifierKeys>? ModifiersResolverForTesting { get; set; }

    private ModifierKeys CurrentModifiers => ModifiersResolverForTesting?.Invoke() ?? Keyboard.Modifiers;

    public void Present(bool activate = true)
    {
        EnsureHandle();
        if (!IsVisible)
        {
            ShowActivated = activate;
            _ = Win32WindowHelper.PositionWindowHidden(_hwnd, _currentPhysicalBounds);
            if (SyncDpiFromVisual())
            {
                RecomputePhysicalBoundsForCurrentDpi(preserveOrigin: false);
                _ = Win32WindowHelper.PositionWindowHidden(_hwnd, _currentPhysicalBounds);
            }

            ApplySizingAndViewportForCurrentDpi();
            Show();
        }

        if (SyncDpiFromVisual())
        {
            RecomputePhysicalBoundsForCurrentDpi(preserveOrigin: true);
        }

        ApplySizingAndViewportForCurrentDpi();
        _ = Win32WindowHelper.SetTopmostPhysicalBounds(_hwnd, _currentPhysicalBounds, activate);
        if (activate)
        {
            Activate();
            _ = Focus();
        }
    }

    public bool CopyCurrentView()
    {
        if (_isClosed || _callbacks?.CopyImage is null)
        {
            return false;
        }

        CapturedImage rendered = RenderCurrentHighResImage();
        bool copied = false;
        ExecuteCallbackSafely(() => copied = _callbacks.CopyImage(rendered));
        if (copied)
        {
            ShowStatusBadge("已复制对比图");
        }

        return copied;
    }

    public bool PushCurrentViewToQueue()
    {
        if (_isClosed || (_callbacks?.PushToQueueWithContext is null && _callbacks?.PushToQueue is null))
        {
            return false;
        }

        CapturedImage rendered = RenderCurrentHighResImage();
        bool enqueued = false;
        bool callbackSucceeded = _callbacks.PushToQueueWithContext is not null
            ? ExecuteCallbackSafely(() => enqueued = _callbacks.PushToQueueWithContext(rendered, _queueSourceContext))
            : ExecuteCallbackSafely(() => enqueued = _callbacks.PushToQueue!(rendered));
        if (!callbackSucceeded)
        {
            return false;
        }

        ShowStatusBadge(enqueued ? "已加入队列" : "队列已满");
        return enqueued;
    }

    public void SaveCurrentView()
    {
        if (_isClosed || _callbacks?.SaveImage is null)
        {
            return;
        }

        CapturedImage rendered = RenderCurrentHighResImage();
        ExecuteCallbackSafely(() => _callbacks.SaveImage(rendered, this));
    }

    public bool QuickSaveCurrentView()
    {
        if (_isClosed || _callbacks?.QuickSaveImage is null)
        {
            return false;
        }

        CapturedImage rendered = RenderCurrentHighResImage();
        bool saved = false;
        ExecuteCallbackSafely(() => saved = _callbacks.QuickSaveImage(rendered, this));
        if (saved)
        {
            ShowStatusBadge("已快速保存");
        }

        return saved;
    }

    public void ApplyWheelZoom(int wheelSteps)
    {
        if (wheelSteps == 0 || _isClosed)
        {
            return;
        }

        double nextScale = PinWindowMath.ComputeNextScale(_currentScale, wheelSteps, PinWindowMath.DefaultZoomStep, _minScale);
        ApplyTargetScale(nextScale);
    }

    public void ResetZoomToOriginal()
    {
        if (_isClosed)
        {
            return;
        }

        ApplyTargetScale(1.0);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyDpiScaleChange(newDpi.DpiScaleX, newDpi.DpiScaleY);
    }

    internal void ApplyDpiScaleChange(double newDpiScaleX, double newDpiScaleY)
    {
        if (!double.IsFinite(newDpiScaleX) || newDpiScaleX <= 0 ||
            !double.IsFinite(newDpiScaleY) || newDpiScaleY <= 0)
        {
            return;
        }

        _dpiScaleX = newDpiScaleX;
        _dpiScaleY = newDpiScaleY;

        int originX = _currentPhysicalBounds.X;
        int originY = _currentPhysicalBounds.Y;
        if (IsVisible && _hwnd != nint.Zero &&
            Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect actual))
        {
            originX = actual.X;
            originY = actual.Y;
        }

        RecomputePhysicalBoundsForCurrentDpi(preserveOrigin: true, originXOverride: originX, originYOverride: originY);

        ApplySizingAndViewportForCurrentDpi();
        if (IsVisible && _hwnd != nint.Zero)
        {
            _ = Win32WindowHelper.SetPhysicalBoundsPreservingVisibility(_hwnd, _currentPhysicalBounds);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _isDraggingCurtain = false;
        DetachTrackSizeHook();
        _statusBadgeTimer.Stop();
        _statusBadgeTimer.Tick -= OnStatusBadgeTimerTick;
        ImageALayer.Source = null;
        ImageBLayer.Source = null;
        DiffImageLayer.Source = null;
        _cachedDiffResult = null;
        base.OnClosed(e);
    }

    private void ShowStatusBadge(string text)
    {
        StatusBadgeText.Text = text;
        StatusBadge.Visibility = Visibility.Visible;
        _statusBadgeTimer.Stop();
        _statusBadgeTimer.Start();
    }

    private void OnStatusBadgeTimerTick(object? sender, EventArgs e)
    {
        _statusBadgeTimer.Stop();
        StatusBadge.Visibility = Visibility.Collapsed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureHandle();
    }

    private bool ExecuteCallbackSafely(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            _callbacks?.OperationFailed?.Invoke(ex);
            return false;
        }
    }
}
