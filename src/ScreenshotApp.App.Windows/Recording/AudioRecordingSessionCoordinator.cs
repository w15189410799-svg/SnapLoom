using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 独立纯系统内录（M4A / WAV · 无 WGC）全生命周期协调器：
/// - 三态流转：Idle → Ready → Recording → Encoding → Idle；
/// - 严守静默常驻 0.00 MB 增量：胶囊严格懒创建、结束即销毁；
/// - 严守历史库物理隔离：完成后仅写纯 CF_HDROP 并触发交付胶囊，绝不写入静图历史库；
/// - 仅采集电脑系统播放声音（WASAPI Loopback），绝不触碰麦克风。
/// </summary>
public sealed partial class AudioRecordingSessionCoordinator : IAudioRecordingBarCallbacks, IDisposable
{
    private readonly IMonitorService _monitorService;
    private readonly IClipboardService _clipboardService;
    private readonly Func<RecordingPreferences> _preferencesProvider;
    private readonly Func<ExportPreferences> _exportPreferencesProvider;
    private readonly Func<IRecordingSessionClient> _clientFactory;
    private readonly Func<MediaFoundationProbeResult> _mediaFoundationProbe;
    private readonly Func<(int PhysicalX, int PhysicalY)?> _cursorPositionProvider;
    private readonly Dispatcher _dispatcher;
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
    private MediaFoundationProbeResult? _probeResult;
    private RecordingFormat _selectedFormat = RecordingFormat.M4a;
    private string? _runtimeAudioNotice;
    private bool _isRuntimeAudioNoticeWarning;
    private long _elapsedMs;
    private int _encodingPercent;
    private string? _activeOutputFilePath;
    private string? _activeTempDirectory;
    private IRecordingSessionClient? _activeClient;
    private IRecordingSessionClient? _teardownClient;
    private string? _teardownOutputToDelete;
    private string? _teardownTempDirToDelete;
    private Task? _activeCancelTask;
    private Task? _activeTerminalFinalizeTask;
    private Task<RecordingWorkerEvent>? _activeStopTask;

    private AudioRecordingBarWindow? _barWindow;
    private bool _hasInitialBarPlacement;
    private bool _hasUserDraggedBar;
    private PixelRect _userDraggedBarBounds = PixelRect.Empty;
    private bool _isAligningBar;

