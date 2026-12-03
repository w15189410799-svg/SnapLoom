using System.Text.Json.Nodes;

namespace ScreenshotApp.Mcp;

/// <summary>
/// MCP 协议版本协商与 3 个高价值原子 Tool 的精确 JSON Schema 声明。
/// </summary>
internal static class McpToolSchemas
{
    public const string ServerName = "SnapLoom";
    public const string LatestProtocolVersion = "2025-11-25";

    public const string ToolListStagedCaptures = "list_staged_captures";
    public const string ToolGetCaptureContext = "get_capture_context";
    public const string ToolRequestUserCapture = "request_user_capture";

    public static readonly IReadOnlyList<string> SupportedProtocolVersions =
    [
        "2024-11-05",
        "2025-03-26",
        "2025-06-18",
        "2025-11-25"
    ];

    public static string NegotiateProtocolVersion(string? requestedVersion)
    {
        if (!string.IsNullOrWhiteSpace(requestedVersion))
        {
            string trimmed = requestedVersion.Trim();
            for (int i = 0; i < SupportedProtocolVersions.Count; i++)
            {
                if (string.Equals(SupportedProtocolVersions[i], trimmed, StringComparison.Ordinal))
                {
                    return SupportedProtocolVersions[i];
                }
            }
        }

        return LatestProtocolVersion;
    }

    public static JsonArray BuildToolsArray()
    {
        return new JsonArray
        {
            BuildListStagedCapturesTool(),
            BuildGetCaptureContextTool(),
            BuildRequestUserCaptureTool()
        };
    }

    private static JsonObject BuildListStagedCapturesTool()
    {
        return new JsonObject
        {
            ["name"] = ToolListStagedCaptures,
            ["description"] = "List metadata of screenshots currently staged in SnapLoom's capture queue (never inlines image bytes; never exposes unstaged captures or the system clipboard).",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject(),
                ["additionalProperties"] = false
            }
        };
    }

    private static JsonObject BuildGetCaptureContextTool()
    {
        return new JsonObject
        {
            ["name"] = ToolGetCaptureContext,
            ["description"] = "Retrieve metadata, optional offline OCR text, and optional single downsampled image for a staged SnapLoom capture by GUID, 8-character prefix, or 'latest'.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["id"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["default"] = "latest",
                        ["description"] = "Staged capture GUID, 8-character ID prefix, or 'latest' (default: 'latest')."
                    },
                    ["include_image"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "When true, includes a single downsampled image content block (<= 512 KB)."
                    },
                    ["max_edge"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 256,
                        ["maximum"] = 1568,
                        ["default"] = 1568,
                        ["description"] = "Maximum image edge length in pixels when include_image is true (256..1568, default 1568)."
                    },
                    ["include_ocr"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "When true, runs local offline OCR on the selected capture."
                    }
                },
                ["additionalProperties"] = false
            }
        };
    }

    private static JsonObject BuildRequestUserCaptureTool()
    {
        return new JsonObject
        {
            ["name"] = ToolRequestUserCapture,
            ["description"] = "Ask the user to interactively capture a screen region via a non-intrusive confirmation capsule. Never captures silently; requires explicit user confirmation.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["reason"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["maxLength"] = 120,
                        ["description"] = "Optional short explanation shown to the user on the confirmation prompt (max 120 characters)."
                    },
                    ["timeout_seconds"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 15,
                        ["maximum"] = 120,
                        ["default"] = 60,
                        ["description"] = "How long to wait for the user to confirm and complete the capture (15..120 seconds, default 60)."
                    },
                    ["include_image"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "When true, includes a single downsampled image content block if capture succeeds."
                    },
                    ["max_edge"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 256,
                        ["maximum"] = 1568,
                        ["default"] = 1568,
                        ["description"] = "Maximum image edge length in pixels when include_image is true (256..1568, default 1568)."
                    },
                    ["include_ocr"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "When true, runs local offline OCR on the captured screenshot."
                    }
                },
                ["additionalProperties"] = false
            }
        };
    }
}
