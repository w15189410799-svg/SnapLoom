using System.Windows;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 统一管理所有存活的桌面基础静态贴图窗（PinWindow），确保应用退出或一键清空时彻底释放。
/// </summary>
public sealed partial class PinWindowManager : IDisposable
{
    private readonly IMonitorService _monitorService;
    private readonly PinWindowCallbacks _windowCallbacks;
    private readonly List<PinWindow> _activeWindows = [];
    private int _disposed;

    public PinWindowManager(
        IMonitorService monitorService,
        Func<CapturedImage, bool>? copyImageAction = null,
        Action<CapturedImage, Window?>? saveImageAction = null,
        Action<Exception>? operationFailedHandler = null,
        IOcrService? ocrService = null,
        Func<string, bool>? copyTextAction = null,
        Action<OcrRecognitionResult>? ocrCompletedHandler = null,
        Func<CapturedImage, bool>? pushToQueueAction = null,
        Func<PrivacyPreferences>? privacyPreferencesProvider = null,
        Func<BeautifyOptions>? beautifyPreferencesProvider = null,
        Action<BeautifyOptions>? beautifyPreferencesChangedHandler = null,
        Func<IReadOnlyList<CustomActionConfig>>? getSingleCustomActions = null,
        Action<PinWindow, CustomActionConfig, CapturedImage>? requestRunCustomAction = null,
        Action<PinWindow, CapturedImage, HistoryDeliveryKind, int>? pinDeliveredHandler = null,
        Action<PinWindow, string>? pinActiveTextExtractedHandler = null,
        Action<string, string, HistoryPinBinding?, CapturedImage, HistoryDeliveryKind, int>? beautifyDeliveredHandler = null,
        Func<CapturedImage, Window?, bool>? saveImageWithResultAction = null,
        Func<CapturedImage, PinQueueEnqueueContext?, bool>? pushToQueueWithContextAction = null,
        Func<CapturedImage, Window?, bool>? quickSaveImageAction = null,
        Func<AnnotationPreferences>? annotationPreferencesProvider = null,
        Action<AnnotationPreferences>? annotationPreferencesChangedHandler = null)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        _monitorService = monitorService;
        _windowCallbacks = new PinWindowCallbacks
        {
            CopyImage = copyImageAction,
            SaveImage = saveImageAction,
            SaveImageWithResult = saveImageWithResultAction,
            QuickSaveImage = quickSaveImageAction,
            PushToQueue = pushToQueueAction,
            PushToQueueWithContext = pushToQueueWithContextAction,
            ResolveMonitorForBounds = ResolveMonitorForBounds,
            ClickThroughStateChanged = OnPinWindowClickThroughStateChanged,
            CanDockToEdge = CanDockWindowToEdge,
            RequestDockToEdge = (win, edge) => _ = DockWindowToEdge(win, edge),
            RequestUndock = (win, release) => _ = UndockWindow(win, release),
            HandleDragReleased = OnPinWindowDragReleased,
            RealignDockedWindow = OnDockedPinWindowRealignRequested,
            RecognizeText = ocrService is not null ? ocrService.RecognizeAsync : null,
            CopyText = copyTextAction,
            OcrCompleted = ocrCompletedHandler,
            GetPrivacyPreferences = privacyPreferencesProvider,
            EditModeEntering = OnPinWindowEditModeEntering,
            GetCompareCandidates = GetCompareMenuOptions,
            RequestCompareWithPin = HandleComparePinRequested,
            RequestBeautify = HandleBeautifyPinRequested,
            GetBeautifyPreferences = beautifyPreferencesProvider,
            UpdateBeautifyPreferences = beautifyPreferencesChangedHandler,
            GetAnnotationPreferences = annotationPreferencesProvider,
            UpdateAnnotationPreferences = annotationPreferencesChangedHandler,
            GetSingleCustomActions = getSingleCustomActions,
            RequestRunCustomAction = requestRunCustomAction,
            PinDelivered = pinDeliveredHandler,
            ActiveTextExtracted = pinActiveTextExtractedHandler,
            BeautifyDelivered = beautifyDeliveredHandler,
            PinActivated = OnPinWindowActivated,
            MarkerChanged = OnPinWindowMarkerChanged,
            AllocateNextMarkerNumber = AllocateNextMarkerNumber,
            CloseAll = CloseAll,
            GetActiveCount = () => ActiveCount,
            OperationFailed = operationFailedHandler
        };
    }

    public int ActiveCount => _activeWindows.Count;

    internal IReadOnlyList<PinWindow> ActiveWindows => _activeWindows;

    /// <summary>
    /// 从截屏选区原位贴图：图像像素与原截屏选区 1:1 零偏移重合，支持无损透传初始本地矢量标注栈。
    /// </summary>
    public PinWindow PinAtSelection(
        CapturedImage image,
        IReadOnlyList<AnnotationItem>? initialAnnotations = null,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? historyBinding = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(image);

        PixelRect sourceBounds = image.SourceBounds.IsEmpty
            ? new PixelRect(0, 0, image.Width, image.Height)
            : image.SourceBounds;

        MonitorInfo? targetMonitor = FindMonitorForPoint(
            sourceBounds.Left + (sourceBounds.Width / 2),
            sourceBounds.Top + (sourceBounds.Height / 2));

        PinPlacementResult placement = PinWindowMath.ComputeInPlacePinBounds(
            sourceBounds,
            PinWindow.BorderPhysicalPixels);

        return CreateAndTrackWindow(image, placement, targetMonitor, initialAnnotations, sourceWindowTitle, sourceProcessName, historyBinding);
    }

    /// <summary>
    /// 贴图超长或超大图像（如滚动长截图）：依据原始选区解析所在显示器与锚点，在目标屏工作区内按比例优雅缩放适配。
    /// </summary>
    public PinWindow PinFitted(
        CapturedImage image,
        PixelRect? anchorSelectionBounds = null,
        IReadOnlyList<AnnotationItem>? initialAnnotations = null,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? historyBinding = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(image);

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        PixelRect effectiveAnchor = anchorSelectionBounds is { IsEmpty: false } sel
            ? sel
            : image.SourceBounds;

        MonitorInfo targetMonitor = ResolveMonitorByIntersection(effectiveAnchor, monitors);
        int anchorX;
        int anchorY;

        if (!effectiveAnchor.IsEmpty)
        {
            PixelRect overlap = SelectionMath.Clamp(effectiveAnchor, targetMonitor.PhysicalBounds);
            PixelRect basis = overlap.IsEmpty ? effectiveAnchor : overlap;
            anchorX = basis.Left + (basis.Width / 2);
            anchorY = basis.Top + (basis.Height / 2);
        }
        else
        {
            PixelRect workArea = targetMonitor.WorkAreaBounds.IsEmpty
                ? targetMonitor.PhysicalBounds
                : targetMonitor.WorkAreaBounds;
            anchorX = workArea.Left + (workArea.Width / 2);
            anchorY = workArea.Top + (workArea.Height / 2);
        }

        PinPlacementResult placement = PinWindowMath.ComputeFittedPinBounds(
            image.Width,
            image.Height,
            anchorX,
            anchorY,
            targetMonitor,
            PinWindow.BorderPhysicalPixels);

        return CreateAndTrackWindow(image, placement, targetMonitor, initialAnnotations, sourceWindowTitle, sourceProcessName, historyBinding);
    }

    /// <summary>
    /// 全局热键 F3 粘贴剪贴板图片到桌面光标所在显示器。
    /// </summary>
    public PinWindow PinFromClipboard(
        CapturedImage image,
        IReadOnlyList<AnnotationItem>? initialAnnotations = null,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? historyBinding = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(image);

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        MonitorInfo targetMonitor;
        int cursorX;
        int cursorY;

        if (Win32WindowHelper.TryGetPhysicalCursorPosition(out int px, out int py))
        {
            cursorX = px;
            cursorY = py;
            targetMonitor = MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, px, py)
                ?? (monitors.Count > 0 ? monitors[0] : CreateFallbackMonitor());
        }
        else
        {
            targetMonitor = monitors.Count > 0 ? monitors[0] : CreateFallbackMonitor();
            cursorX = targetMonitor.WorkAreaBounds.Left + (targetMonitor.WorkAreaBounds.Width / 2);
            cursorY = targetMonitor.WorkAreaBounds.Top + (targetMonitor.WorkAreaBounds.Height / 2);
        }

        PinPlacementResult placement = PinWindowMath.ComputeClipboardPinBounds(
            image.Width,
            image.Height,
            cursorX,
            cursorY,
            targetMonitor,
            PinWindow.BorderPhysicalPixels);

        return CreateAndTrackWindow(
            image,
            placement,
            targetMonitor,
            initialAnnotations,
            sourceWindowTitle,
            sourceProcessName,
            historyBinding);
    }

    public void CloseAll()
    {
        CloseAllBeautifyWindows();
        CloseAllCompareWindows();
        CloseAllEdgeShelves();

        PinWindow[] snapshot = _activeWindows.ToArray();
        _activeWindows.Clear();
        _pinActivationOrder.Clear();
        _areAllHidden = false;

        foreach (PinWindow window in snapshot)
        {
            try
            {
                window.Close();
            }
            catch
            {
                // 忽略已关闭窗口异常，继续释放其余贴图窗。
            }
        }

        NotifyLiveStateChanged();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            CloseAll();
        }
    }

    private PinWindow CreateAndTrackWindow(
        CapturedImage image,
        PinPlacementResult placement,
        MonitorInfo? targetMonitor,
        IReadOnlyList<AnnotationItem>? initialAnnotations = null,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? historyBinding = null)
    {
        if (_areAllHidden)
        {
            // 隐藏态下新建贴图时自动先恢复既有贴图可见性，确保新贴图立即可见且管理器状态不分裂。
            SetAllHidden(false);
        }

        double scaleX = targetMonitor?.ScaleX ?? 1.0;
        double scaleY = targetMonitor?.ScaleY ?? 1.0;

        PinWindow window = new(
            image,
            placement,
            scaleX,
            scaleY,
            _windowCallbacks,
            initialAnnotations,
            sourceWindowTitle,
            sourceProcessName,
            historyBinding);
        window.Closed += OnPinWindowClosed;
        _activeWindows.Add(window);
        window.Present(activate: true);
        NotifyLiveStateChanged();
        return window;
    }

    private void OnPinWindowEditModeEntering(PinWindow enteringWindow)
    {
        PinWindow[] snapshot = _activeWindows.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
        {
            PinWindow other = snapshot[i];
            if (!ReferenceEquals(other, enteringWindow) && other.IsAnnotationEditMode)
            {
                other.ExitAnnotationEditMode(commitPending: true);
            }
        }
    }

    private void OnPinWindowClosed(object? sender, EventArgs e)
    {
        if (sender is PinWindow window)
        {
            window.Closed -= OnPinWindowClosed;
            DetachPinFromEdgeShelf(window);
            _ = _activeWindows.Remove(window);
            _ = _pinActivationOrder.Remove(window);
            ClearComparePromptsReferencing(window);
            if (_activeWindows.Count == 0)
            {
                _areAllHidden = false;
            }

            NotifyLiveStateChanged();
        }
    }

    private MonitorInfo? FindMonitorForPoint(int physicalX, int physicalY)
    {
        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            return null;
        }

        return MonitorTopologyCalculator.FindMonitorContainingPoint(monitors, physicalX, physicalY)
            ?? monitors[0];
    }

    private static MonitorInfo ResolveMonitorByIntersection(PixelRect bounds, IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count == 0)
        {
            return CreateFallbackMonitor();
        }

        if (!bounds.IsEmpty)
        {
            MonitorInfo? best = null;
            long bestArea = 0;

            for (int i = 0; i < monitors.Count; i++)
            {
                MonitorInfo monitor = monitors[i];
                PixelRect overlap = SelectionMath.Clamp(bounds, monitor.PhysicalBounds);
                if (overlap.IsEmpty)
                {
                    continue;
                }

                long area = (long)overlap.Width * overlap.Height;
                if (best is null || area > bestArea || (area == bestArea && monitor.IsPrimary && !best.IsPrimary))
                {
                    best = monitor;
                    bestArea = area;
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        foreach (MonitorInfo monitor in monitors)
        {
            if (monitor.IsPrimary)
            {
                return monitor;
            }
        }

        return monitors[0];
    }

    private static MonitorInfo CreateFallbackMonitor()
    {
        PixelRect bounds = new(0, 0, 1920, 1080);
        return new MonitorInfo("FALLBACK", bounds, bounds, 96, 96, IsPrimary: true);
    }
}