    public AudioRecordingSessionCoordinator(
        IMonitorService monitorService,
        IClipboardService clipboardService,
        Func<RecordingPreferences> preferencesProvider,
        Func<ExportPreferences> exportPreferencesProvider,
        Func<IRecordingSessionClient>? clientFactory = null,
        Func<MediaFoundationProbeResult>? mediaFoundationProbe = null,
        Func<(int PhysicalX, int PhysicalY)?>? cursorPositionProvider = null,
        Dispatcher? dispatcher = null,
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
        _cursorPositionProvider = cursorPositionProvider ?? TryGetDefaultPhysicalCursorPosition;
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _clock = clock ?? (static () => DateTimeOffset.Now);
        _tryExcludeFromCapture = tryExcludeFromCapture ?? Win32WindowHelper.TrySetExcludeFromCapture;
        _tempRootDirectory = string.IsNullOrWhiteSpace(tempRootDirectory)
            ? RecordingSessionCoordinator.GetDefaultTempRootDirectory()
            : Path.GetFullPath(tempRootDirectory);

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public Func<bool>? CanStartSessionGuard { get; set; }

    public event Action? BeforeAudioRecordingSession;

    public event Action? AudioRecordingSessionEnded;

    public event Action<RecordingPreferences>? PreferencesChanged;

    public event Action<RecordingCompletedInfo>? RecordingCompleted;

    public event Action? SessionCancelled;

    public event Action<RecordingSessionFailureInfo>? SessionFailed;

    public RecordingSessionState State => _state;

    public bool IsSessionActive => _state != RecordingSessionState.Idle || _isCancelling || _isFinalizingTerminal;

    public RecordingFormat SelectedFormat => _selectedFormat;

    internal AudioRecordingBarWindow? BarWindow => _barWindow;

    internal string? ActiveTempDirectoryForTesting => _activeTempDirectory;

    internal string? ActiveOutputFilePathForTesting => _activeOutputFilePath;

    public bool BeginReadySession()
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
        if (monitors.Count == 0)
        {
            SessionFailed?.Invoke(new RecordingSessionFailureInfo(
                RecordingErrorCode.Unknown,
                "无法启动系统内录",
                "未检测到可用显示器，无法定位内录控制胶囊。",
                CanFallbackToGif: false));
            return false;
        }

        MonitorInfo targetMonitor = ResolveCursorMonitor(monitors);
        RecordingPreferences prefs = (_preferencesProvider() ?? new RecordingPreferences()).Normalize();
        MediaFoundationProbeResult probeResult = RunProbeSafe();

        Interlocked.Increment(ref _sessionGeneration);
        _ownerMonitor = targetMonitor;
        _probeResult = probeResult;
        _selectedFormat = prefs.DefaultAudioOnlyFormat.IsAudioOnly()
            ? prefs.DefaultAudioOnlyFormat
            : RecordingFormat.M4a;
        _runtimeAudioNotice = null;
        _isRuntimeAudioNoticeWarning = false;
        _elapsedMs = 0;
        _encodingPercent = 0;
        _activeOutputFilePath = null;
        _activeTempDirectory = null;
        _hasInitialBarPlacement = false;
        _hasUserDraggedBar = false;
        _userDraggedBarBounds = PixelRect.Empty;
        _isAligningBar = false;
        _isStartingWorker = false;
        _state = RecordingSessionState.Ready;
        _beforeNotified = true;
        BeforeAudioRecordingSession?.Invoke();

        try
        {
            AudioRecordingBarWindow bar = new(this, _tryExcludeFromCapture);
            _barWindow = bar;
            bar.UpdateSnapshot(BuildBarSnapshot());
            PixelRect barBounds = ComputeInitialBarBounds(bar, monitors, targetMonitor);
            bar.PresentNoActivate(barBounds);
            return true;
        }
        catch
        {
            ResetSessionToIdle(notifyEnded: true, deletePartialOutput: true);
            throw;
        }
    }

    /// <summary>
    /// 全局热键一键启停入口：Idle → 唤起就绪胶囊，Ready → 立即开始内录，Recording → 立即停止保存。
    /// </summary>
    public bool HandleHotkeyToggle()
    {
        if (Volatile.Read(ref _disposed) != 0 || _isStartingWorker || _isCancelling || _isFinalizingTerminal)
        {
            return false;
        }

        switch (_state)
        {
            case RecordingSessionState.Idle:
                return BeginReadySession();

            case RecordingSessionState.Ready:
                if (!CanStartCurrentFormat())
                {
                    RefreshBarUi();
                    return false;
                }

                _ = StartRecordingAsync();
                return true;

            case RecordingSessionState.Recording:
                _ = StopRecordingAsync();
                return true;

            default:
                return false;
        }
    }

    public bool SetFormat(RecordingFormat format)
    {
        if (_state != RecordingSessionState.Ready ||
            _isStartingWorker ||
            _isCancelling ||
            _isFinalizingTerminal ||
            !format.IsAudioOnly() ||
            _selectedFormat == format)
        {
            return false;
        }

        _selectedFormat = format;
        RecordingPreferences updated = ((_preferencesProvider() ?? new RecordingPreferences()) with
        {
            DefaultAudioOnlyFormat = format
        }).Normalize();
        PreferencesChanged?.Invoke(updated);
        RefreshBarUi();
        return true;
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
        _selectedFormat = normalized.DefaultAudioOnlyFormat;
        RefreshBarUi();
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

    private static (int PhysicalX, int PhysicalY)? TryGetDefaultPhysicalCursorPosition()
    {
        return Win32WindowHelper.TryGetPhysicalCursorPosition(out int cx, out int cy)
            ? (cx, cy)
            : null;
    }
}
