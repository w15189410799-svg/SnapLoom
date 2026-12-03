using System.Text.Json;
using System.Text.Json.Nodes;
using ScreenshotApp.Core.Mcp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Mcp;

public sealed class McpClientConfigSnippetGeneratorTests
{
    [Theory]
    [InlineData(McpClientHostPreset.ClaudeDesktop, @"C:\Tools\SnapLoom\mcp\SnapLoom.Mcp.exe")]
    [InlineData(McpClientHostPreset.Cursor, @"D:\Program Files\SnapLoom\mcp\SnapLoom.Mcp.exe")]
    [InlineData(McpClientHostPreset.Antigravity, @"C:\Users\开发者\Apps\SnapLoom\mcp\SnapLoom.Mcp.exe")]
    public void GenerateJson_ProducesValidIndentedJsonAndRoundTripsWindowsBackslashes(
        McpClientHostPreset hostPreset,
        string executablePath)
    {
        string json = McpClientConfigSnippetGenerator.GenerateJson(hostPreset, executablePath);

        Assert.Contains("\n", json, StringComparison.Ordinal);
        Assert.Contains(@"\\", json, StringComparison.Ordinal);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Single(root);

        JsonObject servers = root["mcpServers"]!.AsObject();
        Assert.Single(servers);

        JsonObject snaploom = servers["snaploom"]!.AsObject();
        Assert.Equal(executablePath, snaploom["command"]!.GetValue<string>());

        JsonArray args = snaploom["args"]!.AsArray();
        Assert.Empty(args);
        Assert.Equal(2, snaploom.Count);
        Assert.False(snaploom.ContainsKey("type"));
    }

    [Fact]
    public void GenerateJson_Antigravity_StrictlyOmitsRedundantTypeStdioField()
    {
        const string path = @"C:\SnapLoom\mcp\SnapLoom.Mcp.exe";
        string json = McpClientConfigSnippetGenerator.GenerateJson(McpClientHostPreset.Antigravity, path);

        Assert.DoesNotContain("\"type\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stdio", json, StringComparison.OrdinalIgnoreCase);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement snaploom = doc.RootElement.GetProperty("mcpServers").GetProperty("snaploom");
        Assert.False(snaploom.TryGetProperty("type", out _));
        Assert.Equal(path, snaploom.GetProperty("command").GetString());
        Assert.Equal(JsonValueKind.Array, snaploom.GetProperty("args").ValueKind);
        Assert.Equal(0, snaploom.GetProperty("args").GetArrayLength());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void GenerateJson_EmptyOrWhitespacePath_ThrowsArgumentException(string invalidPath)
    {
        _ = Assert.Throws<ArgumentException>(() =>
            McpClientConfigSnippetGenerator.GenerateJson(McpClientHostPreset.ClaudeDesktop, invalidPath));
    }

    [Fact]
    public void GenerateJson_InvalidHostPreset_ThrowsArgumentOutOfRangeException()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
            McpClientConfigSnippetGenerator.GenerateJson((McpClientHostPreset)999, @"C:\mcp\SnapLoom.Mcp.exe"));
    }

    [Fact]
    public void McpCaptureGuard_ClearAudit_ResetsRingBufferAndAcceptsNewEntries()
    {
        McpCaptureGuard guard = new();
        guard.RecordAudit("Cursor", "list_staged_captures", "ok", "Listed 2");
        guard.RecordAudit("Antigravity", "get_capture_context", "ok", "id=abcd");
        Assert.Equal(2, guard.GetAuditSnapshot().Count);

        guard.ClearAudit();
        Assert.Empty(guard.GetAuditSnapshot());

        guard.RecordAudit("Claude Desktop", "list_staged_captures", "ok", "Listed 0");
        McpAuditEntry latest = Assert.Single(guard.GetAuditSnapshot());
        Assert.Equal("Claude Desktop", latest.ClientName);
    }
}
