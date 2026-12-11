using System.Threading.Channels;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 有界单消费者异步历史入库协调器：
/// - Channel(capacity: 12, SingleReader: true, FullMode: DropOldest)，UI 线程 TryWrite 非阻塞；
/// - 懒初始化：历史关闭或暂停期间不建 Channel 与后台任务，确保日常静默 0.00 MB 增量；
/// - 内置两大隐私硬堵漏：PinToScreen 落盘前必烘焙 LocalAnnotations；仅主动对已烘焙成图取字才回写 OCR；
/// - 退出/关机时提供幂等 1500ms 有界 Flush，防止损坏 index.json 且不拖慢系统关机。
/// </summary>
public sealed partial class HistoryCoordinator : IDisposable
{
    public const int ChannelCapacity = 12;
    public static readonly TimeSpan DefaultPauseDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultShutdownFlushTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly DiskHistoryStore _store;
    private readonly Func<HistoryPreferences> _preferencesProvider;
    private readonly TimeProvider _timeProvider;
    private readonly Action<HistoryEntry>? _onFirstCaptureStored;
    private readonly Action<Exception>? _errorHandler;
    private readonly Action? _stateChanged;
    private readonly object _pipelineLock = new();
    private readonly object _clearStoreGate = new();

    private Channel<HistoryWriteCommand>? _channel;
    private Task? _consumerTask;
    private long _pausedUntilUtcTicks;
    private long _clearGeneration;
    private int _firstCaptureNoticeFired;
    private int _stopRequested;

    public HistoryCoordinator(
        DiskHistoryStore store,
        Func<HistoryPreferences> preferencesProvider,
        TimeProvider? timeProvider = null,
        Action<HistoryEntry>? onFirstCaptureStored = null,
        Action<Exception>? errorHandler = null,
        Action? stateChanged = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(preferencesProvider);

        _store = store;
        _preferencesProvider = preferencesProvider;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _onFirstCaptureStored = onFirstCaptureStored;
        _errorHandler = errorHandler;
        _stateChanged = stateChanged;
    }

    public DiskHistoryStore Store => _store;

    public bool IsEnabled => GetNormalizedPreferences().Enabled;

    public bool IsPaused => GetRemainingPauseDuration() > TimeSpan.Zero;

    internal bool HasBackgroundPipelineStarted
    {
        get
        {
            lock (_pipelineLock)
            {
                return _channel is not null;
            }
        }
    }

    internal Action? BeforeStoreWriteHookForTesting { get; set; }

    public TimeSpan GetRemainingPauseDuration()
    {
        long untilTicks = Volatile.Read(ref _pausedUntilUtcTicks);
        if (untilTicks <= 0)
        {
            return TimeSpan.Zero;
        }

        long nowTicks = _timeProvider.GetUtcNow().UtcTicks;
        if (nowTicks >= untilTicks)
        {
            _ = Interlocked.CompareExchange(ref _pausedUntilUtcTicks, 0, untilTicks);
            return TimeSpan.Zero;
        }

        return TimeSpan.FromTicks(untilTicks - nowTicks);
    }

    public void PauseFor(TimeSpan? duration = null)
    {
        TimeSpan effective = duration ?? DefaultPauseDuration;
        if (effective <= TimeSpan.Zero)
        {
            Resume();
            return;
        }

        long untilTicks = _timeProvider.GetUtcNow().Add(effective).UtcTicks;
        Volatile.Write(ref _pausedUntilUtcTicks, untilTicks);
        _stateChanged?.Invoke();
    }

    public void Resume()
    {
        long previous = Interlocked.Exchange(ref _pausedUntilUtcTicks, 0);
        if (previous != 0)
        {
            _stateChanged?.Invoke();
        }
    }

    public bool TryEnqueueCapture(HistoryCaptureInput input, bool bypassHistory = false)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (bypassHistory || input.BypassHistory || Volatile.Read(ref _stopRequested) != 0)
        {
            input.PinBinding?.MarkExcludedFromHistory();
            return false;
        }

        HistoryPreferences prefs = GetNormalizedPreferences();
        if (!prefs.Enabled)
        {
            input.PinBinding?.MarkExcludedFromHistory();
            return false;
        }

        HistoryPrivacyDecision decision = HistoryPrivacyFilter.Evaluate(
            input.SourceWindowTitle,
            input.SourceProcessName,
            prefs);
        if (decision.ShouldSkip)
        {
            input.PinBinding?.MarkExcludedFromHistory();
            return false;
        }

        if (IsPaused)
        {
            input.PinBinding?.MarkExcludedFromHistory();
            return false;
        }

        AnnotationItem[]? annotationsSnapshot = input.LocalAnnotations is { Count: > 0 } local
            ? [.. local]
            : null;
        byte[]? reusablePng = annotationsSnapshot is null ? input.PreEncodedPngBytes : null;

