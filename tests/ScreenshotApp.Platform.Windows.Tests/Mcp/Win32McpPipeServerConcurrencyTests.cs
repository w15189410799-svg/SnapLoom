using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Mcp;
using ScreenshotApp.Platform.Abstractions.Mcp;
using ScreenshotApp.Platform.Windows.Mcp;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Mcp;

public sealed class Win32McpPipeServerConcurrencyTests
{
    [Fact]
    public async Task ConcurrentRequestsDuringPendingCapture_ListBusyAndCancelAllSucceedOverRealPipe()
    {
        string pipeName = $"SnapLoom.Mcp.Test.Concurrent.{Guid.NewGuid():N}";
        McpCaptureGuard guard = new();
        TaskCompletionSource<bool> firstCaptureEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource firstCaptureCancelSignal = new();

        using Win32McpPipeServer server = new(pipeName);
        server.StartListening(async (frame, ct) =>
        {
            if (frame.Type == McpIpcMessageType.ListStagedCapturesRequest)
            {
                return McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.ListStagedCapturesResponse,
                    new McpListStagedCapturesResponse([]));
            }

            if (frame.Type == McpIpcMessageType.CancelCaptureRequest)
            {
                await firstCaptureCancelSignal.CancelAsync();
                return McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.CancelCaptureResponse,
                    new McpCancelCaptureResponse(Cancelled: true));
            }

            if (frame.Type == McpIpcMessageType.RequestUserCaptureRequest)
            {
                McpRequestUserCaptureRequest req = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureRequest>(frame.Payload);
                McpCaptureAcquireResult acquire = guard.TryBeginRequest(req.RequestId);
                if (acquire.Status == McpCaptureAcquireStatus.Busy)
                {
                    return McpIpcProtocol.CreateJsonFrame(
                        McpIpcMessageType.RequestUserCaptureResponse,
                        new McpRequestUserCaptureResponse(McpCaptureRequestStatuses.Busy, "Another capture is active."));
                }

                try
                {
                    firstCaptureEntered.TrySetResult(true);
                    using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, firstCaptureCancelSignal.Token);
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, linked.Token);
                    }
                    catch (OperationCanceledException) when (firstCaptureCancelSignal.IsCancellationRequested)
                    {
                        return McpIpcProtocol.CreateJsonFrame(
                            McpIpcMessageType.RequestUserCaptureResponse,
                            new McpRequestUserCaptureResponse(McpCaptureRequestStatuses.UserCancelled, "Cancelled via CancelCaptureRequest."));
                    }

