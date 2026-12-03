using System.IO;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Mcp;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Mcp;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Mcp.McpBridgeCoordinatorTests;

namespace ScreenshotApp.App.Windows.Tests.Mcp;

public sealed class McpBridgeCaptureAndCapsuleTests
{
    [Fact]
    public async Task RequestUserCapture_WhenAllowCaptureRequestsDisabled_ReturnsDisabledWithoutPrompt()
    {
        using TempQueueContext ctx = new();
        bool promptInvoked = false;
        McpPreferences prefs = new() { Enabled = true, AllowCaptureRequests = false };

        using McpBridgeCoordinator coordinator = new(
            preferencesProvider: () => prefs,
            stagingQueue: ctx.Queue,
            imageStore: ctx.Store,
            serverFactory: () => new FakeMcpIpcServer(),
            isCaptureBusyProvider: () => false,
            promptPresenter: (_, _) =>
            {
                promptInvoked = true;
                return Task.FromResult(McpCapturePromptDecision.Accepted);
            },
            interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)),
            timeProvider: ctx.Clock);

        McpIpcFrame respFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-dis", "Cursor", "Need UI", 30, false, 1568, false)));

        McpRequestUserCaptureResponse resp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(respFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.Disabled, resp.Status);
        Assert.False(promptInvoked);
    }

    [Fact]
    public async Task RequestUserCapture_WhenCaptureSessionBusy_ReturnsBusyWithoutPrompt()
    {
        using TempQueueContext ctx = new();
        bool promptInvoked = false;
        McpPreferences prefs = new() { Enabled = true, AllowCaptureRequests = true };

        using McpBridgeCoordinator coordinator = new(
            preferencesProvider: () => prefs,
            stagingQueue: ctx.Queue,
            imageStore: ctx.Store,
            serverFactory: () => new FakeMcpIpcServer(),
            isCaptureBusyProvider: () => true,
            promptPresenter: (_, _) =>
            {
                promptInvoked = true;
                return Task.FromResult(McpCapturePromptDecision.Accepted);
            },
            interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)),
            timeProvider: ctx.Clock);

        McpIpcFrame respFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-busy", "Cursor", "Need UI", 30, false, 1568, false)));

        McpRequestUserCaptureResponse resp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(respFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.Busy, resp.Status);
        Assert.False(promptInvoked);
    }

    [Fact]
    public async Task RequestUserCapture_AcceptedAndCaptured_PersistsProtectsCacheAndReturnsMetadataAndImage()
    {
        using TempQueueContext ctx = new();
        McpPreferences prefs = new() { Enabled = true, AllowCaptureRequests = true };
        CapturedImage shot = CreateSolidImage(300, 200, 40, 160, 210);

        using McpBridgeCoordinator coordinator = new(
            preferencesProvider: () => prefs,
            stagingQueue: ctx.Queue,
            imageStore: ctx.Store,
            serverFactory: () => new FakeMcpIpcServer(),
            isCaptureBusyProvider: () => false,
            promptPresenter: (_, _) => Task.FromResult(McpCapturePromptDecision.Accepted),
            interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(
                McpInteractiveCaptureStatus.Captured,
                shot,
                SourceWindowTitle: "Chrome - Docs",
                RedactionCount: 2)),
            ocrService: new StubOcrService("Docs Title"),
            timeProvider: ctx.Clock);

        McpIpcFrame respFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-ok", "Claude", "Capture error dialog", 60, IncludeImage: true, MaxEdge: 1568, IncludeOcr: true)));

        McpRequestUserCaptureResponse resp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(respFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.Captured, resp.Status);
        Assert.NotNull(resp.Capture);
        Assert.Equal("Chrome - Docs", resp.Capture!.SourceWindow);
        Assert.True(resp.Capture.Redacted);
        Assert.Equal(2, resp.Capture.RedactionCount);
        Assert.Equal("inline_base64", resp.ImageDelivery);
        Assert.NotNull(resp.Image);
        Assert.Equal("image/png", resp.Image!.MimeType);
        Assert.Equal("Docs Title", resp.OcrText);

        // 清空队列并 PruneCache 后，已交付路径必须仍处于保护窗口内未被误删。
        _ = ctx.Queue.Clear();
        ctx.Clock.Advance(TimeSpan.FromMinutes(2));
        _ = ctx.Queue.PruneCache();
        Assert.True(File.Exists(resp.Capture.FilePath));
    }

    [Fact]
    public async Task CancelCaptureRequest_CancelsPendingPromptImmediatelyAndReturnsUserCancelled()
    {
        using TempQueueContext ctx = new();
        McpPreferences prefs = new() { Enabled = true, AllowCaptureRequests = true };
        TaskCompletionSource<bool> promptShown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> promptClosedByCancel = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using McpBridgeCoordinator coordinator = new(
            preferencesProvider: () => prefs,
            stagingQueue: ctx.Queue,
            imageStore: ctx.Store,
            serverFactory: () => new FakeMcpIpcServer(),
            isCaptureBusyProvider: () => false,
            promptPresenter: async (_, ct) =>
            {
                promptShown.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return McpCapturePromptDecision.Accepted;
                }
                catch (OperationCanceledException)
                {
                    promptClosedByCancel.TrySetResult(true);
                    return McpCapturePromptDecision.Cancelled;
                }
            },
            interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)),
            timeProvider: ctx.Clock);

        Task<McpIpcFrame> pendingTask = coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-cancel-1", "Cursor", "Wait", 60, false, 1568, false)));

        Assert.True(await promptShown.Task.WaitAsync(TimeSpan.FromSeconds(3)));

        McpIpcFrame cancelRespFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.CancelCaptureRequest,
                new McpCancelCaptureRequest("req-cancel-1", "Cursor")));
        McpCancelCaptureResponse cancelResp = McpIpcProtocol.DeserializeJson<McpCancelCaptureResponse>(cancelRespFrame.Payload);
        Assert.True(cancelResp.Cancelled);
        Assert.True(await promptClosedByCancel.Task.WaitAsync(TimeSpan.FromSeconds(3)));

        McpIpcFrame captureRespFrame = await pendingTask.WaitAsync(TimeSpan.FromSeconds(3));
        McpRequestUserCaptureResponse captureResp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(captureRespFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.UserCancelled, captureResp.Status);
    }

    [Fact]
    public async Task SilenceFiveMinutesFromPrompt_ActivatesSilenceAndRateLimitsNextRequest()
    {
        using TempQueueContext ctx = new();
        McpPreferences prefs = new() { Enabled = true, AllowCaptureRequests = true };

        using McpBridgeCoordinator coordinator = new(
            preferencesProvider: () => prefs,
            stagingQueue: ctx.Queue,
            imageStore: ctx.Store,
            serverFactory: () => new FakeMcpIpcServer(),
            isCaptureBusyProvider: () => false,
            promptPresenter: (_, _) => Task.FromResult(McpCapturePromptDecision.SilencedFiveMinutes),
            interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)),
            timeProvider: ctx.Clock);

        McpIpcFrame firstFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-s1", "Cursor", "Reason", 60, false, 1568, false)));
        McpRequestUserCaptureResponse firstResp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(firstFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.UserDeclined, firstResp.Status);
        Assert.True(coordinator.IsSilenced);

        McpIpcFrame secondFrame = await coordinator.HandleIpcFrameAsync(
            McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureRequest,
                new McpRequestUserCaptureRequest("req-s2", "Cursor", "Reason", 60, false, 1568, false)));
        McpRequestUserCaptureResponse secondResp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(secondFrame.Payload);
        Assert.Equal(McpCaptureRequestStatuses.RateLimited, secondResp.Status);
        Assert.Equal(300, secondResp.RetryAfterSeconds);
    }

    [Fact]
    public void McpCaptureRequestWindow_AppliesNoActivateTopmostStyleAndClosesCleanly()
    {
        RunOnStaThread(() =>
        {
            McpCaptureRequestWindow window = new(new McpCapturePromptRequest(
                RequestId: "ui-1",
                ClientName: "Claude\r\nDesktop",
                Reason: "Please capture the error banner\nwith stack trace",
                TimeoutSeconds: 45));

            window.PresentNoActivate(new PixelRect(120, 120, 364, 130));
            try
            {
                Assert.True(window.WindowHandle != nint.Zero);
                Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(window.WindowHandle));
                Assert.Equal("Claude Desktop 请求截屏", window.DisplayedClientHeader);
                Assert.Equal("Please capture the error banner with stack trace", window.DisplayedReason);
                Assert.Equal("45s", window.DisplayedCountdown);
                Assert.True(window.Topmost);
            }
            finally
            {
                window.CloseWithDecision(McpCapturePromptDecision.Declined);
            }

            Assert.True(window.DecisionTask.IsCompleted);
            Assert.Equal(McpCapturePromptDecision.Declined, window.DecisionTask.Result);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