        HistoryWriteCommand command = new(
            Kind: HistoryWriteCommandKind.RecordCapture,
            ClearGeneration: Volatile.Read(ref _clearGeneration),
            EnqueuedAtUtc: _timeProvider.GetUtcNow(),
            Image: input.Image,
            PreEncodedPngBytes: reusablePng,
            LocalAnnotations: annotationsSnapshot,
            DeliveryKinds: input.DeliveryKinds,
            SourceWindowTitle: decision.SanitizedWindowTitle,
            SourceProcessName: decision.NormalizedProcessName,
            RedactionCount: Math.Max(0, input.RedactionCount),
            PinBinding: input.PinBinding);

        return TryWriteCommand(command);
    }

    public bool TryEnqueuePinSecondaryDelivery(HistoryPinDeliveryInput input, bool bypassHistory = false)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (bypassHistory || input.BypassHistory || Volatile.Read(ref _stopRequested) != 0)
        {
            return false;
        }

        HistoryPreferences prefs = GetNormalizedPreferences();
        if (!prefs.Enabled)
        {
            return false;
        }

        if (input.PinBinding is { IsExcludedFromHistory: true })
        {
            return false;
        }

        bool isPaused = IsPaused;
        if (isPaused && input.PinBinding is null)
        {
            return false;
        }

        HistoryPrivacyDecision decision = HistoryPrivacyFilter.Evaluate(
            input.SourceWindowTitle,
            input.SourceProcessName,
            prefs);
        if (decision.ShouldSkip && input.PinBinding is null)
        {
            return false;
        }

        HistoryWriteCommand command = new(
            Kind: HistoryWriteCommandKind.PinSecondaryDelivery,
            ClearGeneration: Volatile.Read(ref _clearGeneration),
            EnqueuedAtUtc: _timeProvider.GetUtcNow(),
            Image: input.BakedCompositeImage,
            PreEncodedPngBytes: input.PreEncodedPngBytes,
            DeliveryKinds: input.DeliveryKinds,
            SourceWindowTitle: decision.SanitizedWindowTitle,
            SourceProcessName: decision.NormalizedProcessName,
            RedactionCount: Math.Max(0, input.RedactionCount),
            PinBinding: input.PinBinding,
            WasPausedAtEnqueue: isPaused);

        return TryWriteCommand(command);
    }

    /// <summary>
    /// 仅限用户对已烘焙成图主动取字后回写历史 OCR 文本；一键智能脱敏严禁调用此入口。
    /// </summary>
    public bool TryEnqueueActiveOcrTextUpdate(
        HistoryPinBinding? pinBinding,
        string? extractedText,
        bool bypassHistory = false)
    {
        if (bypassHistory ||
            pinBinding is null ||
            pinBinding.IsExcludedFromHistory ||
            string.IsNullOrWhiteSpace(extractedText) ||
            Volatile.Read(ref _stopRequested) != 0)
        {
            return false;
        }

        if (!GetNormalizedPreferences().Enabled)
        {
            return false;
        }

        HistoryWriteCommand command = new(
            Kind: HistoryWriteCommandKind.UpdateOcrText,
            ClearGeneration: Volatile.Read(ref _clearGeneration),
            EnqueuedAtUtc: _timeProvider.GetUtcNow(),
            PinBinding: pinBinding,
            OcrText: extractedText);

        return TryWriteCommand(command);
    }

    public void ClearHistory()
    {
        lock (_clearStoreGate)
        {
            _ = Interlocked.Increment(ref _clearGeneration);
            _store.ClearAll();
        }

        _stateChanged?.Invoke();
    }

    public int ApplyRetentionLimits(HistoryPreferences preferences, bool pruneImmediately = true)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        HistoryRetentionLimits limits = HistoryRetentionLimits.FromPreferences(preferences);
        int evictedCount;

        lock (_clearStoreGate)
        {
            evictedCount = _store.UpdateRetentionLimits(limits, pruneImmediately);
        }

        if (evictedCount > 0)
        {
            _stateChanged?.Invoke();
        }

        return evictedCount;
    }

    public bool FlushAndStop(TimeSpan? timeout = null)
    {
        _ = Interlocked.Exchange(ref _stopRequested, 1);

        Task? consumerTask;
        lock (_pipelineLock)
        {
            _ = _channel?.Writer.TryComplete();
            consumerTask = _consumerTask;
        }

        if (consumerTask is null || consumerTask.IsCompleted)
        {
            return true;
        }

        TimeSpan effectiveTimeout = timeout ?? DefaultShutdownFlushTimeout;
        if (effectiveTimeout < TimeSpan.Zero)
        {
            effectiveTimeout = TimeSpan.Zero;
        }

        try
        {
            return consumerTask.Wait(effectiveTimeout);
        }
        catch (AggregateException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        _ = FlushAndStop(DefaultShutdownFlushTimeout);
    }

    private HistoryPreferences GetNormalizedPreferences()
    {
        return (_preferencesProvider() ?? new HistoryPreferences()).Normalize();
    }
}
