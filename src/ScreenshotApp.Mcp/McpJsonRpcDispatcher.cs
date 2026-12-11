using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScreenshotApp.Platform.Abstractions.Mcp;

namespace ScreenshotApp.Mcp;

/// <summary>
/// 纯 System.Text.Json 手写 MCP JSON-RPC 2.0 协议分发器（零第三方依赖、纯 net8.0）。
/// </summary>
internal sealed partial class McpJsonRpcDispatcher
{
    public const int ConnectTimeoutMs = 1000;
    public static readonly TimeSpan StandardReadTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan OcrReadTimeout = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan CancelReadTimeout = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed class InFlightRequest(CancellationTokenSource cts, string? captureRequestId)
    {
        public CancellationTokenSource Cts { get; } = cts;

        public string? CaptureRequestId { get; set; } = captureRequestId;
    }

    private readonly IMcpIpcClient _ipcClient;
    private readonly Action<string>? _diagnosticLog;
    private readonly string _serverVersion;
    private readonly ConcurrentDictionary<string, InFlightRequest> _inFlight = new(StringComparer.Ordinal);

    private string _clientName = "MCP Client";

    public McpJsonRpcDispatcher(
        IMcpIpcClient ipcClient,
        Action<string>? diagnosticLog = null,
        string? serverVersion = null)
    {
        ArgumentNullException.ThrowIfNull(ipcClient);
        _ipcClient = ipcClient;
        _diagnosticLog = diagnosticLog;
        _serverVersion = string.IsNullOrWhiteSpace(serverVersion)
            ? ResolveDefaultServerVersion()
            : serverVersion.Trim();
    }

    internal readonly record struct PreparedDispatch(
        string? ImmediateResponseJson,
        Func<Task<string?>>? AsyncWork);

    public string ClientName => Volatile.Read(ref _clientName);

    public async Task<string?> HandleMessageLineAsync(string rawLine, CancellationToken shutdownToken = default)
    {
        PreparedDispatch prepared = PrepareMessageLine(rawLine, shutdownToken);
        if (prepared.AsyncWork is not null)
        {
            return await prepared.AsyncWork().ConfigureAwait(false);
        }

        return prepared.ImmediateResponseJson;
    }

