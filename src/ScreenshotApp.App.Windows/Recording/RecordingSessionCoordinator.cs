using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 区域录屏全生命周期协调器（Ready → Recording → Encoding → Completed / Cancelled / Failed）：
/// - 负责跨屏单显裁剪、偶数像素对齐、过小选区拦截与防覆盖路径分配；
/// - 懒创建并管理镂空穿透高亮框与 WS_EX_NOACTIVATE 隐身控制条，结束即销毁零常驻内存；
/// - 完成后仅写入纯 CF_HDROP（SetFileDropList，绝不混写 CF_DIB/PNG），且与静图历史库完全隔离。
/// </summary>
public sealed partial class RecordingSessionCoordinator : IRecordingControlBarCallbacks, IDisposable
{
    private readonly IMonitorService _monitorService;
    private readonly IClipboardService _clipboardService;
    private readonly Func<RecordingPreferences> _preferencesProvider;
    private readonly Func<ExportPreferences> _exportPreferencesProvider;
    private readonly Func<IRecordingSessionClient> _clientFactory;
    private readonly Func<MediaFoundationProbeResult> _mediaFoundationProbe;
    private readonly Dispatcher _dispatcher;
    private readonly Action _flushDwmAction;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<nint, bool, bool> _tryExcludeFromCapture;
    private readonly string _tempRootDirectory;

    private readonly object _clientLifecycleLock = new();
    private RecordingSessionState _state = RecordingSessionState.Idle;
    private long _sessionGeneration;
    private bool _beforeNotified;
    private bool _isStartingWorker;
    private bool _isCancelling;
    private bool _isFinalizingTerminal;
    private int _disposed;

    private MonitorInfo? _ownerMonitor;
    private PixelRect _alignedSelectionRect = PixelRect.Empty;
    private RecordingRegion _alignedRegion;
    private bool _wasCrossMonitorCropped;
    private MediaFoundationProbeResult? _probeResult;
    private RecordingFormat _selectedFormat = RecordingFormat.Mp4;
    private bool _captureCursor = true;
    private bool _captureSystemAudio;
    private bool _activeHasAudioTrack;
    private string? _runtimeAudioNotice;
    private bool _isRuntimeAudioNoticeWarning;
    private int _activeFps = RecordingPreferences.DefaultMp4Fps;
    private long _elapsedMs;
    private int _encodingPercent;
    private string _sourceWindowTitle = string.Empty;
    private string _sourceProcessName = string.Empty;
    private string? _activeOutputFilePath;
    private string? _activeTempDirectory;
    private IRecordingSessionClient? _activeClient;
    private IRecordingSessionClient? _teardownClient;
    private string? _teardownOutputToDelete;
    private string? _teardownTempDirToDelete;
    private Task? _activeCancelTask;
    private Task? _activeTerminalFinalizeTask;
    private Task<RecordingWorkerEvent>? _activeStopTask;

    private RecordingRegionFrameWindow? _frameWindow;
    private RecordingControlBarWindow? _controlBarWindow;
    private bool _hasInitialBarPlacement;
    private bool _hasUserDraggedBar;
    private PixelRect _userDraggedBarBounds = PixelRect.Empty;
    private bool _isAligningBar;

    public RecordingSessionCoordinator(
        IMonitorService monitorService,
        IClipboardService clipboardService,
        Func<RecordingPreferences> preferencesProvider,
        Func<ExportPreferences> exportPreferencesProvider,
        Func<IRecordingSessionClient>? clientFactory = null,
        Func<MediaFoundationProbeResult>? mediaFoundationProbe = null,
        Dispatcher? dispatcher = null,
        Action? flushDwmAction = null,
        string? tempRootDirectory = null,
        Func<DateTimeOffset>? clock = null,
        Func<nint, bool, bool>? tryExcludeFromCapture = null)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        ArgumentNullException.ThrowIfNull(clipboardService);
        ArgumentNullException.ThrowIfNull(preferencesProvider);
        ArgumentNullException.ThrowIfNull(exportPreferencesProvider);

        _monitorService = monitorService;
        _clipboardService = clipboardService;
        _preferencesProvider = preferencesProvider;
        _exportPreferencesProvider = exportPreferencesProvider;
        _clientFactory = clientFactory ?? (static () => new OutOfProcessRecordingClient());
        _mediaFoundationProbe = mediaFoundationProbe ?? MediaFoundationProbe.Probe;
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _flushDwmAction = flushDwmAction ?? Win32WindowHelper.FlushDwmComposition;
        _clock = clock ?? (static () => DateTimeOffset.Now);
        _tryExcludeFromCapture = tryExcludeFromCapture ?? Win32WindowHelper.TrySetExcludeFromCapture;
        _tempRootDirectory = string.IsNullOrWhiteSpace(tempRootDirectory)
            ? GetDefaultTempRootDirectory()
            : Path.GetFullPath(tempRootDirectory);

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public Func<bool>? CanStartSessionGuard { get; set; }

