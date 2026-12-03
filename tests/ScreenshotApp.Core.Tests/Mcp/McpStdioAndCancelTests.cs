using System.Text.Json.Nodes;
using ScreenshotApp.Mcp;
using ScreenshotApp.Platform.Abstractions.Mcp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Mcp;

public sealed class McpStdioAndCancelTests
{
    [Theory]
    [InlineData(McpCaptureRequestStatuses.UserDeclined)]
    [InlineData(McpCaptureRequestStatuses.UserCancelled)]
    [InlineData(McpCaptureRequestStatuses.Timeout)]
    [InlineData(McpCaptureRequestStatuses.Disabled)]
    [InlineData(McpCaptureRequestStatuses.Busy)]
    [InlineData(McpCaptureRequestStatuses.RateLimited)]
    public async Task RequestUserCapture_BusinessTerminalStatesReturnIsErrorFalseWithNoAutoRetryGuidance(string status)
    {
        McpRequestUserCaptureRequest? capturedRequest = null;
        TimeSpan capturedTimeout = TimeSpan.Zero;
        CallbackIpcClient ipc = new((frame, _, readTimeout, _) =>
        {
            capturedTimeout = readTimeout;
            capturedRequest = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureRequest>(frame.Payload);
            return Task.FromResult(McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureResponse,
                new McpRequestUserCaptureResponse(status, "Status detail", RetryAfterSeconds: status == McpCaptureRequestStatuses.RateLimited ? 20 : null)));
        });

        McpJsonRpcDispatcher dispatcher = new(ipc);
        string longReason = new string('X', 150) + "\\nline2";
        string line = "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"tools/call\",\"params\":{\"name\":\"request_user_capture\",\"arguments\":{\"reason\":\"" + longReason + "\",\"timeout_seconds\":30}}}";

        string? raw = await dispatcher.HandleMessageLineAsync(line);
        Assert.NotNull(raw);
        Assert.NotNull(capturedRequest);
        Assert.Equal(30, capturedRequest!.TimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(35), capturedTimeout);
        Assert.True(capturedRequest.Reason!.Length <= 120);
        Assert.DoesNotContain('\n', capturedRequest.Reason);

        JsonObject result = JsonNode.Parse(raw!)!["result"]!.AsObject();
        Assert.False(result["isError"]!.GetValue<bool>());
        JsonObject textJson = JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!.AsObject();
        Assert.Equal(status, textJson["status"]!.GetValue<string>());
        Assert.Contains("未经用户再次同意请勿自动重试", textJson["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NotificationsCancelled_CancelsInFlightCaptureAndSendsCancelCaptureFrame()
    {
        TaskCompletionSource<string> requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string> cancelFrameReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> requestWasCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        CallbackIpcClient ipc = new(async (frame, _, _, ct) =>
        {
            if (frame.Type == McpIpcMessageType.RequestUserCaptureRequest)
            {
                McpRequestUserCaptureRequest req = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureRequest>(frame.Payload);
                requestStarted.TrySetResult(req.RequestId);
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                catch (OperationCanceledException)
                {
                    requestWasCancelled.TrySetResult(true);
                    throw;
                }
            }

            if (frame.Type == McpIpcMessageType.CancelCaptureRequest)
            {
                McpCancelCaptureRequest cancelReq = McpIpcProtocol.DeserializeJson<McpCancelCaptureRequest>(frame.Payload);
                cancelFrameReceived.TrySetResult(cancelReq.RequestId);
                return McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.CancelCaptureResponse,
                    new McpCancelCaptureResponse(Cancelled: true));
            }

            throw new InvalidOperationException($"Unexpected frame: {frame.Type}");
        });

        McpJsonRpcDispatcher dispatcher = new(ipc);
        Task<string?> inFlightTask = dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":77,"method":"tools/call","params":{"name":"request_user_capture","arguments":{"timeout_seconds":60}}}""");

        string captureRequestId = await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        string? notifResp = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":77}}""");
        Assert.Null(notifResp);

