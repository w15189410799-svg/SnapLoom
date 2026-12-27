using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.Chrome;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Capture;
using ScreenshotApp.Platform.Windows.Clipboard;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Input;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows;

public partial class App : Application, IDisposable
{
    private const string SingleInstanceMutexName = @"Local\ScreenshotApp_Windows_SingleInstance";

    private Mutex? _singleInstanceMutex;
    private Win32HotkeyService? _hotkeyService;
    private IDisposable? _activeHotkeyRegistration;
    private IDisposable? _pinHotkeyRegistration;
    private Win32ClipboardService? _clipboardService;
    private OcrEngineRouter? _ocrService;
    private Win32TrayIcon? _trayIcon;
    private OverlayCoordinator? _overlayCoordinator;
    private ScrollingCaptureCoordinator? _scrollingCaptureCoordinator;
    private PinWindowManager? _pinWindowManager;
    private QueueDockManager? _queueDockManager;

    private HotkeyBinding _currentHotkey = HotkeyBinding.DefaultF1;
    private string? _lastSaveDirectory;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _ = DpiAwarenessScope.TrySetProcessPerMonitorV2();
        DispatcherUnhandledException += OnAppDispatcherUnhandledException;

        if (!TryAcquireSingleInstanceMutex(e.Args))
        {
            Shutdown(0);
            return;
        }

        AppConfigLoadResult configLoadResult = InitializeConfigurationAndStartup(e.Args, out OverlayLifecycleOptions lifecycleOptions);

        Win32MonitorService monitorService = new();
        _monitorService = monitorService;
        GdiScreenCaptureService captureService = new(GdiCaptureOptions.Default);
        Win32WindowDetector windowDetector = new(monitorService);
        Win32SubRegionDetector subRegionDetector = new(windowDetector);

        _clipboardService = new Win32ClipboardService();
        InitializeOcrSubsystem();
        InitializePinWorkspaceSubsystem();
        InitializeHistorySubsystem();

        DiskQueueImageStore queueStore = new(DiskQueueImageStore.GetDefaultCacheDirectory());
        StagingQueueController stagingQueue = new(queueStore);
        InitializeQueueHistoryMetadataTracking(stagingQueue);
        InitializePipelineSubsystem(queueStore, stagingQueue);

        _pinWindowManager = new PinWindowManager(
            monitorService,
            copyImageAction: CopyImageToClipboard,
            saveImageAction: SaveImageFromWindow,
            operationFailedHandler: OnPinOperationFailed,
            ocrService: _ocrService,
            copyTextAction: CopyTextToClipboard,
            ocrCompletedHandler: OnPinOcrCompleted,
            pushToQueueAction: TryEnqueuePinImage,
            privacyPreferencesProvider: () => _appConfig.Privacy,
            beautifyPreferencesProvider: () => _appConfig.Beautify,
            beautifyPreferencesChangedHandler: OnBeautifyPreferencesChanged,
            getSingleCustomActions: GetEnabledSingleCustomActions,
            requestRunCustomAction: OnPinCustomActionRequested,
            pinDeliveredHandler: OnPinDeliveredForHistory,
            pinActiveTextExtractedHandler: OnPinActiveTextExtractedForHistory,
            beautifyDeliveredHandler: OnBeautifyDeliveredForHistory,
            saveImageWithResultAction: SaveImageFromWindowWithResult,
            pushToQueueWithContextAction: TryEnqueuePinImageWithContext,
            quickSaveImageAction: QuickSaveImageFromWindow,
            annotationPreferencesProvider: () => _appConfig.Annotation,
            annotationPreferencesChangedHandler: OnPinAnnotationPreferencesChanged);

        QueueDeliveryService deliveryService = new(stagingQueue, queueStore, _clipboardService);
        _queueDockManager = new QueueDockManager(
            stagingQueue,
            deliveryService,
            monitorService,
            Dispatcher,
            initialPreferences: _appConfig.Queue);
        _queueDockManager.BeautifyPreferencesProvider = () => _appConfig.Beautify;
        _queueDockManager.QueueCustomActionsProvider = GetEnabledQueueCustomActions;
        _queueDockManager.BatchSaveToFixedDirectoryHandler = items => BatchQuickSaveQueueCore(
            items,
            queueStore,
            _appConfig.Export,
            _lastSaveDirectory,
            DateTimeOffset.Now,
            _lastQueueSourceWindowTitle);
        _queueDockManager.CustomActionRequested += OnQueueCustomActionRequested;
        _queueDockManager.OpenSmartCollageBeautifyPreviewRequested += OnQueueCollageBeautifyPreviewRequested;
        _queueDockManager.ContinueCaptureRequested += OnTriggerCaptureRequested;
        _queueDockManager.DeliveryStarting += OnQueueDeliveryStarting;
        _queueDockManager.DeliveryFinished += OnQueueDeliveryFinished;
        _queueDockManager.DeliveryCompleted += OnQueueDeliveryCompleted;
        _queueDockManager.BatchSaveCompleted += OnQueueBatchSaveCompleted;
        _queueDockManager.PreferencesChanged += OnQueuePreferencesChanged;
        _queueDockManager.PruneCacheSafe();

        _overlayCoordinator = new OverlayCoordinator(
            monitorService,
            captureService,
            windowDetector,
            lifecycleOptions,
            Dispatcher,
            initialAnnotationPreferences: _appConfig.Annotation,
            ocrService: _ocrService,
            initialPrivacyPreferences: _appConfig.Privacy,
            subRegionDetector: subRegionDetector,
            initialOverlayToolbarPreferences: _appConfig.OverlayToolbar);
        _overlayCoordinator.EnableSmartSubRegionSnap = _appConfig.EnableSmartSubRegionSnap;

