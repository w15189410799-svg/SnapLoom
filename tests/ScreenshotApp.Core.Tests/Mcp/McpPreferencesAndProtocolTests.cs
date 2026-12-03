using System.Buffers.Binary;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Mcp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Mcp;

public sealed class McpPreferencesAndProtocolTests
{
    [Fact]
    public void McpPreferences_DefaultsAreDisabledAndNormalizedWithinBounds()
    {
        McpPreferences defaults = new();
        Assert.False(defaults.Enabled);
        Assert.False(defaults.AllowCaptureRequests);
        Assert.Equal(60, defaults.DefaultCaptureTimeoutSeconds);

        McpPreferences tooLow = new() { Enabled = true, AllowCaptureRequests = true, DefaultCaptureTimeoutSeconds = 2 };
        McpPreferences normalizedLow = tooLow.Normalize();
        Assert.Equal(McpPreferences.MinCaptureTimeoutSeconds, normalizedLow.DefaultCaptureTimeoutSeconds);
        Assert.True(normalizedLow.Enabled);
        Assert.True(normalizedLow.AllowCaptureRequests);

        McpPreferences tooHigh = new() { DefaultCaptureTimeoutSeconds = 999 };
        Assert.Equal(McpPreferences.MaxCaptureTimeoutSeconds, tooHigh.Normalize().DefaultCaptureTimeoutSeconds);
    }

    [Fact]
    public void LegacyAppConfigWithoutMcpSection_LoadsWithMcpDisabledDefaults()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoomMcpConfig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(configPath, """{"schemaVersion":1,"idleDestroyTimeoutSeconds":300}""");

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult result = store.Load();

            Assert.False(result.RecoveredFromCorruption);
            Assert.NotNull(result.Config.Mcp);
            Assert.False(result.Config.Mcp.Enabled);
            Assert.False(result.Config.Mcp.AllowCaptureRequests);
            Assert.Equal(60, result.Config.Mcp.DefaultCaptureTimeoutSeconds);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void McpPipeNaming_ProducesDeterministicDistinctNamesPerSid()
    {
        string pipeA1 = McpPipeNaming.ComputePipeNameForSid("S-1-5-21-1111111111-2222222222-3333333333-1001");
        string pipeA2 = McpPipeNaming.ComputePipeNameForSid(" s-1-5-21-1111111111-2222222222-3333333333-1001 ");
        string pipeB = McpPipeNaming.ComputePipeNameForSid("S-1-5-21-1111111111-2222222222-3333333333-1002");

        Assert.Equal(pipeA1, pipeA2);
        Assert.NotEqual(pipeA1, pipeB);
        Assert.StartsWith(McpPipeNaming.PipeNamePrefix, pipeA1, StringComparison.Ordinal);
        Assert.Equal(McpPipeNaming.PipeNamePrefix.Length + McpPipeNaming.HashHexLength, pipeA1.Length);
    }

    [Fact]
    public async Task McpIpcProtocol_RoundTripsFramesAndRejectsOversizedPayload()
    {
        await using MemoryStream stream = new();
        McpIpcFrame outgoing = McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.ListStagedCapturesRequest,
            new McpListStagedCapturesRequest("Claude Desktop"));

        await McpIpcProtocol.WriteFrameAsync(stream, outgoing);
        stream.Position = 0;

        McpIpcFrame? incoming = await McpIpcProtocol.TryReadFrameAsync(stream);
        Assert.NotNull(incoming);
        Assert.Equal(McpIpcMessageType.ListStagedCapturesRequest, incoming!.Type);

        McpListStagedCapturesRequest decoded = McpIpcProtocol.DeserializeJson<McpListStagedCapturesRequest>(incoming.Payload);
        Assert.Equal("Claude Desktop", decoded.ClientName);

        // 构造超 8 MB 载荷头，确认直接抛 InvalidDataException 阻断 OOM。
        byte[] maliciousHeader = new byte[McpIpcProtocol.FrameHeaderLength];
        BinaryPrimitives.WriteUInt32LittleEndian(maliciousHeader.AsSpan(0, 4), McpIpcProtocol.FrameMagic);
        maliciousHeader[4] = McpIpcProtocol.ProtocolVersion;
        maliciousHeader[5] = (byte)McpIpcMessageType.ListStagedCapturesRequest;
        BinaryPrimitives.WriteInt32LittleEndian(maliciousHeader.AsSpan(8, 4), McpIpcProtocol.MaxFramePayloadBytes + 1);

        await using MemoryStream maliciousStream = new(maliciousHeader);
        _ = await Assert.ThrowsAsync<InvalidDataException>(() => McpIpcProtocol.TryReadFrameAsync(maliciousStream));
    }
}