    public event Action? BeforeRecordingSession;

    public event Action? RecordingSessionEnded;

    public event Action<RecordingPreferences>? PreferencesChanged;

    public event Action<RecordingCompletedInfo>? RecordingCompleted;

    public event Action? SessionCancelled;

    public event Action<RecordingSessionFailureInfo>? SessionFailed;

    public event Action<string, string>? SelectionRejected;

    public RecordingSessionState State => _state;

    public bool IsSessionActive => _state != RecordingSessionState.Idle || _isCancelling || _isFinalizingTerminal;

    public RecordingFormat SelectedFormat => _selectedFormat;

    public bool CaptureCursor => _captureCursor;

    public bool CaptureSystemAudio => _captureSystemAudio;

    public RecordingRegion ActiveRegion => _alignedRegion;

    public bool WasCrossMonitorCropped => _wasCrossMonitorCropped;

    internal RecordingRegionFrameWindow? FrameWindow => _frameWindow;

    internal RecordingControlBarWindow? ControlBarWindow => _controlBarWindow;

    internal string? ActiveTempDirectoryForTesting => _activeTempDirectory;

    internal string? ActiveOutputFilePathForTesting => _activeOutputFilePath;

    public static string GetDefaultTempRootDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, "ScreenshotApp", "cache", "recording-temp");
    }

    public bool BeginReadySession(
        PixelRect selectionBounds,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (IsSessionActive)
        {
            return false;
        }

        if (CanStartSessionGuard is not null && !CanStartSessionGuard())
        {
            return false;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        RecordingRegionPreparationResult prep = RecordingRegionMath.PrepareRegion(selectionBounds, monitors);
        if (!prep.IsValid || prep.OwnerMonitor is null)
        {
            SelectionRejected?.Invoke("无法启动录屏", prep.FailureReason ?? "录制选区无效，请重新框选。");
            return false;
        }

        RecordingPreferences prefs = (_preferencesProvider() ?? new RecordingPreferences()).Normalize();
        MediaFoundationProbeResult probeResult = RunProbeSafe();

        Interlocked.Increment(ref _sessionGeneration);
        _ownerMonitor = prep.OwnerMonitor;
        _alignedSelectionRect = prep.AlignedSelectionRect;
        _alignedRegion = prep.AlignedRegion;
        _wasCrossMonitorCropped = prep.WasCrossMonitorCropped;
        _probeResult = probeResult;
        _selectedFormat = prefs.DefaultFormat;
        _captureCursor = prefs.CaptureCursor;
        _captureSystemAudio = prefs.CaptureSystemAudio;
        _activeHasAudioTrack = false;
        _runtimeAudioNotice = null;
        _isRuntimeAudioNoticeWarning = false;
        _activeFps = ResolveFpsForFormat(_selectedFormat, prefs);
        _elapsedMs = 0;
        _encodingPercent = 0;
        _sourceWindowTitle = sourceWindowTitle ?? string.Empty;
        _sourceProcessName = sourceProcessName ?? string.Empty;
        _activeOutputFilePath = null;
        _activeTempDirectory = null;
        _hasInitialBarPlacement = false;
        _hasUserDraggedBar = false;
        _userDraggedBarBounds = PixelRect.Empty;
        _isAligningBar = false;
        _isStartingWorker = false;
        _state = RecordingSessionState.Ready;
        _beforeNotified = true;
        BeforeRecordingSession?.Invoke();

        try
        {
            _flushDwmAction();

            RecordingRegionFrameWindow frame = new(
                _alignedSelectionRect,
                prep.OwnerMonitor,
                ScrollOverlayPlacementMath.DefaultFrameBorderPhysicalPixels,
                _tryExcludeFromCapture);
            frame.UpdateStateVisual(RecordingSessionState.Ready);
            _frameWindow = frame;
            frame.PresentNonActivating();

            RecordingControlBarWindow bar = new(this, _tryExcludeFromCapture);
            _controlBarWindow = bar;
            bar.UpdateSnapshot(BuildControlBarSnapshot());
            PixelRect barBounds = ComputeControlBarBounds(bar, monitors, prep.OwnerMonitor);
            bar.PresentNoActivate(barBounds);
            return true;
        }
        catch
        {
            ResetSessionToIdle(notifyEnded: true, deletePartialOutput: true);
            throw;
        }
    }

    public bool SetFormat(RecordingFormat format)
    {
        if (_state != RecordingSessionState.Ready ||
            _isStartingWorker ||
            _isCancelling ||
            _isFinalizingTerminal ||
            format is not (RecordingFormat.Mp4 or RecordingFormat.Gif) ||
            _selectedFormat == format)
        {
            return false;
        }

        _selectedFormat = format;
        RecordingPreferences updated = ((_preferencesProvider() ?? new RecordingPreferences()) with
        {
            DefaultFormat = format
        }).Normalize();
        _activeFps = ResolveFpsForFormat(_selectedFormat, updated);
        PreferencesChanged?.Invoke(updated);
        RefreshControlBarUi();
        return true;
    }

    public bool SetCaptureCursor(bool captureCursor)
    {
        if (_state != RecordingSessionState.Ready ||
            _isStartingWorker ||
            _isCancelling ||
            _isFinalizingTerminal ||
            _captureCursor == captureCursor)
        {
            return false;
        }

        _captureCursor = captureCursor;
        RecordingPreferences updated = ((_preferencesProvider() ?? new RecordingPreferences()) with
        {
            CaptureCursor = captureCursor
        }).Normalize();
        PreferencesChanged?.Invoke(updated);
        RefreshControlBarUi();
        return true;
    }

    public void ToggleCaptureCursor()
    {
        _ = SetCaptureCursor(!_captureCursor);
    }

    public bool SetCaptureSystemAudio(bool captureSystemAudio)
    {
        if (_state != RecordingSessionState.Ready ||
            _isStartingWorker ||
            _isCancelling ||
            _isFinalizingTerminal ||
            _captureSystemAudio == captureSystemAudio)
        {
            return false;
        }

        if (captureSystemAudio && !IsAacAvailableForCurrentSession())
        {
            return false;
        }

        _captureSystemAudio = captureSystemAudio;
        RecordingPreferences updated = ((_preferencesProvider() ?? new RecordingPreferences()) with
        {
            CaptureSystemAudio = captureSystemAudio
        }).Normalize();
        PreferencesChanged?.Invoke(updated);
        RefreshControlBarUi();
        return true;
    }

    public void ToggleCaptureSystemAudio()
    {
        _ = SetCaptureSystemAudio(!_captureSystemAudio);
    }

    public void ApplyPreferences(RecordingPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (Volatile.Read(ref _disposed) != 0 ||
            _state != RecordingSessionState.Ready ||
            _isStartingWorker ||
            _isCancelling ||
            _isFinalizingTerminal)
        {
            return;
        }

        RecordingPreferences normalized = preferences.Normalize();
        _selectedFormat = normalized.DefaultFormat;
        _captureCursor = normalized.CaptureCursor;
        _captureSystemAudio = normalized.CaptureSystemAudio;
        _activeFps = ResolveFpsForFormat(_selectedFormat, normalized);
        RefreshControlBarUi();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Interlocked.Increment(ref _sessionGeneration);

        IRecordingSessionClient? activeClient;
        IRecordingSessionClient? teardownClient;
        string? teardownOutput;
        string? teardownTempDir;
        lock (_clientLifecycleLock)
        {
            activeClient = _activeClient;
            teardownClient = _teardownClient;
            teardownOutput = _teardownOutputToDelete;
            teardownTempDir = _teardownTempDirToDelete;
            _activeClient = null;
            _teardownClient = null;
            _teardownOutputToDelete = null;
            _teardownTempDirToDelete = null;
        }

        if (activeClient is not null)
        {
            DetachClientEvents(activeClient);
            DisposeClientSafe(activeClient);
        }

        if (teardownClient is not null && !ReferenceEquals(teardownClient, activeClient))
        {
            DetachClientEvents(teardownClient);
            DisposeClientSafe(teardownClient);
        }

        _isCancelling = false;
        _isFinalizingTerminal = false;
        _activeCancelTask = null;
        _activeTerminalFinalizeTask = null;
        _activeStopTask = null;

        ResetSessionToIdle(notifyEnded: true, deletePartialOutput: true, deleteTempDirectory: true);
        TryDeleteFileSafe(teardownOutput);
        TryDeleteDirectorySafe(teardownTempDir);
    }
}