        Assert.True(await requestWasCancelled.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        string cancelledCaptureId = await cancelFrameReceived.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(captureRequestId, cancelledCaptureId);
        Assert.Null(await inFlightTask.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task McpStdioHost_EmitsSingleLineLfJsonAndExitsCleanlyOnStdinEof()
    {
        McpJsonRpcDispatcher dispatcher = new(new CallbackIpcClient((_, _, _, _) =>
            throw new InvalidOperationException("Should not call IPC for initialize/ping.")));

        string inputScript =
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","clientInfo":{"name":"Cursor"}}}""" + "\n" +
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""" + "\n" +
            """{"jsonrpc":"2.0","id":2,"method":"ping"}""" + "\n";

        using StringReader stdin = new(inputScript);
        using StringWriter stdout = new();
        using StringWriter stderr = new();
        using McpStdioHost host = new(dispatcher, stdin, stdout, stderr);

        await host.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        string outputText = stdout.ToString();
        Assert.DoesNotContain('\r', outputText);
        string[] lines = outputText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains(lines, l => JsonNode.Parse(l)!["id"]!.GetValue<int>() == 1);
        Assert.Contains(lines, l => JsonNode.Parse(l)!["id"]!.GetValue<int>() == 2);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Equal(0, host.ActiveTaskCount);
    }

    [Fact]
    public async Task RequestUserCapture_OmittedTimeoutSendsZeroAndAddsOcrReadBufferWhenIncludeOcrEnabled()
    {
        McpRequestUserCaptureRequest? lastRequest = null;
        TimeSpan lastReadTimeout = TimeSpan.Zero;
        CallbackIpcClient ipc = new((frame, _, readTimeout, _) =>
        {
            lastRequest = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureRequest>(frame.Payload);
            lastReadTimeout = readTimeout;
            return Task.FromResult(McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureResponse,
                new McpRequestUserCaptureResponse(McpCaptureRequestStatuses.UserDeclined, "Declined")));
        });

        McpJsonRpcDispatcher dispatcher = new(ipc);

        _ = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":20,"method":"tools/call","params":{"name":"request_user_capture","arguments":{}}}""");
        Assert.NotNull(lastRequest);
        Assert.Equal(0, lastRequest!.TimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(125), lastReadTimeout);

        _ = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":21,"method":"tools/call","params":{"name":"request_user_capture","arguments":{"include_ocr":true}}}""");
        Assert.Equal(0, lastRequest!.TimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(140), lastReadTimeout);

        _ = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":22,"method":"tools/call","params":{"name":"request_user_capture","arguments":{"timeout_seconds":30,"include_ocr":true}}}""");
        Assert.Equal(30, lastRequest!.TimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(50), lastReadTimeout);
    }

    [Fact]
    public async Task McpStdioHost_BackToBackInitializeThenToolCalls_PreservesClientNameAndLeavesZeroActiveTasks()
    {
        List<string> observedClientNames = [];
        object sync = new();
        CallbackIpcClient ipc = new((frame, _, _, _) =>
        {
            McpListStagedCapturesRequest req = McpIpcProtocol.DeserializeJson<McpListStagedCapturesRequest>(frame.Payload);
            lock (sync)
            {
                observedClientNames.Add(req.ClientName);
            }

            return Task.FromResult(McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.ListStagedCapturesResponse,
                new McpListStagedCapturesResponse([])));
        });

        McpJsonRpcDispatcher dispatcher = new(ipc);
        System.Text.StringBuilder script = new();
        script.AppendLine("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","clientInfo":{"name":"OrderedHost"}}}""");
        script.AppendLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        for (int i = 2; i <= 21; i++)
        {
            script.AppendLine("{\"jsonrpc\":\"2.0\",\"id\":" + i + ",\"method\":\"tools/call\",\"params\":{\"name\":\"list_staged_captures\",\"arguments\":{}}}");
        }

        using StringReader stdin = new(script.ToString());
        using StringWriter stdout = new();
        using StringWriter stderr = new();
        using McpStdioHost host = new(dispatcher, stdin, stdout, stderr);

        await host.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(20, observedClientNames.Count);
        Assert.All(observedClientNames, name => Assert.Equal("OrderedHost", name));
        Assert.Equal(0, host.ActiveTaskCount);
    }

    [Fact]
    public async Task Dispatcher_CorruptIpcResponsePayload_ReturnsJsonRpcInternalErrorInsteadOfDroppingResponse()
    {
        List<string> diagnostics = [];
        CallbackIpcClient ipc = new((_, _, _, _) => Task.FromResult(
            new McpIpcFrame(McpIpcMessageType.ListStagedCapturesResponse, System.Text.Encoding.UTF8.GetBytes("{corrupt"))));

        McpJsonRpcDispatcher dispatcher = new(ipc, message => diagnostics.Add(message));
        string? raw = await dispatcher.HandleMessageLineAsync(
            """{"jsonrpc":"2.0","id":99,"method":"tools/call","params":{"name":"list_staged_captures","arguments":{}}}""");

        Assert.NotNull(raw);
        JsonObject response = JsonNode.Parse(raw!)!.AsObject();
        Assert.Equal(99, response["id"]!.GetValue<int>());
        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.NotEmpty(diagnostics);
    }

    private sealed class CallbackIpcClient(
        Func<McpIpcFrame, int, TimeSpan, CancellationToken, Task<McpIpcFrame>> callback) : IMcpIpcClient
    {
        public Task<McpIpcFrame> SendAsync(
            McpIpcFrame request,
            int connectTimeoutMs,
            TimeSpan readTimeout,
            CancellationToken cancellationToken = default)
        {
            return callback(request, connectTimeoutMs, readTimeout, cancellationToken);
        }
    }
}
