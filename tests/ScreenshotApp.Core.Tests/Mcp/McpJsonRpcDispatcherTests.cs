using System.Globalization;
using System.Text.Json.Nodes;
using ScreenshotApp.Mcp;
using ScreenshotApp.Platform.Abstractions.Mcp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Mcp;

public sealed class McpJsonRpcDispatcherTests
{
    [Theory]
    [InlineData("2024-11-05", "2024-11-05")]
    [InlineData("2025-03-26", "2025-03-26")]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2099-01-01", "2025-11-25")]
    public async Task Initialize_NegotiatesProtocolVersionAndRecordsClientName(string requested, string expected)
    {
        StubIpcClient ipc = new();
        McpJsonRpcDispatcher dispatcher = new(ipc);

        string request = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + requested + "\",\"clientInfo\":{\"name\":\"Claude Desktop\",\"version\":\"1.0\"}}}";
        string? rawResponse = await dispatcher.HandleMessageLineAsync(request);

        Assert.NotNull(rawResponse);
        JsonObject response = JsonNode.Parse(rawResponse!)!.AsObject();
        JsonObject result = response["result"]!.AsObject();
        Assert.Equal(expected, result["protocolVersion"]!.GetValue<string>());
        Assert.Equal("SnapLoom", result["serverInfo"]!["name"]!.GetValue<string>());
        Assert.NotNull(result["capabilities"]!["tools"]);
        Assert.Equal("Claude Desktop", dispatcher.ClientName);
    }