        _overlayCoordinator.BeforeScreenCapture += OnBeforeScreenCapture;
        _overlayCoordinator.CaptureSessionEnded += OnCaptureSessionEnded;
        _overlayCoordinator.StagingQueueCountProvider = () => _queueDockManager?.QueueCount ?? 0;
        _overlayCoordinator.SingleCustomActionsProvider = GetEnabledSingleCustomActions;
        _overlayCoordinator.CanStartCaptureGuard = () =>
            _scrollingCaptureCoordinator is not { IsSessionActive: true } && !IsAnyRecordingSessionActive;
        _overlayCoordinator.CopyTextToClipboard = CopyTextToClipboard;
        _overlayCoordinator.SelectionCompleted += OnSelectionCompleted;
        _overlayCoordinator.SessionCancelled += OnMcpOverlaySessionCancelled;
        _overlayCoordinator.ScrollingCaptureRequested += OnScrollingCaptureRequested;
        _overlayCoordinator.RecordingRequested += OnOverlayRecordingRequested;
        _overlayCoordinator.ColorPicked += OnColorPicked;
        _overlayCoordinator.OcrTextExtracted += OnOcrTextExtracted;
        _overlayCoordinator.SmartRedactionOcrCompleted += OnOverlaySmartRedactionOcrCompleted;
        _overlayCoordinator.WarmPoolDestroyed += OnWarmPoolDestroyed;
        _overlayCoordinator.OperationFailed += OnOverlayOperationFailed;
        _overlayCoordinator.PreferencesChanged += OnOverlayPreferencesChanged;

        Win32ScrollInputService scrollInputService = new();
        _scrollingCaptureCoordinator = new ScrollingCaptureCoordinator(
            monitorService,
            captureService,
            scrollInputService,
            dispatcher: Dispatcher,
            initialPreferences: _appConfig.Scrolling);
        _scrollingCaptureCoordinator.CanStartSessionGuard = () =>
            _overlayCoordinator is not { IsSessionActive: true } && !IsAnyRecordingSessionActive;
        _scrollingCaptureCoordinator.BeforeScrollingCapture += OnBeforeScrollingCapture;
        _scrollingCaptureCoordinator.ScrollingSessionEnded += OnScrollingSessionEnded;
        _scrollingCaptureCoordinator.ScrollingCompleted += OnScrollingCompleted;
        _scrollingCaptureCoordinator.OperationFailed += OnScrollingOperationFailed;
        _scrollingCaptureCoordinator.PreferencesChanged += OnScrollingPreferencesChanged;

        InitializeRecordingSubsystem(monitorService);
        InitializeAudioRecordingSubsystem(monitorService);
        InitializeMcpSubsystem(queueStore, stagingQueue, monitorService);

        _hotkeyService = new Win32HotkeyService(HandleBackgroundCallbackError);

        _trayIcon = new Win32TrayIcon(
            tooltip: "SnapLoom",
            contextMenuFactory: BuildTrayContextMenu,
            callbackExceptionHandler: HandleBackgroundCallbackError,
            customContextMenuHandler: ShowModernTrayContextMenu,
            fallbackIcoBytes: DarkWindowChromeHelper.GetBrandIcoBytes());
        _trayIcon.LeftClick += OnTriggerCaptureRequested;

        HotkeyRegistrationMode startupHotkeyMode = ResolveStartupHotkeyRegistrationMode(_isRestartHandoff);
        TryBindHotkey(
            _currentHotkey,
            showSuccessBalloon: false,
            persistOnSuccess: false,
            showFailureBalloon: false,
            registrationMode: startupHotkeyMode);
        TryBindPinHotkey(
            showSuccessBalloon: false,
            showFailureBalloon: false,
            registrationMode: startupHotkeyMode);
        TryBindLivePinHotkeys(startupHotkeyMode);
        InitializeHistoryHotkeyOnStartup(startupHotkeyMode);
        InitializeAudioRecordingHotkeyOnStartup(startupHotkeyMode);

        (string Title, string Message, TrayBalloonIcon Icon)? startupNotice = BuildStartupNotification(
            _isRestartHandoff,
            _isProcessElevated,
            _currentHotkey,
            _captureHotkeyState,
            _pinHotkeyState);
        _isRestartHandoff = false;

        if (startupNotice is { } notice)
        {
            _trayIcon.ShowBalloonTip(notice.Title, notice.Message, notice.Icon);
        }
        else if (configLoadResult.RecoveredFromCorruption && !string.IsNullOrWhiteSpace(configLoadResult.WarningMessage))
        {
            _trayIcon.ShowBalloonTip("配置已恢复默认", configLoadResult.WarningMessage, TrayBalloonIcon.Warning);
        }

