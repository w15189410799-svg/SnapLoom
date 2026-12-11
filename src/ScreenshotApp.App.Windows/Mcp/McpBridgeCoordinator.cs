using System.Diagnostics;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Mcp;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Mcp;

/// <summary>
/// 本地 MCP 桥接核心编排器：
/// - 按 AppConfig.Mcp.Enabled 按需懒启停 IMcpIpcServer（默认关闭 = 零管道、零监听线程、0.00 MB 常驻增量）；
/// - 维护纯内存连拍队列元信息（source_window / redacted / redaction_count），随队列移除自动清理；
/// - 严格执行隐私隔离：仅暴露用户显式入队或经 request_user_capture 确认交付的截图，绝不读取普通 Ctrl+C 截图或剪贴板；
/// - 任何路径返回前均调用 StagingQueueController.MarkFilesDelivered 纳入缓存保护窗口。
/// </summary>
public sealed partial class McpBridgeCoordinator : IDisposable
{
    private const int MaxOverflowDeliveredEntries = 10;

    private readonly Func<McpPreferences> _preferencesProvider;
    private readonly StagingQueueController _stagingQueue;
    private readonly IQueueImageStore _imageStore;
    private readonly Func<IMcpIpcServer> _serverFactory;
    private readonly Func<bool> _isCaptureBusyProvider;
    private readonly Func<McpCapturePromptRequest, CancellationToken, Task<McpCapturePromptDecision>> _promptPresenter;
    private readonly Func<CancellationToken, Task<McpInteractiveCaptureOutcome>> _interactiveCaptureRunner;
    private readonly IOcrService? _ocrService;
    private readonly TimeProvider _timeProvider;
    private readonly McpCaptureGuard _guard;

    private readonly object _lifecycleLock = new();
    private readonly object _metadataLock = new();
    private readonly object _activeCancelLock = new();
    private readonly Dictionary<Guid, McpStagedCaptureExtraMetadata> _queueMetadata = [];
    private readonly List<McpStagedCaptureMetadata> _mcpDeliveredOverflow = [];

    private IMcpIpcServer? _server;
    private string? _lastStartError;
    private string? _activeCaptureRequestId;
    private CancellationTokenSource? _activeCaptureCancelCts;
    private long _overflowSequence;
    private int _disposed;

    public event Action? StateChanged;

    public event Action<Guid, string, string, int>? CaptureEnqueuedToStaging;

    internal bool HasStateChangedSubscribers => StateChanged is not null;

    public McpBridgeCoordinator(
        Func<McpPreferences> preferencesProvider,
        StagingQueueController stagingQueue,
        IQueueImageStore imageStore,
        Func<IMcpIpcServer> serverFactory,
        Func<bool> isCaptureBusyProvider,
        Func<McpCapturePromptRequest, CancellationToken, Task<McpCapturePromptDecision>> promptPresenter,
        Func<CancellationToken, Task<McpInteractiveCaptureOutcome>> interactiveCaptureRunner,
        IOcrService? ocrService = null,
        TimeProvider? timeProvider = null,
        McpCaptureGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(preferencesProvider);
        ArgumentNullException.ThrowIfNull(stagingQueue);
        ArgumentNullException.ThrowIfNull(imageStore);
        ArgumentNullException.ThrowIfNull(serverFactory);
        ArgumentNullException.ThrowIfNull(isCaptureBusyProvider);
        ArgumentNullException.ThrowIfNull(promptPresenter);
        ArgumentNullException.ThrowIfNull(interactiveCaptureRunner);

        _preferencesProvider = preferencesProvider;
        _stagingQueue = stagingQueue;
        _imageStore = imageStore;
        _serverFactory = serverFactory;
        _isCaptureBusyProvider = isCaptureBusyProvider;
        _promptPresenter = promptPresenter;
        _interactiveCaptureRunner = interactiveCaptureRunner;
        _ocrService = ocrService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _guard = guard ?? new McpCaptureGuard(_timeProvider);

        _stagingQueue.Changed += OnStagingQueueChanged;
    }

