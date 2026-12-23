using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Queue;

/// <summary>
/// 从悬浮队列胶囊发起「拼图并进入美化预览」时携带的原始高清拼图与本次参与拼图的快照 ID。
/// </summary>
public sealed record CollageBeautifyPreviewRequest(
    CollageRenderResult CollageResult,
    IReadOnlyList<Guid> SourceItemIds);

/// <summary>
/// 连拍队列批量保存到固定目录的结构化结果。
/// </summary>
public sealed record QueueBatchSaveResult(
    bool Succeeded,
    int SavedCount,
    string TargetDirectory,
    string Message,
    IReadOnlyList<string> SavedFilePaths);

/// <summary>
/// 协调连拍暂存队列、三形态交付服务与桌面悬浮队列胶囊（QueueDockWindow）的生命周期：
/// - 响应 StagingQueueController.Changed（基于单调版本号防止旧快照覆盖新状态）；
/// - 按用户确认策略：默认浮现于最后一次入队截图所在显示器工作区右下角（避开任务栏），支持拖拽位置；
/// - 抓屏前自动临时隐藏并 DwmFlush 防截入，截屏结束或异常时必定恢复；
/// - 交付后默认保留队列（ClearQueueAfterDelivery=false），胶囊内提供一键切换开关。
/// </summary>
public sealed class QueueDockManager : IDisposable
{
    private readonly StagingQueueController _queue;
    private readonly QueueDeliveryService _deliveryService;
    private readonly IMonitorService _monitorService;
    private readonly Dispatcher _dispatcher;
    private readonly Action _flushDwmAction;

    private QueueDockWindow? _dockWindow;
    private long _lastAppliedVersion = -1;
    private PixelRect? _lastCapturedSourceBounds;
    private PixelRect _lastDockPhysicalBounds = PixelRect.Empty;
    private bool _hasUserCustomPosition;
    private bool _isCaptureSuspended;
    private int _disposed;