        ScheduleAutoRestorePinWorkspaceIfEnabled();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        PersistPinWorkspaceBeforeShutdownOnce();
        FlushHistoryBeforeShutdownOnce();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        PersistPinWorkspaceBeforeShutdownOnce();
        FlushHistoryBeforeShutdownOnce();
        Dispose();
        Debug.Assert(GdiResourceTracker.LiveDIBs == 0, $"Expected LiveDIBs=0 on exit, got {GdiResourceTracker.LiveDIBs}.");
        Debug.Assert(!MediaResourceTracker.HasAnyLiveResources, "Expected MediaResourceTracker live resources == 0 on exit.");
        Debug.Assert(Win32UiaInterop.LiveComObjects == 0, $"Expected Win32UiaInterop.LiveComObjects=0 on exit, got {Win32UiaInterop.LiveComObjects}.");
        base.OnExit(e);
    }

    private void RequestApplicationShutdown()
    {
        PersistPinWorkspaceBeforeShutdownOnce();
        FlushHistoryBeforeShutdownOnce();
        Shutdown(0);
    }

    public void Dispose()
    {
        CloseActiveTrayMenuIfOpen();
        CloseSettingsWindowIfOpen();
        CloseHistoryGalleryWindowIfOpen();
        DispatcherUnhandledException -= OnAppDispatcherUnhandledException;

        _activeHotkeyRegistration?.Dispose();
        _activeHotkeyRegistration = null;

        _pinHotkeyRegistration?.Dispose();
        _pinHotkeyRegistration = null;

        DisposeLivePinHotkeys();
        DisposeHistoryHotkey();
        DisposeAudioRecordingHotkey();

        _hotkeyService?.Dispose();
        _hotkeyService = null;

        DisposeMcpSubsystem();
        DisposeAudioRecordingSubsystem();
        DisposeRecordingSubsystem();

        if (_scrollingCaptureCoordinator is not null)
        {
            _scrollingCaptureCoordinator.CanStartSessionGuard = null;
            _scrollingCaptureCoordinator.BeforeScrollingCapture -= OnBeforeScrollingCapture;
            _scrollingCaptureCoordinator.ScrollingSessionEnded -= OnScrollingSessionEnded;
            _scrollingCaptureCoordinator.ScrollingCompleted -= OnScrollingCompleted;
            _scrollingCaptureCoordinator.OperationFailed -= OnScrollingOperationFailed;
            _scrollingCaptureCoordinator.PreferencesChanged -= OnScrollingPreferencesChanged;
            _scrollingCaptureCoordinator.Dispose();
            _scrollingCaptureCoordinator = null;
        }

        if (_overlayCoordinator is not null)
        {
            _overlayCoordinator.BeforeScreenCapture -= OnBeforeScreenCapture;
            _overlayCoordinator.CaptureSessionEnded -= OnCaptureSessionEnded;
            _overlayCoordinator.StagingQueueCountProvider = null;
            _overlayCoordinator.SingleCustomActionsProvider = null;
            _overlayCoordinator.CanStartCaptureGuard = null;
            _overlayCoordinator.CopyTextToClipboard = null;
            _overlayCoordinator.SelectionCompleted -= OnSelectionCompleted;
            _overlayCoordinator.SessionCancelled -= OnMcpOverlaySessionCancelled;
            _overlayCoordinator.ScrollingCaptureRequested -= OnScrollingCaptureRequested;
            _overlayCoordinator.RecordingRequested -= OnOverlayRecordingRequested;
            _overlayCoordinator.ColorPicked -= OnColorPicked;
            _overlayCoordinator.OcrTextExtracted -= OnOcrTextExtracted;
            _overlayCoordinator.SmartRedactionOcrCompleted -= OnOverlaySmartRedactionOcrCompleted;
            _overlayCoordinator.WarmPoolDestroyed -= OnWarmPoolDestroyed;
            _overlayCoordinator.OperationFailed -= OnOverlayOperationFailed;
            _overlayCoordinator.PreferencesChanged -= OnOverlayPreferencesChanged;
            _overlayCoordinator.Dispose();
            _overlayCoordinator = null;
        }

        if (_queueDockManager is not null)
        {
            _queueDockManager.BeautifyPreferencesProvider = null;
            _queueDockManager.QueueCustomActionsProvider = null;
            _queueDockManager.BatchSaveToFixedDirectoryHandler = null;
            _queueDockManager.CustomActionRequested -= OnQueueCustomActionRequested;
            _queueDockManager.OpenSmartCollageBeautifyPreviewRequested -= OnQueueCollageBeautifyPreviewRequested;
            _queueDockManager.ContinueCaptureRequested -= OnTriggerCaptureRequested;
            _queueDockManager.DeliveryStarting -= OnQueueDeliveryStarting;
            _queueDockManager.DeliveryFinished -= OnQueueDeliveryFinished;
            _queueDockManager.DeliveryCompleted -= OnQueueDeliveryCompleted;
            _queueDockManager.BatchSaveCompleted -= OnQueueBatchSaveCompleted;
            _queueDockManager.PreferencesChanged -= OnQueuePreferencesChanged;
            _queueDockManager.Dispose();
            _queueDockManager = null;
        }

        _pinWindowManager?.Dispose();
        _pinWindowManager = null;

        DisposePipelineSubsystem();
        DisposeHistorySubsystem();

        _clipboardService?.Dispose();
        _clipboardService = null;

        DisposeOcrPackSubsystem();

        _ocrService?.Dispose();
        _ocrService = null;

        if (_trayIcon is not null)
        {
            _trayIcon.LeftClick -= OnTriggerCaptureRequested;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        ReleaseSingleInstanceMutex();

        GC.SuppressFinalize(this);
    }

    private void OnCaptureHotkeyTriggered()
    {
        if (TryForwardRecordedGlobalHotkey(_currentHotkey))
        {
            return;
        }

        OnTriggerCaptureRequested();
    }

    private void OnPinHotkeyTriggered()
    {
        if (TryForwardRecordedGlobalHotkey(HotkeyBinding.DefaultPinF3))
        {
            return;
        }

        if (TryDispatchGlobalPinHotkeyToHistoryGallery(
            _isRecordingCaptureHotkey,
            _scrollingCaptureCoordinator is { IsSessionActive: true } || IsAnyRecordingSessionActive,
            _overlayCoordinator is { IsSessionActive: true },
            _historyWindow))
        {
            return;
        }

        OnPinFromClipboardRequested();
    }

    private void OnTriggerCaptureRequested()
    {
        _ = CloseActiveTrayMenuIfOpen(flushDwmIfClosed: true);
        if (_isRecordingCaptureHotkey)
        {
            return;
        }

        if (IsAudioRecordingSessionActive)
        {
            _trayIcon?.ShowBalloonTip(
                "系统内录进行中",
                "请先在悬浮系统内录胶囊或托盘菜单中停止或取消当前系统内录。",
                TrayBalloonIcon.Info);
            return;
        }

        if (IsRecordingSessionActive)
        {
            _trayIcon?.ShowBalloonTip(
                "录屏进行中",
                "请先在悬浮录屏控制条或托盘菜单中停止或取消当前录屏。",
                TrayBalloonIcon.Info);
            return;
        }

        if (_scrollingCaptureCoordinator is { IsSessionActive: true })
        {
            _trayIcon?.ShowBalloonTip(
                "长截图进行中",
                "请先在悬浮控制条中完成或取消当前滚动长截图。",
                TrayBalloonIcon.Info);
            return;
        }

        if (_overlayCoordinator is null)
        {
            return;
        }

        try
        {
            _ = _overlayCoordinator.StartCaptureSession();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("截屏失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void OnPinFromClipboardRequested()
    {
        if (_isRecordingCaptureHotkey ||
            _scrollingCaptureCoordinator is { IsSessionActive: true } ||
            IsAnyRecordingSessionActive)
        {
            return;
        }

        bool inOverlaySession = _overlayCoordinator is { IsSessionActive: true };
        Debug.WriteLine($"[PinClipboard] F3 triggered (Elevated={_isProcessElevated}, InOverlaySession={inOverlaySession}).");

        if (inOverlaySession)
        {
            // 全局热键 F3 注册成功后会被系统直接转为 WM_HOTKEY，截屏态内由协调器直接执行选区原位贴图。
            _overlayCoordinator!.HandlePinSelection();
            return;
        }

        if (_clipboardService is null || _pinWindowManager is null)
        {
            return;
        }

        try
        {
            ClipboardImageReadResult readResult = _clipboardService.TryGetImageWithDiagnostics();
            if (!readResult.Succeeded || readResult.ImageData is null)
            {
                Debug.WriteLine(
                    $"[PinClipboard] TryGetImage failed: Kind={readResult.FailureKind}, Formats=[{string.Join(", ", readResult.AvailableFormats)}], Detail={readResult.DiagnosticDetail}");
                (string title, string message) = FormatClipboardPinFailureNotice(readResult);
                _trayIcon?.ShowBalloonTip(title, message, TrayBalloonIcon.Info);
                return;
            }

            CapturedImage? image = ImageCodec.TryFromClipboard(readResult.ImageData, out string? decodeFailure);
            if (image is null)
            {
                Debug.WriteLine(
                    $"[PinClipboard] ImageCodec.TryFromClipboard failed: Source={readResult.ImageData.SourceFormat}, Formats=[{string.Join(", ", readResult.AvailableFormats)}], Reason={decodeFailure}");
                (string title, string message) = FormatClipboardPinFailureNotice(readResult, decodeFailure);
                _trayIcon?.ShowBalloonTip(title, message, TrayBalloonIcon.Warning);
                return;
            }

            _ = _pinWindowManager.PinFromClipboard(image);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("贴图失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private bool TryBindHotkey(
        HotkeyBinding binding,
        bool showSuccessBalloon,
        bool persistOnSuccess,
        bool showFailureBalloon = true,
        HotkeyRegistrationMode registrationMode = HotkeyRegistrationMode.Manual)
    {
        if (_hotkeyService is null)
        {
            return false;
        }

        IDisposable? previousRegistration = _activeHotkeyRegistration;
        HotkeyBinding previousBinding = _currentHotkey;
        bool previouslyRegistered = IsCaptureHotkeyRegistered;

        previousRegistration?.Dispose();
        _activeHotkeyRegistration = null;
        _captureHotkeyState = HotkeyBindState.Unbound;

        try
        {
            _activeHotkeyRegistration = RegisterHotkeyWithMode(
                binding.Modifiers,
                binding.VirtualKey,
                binding.DisplayName,
                OnCaptureHotkeyTriggered,
                registrationMode);

            _currentHotkey = binding;
            _captureHotkeyState = HotkeyBindState.Bound;
            RefreshTrayTooltip();

            if (persistOnSuccess)
            {
                PersistHotkeyChange(binding);
            }

            if (showSuccessBalloon)
            {
                _trayIcon?.ShowBalloonTip(
                    "全局热键已更新",
                    $"按 {binding.DisplayName} 或单击托盘图标即可极速截屏。",
                    TrayBalloonIcon.Info);
            }

            return true;
        }
        catch (HotkeyRegistrationException ex)
        {
            // 按用户确认策略：热键冲突时不擅自改键，托盘气泡提示冲突并保持常驻（可点击托盘图标截屏）。
            if (previouslyRegistered && previousBinding != binding)
            {
                try
                {
                    _activeHotkeyRegistration = _hotkeyService.Register(
                        previousBinding.Modifiers,
                        previousBinding.VirtualKey,
                        OnCaptureHotkeyTriggered);
                    _currentHotkey = previousBinding;
                    _captureHotkeyState = HotkeyBindState.Bound;
                }
                catch (HotkeyRegistrationException rollbackEx)
                {
                    _currentHotkey = binding;
                    _captureHotkeyState = HotkeyBindState.Failed(rollbackEx.IsConflict, rollbackEx.NativeErrorCode);
                }
            }
            else
            {
                _currentHotkey = binding;
                _captureHotkeyState = HotkeyBindState.Failed(ex.IsConflict, ex.NativeErrorCode);
            }

            RefreshTrayTooltip();

            if (showFailureBalloon)
            {
                string message = ex.IsConflict
                    ? $"热键 {binding.DisplayName} 已被其他软件占用，未自动修改热键。您可单击托盘图标截屏，或右键菜单切换其他热键。"
                    : $"热键 {binding.DisplayName} 注册失败（Win32 错误 {ex.NativeErrorCode}），您可单击托盘图标截屏。";

                _trayIcon?.ShowBalloonTip("全局热键冲突", message, TrayBalloonIcon.Warning);
            }

            return false;
        }
    }

    private bool TryBindPinHotkey(
        bool showSuccessBalloon = false,
        bool showFailureBalloon = true,
        HotkeyRegistrationMode registrationMode = HotkeyRegistrationMode.Manual)
    {
        if (_hotkeyService is null)
        {
            return false;
        }

        _pinHotkeyRegistration?.Dispose();
        _pinHotkeyRegistration = null;
        _pinHotkeyState = HotkeyBindState.Unbound;

        HotkeyBinding pinBinding = HotkeyBinding.DefaultPinF3;
        try
        {
            _pinHotkeyRegistration = RegisterHotkeyWithMode(
                pinBinding.Modifiers,
                pinBinding.VirtualKey,
                pinBinding.DisplayName,
                OnPinHotkeyTriggered,
                registrationMode);
            _pinHotkeyState = HotkeyBindState.Bound;
            RefreshTrayTooltip();

            if (showSuccessBalloon)
            {
                _trayIcon?.ShowBalloonTip(
                    "贴图热键已绑定",
                    $"已成功绑定全局贴图热键 {pinBinding.DisplayName}（若前台为管理员窗口需开启管理员模式）。",
                    TrayBalloonIcon.Info);
            }

            return true;
        }
        catch (HotkeyRegistrationException ex)
        {
            _pinHotkeyState = HotkeyBindState.Failed(ex.IsConflict, ex.NativeErrorCode);
            RefreshTrayTooltip();

            if (showFailureBalloon)
            {
                string message = ex.IsConflict
                    ? $"贴图热键 {pinBinding.DisplayName} 已被其他软件占用，未自动修改热键。您仍可在截屏内按 F3 或通过托盘菜单贴图，释放冲突后可点菜单重新注册。"
                    : $"贴图热键 {pinBinding.DisplayName} 注册失败（Win32 错误 {ex.NativeErrorCode}），您可在托盘菜单点击重新注册。";

                _trayIcon?.ShowBalloonTip("贴图热键冲突", message, TrayBalloonIcon.Warning);
            }

            return false;
        }
    }

    private List<TrayMenuItem> BuildTrayContextMenu()
    {
        return CreateSlimTrayMenuItems(
            _currentHotkey,
            _captureHotkeyState,
            _pinHotkeyState,
            BuildLivePinTrayMenuItems(),
            _queueDockManager?.QueueCount ?? 0,
            BuildPinWorkspaceTrayMenuItem(),
            BuildOcrTrayMenuItem(),
            BuildPrivilegeTrayMenuItem(),
            onTriggerCapture: OnTriggerCaptureRequested,
            onPinFromClipboard: OnPinFromClipboardRequested,
            onRebindPinHotkey: () => _ = TryBindPinHotkey(showSuccessBalloon: true, showFailureBalloon: true),
            onShowQueueDock: () => _queueDockManager?.ShowAndRecenterDock(),
            onClearQueue: () => _queueDockManager?.ClearQueue(),
            onOpenSettings: () => OpenSettingsWindow(),
            onExit: RequestApplicationShutdown,
            historyItems: BuildHistoryTrayMenuItems(),
            recordingItems: BuildRecordingTrayMenuItems(),
            audioRecordingItems: BuildAudioRecordingTrayMenuItems());
    }

    internal static List<TrayMenuItem> CreateSlimTrayMenuItems(
        HotkeyBinding captureHotkey,
        HotkeyBindState captureState,
        HotkeyBindState pinState,
        IReadOnlyList<TrayMenuItem> livePinItems,
        int queuedItems,
        TrayMenuItem pinWorkspaceItem,
        TrayMenuItem ocrItem,
        TrayMenuItem privilegeItem,
        Action onTriggerCapture,
        Action onPinFromClipboard,
        Action onRebindPinHotkey,
        Action onShowQueueDock,
        Action onClearQueue,
        Action onOpenSettings,
        Action onExit,
        IReadOnlyList<TrayMenuItem>? historyItems = null,
        IReadOnlyList<TrayMenuItem>? recordingItems = null,
        IReadOnlyList<TrayMenuItem>? audioRecordingItems = null)
    {
        List<TrayMenuItem> menu = [];
        List<TrayMenuItem> activeTopControlItems = [];
        List<TrayMenuItem> idleAudioEntryItems = [];

        if (recordingItems is { Count: > 0 })
        {
            activeTopControlItems.AddRange(recordingItems);
        }

        if (audioRecordingItems is { Count: > 0 })
        {
            for (int i = 0; i < audioRecordingItems.Count; i++)
            {
                TrayMenuItem audioItem = audioRecordingItems[i];
                if (string.Equals(audioItem.Text, "录制系统声音", StringComparison.Ordinal))
                {
                    idleAudioEntryItems.Add(audioItem);
                }
                else
                {
                    activeTopControlItems.Add(audioItem);
                }
            }
        }

        if (activeTopControlItems.Count > 0)
        {
            menu.AddRange(activeTopControlItems);
            menu.Add(TrayMenuItem.Separator());
        }

        (string captureTitle, string captureShortcut) = FormatCaptureMenuParts(captureHotkey, captureState);
        (string pinTitle, string pinShortcut) = FormatPinMenuParts(pinState);

        menu.Add(TrayMenuItem.Command(
            captureTitle,
            onTriggerCapture,
            iconKey: "IconCaptureCropGeometry",
            shortcutText: captureShortcut,
            requiresDwmFlushBeforeInvoke: true));
        menu.Add(TrayMenuItem.Command(
            pinTitle,
            onPinFromClipboard,
            iconKey: "IconPinGeometry",
            shortcutText: pinShortcut));

        if (idleAudioEntryItems.Count > 0)
        {
            menu.AddRange(idleAudioEntryItems);
        }

        if (!pinState.IsRegistered)
        {
            menu.Add(TrayMenuItem.Command(
                "重新注册贴图热键",
                onRebindPinHotkey,
                iconKey: "IconRotate90Geometry",
                shortcutText: HotkeyBinding.DefaultPinF3.DisplayName));
        }

        List<TrayMenuItem> workspaceBatchItems = [];
        for (int i = 0; i < livePinItems.Count; i++)
        {
            TrayMenuItem liveItem = livePinItems[i];
            if (liveItem.IsSeparator)
            {
                continue;
            }

            if (IsClickThroughRescueMenuItem(liveItem))
            {
                menu.Add(liveItem);
            }
            else
            {
                workspaceBatchItems.Add(liveItem);
            }
        }

        if (queuedItems > 0)
        {
            menu.Add(TrayMenuItem.Command(
                $"定位悬浮队列胶囊 ({queuedItems})",
                onShowQueueDock,
                iconKey: "IconMultiCopyGeometry"));
            menu.Add(TrayMenuItem.Command(
                $"清空连拍队列 ({queuedItems})",
                onClearQueue,
                iconKey: "IconTrashGeometry",
                isDanger: true));
        }

        List<TrayMenuItem> historySubMenus = [];
        if (historyItems is { Count: > 0 })
        {
            for (int i = 0; i < historyItems.Count; i++)
            {
                TrayMenuItem histItem = historyItems[i];
                if (histItem.IsSeparator)
                {
                    continue;
                }

                if (histItem.Children.Count > 0)
                {
                    historySubMenus.Add(histItem);
                }
                else
                {
                    menu.Add(histItem);
                }
            }
        }

        TrayMenuItem mergedPinWorkspaceItem = MergeLivePinItemsIntoWorkspaceSubMenu(pinWorkspaceItem, workspaceBatchItems);

        menu.Add(TrayMenuItem.Separator());
        menu.Add(mergedPinWorkspaceItem);
        menu.AddRange(historySubMenus);
        menu.Add(ocrItem);
        menu.Add(TrayMenuItem.Command("设置...", onOpenSettings, iconKey: "IconSettingsSlidersGeometry"));
        menu.Add(privilegeItem);
        menu.Add(TrayMenuItem.Separator());
        menu.Add(TrayMenuItem.Command("退出", onExit, iconKey: "IconPowerExitGeometry", isDanger: true));
        return menu;
    }

    private static bool IsClickThroughRescueMenuItem(TrayMenuItem item)
    {
        return string.Equals(item.IconKey, "IconClickThroughGeometry", StringComparison.Ordinal) ||
            item.Text.StartsWith("解除全部贴图穿透", StringComparison.Ordinal);
    }

    private static TrayMenuItem MergeLivePinItemsIntoWorkspaceSubMenu(
        TrayMenuItem pinWorkspaceItem,
        IReadOnlyList<TrayMenuItem> workspaceBatchItems)
    {
        if (workspaceBatchItems.Count == 0)
        {
            return pinWorkspaceItem;
        }

        List<TrayMenuItem> mergedChildren = [.. workspaceBatchItems];
        if (pinWorkspaceItem.Children.Count > 0)
        {
            mergedChildren.Add(TrayMenuItem.Separator());
            mergedChildren.AddRange(pinWorkspaceItem.Children);
        }

        return TrayMenuItem.SubMenu(
            pinWorkspaceItem.Text,
            mergedChildren,
            iconKey: pinWorkspaceItem.IconKey ?? "IconWorkspaceLayersGeometry");
    }

    private void RefreshTrayTooltip()
    {
        string tooltip = FormatTrayTooltip(
            _isProcessElevated,
            _currentHotkey,
            _captureHotkeyState,
            _pinHotkeyState);
        _trayIcon?.UpdateTooltip(tooltip);
        NotifySettingsWindowStateChanged();
    }

    private void OnSelectionCompleted(SelectionCompletedInfo args)
    {
        Debug.Assert(GdiResourceTracker.LiveDIBs == 0, $"Expected LiveDIBs=0 after overlay exit, got {GdiResourceTracker.LiveDIBs}.");

        try
        {
            bool mcpRequested = TryConsumeMcpRequestedCapture(args, out bool consumedByMcp);
            if (consumedByMcp)
            {
                CapturedImage mcpDeliveryImage = ResolveMcpDeliveryImage(args);
                RecordHistoryCapture(
                    mcpDeliveryImage,
                    HistoryDeliveryKind.McpInteractive,
                    args.SourceWindowTitle,
                    args.SourceProcessName,
                    redactionCount: args.RedactionCount);
                return;
            }

            HistoryDeliveryKind mcpFlag = mcpRequested ? HistoryDeliveryKind.McpInteractive : HistoryDeliveryKind.None;

            switch (args.Outcome)
            {
                case SelectionOutcomeKind.CopyToClipboard:
                    if (CopyImageToClipboard(args.Image, out byte[]? copiedPngBytes))
                    {
                        TryAutoSaveOnCopyIfEnabled(args.Image, args.SourceWindowTitle, reusablePngBytes: copiedPngBytes);
                        RecordHistoryCapture(
                            args.Image,
                            HistoryDeliveryKind.Clipboard | mcpFlag,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            preEncodedPngBytes: copiedPngBytes,
                            redactionCount: args.RedactionCount);
                    }

                    break;

                case SelectionOutcomeKind.SaveAsPng:
                    bool saveSucceeded = ShouldRouteSaveAsToQuickSave(_appConfig.Export)
                        ? QuickSaveImage(args.Image, args.SourceWindowTitle, out byte[]? savedPngBytes, out _, out _)
                        : SaveImageWithDialog(args.Image, owner: null, args.SourceWindowTitle, out savedPngBytes);
                    if (saveSucceeded)
                    {
                        RecordHistoryCapture(
                            args.Image,
                            HistoryDeliveryKind.FileSave | mcpFlag,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            preEncodedPngBytes: savedPngBytes,
                            redactionCount: args.RedactionCount);
                    }

                    break;

                case SelectionOutcomeKind.QuickSave:
                    if (QuickSaveImage(args.Image, args.SourceWindowTitle, out byte[]? quickSavedPngBytes, out _, out _))
                    {
                        RecordHistoryCapture(
                            args.Image,
                            HistoryDeliveryKind.FileSave | mcpFlag,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            preEncodedPngBytes: quickSavedPngBytes,
                            redactionCount: args.RedactionCount);
                    }

                    break;

                case SelectionOutcomeKind.PinToScreen:
                    HistoryPinBinding pinBinding = new();
                    PinWindow? pinned = _pinWindowManager?.PinAtSelection(
                        args.Image,
                        args.InitialPinAnnotations,
                        args.SourceWindowTitle,
                        args.SourceProcessName,
                        pinBinding);
                    RecordHistoryCapture(
                        args.Image,
                        HistoryDeliveryKind.Pin | mcpFlag,
                        args.SourceWindowTitle,
                        args.SourceProcessName,
                        localAnnotations: args.InitialPinAnnotations,
                        redactionCount: args.RedactionCount,
                        pinBinding: pinned is not null ? pinBinding : null);
                    break;

                case SelectionOutcomeKind.EnqueueToStaging:
                    _lastQueueSourceWindowTitle = args.SourceWindowTitle;
                    if (EnqueueCapturedImage(args.Image, args.SourceWindowTitle, args.SourceProcessName, args.RedactionCount))
                    {
                        RecordHistoryCapture(
                            args.Image,
                            HistoryDeliveryKind.Queue | mcpFlag,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            redactionCount: args.RedactionCount);
                    }

                    break;

                case SelectionOutcomeKind.RunCustomAction:
                    if (args.CustomAction is not null)
                    {
                        OnOverlayCustomActionRequested(args.CustomAction, args.Image, args.SourceWindowTitle);
                        RecordHistoryCapture(
                            args.Image,
                            HistoryDeliveryKind.CustomAction | mcpFlag,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            redactionCount: args.RedactionCount);
                    }

                    break;

                case SelectionOutcomeKind.Beautify:
                    if (mcpRequested)
                    {
                        RecordHistoryCapture(
                            args.Image,
                            HistoryDeliveryKind.McpInteractive,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            redactionCount: args.RedactionCount);
                    }

                    HistoryPinBinding? beautifyHistoryBinding = CreateSelectionBeautifyHistoryBinding(
                        args.SourceWindowTitle,
                        args.SourceProcessName);
                    _ = _pinWindowManager?.OpenBeautifyWindowForImage(
                        args.Image,
                        sourceWindowTitle: args.SourceWindowTitle,
                        sourceProcessName: args.SourceProcessName,
                        sourceHistoryBinding: beautifyHistoryBinding,
                        sourceRedactionCount: args.RedactionCount);
                    break;
            }
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("操作失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void OnBeforeScreenCapture()
    {
        _ = CloseActiveTrayMenuIfOpen(flushDwmIfClosed: true);
        _queueDockManager?.SuspendForCapture();
    }

    private void OnCaptureSessionEnded()
    {
        OnMcpOverlaySessionEnded();

        if (_scrollingCaptureCoordinator is not { IsSessionActive: true } &&
            !IsRecordingSessionActive)
        {
            _queueDockManager?.ResumeAfterCapture();
        }

        NotifySettingsWindowStateChanged();
    }

    private void OnScrollingCaptureRequested(PixelRect selectionRect)
    {
        if (_scrollingCaptureCoordinator is null)
        {
            return;
        }

        try
        {
            (string fallbackTitle, string fallbackProcess) =
                _overlayCoordinator?.ConsumePendingScrollingSourceContext() ?? (string.Empty, string.Empty);
            _ = _scrollingCaptureCoordinator.StartSession(selectionRect, fallbackTitle, fallbackProcess);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("滚动长截图启动失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void OnBeforeScrollingCapture()
    {
        _queueDockManager?.SuspendForCapture();
    }

    private void OnScrollingSessionEnded()
    {
        if (_overlayCoordinator is not { IsSessionActive: true } &&
            !IsRecordingSessionActive)
        {
            _queueDockManager?.ResumeAfterCapture();
        }
    }

    private void OnScrollingCompleted(ScrollingCaptureCompletedInfo args)
    {
        Debug.Assert(GdiResourceTracker.LiveDIBs == 0, $"Expected LiveDIBs=0 after scrolling capture exit, got {GdiResourceTracker.LiveDIBs}.");

        if (args.StitchResult.Image is not { } image)
        {
            return;
        }

        try
        {
            switch (args.ExportKind)
            {
                case ScrollingCaptureExportKind.CopyToClipboard:
                    if (CopyImageToClipboard(image, out byte[]? copiedPngBytes))
                    {
                        TryAutoSaveOnCopyIfEnabled(image, args.SourceWindowTitle, reusablePngBytes: copiedPngBytes);
                        RecordHistoryCapture(
                            image,
                            HistoryDeliveryKind.Scrolling | HistoryDeliveryKind.Clipboard,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            preEncodedPngBytes: copiedPngBytes);
                    }

                    break;

                case ScrollingCaptureExportKind.SaveAsPng:
                    bool scrollSaveSucceeded = ShouldRouteSaveAsToQuickSave(_appConfig.Export)
                        ? QuickSaveImage(image, args.SourceWindowTitle, out byte[]? savedPngBytes, out _, out _)
                        : SaveImageWithDialog(image, owner: null, args.SourceWindowTitle, out savedPngBytes);
                    if (scrollSaveSucceeded)
                    {
                        RecordHistoryCapture(
                            image,
                            HistoryDeliveryKind.Scrolling | HistoryDeliveryKind.FileSave,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            preEncodedPngBytes: savedPngBytes);
                    }

                    break;

                case ScrollingCaptureExportKind.QuickSave:
                    if (QuickSaveImage(image, args.SourceWindowTitle, out byte[]? quickSavedPngBytes, out _, out _))
                    {
                        RecordHistoryCapture(
                            image,
                            HistoryDeliveryKind.Scrolling | HistoryDeliveryKind.FileSave,
                            args.SourceWindowTitle,
                            args.SourceProcessName,
                            preEncodedPngBytes: quickSavedPngBytes);
                    }

                    break;

                case ScrollingCaptureExportKind.PinToScreen:
                    HistoryPinBinding pinBinding = new();
                    PinWindow? pinned = _pinWindowManager?.PinFitted(
                        image,
                        args.SelectionRect,
                        sourceWindowTitle: args.SourceWindowTitle,
                        sourceProcessName: args.SourceProcessName,
                        historyBinding: pinBinding);
                    RecordHistoryCapture(
                        image,
                        HistoryDeliveryKind.Scrolling | HistoryDeliveryKind.Pin,
                        args.SourceWindowTitle,
                        args.SourceProcessName,
                        pinBinding: pinned is not null ? pinBinding : null);
                    break;

                case ScrollingCaptureExportKind.EnqueueToStaging:
                    if (EnqueueCapturedImage(image, args.SourceWindowTitle, args.SourceProcessName))
                    {
                        RecordHistoryCapture(
                            image,
                            HistoryDeliveryKind.Scrolling | HistoryDeliveryKind.Queue,
                            args.SourceWindowTitle,
                            args.SourceProcessName);
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("长截图导出失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void OnScrollingOperationFailed(Exception ex)
    {
        HandleBackgroundCallbackError(ex);
        _trayIcon?.ShowBalloonTip("长截图采集异常", ex.Message, TrayBalloonIcon.Warning);
    }

    private bool EnqueueCapturedImage(
        CapturedImage image,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        int redactionCount = 0)
    {
        if (_queueDockManager is null)
        {
            return false;
        }

        if (_queueDockManager.TryEnqueue(image, out StagingQueueItem? item) && item is not null)
        {
            _mcpBridgeCoordinator?.RecordStagedCaptureMetadata(item.Id, sourceWindowTitle, redactionCount);
            RecordQueueItemHistoryMetadata(item.Id, sourceWindowTitle, sourceProcessName, redactionCount);
            return true;
        }

        _trayIcon?.ShowBalloonTip(
            "连拍队列已满",
            $"当前队列已达上限（{_queueDockManager.MaxItems} 张），请先在悬浮队列胶囊中交付或清空后再继续入队。",
            TrayBalloonIcon.Warning);
        return false;
    }

    private void OnQueueDeliveryStarting()
    {
        _queueHistoryMetadata?.BeginDeliveryScope();
    }

    private void OnQueueDeliveryFinished()
    {
        _queueHistoryMetadata?.EndDeliveryScope();
    }

    private void OnQueueDeliveryCompleted(QueueDeliveryResult result)
    {
        if (!result.Succeeded)
        {
            _trayIcon?.ShowBalloonTip(
                "队列交付失败",
                result.FailureReason ?? "剪贴板当前被占用，请稍后重试。",
                TrayBalloonIcon.Warning);
            return;
        }

        if (result.Kind == QueueDeliveryKind.SmartCollage &&
            result.IsBeautified &&
            result.CollageResult is { } beautifiedCollage)
        {
            CollageHistoryEvaluation evaluation = EvaluateCollageHistoryForDelivery(result.EffectiveItemIds);
            if (!evaluation.ShouldSkipHistory)
            {
                RecordHistoryCapture(
                    beautifiedCollage.Image,
                    HistoryDeliveryKind.Beautify | HistoryDeliveryKind.Clipboard,
                    sourceWindowTitle: string.Create(CultureInfo.InvariantCulture, $"连拍美化拼图 ({result.DeliveredItemCount} 张)"),
                    sourceProcessName: string.Empty,
                    preEncodedPngBytes: beautifiedCollage.PngBytes,
                    redactionCount: evaluation.TotalRedactionCount);
            }
        }

        // 若启用了「交付后清空」，胶囊会立即收起，此时补发一次托盘气泡提示确认已写入剪贴板。
        if (_queueDockManager is { IsDockVisible: false })
        {
            string summary = result.Kind switch
            {
                QueueDeliveryKind.FileDropList => $"已复制 {result.DeliveredItemCount} 张独立原图，按 Ctrl+V 一次粘贴。",
                QueueDeliveryKind.SmartCollage => result.IsBeautified
                    ? $"已复制美化拼图 ({result.DeliveredItemCount} 张)，按 Ctrl+V 粘贴。"
                    : $"已复制拼图 ({result.DeliveredItemCount} 张)，按 Ctrl+V 粘贴。",
                QueueDeliveryKind.FormattedPaths => $"已复制 {result.DeliveredItemCount} 条图片路径，可直接粘贴给 AI。",
                _ => "已写入剪贴板。"
            };

            _trayIcon?.ShowBalloonTip("队列交付完成", summary, TrayBalloonIcon.Info);
        }
    }

    private void OnQueueBatchSaveCompleted(QueueBatchSaveResult result)
    {
        if (!result.Succeeded)
        {
            if (_queueDockManager is { IsDockVisible: false })
            {
                _trayIcon?.ShowBalloonTip("批量保存失败", result.Message, TrayBalloonIcon.Warning);
            }

            return;
        }

        if (_queueDockManager is { IsDockVisible: false })
        {
            _trayIcon?.ShowBalloonTip("队列批量保存完成", result.Message, TrayBalloonIcon.Info);
        }
    }

    private void OnQueueCollageBeautifyPreviewRequested(CollageBeautifyPreviewRequest request)
    {
        if (_pinWindowManager is null)
        {
            return;
        }

        try
        {
            CollageHistoryEvaluation evaluation = EvaluateCollageHistoryForPreview(request.SourceItemIds);
            string sourceTitle = string.Create(CultureInfo.InvariantCulture, $"连拍拼图 ({request.SourceItemIds.Count} 张)");
            _ = _pinWindowManager.OpenBeautifyWindowForImage(
                request.CollageResult.Image,
                sourceWindowTitle: sourceTitle,
                sourceProcessName: string.Empty,
                sourceHistoryBinding: evaluation.PreviewHistoryBinding,
                sourceRedactionCount: evaluation.TotalRedactionCount,
                allowPushToQueue: false,
                onDelivered: () => _ = _queueDockManager?.CompleteExternalCollageDeliveryIfAutoClear(request.SourceItemIds));
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("打开拼图美化预览失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private bool CopyImageToClipboard(CapturedImage image)
    {
        return CopyImageToClipboard(image, out _);
    }

    private bool CopyImageToClipboard(CapturedImage image, out byte[]? pngBytes)
    {
        pngBytes = null;
        if (_clipboardService is null)
        {
            return false;
        }

        byte[] encodedPng = ImageCodec.EncodePng(image);
        bool copied = _clipboardService.SetImage(
            image.GetPixelBytes(),
            image.Width,
            image.Height,
            image.Stride,
            encodedPng);

        if (!copied)
        {
            _trayIcon?.ShowBalloonTip("复制失败", "剪贴板当前被其他程序占用，请稍后重试。", TrayBalloonIcon.Warning);
            return false;
        }

        pngBytes = encodedPng;
        return true;
    }

    private bool CopyTextToClipboard(string text)
    {
        if (_clipboardService is null || string.IsNullOrEmpty(text))
        {
            return false;
        }

        return _clipboardService.SetText(text);
    }

    private void OnOcrTextExtracted(OcrTextExtractedInfo args)
    {
        Debug.Assert(GdiResourceTracker.LiveDIBs == 0, $"Expected LiveDIBs=0 after OCR overlay exit, got {GdiResourceTracker.LiveDIBs}.");
        _trayIcon?.ShowBalloonTip(
            "已提取文字",
            FormatSelectionOcrExtractedTrayMessage(args.CharacterCount),
            TrayBalloonIcon.Info);
    }

    private void OnPinOperationFailed(Exception ex)
    {
        HandleBackgroundCallbackError(ex);
        _trayIcon?.ShowBalloonTip("贴图操作失败", ex.Message, TrayBalloonIcon.Error);
    }

    private void OnColorPicked(ColorPickedInfo args)
    {
        if (_clipboardService is null)
        {
            return;
        }

        bool copied = _clipboardService.SetText(args.FormattedColor);
        if (copied)
        {
            _trayIcon?.ShowBalloonTip(
                "已复制色值",
                $"{args.FormattedColor} @ ({args.PhysicalX}, {args.PhysicalY})",
                TrayBalloonIcon.Info);
        }
        else
        {
            _trayIcon?.ShowBalloonTip(
                "色值复制失败",
                $"剪贴板被占用，未能写入 {args.FormattedColor}。",
                TrayBalloonIcon.Warning);
        }
    }

    private void OnOverlayOperationFailed(Exception ex)
    {
        HandleBackgroundCallbackError(ex);
        _trayIcon?.ShowBalloonTip("截屏处理失败", ex.Message, TrayBalloonIcon.Error);
    }

    private void OnAppDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        HandleBackgroundCallbackError(e.Exception);
        _trayIcon?.ShowBalloonTip("操作发生异常", e.Exception.Message, TrayBalloonIcon.Error);
        e.Handled = true;
    }

    private void OnWarmPoolDestroyed()
    {
        Debug.WriteLine($"[Overlay] Idle warm windows destroyed -> Cold state. LiveDIBs={GdiResourceTracker.LiveDIBs}");
        NotifySettingsWindowStateChanged();
    }

    private static void HandleBackgroundCallbackError(Exception ex)
    {
        Debug.WriteLine($"[ScreenshotApp] Unhandled callback error: {ex}");
    }
}