    [Fact]
    public async Task NotificationsInitialized_IsSilent_PingAndUnknownMethodAndParseErrorFollowJsonRpc2()
    {
        McpJsonRpcDispatcher dispatcher = new(new StubIpcClient());

        string? initNotif = await dispatcher.HandleMessageLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.Null(initNotif);

        string? pingResp = await dispatcher.HandleMessageLineAsync("""{"jsonrpc":"2.0","id":"p1","method":"ping"}""");
        Assert.NotNull(pingResp);
        JsonObject pingJson = JsonNode.Parse(pingResp!)!.AsObject();
        Assert.Equal("p1", pingJson["id"]!.GetValue<string>());
        Assert.Empty(pingJson["result"]!.AsObject());

        string? unknownResp = await dispatcher.HandleMessageLineAsync("""{"jsonrpc":"2.0","id":9,"method":"resources/list"}""");
        JsonObject unknownJson = JsonNode.Parse(unknownResp!)!.AsObject();
        Assert.Equal(-32601, unknownJson["error"]!["code"]!.GetValue<int>());

        string? parseErrResp = await dispatcher.HandleMessageLineAsync("{bad-json");
        JsonObject parseErrJson = JsonNode.Parse(parseErrResp!)!.AsObject();
        Assert.Equal(-32700, parseErrJson["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task ToolsList_ExposesExactlyThreeAtomicToolsWithExpectedSchemas()
    {
        McpJsonRpcDispatcher dispatcher = new(new StubIpcClient());
        string? raw = await dispatcher.HandleMessageLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        JsonArray tools = JsonNode.Parse(raw!)!["result"]!["tools"]!.AsArray();
        Assert.Equal(3, tools.Count);

        string[] names = tools.Select(t => t!["name"]!.GetValue<string>()).ToArray();
        Assert.Equal(
            [
                McpToolSchemas.ToolListStagedCaptures,
                McpToolSchemas.ToolGetCaptureContext,
                McpToolSchemas.ToolRequestUserCapture
            ],
            names);

        JsonObject getCtxProps = tools[1]!["inputSchema"]!["properties"]!.AsObject();
        Assert.Equal(1568, getCtxProps["max_edge"]!["maximum"]!.GetValue<int>());
        Assert.Equal(256, getCtxProps["max_edge"]!["minimum"]!.GetValue<int>());

        JsonObject reqProps = tools[2]!["inputSchema"]!["properties"]!.AsObject();
        Assert.Equal(15, reqProps["timeout_seconds"]!["minimum"]!.GetValue<int>());
        Assert.Equal(120, reqProps["timeout_seconds"]!["maximum"]!.GetValue<int>());
        Assert.Equal(120, reqProps["reason"]!["maxLength"]!.GetValue<int>());
    }

    [Fact]
    public async Task ToolsCall_ListAndGetContext_ApplyTimeoutsAndClaimCheckDualTrack()
    {
        StubIpcClient ipc = new();
        McpStagedCaptureMetadata meta = new(
            Id: "11111111-2222-3333-4444-555555555555",
            FilePath: @"C:\temp\cap.png",
            Width: 800,
            Height: 600,
            CapturedAt: DateTimeOffset.Parse("2026-04-01T12:00:00Z", CultureInfo.InvariantCulture),
            SourceWindow: "Visual Studio Code",
            Redacted: true,
            RedactionCount: 2);

        ipc.Handler = (frame, _, _) =>
        {
            return frame.Type switch
            {
                McpIpcMessageType.ListStagedCapturesRequest => Task.FromResult(
                    McpIpcProtocol.CreateJsonFrame(
                        McpIpcMessageType.ListStagedCapturesResponse,
                        new McpListStagedCapturesResponse([meta]))),
                McpIpcMessageType.GetCaptureContextRequest => Task.FromResult(
                    McpIpcProtocol.CreateJsonFrame(
                        McpIpcMessageType.GetCaptureContextResponse,
                        new McpGetCaptureContextResponse(
                            Found: true,
                            Capture: meta,
                            OcrText: "hello world",
                            OcrStatus: "ok",
                            ImageDelivery: "inline_base64",
                            Image: new McpInlineImagePayload("image/png", "iVBORw==", 800, 600, 4)))),
                _ => throw new InvalidOperationException("Unexpected frame")
            };
        };

        McpJsonRpcDispatcher dispatcher = new(ipc);
        string? listRaw = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_staged_captures","arguments":{}}}""");
        JsonObject listResult = JsonNode.Parse(listRaw!)!["result"]!.AsObject();
        Assert.False(listResult["isError"]!.GetValue<bool>());
        Assert.Single(listResult["content"]!.AsArray());
        Assert.Equal(TimeSpan.FromSeconds(5), ipc.LastReadTimeout);

        string? ctxRaw = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"get_capture_context","arguments":{"id":"latest","include_image":true,"include_ocr":true,"max_edge":1200}}}""");
        JsonObject ctxResult = JsonNode.Parse(ctxRaw!)!["result"]!.AsObject();
        Assert.False(ctxResult["isError"]!.GetValue<bool>());
        Assert.Equal(TimeSpan.FromSeconds(20), ipc.LastReadTimeout);

        JsonArray content = ctxResult["content"]!.AsArray();
        Assert.Equal(2, content.Count);
        Assert.Equal("text", content[0]!["type"]!.GetValue<string>());
        Assert.Equal("image", content[1]!["type"]!.GetValue<string>());
        Assert.Equal("image/png", content[1]!["mimeType"]!.GetValue<string>());
        Assert.Equal("iVBORw==", content[1]!["data"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(McpIpcErrorCodes.NotRunningOrDisabled)]
    [InlineData(McpIpcErrorCodes.ElevatedMismatch)]
    public async Task ToolsCall_MapsTransportErrorsToStructuredToolErrorWithoutCrashing(string errorCode)
    {
        StubIpcClient ipc = new()
        {
            Handler = (_, _, _) => throw new McpIpcTransportException(errorCode, "Simulated transport error")
        };
        McpJsonRpcDispatcher dispatcher = new(ipc);

        string? raw = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"list_staged_captures","arguments":{}}}""");

        JsonObject result = JsonNode.Parse(raw!)!["result"]!.AsObject();
        Assert.True(result["isError"]!.GetValue<bool>());
        JsonObject textPayload = JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!.AsObject();
        Assert.Equal(errorCode, textPayload["error_code"]!.GetValue<string>());
    }

    private sealed class StubIpcClient : IMcpIpcClient
    {
        public Func<McpIpcFrame, int, TimeSpan, Task<McpIpcFrame>>? Handler { get; set; }

        public TimeSpan LastReadTimeout { get; private set; }

        public Task<McpIpcFrame> SendAsync(
            McpIpcFrame request,
            int connectTimeoutMs,
            TimeSpan readTimeout,
            CancellationToken cancellationToken = default)
        {
            LastReadTimeout = readTimeout;
            return Handler is not null
                ? Handler(request, connectTimeoutMs, readTimeout)
                : throw new InvalidOperationException("No handler configured.");
        }
    }
}