    public QueueDockManager(
        StagingQueueController queue,
        QueueDeliveryService deliveryService,
        IMonitorService monitorService,
        Dispatcher? dispatcher = null,
        Action? flushDwmAction = null,
        QueuePreferences? initialPreferences = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(deliveryService);
        ArgumentNullException.ThrowIfNull(monitorService);

        _queue = queue;
        _deliveryService = deliveryService;
        _monitorService = monitorService;
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _flushDwmAction = flushDwmAction ?? Win32WindowHelper.FlushDwmComposition;

        if (initialPreferences is not null)
        {
            QueuePreferences normalized = initialPreferences.Normalize();
            SelectedCollageLayout = normalized.CollageLayout;
            ShowCollageStepBadges = normalized.ShowCollageStepBadges;
            SelectedPathFormatMode = normalized.PathFormatMode;
            ClearQueueAfterDelivery = normalized.ClearQueueAfterDelivery;
            ApplyBeautifyToCollage = normalized.ApplyBeautifyToCollage;
        }

        _queue.Changed += OnQueueChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public event Action? ContinueCaptureRequested;

    public event Action? DeliveryStarting;

    public event Action? DeliveryFinished;

    public event Action<QueueDeliveryResult>? DeliveryCompleted;

    public event Action<QueueBatchSaveResult>? BatchSaveCompleted;

    public event Action<QueuePreferences>? PreferencesChanged;

    public event Action? QueueStateChanged;

    public event Action<CustomActionConfig>? CustomActionRequested;

    public event Action<CollageBeautifyPreviewRequest>? OpenSmartCollageBeautifyPreviewRequested;

    /// <summary>
    /// 当前美化出片预设读取回调；开启「智能拼图默认套用美化外壳」时使用。
    /// </summary>
    public Func<BeautifyOptions>? BeautifyPreferencesProvider { get; set; }

    /// <summary>
    /// 当前已启用且支持 Queue/Both 作用域的自定义动作提供者；为空或返回空列表时队列胶囊完全隐藏入口。
    /// </summary>
    public Func<IReadOnlyList<CustomActionConfig>>? QueueCustomActionsProvider { get; set; }

    /// <summary>
    /// 连拍队列一键批量保存到固定目录处理器（按当前队列显示顺序无覆盖落盘，严禁重复写入历史库）。
    /// </summary>
    public Func<IReadOnlyList<StagingQueueItem>, QueueBatchSaveResult>? BatchSaveToFixedDirectoryHandler { get; set; }

    public int QueueCount => _queue.Count;

    public int MaxItems => _queue.Options.MaxItems;

    public bool IsCaptureSuspended => _isCaptureSuspended;

    public bool IsDockVisible => _dockWindow is { IsVisible: true };

    public bool HasUserCustomPosition => _hasUserCustomPosition;

    public PixelRect LastDockPhysicalBounds => _lastDockPhysicalBounds;

    public CollageLayout SelectedCollageLayout { get; private set; } = CollageLayout.Vertical;

    public bool ShowCollageStepBadges { get; private set; } = true;

    public AiPathFormatMode SelectedPathFormatMode { get; private set; } = AiPathFormatMode.NewLineList;

    /// <summary>
    /// 交付成功后是否自动清空队列（按用户确认策略默认 false：保留队列以便连续走多图/拼图/路径）。
    /// </summary>
    public bool ClearQueueAfterDelivery { get; private set; }

    /// <summary>
    /// 点击一键「智能拼图」时是否自动套用当前美化外壳预设（默认 false，保证老用户零行为变化）。
    /// </summary>
    public bool ApplyBeautifyToCollage { get; private set; }

    public QueuePreferences CurrentPreferences => new()
    {
        CollageLayout = SelectedCollageLayout,
        ShowCollageStepBadges = ShowCollageStepBadges,
        PathFormatMode = SelectedPathFormatMode,
        ClearQueueAfterDelivery = ClearQueueAfterDelivery,
        ApplyBeautifyToCollage = ApplyBeautifyToCollage
    };

    internal QueueDockWindow? DockWindow => _dockWindow;

    public bool TryEnqueue(
        CapturedImage image,
        out StagingQueueItem? item,
        ReadOnlySpan<byte> preEncodedPng = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(image);

        if (!image.SourceBounds.IsEmpty)
        {
            _lastCapturedSourceBounds = image.SourceBounds;
        }

        return _queue.TryEnqueue(image, out item, preEncodedPng);
    }

    /// <summary>
    /// 在抓屏开始前隐藏悬浮队列胶囊并等待 DWM 提交帧，确保胶囊绝不被截入画面或干扰 DWM 窗口吸附。
    /// </summary>
    public void SuspendForCapture()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _isCaptureSuspended = true;
        if (_dockWindow is { IsVisible: true })
        {
            _dockWindow.HideDock();
            _flushDwmAction();
        }
    }