    public bool IsListening
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _server is { IsListening: true } && Volatile.Read(ref _disposed) == 0;
            }
        }
    }

    public string? ActivePipeName
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _server?.PipeName;
            }
        }
    }

    public string? LastStartError
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _lastStartError;
            }
        }
    }

    public McpBridgeRuntimeStatus GetRuntimeStatus(McpPreferences? preferences = null)
    {
        McpPreferences effective = (preferences ?? _preferencesProvider() ?? new McpPreferences()).Normalize();
        if (!effective.Enabled)
        {
            return McpBridgeRuntimeStatus.Disabled;
        }

        lock (_lifecycleLock)
        {
            if (_server is { IsListening: true } && Volatile.Read(ref _disposed) == 0)
            {
                return McpBridgeRuntimeStatus.Running;
            }

            return McpBridgeRuntimeStatus.Faulted;
        }
    }

    public bool IsSilenced => _guard.IsSilenced;

    public TimeSpan RemainingSilence => _guard.GetRemainingSilence();

    public IReadOnlyList<McpAuditEntry> GetAuditSnapshot() => _guard.GetAuditSnapshot();

    public void SilenceForFiveMinutes()
    {
        _guard.SilenceForFiveMinutes();
        NotifyStateChanged();
    }

    public void ClearSilence()
    {
        _guard.ClearSilence();
        NotifyStateChanged();
    }

    public void ClearAudit()
    {
        _guard.ClearAudit();
        NotifyStateChanged();
    }

    public void SyncPreferences(McpPreferences? preferences = null)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        McpPreferences effective = (preferences ?? _preferencesProvider() ?? new McpPreferences()).Normalize();
        try
        {
            if (effective.Enabled)
            {
                StartServerIfNeeded();
                if (!effective.AllowCaptureRequests)
                {
                    // 单独关闭二层「允许 AI 发起截屏请求」开关时，立即撤销已弹出或挂起的确认胶囊/交互截屏。
                    CancelActiveCaptureRequestInternal(requestId: null);
                }
            }
            else
            {
                StopAndDisposeServer();
            }
        }
        finally
        {
            NotifyStateChanged();
        }
    }

    public void RecordStagedCaptureMetadata(Guid itemId, string? sourceWindowTitle, int redactionCount)
    {
        if (itemId == Guid.Empty || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        McpStagedCaptureExtraMetadata extra = new(
            SourceWindow: McpCaptureGuard.SanitizeSingleLine(sourceWindowTitle, 160),
            RedactionCount: Math.Max(0, redactionCount));

        lock (_metadataLock)
        {
            _queueMetadata[itemId] = extra;
        }
    }

    public bool TryGetStagedCaptureMetadata(Guid itemId, out McpStagedCaptureExtraMetadata metadata)
    {
        lock (_metadataLock)
        {
            if (_queueMetadata.TryGetValue(itemId, out McpStagedCaptureExtraMetadata? found))
            {
                metadata = found;
                return true;
            }
        }

        metadata = McpStagedCaptureExtraMetadata.Empty;
        return false;
    }

    public Task<McpIpcFrame> HandleIpcFrameAsync(McpIpcFrame requestFrame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requestFrame);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.FromResult(McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.Error,
                new McpIpcErrorPayload(McpIpcErrorCodes.NotRunningOrDisabled, "SnapLoom MCP bridge is shutting down.")));
        }

        return requestFrame.Type switch
        {
            McpIpcMessageType.ListStagedCapturesRequest => Task.FromResult(HandleListStagedCaptures(requestFrame.Payload)),
            McpIpcMessageType.GetCaptureContextRequest => HandleGetCaptureContextAsync(requestFrame.Payload, cancellationToken),
            McpIpcMessageType.RequestUserCaptureRequest => HandleRequestUserCaptureAsync(requestFrame.Payload, cancellationToken),
            McpIpcMessageType.CancelCaptureRequest => Task.FromResult(HandleCancelCapture(requestFrame.Payload)),
            _ => Task.FromResult(McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.Error,
                new McpIpcErrorPayload(McpIpcErrorCodes.InvalidRequest, $"Unsupported MCP IPC message type: {requestFrame.Type}.")))
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stagingQueue.Changed -= OnStagingQueueChanged;
        CancelActiveCaptureRequestInternal(requestId: null);
        StopAndDisposeServer();
    }

    private void StartServerIfNeeded()
    {
        lock (_lifecycleLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _server is { IsListening: true })
            {
                return;
            }

            IMcpIpcServer server = _server ?? _serverFactory();
            try
            {
                server.StartListening(HandleIpcFrameAsync);
                _server = server;
                _lastStartError = null;
            }
            catch (Exception ex)
            {
                _lastStartError = ex.Message;
                _server = null;
                try
                {
                    server.Dispose();
                }
                catch
                {
                    // Ignore secondary disposal error on failed startup.
                }

                throw;
            }
        }
    }

    private void StopAndDisposeServer()
    {
        CancelActiveCaptureRequestInternal(requestId: null);

        IMcpIpcServer? serverToDispose;
        lock (_lifecycleLock)
        {
            serverToDispose = _server;
            _server = null;
            _lastStartError = null;
        }

        if (serverToDispose is null)
        {
            return;
        }

        try
        {
            serverToDispose.StopListening();
        }
        finally
        {
            serverToDispose.Dispose();
        }
    }

    private void RecordAuditAndNotify(string? clientName, string toolName, string status, string? summary)
    {
        _guard.RecordAudit(clientName, toolName, status, summary);
        NotifyStateChanged();
    }

    private void NotifyStateChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[McpBridge] StateChanged observer error: {ex.Message}");
        }
    }

    private McpIpcFrame HandleListStagedCaptures(ReadOnlySpan<byte> payload)
    {
        McpListStagedCapturesRequest request = McpIpcProtocol.DeserializeJson<McpListStagedCapturesRequest>(payload);
        IReadOnlyList<StagingQueueItem> snapshot = _stagingQueue.GetItemsSnapshot();
        List<McpStagedCaptureMetadata> result = new(snapshot.Count);
        List<string> pathsToProtect = new(snapshot.Count);

        for (int i = 0; i < snapshot.Count; i++)
        {
            StagingQueueItem item = snapshot[i];
            if (!_imageStore.Exists(item.FilePath))
            {
                continue;
            }

            pathsToProtect.Add(item.FilePath);
            result.Add(BuildMetadataForQueueItem(item));
        }

        if (pathsToProtect.Count > 0)
        {
            _stagingQueue.MarkFilesDelivered(pathsToProtect);
        }

        RecordAuditAndNotify(request.ClientName, "list_staged_captures", "ok", $"Listed {result.Count} staged capture(s)");
        return McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.ListStagedCapturesResponse,
            new McpListStagedCapturesResponse(result));
    }

    private async Task<McpIpcFrame> HandleGetCaptureContextAsync(byte[] payload, CancellationToken cancellationToken)
    {
        McpGetCaptureContextRequest request = McpIpcProtocol.DeserializeJson<McpGetCaptureContextRequest>(payload);
        if (!TryResolveCaptureMetadata(request.Id, out McpStagedCaptureMetadata? capture, out string? notFoundMessage) ||
            capture is null)
        {
            RecordAuditAndNotify(request.ClientName, "get_capture_context", "not_found", $"id={request.Id}");
            return McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.GetCaptureContextResponse,
                new McpGetCaptureContextResponse(
                    Found: false,
                    ErrorCode: McpIpcErrorCodes.CaptureNotFound,
                    ErrorMessage: notFoundMessage ?? "No matching staged capture was found."));
        }

        _stagingQueue.MarkFilesDelivered([capture.FilePath]);
        byte[]? pngBytes = _imageStore.TryReadPngBytes(capture.FilePath);
        if (pngBytes is null || pngBytes.Length == 0)
        {
            RecordAuditAndNotify(request.ClientName, "get_capture_context", "not_found", $"missing_file id={capture.Id[..Math.Min(8, capture.Id.Length)]}");
            return McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.GetCaptureContextResponse,
                new McpGetCaptureContextResponse(
                    Found: false,
                    ErrorCode: McpIpcErrorCodes.CaptureNotFound,
                    ErrorMessage: "The staged capture file is no longer available on disk."));
        }

        McpInlineImagePayload? inlineImage = null;
        string imageDelivery = "path_only";
        if (request.IncludeImage)
        {
            McpEncodedImage encoded = McpImageEncoder.EncodeFromEncodedBytes(pngBytes, request.MaxEdge);
            inlineImage = new McpInlineImagePayload(
                encoded.MimeType,
                encoded.ToBase64(),
                encoded.Width,
                encoded.Height,
                encoded.Bytes.Length);
            imageDelivery = "inline_base64";
        }

        string? ocrText = null;
        string ocrStatus = "skipped";
        if (request.IncludeOcr)
        {
            (ocrText, ocrStatus) = await TryRunOcrFromEncodedBytesAsync(pngBytes, cancellationToken).ConfigureAwait(false);
        }

        string shortId = capture.Id[..Math.Min(8, capture.Id.Length)];
        RecordAuditAndNotify(
            request.ClientName,
            "get_capture_context",
            "ok",
            $"id={shortId} img={request.IncludeImage} ocr={request.IncludeOcr}");

        return McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.GetCaptureContextResponse,
            new McpGetCaptureContextResponse(
                Found: true,
                Capture: capture,
                OcrText: ocrText,
                OcrStatus: ocrStatus,
                ImageDelivery: imageDelivery,
                Image: inlineImage));
    }

    private void OnStagingQueueChanged(object? sender, StagingQueueChangedEventArgs e)
    {
        lock (_metadataLock)
        {
            switch (e.Kind)
            {
                case QueueChangeKind.Cleared:
                    _queueMetadata.Clear();
                    break;

                case QueueChangeKind.ItemRemoved when e.AffectedItem is not null:
                    _ = _queueMetadata.Remove(e.AffectedItem.Id);
                    break;

                case QueueChangeKind.ItemsRemoved:
                    if (e.Items.Count == 0)
                    {
                        _queueMetadata.Clear();
                        break;
                    }

                    HashSet<Guid> activeIds = new(e.Items.Count);
                    for (int i = 0; i < e.Items.Count; i++)
                    {
                        _ = activeIds.Add(e.Items[i].Id);
                    }

                    List<Guid>? staleKeys = null;
                    foreach (Guid key in _queueMetadata.Keys)
                    {
                        if (!activeIds.Contains(key))
                        {
                            staleKeys ??= [];
                            staleKeys.Add(key);
                        }
                    }

                    if (staleKeys is not null)
                    {
                        for (int i = 0; i < staleKeys.Count; i++)
                        {
                            _ = _queueMetadata.Remove(staleKeys[i]);
                        }
                    }

                    break;
            }
        }
    }
}
