using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotApp.Core.Mcp;

/// <summary>
/// 支持一键生成 MCP 客户端配置片段的主流宿主预设。
/// </summary>
public enum McpClientHostPreset
{
    ClaudeDesktop,
    Cursor,
    Antigravity
}

/// <summary>
/// 纯 Core MCP 客户端 JSON 配置片段生成器（零 WPF / Win32 依赖，强制使用 System.Text.Json 安全序列化）。
/// </summary>
public static class McpClientConfigSnippetGenerator
{
    public const string DefaultServerKey = "snaploom";

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// 生成面向指定 MCP 宿主的合法缩进 JSON 配置片段。
    /// - Claude Desktop / Cursor：输出标准 mcpServers.snaploom（command + args: []）；
    /// - Antigravity：严格按实证兼容规则输出 mcpServers.snaploom（仅含 command + args: []，严禁写入冗余 "type": "stdio"）。
    /// </summary>
    public static string GenerateJson(McpClientHostPreset hostPreset, string mcpExecutablePath)
    {
        if (!Enum.IsDefined(hostPreset))
        {
            throw new ArgumentOutOfRangeException(nameof(hostPreset), hostPreset, "Unsupported MCP client host preset.");
        }

        if (string.IsNullOrWhiteSpace(mcpExecutablePath))
        {
            throw new ArgumentException("MCP executable path must not be empty.", nameof(mcpExecutablePath));
        }

        string normalizedPath = mcpExecutablePath.Trim();

        // 三类主流桌面宿主均实证采用统一的 mcpServers.snaploom 结构，
        // 且 Antigravity 明确不得冗余写入 "type": "stdio"。
        JsonObject serverEntry = hostPreset switch
        {
            McpClientHostPreset.ClaudeDesktop => CreateStdioServerEntry(normalizedPath),
            McpClientHostPreset.Cursor => CreateStdioServerEntry(normalizedPath),
            McpClientHostPreset.Antigravity => CreateStdioServerEntry(normalizedPath),
            _ => throw new ArgumentOutOfRangeException(nameof(hostPreset), hostPreset, "Unsupported MCP client host preset.")
        };

        JsonObject root = new()
        {
            ["mcpServers"] = new JsonObject
            {
                [DefaultServerKey] = serverEntry
            }
        };

        return root.ToJsonString(IndentedJsonOptions);
    }

    public static string GetHostDisplayName(McpClientHostPreset hostPreset)
    {
        return hostPreset switch
        {
            McpClientHostPreset.ClaudeDesktop => "Claude Desktop",
            McpClientHostPreset.Cursor => "Cursor",
            McpClientHostPreset.Antigravity => "Antigravity",
            _ => "MCP Client"
        };
    }

    public static string GetConfigLocationHint(McpClientHostPreset hostPreset)
    {
        return hostPreset switch
        {
            McpClientHostPreset.ClaudeDesktop => @"粘贴到 %APPDATA%\Claude\claude_desktop_config.json 的 mcpServers 中（合并而非覆盖其他服务）。",
            McpClientHostPreset.Cursor => @"粘贴到 %USERPROFILE%\.cursor\mcp.json 或项目级 .cursor\mcp.json 的 mcpServers 中。",
            McpClientHostPreset.Antigravity => @"粘贴到 Antigravity 的 MCP 配置文件（mcp_config.json）的 mcpServers 中（不含冗余 type 字段）。",
            _ => string.Empty
        };
    }

    private static JsonObject CreateStdioServerEntry(string executablePath)
    {
        return new JsonObject
        {
            ["command"] = executablePath,
            ["args"] = new JsonArray()
        };
    }
}
