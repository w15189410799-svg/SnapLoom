using System.Text.Json.Serialization;

namespace ScreenshotApp.Platform.Abstractions.Mcp;

/// <summary>
/// 主进程与独立极轻桥接进程 SnapLoom.Mcp 之间的长度前缀 IPC 消息类型。
/// </summary>
public enum McpIpcMessageType : byte
{
    ListStagedCapturesRequest = 1,
    ListStagedCapturesResponse = 2,
    GetCaptureContextRequest = 3,
    GetCaptureContextResponse = 4,
    RequestUserCaptureRequest = 5,
    RequestUserCaptureResponse = 6,
    CancelCaptureRequest = 7,
    CancelCaptureResponse = 8,
    Error = 255
}

/// <summary>
/// 本地 MCP IPC 结构化错误码。
/// </summary>
public static class McpIpcErrorCodes
{
    public const string NotRunningOrDisabled = "SNAPLOOM_NOT_RUNNING_OR_MCP_DISABLED";
    public const string ElevatedMismatch = "SNAPLOOM_ELEVATED_MISMATCH";
    public const string InvalidRequest = "SNAPLOOM_INVALID_REQUEST";
    public const string CaptureNotFound = "SNAPLOOM_CAPTURE_NOT_FOUND";
    public const string InternalError = "SNAPLOOM_INTERNAL_ERROR";
}

/// <summary>
/// request_user_capture 业务终态枚举值（统一以 isError=false 返回结构化状态）。
/// </summary>
public static class McpCaptureRequestStatuses
{
    public const string Captured = "captured";
    public const string UserDeclined = "user_declined";
    public const string UserCancelled = "user_cancelled";
    public const string Timeout = "timeout";
    public const string Disabled = "disabled";
    public const string Busy = "busy";
    public const string RateLimited = "rate_limited";
}

/// <summary>
/// 单条暂存/交付截图的元数据快照（严禁在此结构中内联图像字节）。
/// </summary>
public sealed record McpStagedCaptureMetadata(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("file_path")] string FilePath,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("captured_at")] DateTimeOffset CapturedAt,
    [property: JsonPropertyName("source_window")] string SourceWindow,
    [property: JsonPropertyName("redacted")] bool Redacted,
    [property: JsonPropertyName("redaction_count")] int RedactionCount);

/// <summary>
/// 编码后可直接用于 MCP content[1] image 块的内联图像载荷（MIME 与真实编码魔数 100% 一致）。
/// </summary>
public sealed record McpInlineImagePayload(
    [property: JsonPropertyName("mime_type")] string MimeType,
    [property: JsonPropertyName("base64_data")] string Base64Data,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("byte_length")] int ByteLength);

public sealed record McpListStagedCapturesRequest(
    [property: JsonPropertyName("client_name")] string ClientName);

public sealed record McpListStagedCapturesResponse(
    [property: JsonPropertyName("items")] IReadOnlyList<McpStagedCaptureMetadata> Items);

public sealed record McpGetCaptureContextRequest(
    [property: JsonPropertyName("client_name")] string ClientName,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("include_image")] bool IncludeImage,
    [property: JsonPropertyName("max_edge")] int MaxEdge,
    [property: JsonPropertyName("include_ocr")] bool IncludeOcr);

public sealed record McpGetCaptureContextResponse(
    [property: JsonPropertyName("found")] bool Found,
    [property: JsonPropertyName("error_code")] string? ErrorCode = null,
    [property: JsonPropertyName("error_message")] string? ErrorMessage = null,
    [property: JsonPropertyName("capture")] McpStagedCaptureMetadata? Capture = null,
    [property: JsonPropertyName("ocr_text")] string? OcrText = null,
    [property: JsonPropertyName("ocr_status")] string? OcrStatus = null,
    [property: JsonPropertyName("image_delivery")] string ImageDelivery = "path_only",
    [property: JsonPropertyName("image")] McpInlineImagePayload? Image = null);

public sealed record McpRequestUserCaptureRequest(
    [property: JsonPropertyName("request_id")] string RequestId,
    [property: JsonPropertyName("client_name")] string ClientName,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("timeout_seconds")] int TimeoutSeconds,
    [property: JsonPropertyName("include_image")] bool IncludeImage,
    [property: JsonPropertyName("max_edge")] int MaxEdge,
    [property: JsonPropertyName("include_ocr")] bool IncludeOcr);

public sealed record McpRequestUserCaptureResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("retry_after_seconds")] int? RetryAfterSeconds = null,
    [property: JsonPropertyName("capture")] McpStagedCaptureMetadata? Capture = null,
    [property: JsonPropertyName("ocr_text")] string? OcrText = null,
    [property: JsonPropertyName("ocr_status")] string? OcrStatus = null,
    [property: JsonPropertyName("image_delivery")] string ImageDelivery = "none",
    [property: JsonPropertyName("image")] McpInlineImagePayload? Image = null);

public sealed record McpCancelCaptureRequest(
    [property: JsonPropertyName("request_id")] string RequestId,
    [property: JsonPropertyName("client_name")] string ClientName);

public sealed record McpCancelCaptureResponse(
    [property: JsonPropertyName("cancelled")] bool Cancelled);

public sealed record McpIpcErrorPayload(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

public sealed record McpIpcFrame(
    McpIpcMessageType Type,
    byte[] Payload);