                    return McpIpcProtocol.CreateJsonFrame(
                        McpIpcMessageType.RequestUserCaptureResponse,
                        new McpRequestUserCaptureResponse(McpCaptureRequestStatuses.Timeout, "Timed out."));
                }
                finally
                {
                    guard.CompleteRequest(req.RequestId, McpCaptureCompletionKind.UserCancelled);
                }
            }

            return frame;
        });

        NamedPipeMcpIpcClient client = new(pipeName);

        // 1. 发起挂起等待的 RequestUserCaptureRequest（占用 1 个池槽位）。
        Task<McpIpcFrame> firstCaptureTask = client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-first", "Cursor", "Wait", 60, false, 1568, false)),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(10));

        Assert.True(await firstCaptureEntered.Task.WaitAsync(TimeSpan.FromSeconds(3)));

        // 2. 并发 ListStagedCapturesRequest 立即成功，不被挂起截屏阻塞或误报未运行。
        McpIpcFrame listResp = await client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Cursor")),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(3));
        Assert.Equal(McpIpcMessageType.ListStagedCapturesResponse, listResp.Type);

        // 3. 并发第 2 条 RequestUserCaptureRequest 可达服务端并准确返回 busy。
        McpIpcFrame secondCaptureFrame = await client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-second", "Cursor", "Concurrent", 60, false, 1568, false)),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(3));
        McpRequestUserCaptureResponse secondResp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(secondCaptureFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.Busy, secondResp.Status);

        // 4. 并发 CancelCaptureRequest 立即送达并干净结束第 1 条请求。
        McpIpcFrame cancelFrame = await client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.CancelCaptureRequest, new McpCancelCaptureRequest("req-first", "Cursor")),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(3));
        Assert.True(McpIpcProtocol.DeserializeJson<McpCancelCaptureResponse>(cancelFrame.Payload).Cancelled);

        McpIpcFrame firstRespFrame = await firstCaptureTask.WaitAsync(TimeSpan.FromSeconds(3));
        McpRequestUserCaptureResponse firstResp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(firstRespFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.UserCancelled, firstResp.Status);
    }

    [Fact]
    public async Task StalledClientSendingNoFrame_TimesOutAndReleasesSlotWithoutReportingError()
    {
        string pipeName = $"SnapLoom.Mcp.Test.Stall.{Guid.NewGuid():N}";
        ConcurrentBag<Exception> reportedErrors = [];

        using Win32McpPipeServer server = new(
            pipeName,
            errorHandler: ex => reportedErrors.Add(ex),
            requestReadTimeout: TimeSpan.FromMilliseconds(180));
        server.StartListening((frame, _) => Task.FromResult(
            McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesResponse, new McpListStagedCapturesResponse([]))));

        // 占满全部 4 个槽位且不发任何字节，验证服务端在读超时后全部回收槽位。
        NamedPipeClientStream[] stalledClients = new NamedPipeClientStream[Win32McpPipeServer.MaxServerInstances];
        try
        {
            for (int i = 0; i < stalledClients.Length; i++)
            {
                stalledClients[i] = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await stalledClients[i].ConnectAsync(1000);
            }

            // 全部占槽客户端持续保持打开，在有界总预算内通过短超时退避重试验证服务端自动回收槽位。
            NamedPipeMcpIpcClient healthyClient = new(pipeName);
            McpIpcFrame resp = await SendListStagedCapturesWithBoundedRetryAsync(
                healthyClient,
                totalBudget: TimeSpan.FromSeconds(5));
            Assert.Equal(McpIpcMessageType.ListStagedCapturesResponse, resp.Type);
            Assert.Empty(reportedErrors);
        }
        finally
        {
            for (int i = 0; i < stalledClients.Length; i++)
            {
                stalledClients[i]?.Dispose();
            }
        }
    }

    [Fact]
    public async Task ClientDisconnectCancellingHandler_DoesNotInvokeErrorHandler()
    {
        string pipeName = $"SnapLoom.Mcp.Test.SilentCancel.{Guid.NewGuid():N}";
        List<Exception> reportedErrors = [];
        TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using Win32McpPipeServer server = new(pipeName, errorHandler: ex => reportedErrors.Add(ex));
        server.StartListening(async (frame, ct) =>
        {
            entered.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult(true);
                throw;
            }

            return frame;
        });

        NamedPipeMcpIpcClient client = new(pipeName);
        using CancellationTokenSource clientCts = new();
        Task<McpIpcFrame> inFlight = client.SendAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-silent", "Cursor", "Wait", 60, false, 1568, false)),
            connectTimeoutMs: 1000,
            readTimeout: TimeSpan.FromSeconds(10),
            cancellationToken: clientCts.Token);

        Assert.True(await entered.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        await clientCts.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inFlight.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3)));

        await Task.Delay(80);
        Assert.Empty(reportedErrors);
    }

    [Fact]
    public async Task NamedPipeMcpIpcClient_MalformedServerFrame_MapsInvalidDataToTransportInternalError()
    {
        string pipeName = $"SnapLoom.Mcp.Test.BadFrame.{Guid.NewGuid():N}";
        await using NamedPipeServerStream rawServer = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            4096,
            4096,
            Win32McpPipeServer.CreatePipeSecurity());

        Task serverTask = Task.Run(async () =>
        {
            await rawServer.WaitForConnectionAsync();
            _ = await McpIpcProtocol.TryReadFrameAsync(rawServer);
            byte[] badHeader = new byte[McpIpcProtocol.FrameHeaderLength];
            badHeader[0] = 0xDE;
            badHeader[1] = 0xAD;
            await rawServer.WriteAsync(badHeader);
            await rawServer.FlushAsync();
        });

        NamedPipeMcpIpcClient client = new(pipeName);
        McpIpcTransportException ex = await Assert.ThrowsAsync<McpIpcTransportException>(() =>
            client.SendAsync(
                McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Cursor")),
                connectTimeoutMs: 1000,
                readTimeout: TimeSpan.FromSeconds(3)));

        Assert.Equal(McpIpcErrorCodes.InternalError, ex.ErrorCode);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task SlowReadingClientAfterFastServerResponse_ReceivesCompleteSmallAndLargeFramesWithoutPrematureDisconnect()
    {
        string pipeName = $"SnapLoom.Mcp.Test.SlowReader.{Guid.NewGuid():N}";
        List<Exception> reportedErrors = [];
        byte[] largePayload = new byte[96 * 1024];
        for (int i = 0; i < largePayload.Length; i++)
        {
            largePayload[i] = (byte)(i % 251);
        }

        using Win32McpPipeServer server = new(pipeName, errorHandler: ex => reportedErrors.Add(ex));
        server.StartListening((frame, _) =>
        {
            if (frame.Type == McpIpcMessageType.GetCaptureContextRequest)
            {
                return Task.FromResult(new McpIpcFrame(McpIpcMessageType.GetCaptureContextResponse, largePayload));
            }

            return Task.FromResult(McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.ListStagedCapturesResponse,
                new McpListStagedCapturesResponse([])));
        });

        // 1. 模拟跨进程调度延迟：服务端极快写完小帧响应，客户端延迟 80ms 才开始读，必须完整读到且不报 EOF。
        for (int i = 0; i < 5; i++)
        {
            await using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(1000);
            await McpIpcProtocol.WriteFrameAsync(
                client,
                McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Antigravity")));

            await Task.Delay(80);
            McpIpcFrame? response = await McpIpcProtocol.TryReadFrameAsync(client);
            Assert.NotNull(response);
            Assert.Equal(McpIpcMessageType.ListStagedCapturesResponse, response!.Type);
        }

        // 2. 超过 64KB 合并阈值的大帧在慢读场景下也必须 100% 完整送达。
        await using (NamedPipeClientStream largeClient = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await largeClient.ConnectAsync(1000);
            await McpIpcProtocol.WriteFrameAsync(
                largeClient,
                McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.GetCaptureContextRequest,
                    new McpGetCaptureContextRequest("Antigravity", "latest", true, 1568, false)));

            await Task.Delay(80);
            McpIpcFrame? largeResponse = await McpIpcProtocol.TryReadFrameAsync(largeClient);
            Assert.NotNull(largeResponse);
            Assert.Equal(McpIpcMessageType.GetCaptureContextResponse, largeResponse!.Type);
            Assert.Equal(largePayload, largeResponse.Payload);
        }

        Assert.Empty(reportedErrors);
    }

    [Fact]
    public async Task ClientHoldingPipeOpenAfterReadingResponse_ReleasesSlotAfterBoundedDrainTimeout()
    {
        string pipeName = $"SnapLoom.Mcp.Test.DrainTimeout.{Guid.NewGuid():N}";
        ConcurrentBag<Exception> reportedErrors = [];

        using Win32McpPipeServer server = new(
            pipeName,
            errorHandler: ex => reportedErrors.Add(ex),
            responseDrainTimeout: TimeSpan.FromMilliseconds(150));
        server.StartListening((_, _) => Task.FromResult(
            McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesResponse, new McpListStagedCapturesResponse([]))));

        NamedPipeClientStream[] lingeringClients = new NamedPipeClientStream[Win32McpPipeServer.MaxServerInstances];
        try
        {
            for (int i = 0; i < lingeringClients.Length; i++)
            {
                lingeringClients[i] = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await lingeringClients[i].ConnectAsync(1000);
                await McpIpcProtocol.WriteFrameAsync(
                    lingeringClients[i],
                    McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Cursor")));
                McpIpcFrame? resp = await McpIpcProtocol.TryReadFrameAsync(lingeringClients[i]);
                Assert.NotNull(resp);
            }

            // 全部客户端故意不关闭连接，在有界总预算内通过短超时退避重试验证服务端在 drain 超时后自动回收槽位。
            NamedPipeMcpIpcClient healthyClient = new(pipeName);
            McpIpcFrame healthyResp = await SendListStagedCapturesWithBoundedRetryAsync(
                healthyClient,
                totalBudget: TimeSpan.FromSeconds(5));
            Assert.Equal(McpIpcMessageType.ListStagedCapturesResponse, healthyResp.Type);
            Assert.Empty(reportedErrors);
        }
        finally
        {
            for (int i = 0; i < lingeringClients.Length; i++)
            {
                lingeringClients[i]?.Dispose();
            }
        }
    }

    private static async Task<McpIpcFrame> SendListStagedCapturesWithBoundedRetryAsync(
        NamedPipeMcpIpcClient client,
        TimeSpan totalBudget)
    {
        Stopwatch sw = Stopwatch.StartNew();
        McpIpcFrame request = McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.ListStagedCapturesRequest,
            new McpListStagedCapturesRequest("Cursor"));

        McpIpcTransportException? lastError = null;
        while (true)
        {
            try
            {
                return await client.SendAsync(
                    request,
                    connectTimeoutMs: 250,
                    readTimeout: TimeSpan.FromSeconds(3));
            }
            catch (McpIpcTransportException ex) when (ex.ErrorCode == McpIpcErrorCodes.NotRunningOrDisabled)
            {
                lastError = ex;
                TimeSpan remaining = totalBudget - sw.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new TimeoutException(
                        $"Timed out after {sw.ElapsedMilliseconds} ms waiting for reclaimed MCP pipe slot.",
                        lastError);
                }

                int backoffMs = Math.Min(50, Math.Max(10, (int)remaining.TotalMilliseconds));
                await Task.Delay(backoffMs);
            }
        }
    }
}