    /// <summary>
    /// 截屏会话结束（无论入队、复制、取消或异常）后恢复悬浮胶囊展示。
    /// </summary>
    public void ResumeAfterCapture()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _isCaptureSuspended = false;
        RefreshDockUi(_queue.GetItemsSnapshot(), _queue.Version);
    }

    public void ShowAndRecenterDock()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _hasUserCustomPosition = false;
        RefreshDockUi(_queue.GetItemsSnapshot(), _queue.Version);
    }

    public void RemoveItem(Guid id)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = _queue.RemoveById(id);
    }

    public void MoveItem(Guid id, int targetIndex)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = _queue.MoveById(id, targetIndex);
    }

    public void ClearQueue()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = _queue.Clear();
    }

    public void SetCollageLayout(CollageLayout layout)
    {
        bool changed = SelectedCollageLayout != layout;
        SelectedCollageLayout = layout;
        _dockWindow?.SyncOptionButtons();
        if (changed)
        {
            PreferencesChanged?.Invoke(CurrentPreferences);
        }
    }

    public void ToggleCollageStepBadges()
    {
        ShowCollageStepBadges = !ShowCollageStepBadges;
        _dockWindow?.SyncOptionButtons();
        PreferencesChanged?.Invoke(CurrentPreferences);
    }

    public void TogglePathFormatMode()
    {
        SelectedPathFormatMode = SelectedPathFormatMode == AiPathFormatMode.NewLineList
            ? AiPathFormatMode.AtMention
            : AiPathFormatMode.NewLineList;
        _dockWindow?.SyncOptionButtons();
        PreferencesChanged?.Invoke(CurrentPreferences);
    }

    public void ToggleClearQueueAfterDelivery()
    {
        ClearQueueAfterDelivery = !ClearQueueAfterDelivery;
        _dockWindow?.SyncOptionButtons();
        PreferencesChanged?.Invoke(CurrentPreferences);
    }

    public void ToggleApplyBeautifyToCollage()
    {
        ApplyBeautifyToCollage = !ApplyBeautifyToCollage;
        _dockWindow?.SyncOptionButtons();
        PreferencesChanged?.Invoke(CurrentPreferences);
    }

    public void ApplyPreferences(QueuePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        QueuePreferences normalized = preferences.Normalize();
        SelectedCollageLayout = normalized.CollageLayout;
        ShowCollageStepBadges = normalized.ShowCollageStepBadges;
        SelectedPathFormatMode = normalized.PathFormatMode;
        ClearQueueAfterDelivery = normalized.ClearQueueAfterDelivery;
        ApplyBeautifyToCollage = normalized.ApplyBeautifyToCollage;
        _dockWindow?.SyncOptionButtons();
    }

    public void RequestContinueCapture()
    {
        ContinueCaptureRequested?.Invoke();
    }

    internal IReadOnlyList<CustomActionConfig> GetAvailableQueueCustomActions()
    {
        IReadOnlyList<CustomActionConfig>? actions = QueueCustomActionsProvider?.Invoke();
        if (actions is null || actions.Count == 0)
        {
            return [];
        }

        List<CustomActionConfig>? matched = null;
        for (int i = 0; i < actions.Count; i++)
        {
            CustomActionConfig? action = actions[i];
            if (action is not null && action.Enabled && action.SupportsQueue)
            {
                matched ??= [];
                matched.Add(action);
            }
        }

        return matched is null ? [] : matched;
    }

    public void RequestRunCustomAction(CustomActionConfig action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Volatile.Read(ref _disposed) != 0 || _queue.IsEmpty)
        {
            return;
        }

        CustomActionRequested?.Invoke(action);
    }

    public void ShowCustomActionFeedback(string message, bool isError)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        void Apply()
        {
            if (Volatile.Read(ref _disposed) == 0 && _dockWindow is { IsVisible: true })
            {
                _dockWindow.ShowFeedback(message, isError);
            }
        }

        if (_dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            _ = _dispatcher.BeginInvoke(Apply);
        }
    }

    public void RefreshCustomActionsUi()
    {
        if (Volatile.Read(ref _disposed) != 0 || _dockWindow is null)
        {
            return;
        }

        void Apply()
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _dockWindow?.SyncCustomActionButtons();
            }
        }

        if (_dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            _ = _dispatcher.BeginInvoke(Apply);
        }
    }

    public QueueDeliveryResult DeliverFileDropList()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        DeliveryStarting?.Invoke();
        try
        {
            QueueDeliveryResult result;
            try
            {
                result = _deliveryService.DeliverFileDropList(clearQueueOnSuccess: ClearQueueAfterDelivery);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[QueueDock] DeliverFileDropList failed: {ex}");
                result = QueueDeliveryResult.Fail(QueueDeliveryKind.FileDropList, ex.Message);
            }

            HandleDeliveryOutcome(result);
            return result;
        }
        finally
        {
            DeliveryFinished?.Invoke();
        }
    }

    public QueueDeliveryResult DeliverSmartCollage()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        DeliveryStarting?.Invoke();
        try
        {
            QueueDeliveryResult result;
            try
            {
                CollageOptions options = new()
                {
                    Layout = SelectedCollageLayout,
                    ShowStepBadges = ShowCollageStepBadges
                };
                BeautifyOptions? beautifyOptions = ApplyBeautifyToCollage
                    ? (BeautifyPreferencesProvider?.Invoke() ?? BeautifyOptions.Default).Normalize()
                    : null;
                result = _deliveryService.DeliverSmartCollage(
                    options,
                    clearQueueOnSuccess: ClearQueueAfterDelivery,
                    beautifyOptions: beautifyOptions);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[QueueDock] DeliverSmartCollage failed: {ex}");
                result = QueueDeliveryResult.Fail(QueueDeliveryKind.SmartCollage, ex.Message);
            }

            HandleDeliveryOutcome(result);
            return result;
        }
        finally
        {
            DeliveryFinished?.Invoke();
        }
    }

    public SmartCollagePreviewBuildResult RequestOpenSmartCollageBeautifyPreview()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        SmartCollagePreviewBuildResult buildResult;
        try
        {
            CollageOptions options = new()
            {
                Layout = SelectedCollageLayout,
                ShowStepBadges = ShowCollageStepBadges
            };
            buildResult = _deliveryService.BuildSmartCollageForPreview(options);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[QueueDock] BuildSmartCollageForPreview failed: {ex}");
            buildResult = SmartCollagePreviewBuildResult.Fail(ex.Message);
        }

        if (!buildResult.Succeeded || buildResult.CollageResult is null)
        {
            if (_dockWindow is { IsVisible: true })
            {
                _dockWindow.ShowFeedback(
                    $"拼图预览失败：{buildResult.FailureReason ?? "队列为空或缓存读取失败"}",
                    isError: true);
            }

            return buildResult;
        }

        OpenSmartCollageBeautifyPreviewRequested?.Invoke(
            new CollageBeautifyPreviewRequest(buildResult.CollageResult, buildResult.EffectiveItemIds));
        return buildResult;
    }

    public int CompleteExternalCollageDeliveryIfAutoClear(IReadOnlyList<Guid> deliveredItemIds)
    {
        ArgumentNullException.ThrowIfNull(deliveredItemIds);
        if (Volatile.Read(ref _disposed) != 0 || !ClearQueueAfterDelivery || deliveredItemIds.Count == 0)
        {
            return 0;
        }

        return _deliveryService.RemoveDeliveredItems(deliveredItemIds);
    }

    public QueueDeliveryResult DeliverFormattedPaths()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        DeliveryStarting?.Invoke();
        try
        {
            QueueDeliveryResult result;
            try
            {
                AiPathFormatOptions options = new()
                {
                    Mode = SelectedPathFormatMode
                };
                result = _deliveryService.DeliverFormattedPaths(options, clearQueueOnSuccess: ClearQueueAfterDelivery);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[QueueDock] DeliverFormattedPaths failed: {ex}");
                result = QueueDeliveryResult.Fail(QueueDeliveryKind.FormattedPaths, ex.Message);
            }

            HandleDeliveryOutcome(result);
            return result;
        }
        finally
        {
            DeliveryFinished?.Invoke();
        }
    }

    public QueueBatchSaveResult DeliverBatchSaveToFixedDirectory()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        DeliveryStarting?.Invoke();
        try
        {
            IReadOnlyList<StagingQueueItem> items = _queue.GetItemsSnapshot();
            QueueBatchSaveResult result;
            if (items.Count == 0)
            {
                result = new QueueBatchSaveResult(false, 0, string.Empty, "当前连拍队列为空，无法保存。", []);
            }
            else if (BatchSaveToFixedDirectoryHandler is null)
            {
                result = new QueueBatchSaveResult(false, 0, string.Empty, "批量保存功能尚未初始化。", []);
            }
            else
            {
                try
                {
                    result = BatchSaveToFixedDirectoryHandler(items);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[QueueDock] DeliverBatchSaveToFixedDirectory failed: {ex}");
                    result = new QueueBatchSaveResult(false, 0, string.Empty, $"批量保存失败：{ex.Message}", []);
                }

                if (result.Succeeded && ClearQueueAfterDelivery)
                {
                    Guid[] deliveredIds = new Guid[items.Count];
                    for (int i = 0; i < items.Count; i++)
                    {
                        deliveredIds[i] = items[i].Id;
                    }

                    _ = _deliveryService.RemoveDeliveredItems(deliveredIds);
                }
            }

            if (_dockWindow is { IsVisible: true } && !string.IsNullOrWhiteSpace(result.Message))
            {
                string feedbackText = result.Succeeded && !result.Message.StartsWith('✓')
                    ? $"✓ {result.Message}"
                    : result.Message;
                _dockWindow.ShowFeedback(feedbackText, isError: !result.Succeeded);
            }

            BatchSaveCompleted?.Invoke(result);
            return result;
        }
        finally
        {
            DeliveryFinished?.Invoke();
        }
    }

    public void PruneCacheSafe()
    {
        try
        {
            _ = _queue.PruneCache();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[QueueDock] Cache prune skipped due to error: {ex.Message}");
        }
    }

    internal void CommitUserDragPosition(PixelRect draggedPhysicalBounds)
    {
        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        PixelRect clamped = QueueDockPlacementMath.ClampToMonitors(draggedPhysicalBounds, monitors);
        _hasUserCustomPosition = true;
        _lastDockPhysicalBounds = clamped;

        if (_dockWindow is { IsVisible: true } && _dockWindow.WindowHandle != nint.Zero)
        {
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_dockWindow.WindowHandle, clamped.X, clamped.Y);
        }
    }

    internal void AlignVisibleBoundsAfterLayout(PixelRect actualPhysicalBounds)
    {
        if (actualPhysicalBounds.IsEmpty || _dockWindow is not { IsVisible: true } || _dockWindow.WindowHandle == nint.Zero)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            _lastDockPhysicalBounds = actualPhysicalBounds;
            return;
        }

        PixelRect aligned;
        if (_hasUserCustomPosition)
        {
            aligned = QueueDockPlacementMath.ClampToMonitors(actualPhysicalBounds, monitors);
        }
        else
        {
            MonitorInfo? targetMonitor = QueueDockPlacementMath.ResolveTargetMonitor(monitors, _lastCapturedSourceBounds);
            if (targetMonitor is null)
            {
                _lastDockPhysicalBounds = actualPhysicalBounds;
                return;
            }

            int marginPhys = Math.Max(12, DpiScaleMath.ToPhysicalPixel(QueueDockPlacementMath.DefaultEdgeMarginPhysical, targetMonitor.ScaleX));
            aligned = QueueDockPlacementMath.ComputeDefaultBounds(
                targetMonitor,
                actualPhysicalBounds.Width,
                actualPhysicalBounds.Height,
                marginPhys);
        }

        _lastDockPhysicalBounds = aligned;
        if (aligned.X != actualPhysicalBounds.X || aligned.Y != actualPhysicalBounds.Y)
        {
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_dockWindow.WindowHandle, aligned.X, aligned.Y);
        }
    }

    internal void EnsureVisibleBoundsWithinWorkArea(PixelRect actualPhysicalBounds)
    {
        if (actualPhysicalBounds.IsEmpty || _dockWindow is not { IsVisible: true } || _dockWindow.WindowHandle == nint.Zero)
        {
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            return;
        }

        PixelRect clamped = QueueDockPlacementMath.ClampToMonitors(actualPhysicalBounds, monitors);
        if (clamped.X != actualPhysicalBounds.X || clamped.Y != actualPhysicalBounds.Y)
        {
            _lastDockPhysicalBounds = clamped;
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_dockWindow.WindowHandle, clamped.X, clamped.Y);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.Changed -= OnQueueChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_dockWindow is not null)
        {
            try
            {
                _dockWindow.CloseForDisposal();
            }
            catch
            {
                // 忽略窗口关闭异常，确保资源释放完成。
            }

            _dockWindow = null;
        }
    }

    private void OnQueueChanged(object? sender, StagingQueueChangedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            RefreshDockUi(e.Items, e.Version);
            QueueStateChanged?.Invoke();
        }
        else
        {
            _ = _dispatcher.BeginInvoke(() =>
            {
                RefreshDockUi(e.Items, e.Version);
                QueueStateChanged?.Invoke();
            });
        }
    }

    private void RefreshDockUi(IReadOnlyList<StagingQueueItem> items, long version)
    {
        if (Volatile.Read(ref _disposed) != 0 || version < _lastAppliedVersion)
        {
            return;
        }

        _lastAppliedVersion = version;

        if (items.Count == 0)
        {
            _hasUserCustomPosition = false;
            _lastDockPhysicalBounds = PixelRect.Empty;
            _dockWindow?.UpdateItems(items);
            _dockWindow?.HideDock();
            return;
        }

        if (_isCaptureSuspended)
        {
            _dockWindow?.UpdateItems(items);
            return;
        }

        QueueDockWindow window = EnsureDockWindow();
        window.UpdateItems(items);

        PixelRect targetBounds = ComputeDockPhysicalBounds(window);
        _lastDockPhysicalBounds = targetBounds;
        window.PresentNoActivate(targetBounds);
    }

    private QueueDockWindow EnsureDockWindow()
    {
        _dockWindow ??= new QueueDockWindow(this);
        return _dockWindow;
    }

    private PixelRect ComputeDockPhysicalBounds(QueueDockWindow window)
    {
        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        MonitorInfo? targetMonitor = QueueDockPlacementMath.ResolveTargetMonitor(monitors, _lastCapturedSourceBounds);

        double scaleX = targetMonitor?.ScaleX ?? 1.0;
        double scaleY = targetMonitor?.ScaleY ?? 1.0;
        (double logicalWidth, double logicalHeight) = window.MeasureDesiredLogicalSize();
        int physWidth = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalWidth, scaleX));
        int physHeight = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalHeight, scaleY));

        if (_hasUserCustomPosition && !_lastDockPhysicalBounds.IsEmpty && monitors.Count > 0)
        {
            PixelRect desired = new(_lastDockPhysicalBounds.X, _lastDockPhysicalBounds.Y, physWidth, physHeight);
            return QueueDockPlacementMath.ClampToMonitors(desired, monitors);
        }

        if (targetMonitor is null)
        {
            return new PixelRect(16, 16, physWidth, physHeight);
        }

        int marginPhys = Math.Max(12, DpiScaleMath.ToPhysicalPixel(QueueDockPlacementMath.DefaultEdgeMarginPhysical, scaleX));
        return QueueDockPlacementMath.ComputeDefaultBounds(targetMonitor, physWidth, physHeight, marginPhys);
    }

    private void HandleDeliveryOutcome(QueueDeliveryResult result)
    {
        if (_dockWindow is { IsVisible: true })
        {
            string message = FormatFeedbackMessage(result);
            _dockWindow.ShowFeedback(message, isError: !result.Succeeded);
        }

        DeliveryCompleted?.Invoke(result);
    }

    private static string FormatFeedbackMessage(QueueDeliveryResult result)
    {
        if (!result.Succeeded)
        {
            return $"交付失败：{result.FailureReason ?? "剪贴板繁忙，请重试"}";
        }

        return result.Kind switch
        {
            QueueDeliveryKind.FileDropList => string.Create(
                CultureInfo.InvariantCulture,
                $"✓ 已复制 {result.DeliveredItemCount} 张原图，按 Ctrl+V 一次粘贴"),
            QueueDeliveryKind.SmartCollage => result.IsBeautified
                ? (result.CollageResult is { } beautifiedCollage
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"✓ 已复制美化拼图 ({result.DeliveredItemCount} 张 · {beautifiedCollage.Image.Width}×{beautifiedCollage.Image.Height})")
                    : string.Create(CultureInfo.InvariantCulture, $"✓ 已复制美化拼图 ({result.DeliveredItemCount} 张)"))
                : (result.CollageResult is { } collage
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"✓ 已复制拼图 ({result.DeliveredItemCount} 张 · {collage.Image.Width}×{collage.Image.Height})")
                    : string.Create(CultureInfo.InvariantCulture, $"✓ 已复制拼图 ({result.DeliveredItemCount} 张)")),
            QueueDeliveryKind.FormattedPaths => string.Create(
                CultureInfo.InvariantCulture,
                $"✓ 已复制 {result.DeliveredItemCount} 条本地路径，可直接粘贴给 AI"),
            _ => "✓ 已写入剪贴板"
        };
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || !IsDockVisible || _isCaptureSuspended)
            {
                return;
            }

            RefreshDockUi(_queue.GetItemsSnapshot(), _queue.Version);
        });
    }
}