    /// <summary>
    /// 在 stdin 读循环线程上同步完成 JSON 解析、initialize 握手状态更新、notifications/cancelled 即时取消
    /// 以及 tools/call 的 _inFlight 预登记，确保连续帧零乱序竞态，同时将阻塞型 tools/call 卸载到异步任务并发执行。
    /// </summary>
    public PreparedDispatch PrepareMessageLine(string rawLine, CancellationToken shutdownToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return default;
        }

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(rawLine);
        }
        catch (JsonException)
        {
            return new PreparedDispatch(
                SerializeJson(CreateErrorResponse(idNode: null, code: -32700, message: "Parse error: invalid JSON.")),
                AsyncWork: null);
        }

        if (rootNode is not JsonObject message)
        {
            return new PreparedDispatch(
                SerializeJson(CreateErrorResponse(idNode: null, code: -32600, message: "Invalid Request: expected JSON object.")),
                AsyncWork: null);
        }

        bool hasId = message.TryGetPropertyValue("id", out JsonNode? idNode) && idNode is not null;
        string? method = TryReadString(message, "method");
        if (string.IsNullOrWhiteSpace(method))
        {
            return hasId
                ? new PreparedDispatch(
                    SerializeJson(CreateErrorResponse(idNode, -32600, "Invalid Request: missing 'method'.")),
                    AsyncWork: null)
                : default;
        }

        JsonObject? parameters = message.TryGetPropertyValue("params", out JsonNode? paramsNode)
            ? paramsNode as JsonObject
            : null;

        if (!hasId)
        {
            return PrepareNotification(method, parameters, shutdownToken);
        }

        if (string.Equals(method, "initialize", StringComparison.Ordinal))
        {
            return new PreparedDispatch(SerializeJson(HandleInitialize(idNode!, parameters)), AsyncWork: null);
        }

        if (string.Equals(method, "ping", StringComparison.Ordinal))
        {
            return new PreparedDispatch(SerializeJson(CreateResultResponse(idNode!, new JsonObject())), AsyncWork: null);
        }

        if (string.Equals(method, "tools/list", StringComparison.Ordinal))
        {
            return new PreparedDispatch(
                SerializeJson(CreateResultResponse(idNode!, new JsonObject { ["tools"] = McpToolSchemas.BuildToolsArray() })),
                AsyncWork: null);
        }

        if (!string.Equals(method, "tools/call", StringComparison.Ordinal))
        {
            return new PreparedDispatch(
                SerializeJson(CreateErrorResponse(idNode!, -32601, $"Method not found: {method}")),
                AsyncWork: null);
        }

        string idKey = CanonicalizeId(idNode!);
        string? toolName = TryReadString(parameters, "name");
        string? captureRequestId = string.Equals(toolName, McpToolSchemas.ToolRequestUserCapture, StringComparison.Ordinal)
            ? Guid.NewGuid().ToString("N")
            : null;

        CancellationTokenSource requestCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        InFlightRequest tracker = new(requestCts, captureRequestId);
        _inFlight[idKey] = tracker;

        return new PreparedDispatch(
            ImmediateResponseJson: null,
            AsyncWork: () => ExecuteToolsCallTrackedAsync(idNode!, idKey, parameters, tracker, requestCts));
    }

    private async Task<string?> ExecuteToolsCallTrackedAsync(
        JsonNode idNode,
        string idKey,
        JsonObject? parameters,
        InFlightRequest tracker,
        CancellationTokenSource requestCts)
    {
        try
        {
            JsonObject response = await HandleToolsCallAsync(idNode, parameters, tracker, requestCts.Token).ConfigureAwait(false);
            return SerializeJson(response);
        }
        catch (OperationCanceledException) when (requestCts.IsCancellationRequested)
        {
            // 若由 notifications/cancelled 或进程关闭取消，静默结束而不伪造成功响应。
            return null;
        }
        catch (Exception ex)
        {
            _diagnosticLog?.Invoke($"[SnapLoom.Mcp] Internal error while handling tools/call: {ex.Message}");
            return SerializeJson(CreateErrorResponse(idNode, -32603, $"Internal error: {ex.Message}"));
        }
        finally
        {
            _ = _inFlight.TryRemove(new KeyValuePair<string, InFlightRequest>(idKey, tracker));
            requestCts.Dispose();
        }
    }

    public async Task CancelInFlightCaptureRequestsAsync(TimeSpan cancelSendTimeout)
    {
        List<string> captureRequestIds = [];
        foreach (KeyValuePair<string, InFlightRequest> entry in _inFlight)
        {
            if (string.IsNullOrEmpty(entry.Value.CaptureRequestId))
            {
                continue;
            }

            captureRequestIds.Add(entry.Value.CaptureRequestId);
            try
            {
                await entry.Value.Cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Ignore race with completion.
            }
        }

        if (captureRequestIds.Count == 0)
        {
            return;
        }

        using CancellationTokenSource timeoutCts = new(cancelSendTimeout > TimeSpan.Zero ? cancelSendTimeout : TimeSpan.FromMilliseconds(500));
        for (int i = 0; i < captureRequestIds.Count; i++)
        {
            await TrySendCancelCaptureFrameAsync(captureRequestIds[i], timeoutCts.Token).ConfigureAwait(false);
        }
    }

    public async Task CancelAllInFlightAsync(TimeSpan cancelSendTimeout)
    {
        await CancelInFlightCaptureRequestsAsync(cancelSendTimeout).ConfigureAwait(false);

        foreach (KeyValuePair<string, InFlightRequest> entry in _inFlight)
        {
            try
            {
                await entry.Value.Cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Ignore race with completion.
            }
        }
    }

    private JsonObject HandleInitialize(JsonNode idNode, JsonObject? parameters)
    {
        string? requestedVersion = TryReadString(parameters, "protocolVersion");
        string negotiatedVersion = McpToolSchemas.NegotiateProtocolVersion(requestedVersion);

        if (parameters is not null &&
            parameters.TryGetPropertyValue("clientInfo", out JsonNode? clientInfoNode) &&
            clientInfoNode is JsonObject clientInfo)
        {
            string? rawClientName = TryReadString(clientInfo, "name");
            string sanitized = SanitizeSingleLine(rawClientName, 64);
            if (!string.IsNullOrEmpty(sanitized))
            {
                Volatile.Write(ref _clientName, sanitized);
            }
        }

        JsonObject result = new()
        {
            ["protocolVersion"] = negotiatedVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject()
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = McpToolSchemas.ServerName,
                ["version"] = _serverVersion
            }
        };

        return CreateResultResponse(idNode, result);
    }

    private PreparedDispatch PrepareNotification(string method, JsonObject? parameters, CancellationToken shutdownToken)
    {
        if (string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
        {
            return default;
        }

        if (string.Equals(method, "notifications/cancelled", StringComparison.Ordinal) &&
            parameters is not null &&
            parameters.TryGetPropertyValue("requestId", out JsonNode? targetIdNode) &&
            targetIdNode is not null)
        {
            string key = CanonicalizeId(targetIdNode);
            if (_inFlight.TryGetValue(key, out InFlightRequest? tracker))
            {
                string? captureRequestId = tracker.CaptureRequestId;
                try
                {
                    tracker.Cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Ignore race with completion.
                }

                if (!string.IsNullOrEmpty(captureRequestId))
                {
                    return new PreparedDispatch(
                        ImmediateResponseJson: null,
                        AsyncWork: async () =>
                        {
                            await TrySendCancelCaptureFrameAsync(captureRequestId, shutdownToken).ConfigureAwait(false);
                            return null;
                        });
                }
            }
        }

        return default;
    }

    private async Task TrySendCancelCaptureFrameAsync(string captureRequestId, CancellationToken cancellationToken)
    {
        try
        {
            McpIpcFrame cancelFrame = McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.CancelCaptureRequest,
                new McpCancelCaptureRequest(captureRequestId, ClientName));
            _ = await _ipcClient.SendAsync(cancelFrame, ConnectTimeoutMs, CancelReadTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnosticLog?.Invoke($"[SnapLoom.Mcp] CancelCaptureRequest notify failed: {ex.Message}");
        }
    }

    private static string ResolveDefaultServerVersion()
    {
        Assembly assembly = typeof(McpJsonRpcDispatcher).Assembly;
        Version? version = assembly.GetName().Version;
        return version is null
            ? "1.8.0"
            : string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}");
    }

    private static string CanonicalizeId(JsonNode idNode)
    {
        return idNode.ToJsonString(CompactJsonOptions);
    }

    private static JsonObject CreateResultResponse(JsonNode idNode, JsonNode result)
    {
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode.DeepClone(),
            ["result"] = result
        };
    }

    private static JsonObject CreateErrorResponse(JsonNode? idNode, int code, string message)
    {
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode?.DeepClone(),
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };
    }

    private static string SerializeJson(JsonNode node)
    {
        return node.ToJsonString(CompactJsonOptions);
    }

    private static string SanitizeSingleLine(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        StringBuilder sb = new(Math.Min(value.Length, maxLength));
        bool lastWasSpace = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsControl(c))
            {
                if ((c == '\r' || c == '\n' || c == '\t') && sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            sb.Append(c);
            lastWasSpace = false;
        }

        string trimmed = sb.ToString().Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        int cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(trimmed[cut - 1]))
        {
            cut--;
        }

        return trimmed[..cut].TrimEnd();
    }
}
