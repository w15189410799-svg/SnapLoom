using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScreenshotApp.Platform.Abstractions.Mcp;

namespace ScreenshotApp.Mcp;

internal sealed partial class McpJsonRpcDispatcher
{
    private const int MinMaxEdge = 256;
    private const int MaxMaxEdge = 1568;
    private const int DefaultMaxEdge = 1568;
    private const int MinCaptureTimeoutSeconds = 15;
    private const int MaxCaptureTimeoutSeconds = 120;
    private const int MaxReasonLength = 120;

    private const string DoNotAutoRetryGuidance =
        "未经用户再次同意请勿自动重试 (Do not automatically retry without explicit user consent).";

    private async Task<JsonObject> HandleToolsCallAsync(
        JsonNode idNode,
        JsonObject? parameters,
        InFlightRequest tracker,
        CancellationToken cancellationToken)
    {
        string? toolName = TryReadString(parameters, "name");
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return CreateErrorResponse(idNode, -32602, "Invalid params: missing tool 'name'.");
        }

        JsonObject? arguments = parameters is not null &&
            parameters.TryGetPropertyValue("arguments", out JsonNode? argsNode)
            ? argsNode as JsonObject
            : null;

        try
        {
            JsonObject toolResult = toolName switch
            {
                McpToolSchemas.ToolListStagedCaptures =>
                    await CallListStagedCapturesAsync(cancellationToken).ConfigureAwait(false),
                McpToolSchemas.ToolGetCaptureContext =>
                    await CallGetCaptureContextAsync(arguments, cancellationToken).ConfigureAwait(false),
                McpToolSchemas.ToolRequestUserCapture =>
                    await CallRequestUserCaptureAsync(arguments, tracker, cancellationToken).ConfigureAwait(false),
                _ => throw new KeyNotFoundException($"Unknown tool: {toolName}")
            };

            return CreateResultResponse(idNode, toolResult);
        }
        catch (KeyNotFoundException ex)
        {
            return CreateErrorResponse(idNode, -32602, ex.Message);
        }
        catch (McpIpcTransportException ex)
        {
            return CreateResultResponse(idNode, BuildTransportErrorToolResult(ex));
        }
    }

    private async Task<JsonObject> CallListStagedCapturesAsync(CancellationToken cancellationToken)
    {
        McpIpcFrame request = McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.ListStagedCapturesRequest,
            new McpListStagedCapturesRequest(ClientName));

        McpIpcFrame responseFrame = await _ipcClient
            .SendAsync(request, ConnectTimeoutMs, StandardReadTimeout, cancellationToken)
            .ConfigureAwait(false);

        if (TryBuildIpcErrorToolResult(responseFrame, out JsonObject? errorResult))
        {
            return errorResult!;
        }

        McpListStagedCapturesResponse response = McpIpcProtocol.DeserializeJson<McpListStagedCapturesResponse>(responseFrame.Payload);
        JsonArray capturesArray = [];
        for (int i = 0; i < response.Items.Count; i++)
        {
            capturesArray.Add(BuildCaptureMetadataJson(response.Items[i]));
        }

        JsonObject payload = new()
        {
            ["count"] = response.Items.Count,
            ["captures"] = capturesArray
        };

        return BuildToolResult(payload, image: null, isError: false);
    }

    private async Task<JsonObject> CallGetCaptureContextAsync(JsonObject? arguments, CancellationToken cancellationToken)
    {
        string rawId = TryReadString(arguments, "id") ?? "latest";
        string id = string.IsNullOrWhiteSpace(rawId) ? "latest" : rawId.Trim();
        bool includeImage = TryReadBool(arguments, "include_image", defaultValue: false);
        int maxEdge = Math.Clamp(TryReadInt(arguments, "max_edge", DefaultMaxEdge), MinMaxEdge, MaxMaxEdge);
        bool includeOcr = TryReadBool(arguments, "include_ocr", defaultValue: false);

        McpIpcFrame request = McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.GetCaptureContextRequest,
            new McpGetCaptureContextRequest(ClientName, id, includeImage, maxEdge, includeOcr));

        TimeSpan readTimeout = includeOcr ? OcrReadTimeout : StandardReadTimeout;
        McpIpcFrame responseFrame = await _ipcClient
            .SendAsync(request, ConnectTimeoutMs, readTimeout, cancellationToken)
            .ConfigureAwait(false);

        if (TryBuildIpcErrorToolResult(responseFrame, out JsonObject? errorResult))
        {
            return errorResult!;
        }

        McpGetCaptureContextResponse response = McpIpcProtocol.DeserializeJson<McpGetCaptureContextResponse>(responseFrame.Payload);
        if (!response.Found || response.Capture is null)
        {
            JsonObject notFoundPayload = new()
            {
                ["error_code"] = response.ErrorCode ?? McpIpcErrorCodes.CaptureNotFound,
                ["message"] = response.ErrorMessage ?? "No matching staged capture was found."
            };
            return BuildToolResult(notFoundPayload, image: null, isError: true);
        }

        JsonObject payload = BuildCaptureMetadataJson(response.Capture);
        payload["image_delivery"] = response.ImageDelivery;
        if (!string.IsNullOrEmpty(response.OcrStatus))
        {
            payload["ocr_status"] = response.OcrStatus;
        }

        if (response.OcrText is not null)
        {
            payload["ocr_text"] = response.OcrText;
        }

        return BuildToolResult(payload, response.Image, isError: false);
    }

    private async Task<JsonObject> CallRequestUserCaptureAsync(
        JsonObject? arguments,
        InFlightRequest tracker,
        CancellationToken cancellationToken)
    {
        string reason = SanitizeSingleLine(TryReadString(arguments, "reason"), MaxReasonLength);
        bool hasExplicitTimeout = TryReadExplicitInt(arguments, "timeout_seconds", out int explicitTimeoutSeconds);
        int requestedTimeoutSeconds = hasExplicitTimeout
            ? Math.Clamp(explicitTimeoutSeconds, MinCaptureTimeoutSeconds, MaxCaptureTimeoutSeconds)
            : 0;
        bool includeImage = TryReadBool(arguments, "include_image", defaultValue: false);
        int maxEdge = Math.Clamp(TryReadInt(arguments, "max_edge", DefaultMaxEdge), MinMaxEdge, MaxMaxEdge);
        bool includeOcr = TryReadBool(arguments, "include_ocr", defaultValue: false);

        string captureRequestId = !string.IsNullOrEmpty(tracker.CaptureRequestId)
            ? tracker.CaptureRequestId
            : Guid.NewGuid().ToString("N");
        tracker.CaptureRequestId = captureRequestId;

        McpIpcFrame request = McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.RequestUserCaptureRequest,
            new McpRequestUserCaptureRequest(
                captureRequestId,
                ClientName,
                reason,
                requestedTimeoutSeconds,
                includeImage,
                maxEdge,
                includeOcr));

        int waitBaseSeconds = hasExplicitTimeout ? requestedTimeoutSeconds : MaxCaptureTimeoutSeconds;
        TimeSpan readBuffer = includeOcr ? OcrReadTimeout : StandardReadTimeout;
        TimeSpan readTimeout = TimeSpan.FromSeconds(waitBaseSeconds) + readBuffer;
        McpIpcFrame responseFrame = await _ipcClient
            .SendAsync(request, ConnectTimeoutMs, readTimeout, cancellationToken)
            .ConfigureAwait(false);

        if (TryBuildIpcErrorToolResult(responseFrame, out JsonObject? errorResult))
        {
            return errorResult!;
        }

        McpRequestUserCaptureResponse response = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(responseFrame.Payload);
        bool isCaptured = string.Equals(response.Status, McpCaptureRequestStatuses.Captured, StringComparison.Ordinal);

        string message = response.Message;
        if (!isCaptured && !message.Contains("未经用户再次同意请勿自动重试", StringComparison.Ordinal))
        {
            message = string.IsNullOrWhiteSpace(message)
                ? DoNotAutoRetryGuidance
                : $"{message} {DoNotAutoRetryGuidance}";
        }

        JsonObject payload = new()
        {
            ["status"] = response.Status,
            ["message"] = message
        };

        if (response.RetryAfterSeconds is > 0)
        {
            payload["retry_after_seconds"] = response.RetryAfterSeconds.Value;
        }

        if (isCaptured && response.Capture is not null)
        {
            payload["capture"] = BuildCaptureMetadataJson(response.Capture);
            payload["image_delivery"] = response.ImageDelivery;
            if (!string.IsNullOrEmpty(response.OcrStatus))
            {
                payload["ocr_status"] = response.OcrStatus;
            }

            if (response.OcrText is not null)
            {
                payload["ocr_text"] = response.OcrText;
            }
        }

        // 所有业务终态（captured / user_declined / user_cancelled / timeout / disabled / busy / rate_limited）一律返回 isError=false。
        return BuildToolResult(payload, isCaptured ? response.Image : null, isError: false);
    }

    private static bool TryBuildIpcErrorToolResult(McpIpcFrame frame, out JsonObject? toolResult)
    {
        if (frame.Type != McpIpcMessageType.Error)
        {
            toolResult = null;
            return false;
        }

        McpIpcErrorPayload error = McpIpcProtocol.DeserializeJson<McpIpcErrorPayload>(frame.Payload);
        JsonObject payload = new()
        {
            ["error_code"] = error.Code,
            ["message"] = error.Message
        };
        toolResult = BuildToolResult(payload, image: null, isError: true);
        return true;
    }

    private static JsonObject BuildTransportErrorToolResult(McpIpcTransportException ex)
    {
        string hint = string.Equals(ex.ErrorCode, McpIpcErrorCodes.ElevatedMismatch, StringComparison.Ordinal)
            ? "请确保 SnapLoom 与当前 MCP 宿主以相同的 Windows 权限级别（同为普通权限或同为管理员权限）运行。"
            : "请先手动启动 SnapLoom 并在设置中开启「本地 MCP 桥接」（桥接进程不会私自拉起桌面应用）。";

        JsonObject payload = new()
        {
            ["error_code"] = ex.ErrorCode,
            ["message"] = ex.Message,
            ["hint"] = hint
        };

        return BuildToolResult(payload, image: null, isError: true);
    }

    private static JsonObject BuildToolResult(JsonObject textPayload, McpInlineImagePayload? image, bool isError)
    {
        JsonArray content =
        [
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = SerializeJson(textPayload)
            }
        ];

        if (image is not null && !string.IsNullOrEmpty(image.Base64Data) && !string.IsNullOrEmpty(image.MimeType))
        {
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["data"] = image.Base64Data,
                ["mimeType"] = image.MimeType
            });
        }

        return new JsonObject
        {
            ["content"] = content,
            ["isError"] = isError
        };
    }

    private static JsonObject BuildCaptureMetadataJson(McpStagedCaptureMetadata capture)
    {
        return new JsonObject
        {
            ["id"] = capture.Id,
            ["file_path"] = capture.FilePath,
            ["width"] = capture.Width,
            ["height"] = capture.Height,
            ["captured_at"] = capture.CapturedAt.ToString("O", CultureInfo.InvariantCulture),
            ["source_window"] = capture.SourceWindow,
            ["redacted"] = capture.Redacted,
            ["redaction_count"] = capture.RedactionCount
        };
    }

    private static string? TryReadString(JsonObject? obj, string propertyName)
    {
        if (obj is null || !obj.TryGetPropertyValue(propertyName, out JsonNode? node) || node is not JsonValue value)
        {
            return null;
        }

        return value.TryGetValue(out string? str) ? str : null;
    }

    private static bool TryReadBool(JsonObject? obj, string propertyName, bool defaultValue)
    {
        if (obj is null || !obj.TryGetPropertyValue(propertyName, out JsonNode? node) || node is not JsonValue value)
        {
            return defaultValue;
        }

        return value.TryGetValue(out bool parsed) ? parsed : defaultValue;
    }

    private static int TryReadInt(JsonObject? obj, string propertyName, int defaultValue)
    {
        return TryReadExplicitInt(obj, propertyName, out int parsed) ? parsed : defaultValue;
    }

    private static bool TryReadExplicitInt(JsonObject? obj, string propertyName, out int parsedValue)
    {
        parsedValue = 0;
        if (obj is null || !obj.TryGetPropertyValue(propertyName, out JsonNode? node) || node is not JsonValue value)
        {
            return false;
        }

        if (value.TryGetValue(out int intVal))
        {
            parsedValue = intVal;
            return true;
        }

        if (value.TryGetValue(out double doubleVal) && !double.IsNaN(doubleVal) && !double.IsInfinity(doubleVal))
        {
            parsedValue = (int)Math.Round(doubleVal, MidpointRounding.AwayFromZero);
            return true;
        }

        return false;
    }
}
