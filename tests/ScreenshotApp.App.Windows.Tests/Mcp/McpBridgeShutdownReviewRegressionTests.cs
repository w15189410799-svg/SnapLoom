using System.Diagnostics;
using System.IO.Pipes;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Mcp;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Mcp;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Mcp;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Mcp.McpBridgeCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Mcp;

public sealed class McpBridgeShutdownReviewRegressionTests
{
    [Fact]
    public void DisableMcpMasterSwitchOnUiThread_WhileCaptureCapsuleIsOpen_ReturnsImmediatelyWithoutDeadlockAndReleasesPipe()
    {
        RunOnStaThread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            using TempQueueContext ctx = new();
            string pipeName = $"SnapLoom.Mcp.Review.NoDeadlock.{Guid.NewGuid():N}";
            List<Exception> serverErrors = [];
            McpPreferences prefs = new() { Enabled = true, AllowCaptureRequests = true, DefaultCaptureTimeoutSeconds = 60 };
            McpCaptureRequestWindow? openedCapsule = null;
            TaskCompletionSource<bool> capsuleShown = new(TaskCreationOptions.RunContinuationsAsynchronously);

            using McpBridgeCoordinator coordinator = new(
                preferencesProvider: () => prefs,
                stagingQueue: ctx.Queue,
                imageStore: ctx.Store,
                serverFactory: () => new Win32McpPipeServer(pipeName, errorHandler: ex => serverErrors.Add(ex)),
                isCaptureBusyProvider: () => false,
                promptPresenter: (req, ct) => App.PresentMcpCapturePromptOnDispatcherAsync(
                    dispatcher,
                    req,
                    capsule =>
                    {
                        openedCapsule = capsule;
                        capsuleShown.TrySetResult(true);
                        return new PixelRect(40, 40, 360, 130);
                    },
                    actual => actual,
                    static () => { },
                    ct),
                interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)));

            coordinator.SyncPreferences(prefs);
            Assert.True(coordinator.IsListening);

            Task<McpIpcFrame?> clientTask = SendSingleFrameOverPipeAsync(
                pipeName,
                McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.RequestUserCaptureRequest,
                    new McpRequestUserCaptureRequest("req-deadlock", "Cursor", "Verify non-blocking stop", 60, false, 1568, false)));

            PumpUntil(dispatcher, () => capsuleShown.Task.IsCompleted && openedCapsule is not null && !openedCapsule.IsClosed);

            // 关键回归点：模拟用户在设置页关闭总开关（同步运行于 WPF UI 线程），
            // 修复前会因为 UI 线程 Wait(2s) 与等待 Dispatcher 的确认胶囊互锁导致 2000ms 确定性冻结。
            Stopwatch sw = Stopwatch.StartNew();
            prefs = prefs with { Enabled = false };
            coordinator.SyncPreferences(prefs);
            sw.Stop();

            Assert.True(
                sw.Elapsed < TimeSpan.FromMilliseconds(800),
                $"Disabling MCP bridge on UI thread took {sw.ElapsedMilliseconds} ms (expected immediate return without deadlock).");
            Assert.False(coordinator.IsListening);
            Assert.NotNull(openedCapsule);
            PumpUntil(dispatcher, () => openedCapsule!.IsClosed);

            // 管道句柄必须已同步释放，可立即重新绑定同名管道，且后台客户端请求干净结束无异常上报。
            using Win32McpPipeServer rebound = new(pipeName);
            rebound.StartListening((frame, _) => Task.FromResult(frame));
            Assert.True(rebound.IsListening);

            PumpUntil(dispatcher, () => clientTask.IsCompleted);
            Assert.Empty(serverErrors);
        });
    }

    [Fact]
    public void DisableAllowCaptureRequestsOnly_CancelsActiveCaptureCapsuleWhileKeepingMcpServerListening()
    {
        RunOnStaThread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            using TempQueueContext ctx = new();
            string pipeName = $"SnapLoom.Mcp.Review.SecondaryToggle.{Guid.NewGuid():N}";
            McpPreferences prefs = new() { Enabled = true, AllowCaptureRequests = true, DefaultCaptureTimeoutSeconds = 60 };
            McpCaptureRequestWindow? openedCapsule = null;
            TaskCompletionSource<bool> capsuleShown = new(TaskCreationOptions.RunContinuationsAsynchronously);

            using McpBridgeCoordinator coordinator = new(
                preferencesProvider: () => prefs,
                stagingQueue: ctx.Queue,
                imageStore: ctx.Store,
                serverFactory: () => new Win32McpPipeServer(pipeName),
                isCaptureBusyProvider: () => false,
                promptPresenter: (req, ct) => App.PresentMcpCapturePromptOnDispatcherAsync(
                    dispatcher,
                    req,
                    capsule =>
                    {
                        openedCapsule = capsule;
                        capsuleShown.TrySetResult(true);
                        return new PixelRect(40, 40, 360, 130);
                    },
                    actual => actual,
                    static () => { },
                    ct),
                interactiveCaptureRunner: _ => Task.FromResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled)));

            coordinator.SyncPreferences(prefs);

            Task<McpIpcFrame?> captureClientTask = SendSingleFrameOverPipeAsync(
                pipeName,
                McpIpcProtocol.CreateJsonFrame(
                    McpIpcMessageType.RequestUserCaptureRequest,
                    new McpRequestUserCaptureRequest("req-secondary", "Antigravity", "Turn off secondary toggle", 60, false, 1568, false)));

            PumpUntil(dispatcher, () => capsuleShown.Task.IsCompleted && openedCapsule is not null && !openedCapsule.IsClosed);

            // 仅关闭二层开关 AllowCaptureRequests（保持总开关 Enabled=true）：
            // 活跃确认胶囊必须立即撤销关闭，同时管道服务保持监听可继续响应 list_staged_captures。
            prefs = prefs with { AllowCaptureRequests = false };
            coordinator.SyncPreferences(prefs);

            Assert.True(coordinator.IsListening);
            Assert.NotNull(openedCapsule);
            PumpUntil(dispatcher, () => openedCapsule!.IsClosed);

            PumpUntil(dispatcher, () => captureClientTask.IsCompleted);
            McpIpcFrame? responseFrame = captureClientTask.GetAwaiter().GetResult();
            Assert.NotNull(responseFrame);
            McpRequestUserCaptureResponse captureResp = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureResponse>(responseFrame!.Payload);
            Assert.Equal(McpCaptureRequestStatuses.UserCancelled, captureResp.Status);

            Task<McpIpcFrame?> listTask = SendSingleFrameOverPipeAsync(
                pipeName,
                McpIpcProtocol.CreateJsonFrame(McpIpcMessageType.ListStagedCapturesRequest, new McpListStagedCapturesRequest("Antigravity")));
            PumpUntil(dispatcher, () => listTask.IsCompleted);
            Assert.Equal(McpIpcMessageType.ListStagedCapturesResponse, listTask.GetAwaiter().GetResult()?.Type);
        });
    }

    private static async Task<McpIpcFrame?> SendSingleFrameOverPipeAsync(string pipeName, McpIpcFrame request)
    {
        await using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(2000).ConfigureAwait(false);
        await McpIpcProtocol.WriteFrameAsync(client, request).ConfigureAwait(false);
        try
        {
            return await McpIpcProtocol.TryReadFrameAsync(client).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void PumpUntil(Dispatcher dispatcher, Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(4);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            DispatcherFrame frame = new();
            _ = dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new DispatcherOperationCallback(static state =>
                {
                    ((DispatcherFrame)state).Continue = false;
                    return null;
                }),
                frame);
            Dispatcher.PushFrame(frame);
            if (!condition())
            {
                Thread.Sleep(10);
            }
        }

        Assert.True(condition(), "Timed out waiting for MCP UI shutdown regression condition.");
    }
}
