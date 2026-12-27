using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecordingUiReviewFixesTests
{
    [Fact]
    public void CancelSessionAsync_WhilePending_KeepsActiveDelaysCleanupAndDisposeKillsCancellingClient()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_fix1");
        string outputDir = Path.Combine(tempRoot, "out");
        string workTempDir = Path.Combine(tempRoot, "work");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                RecordingPreferences prefs = new() { OutputDirectory = outputDir };
                AsyncControlRecordingClient client1 = new();
                int cancelledCount = 0;
                int endedCount = 0;

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => client1,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: workTempDir,
                    tryExcludeFromCapture: static (_, _) => true);

                coordinator.SessionCancelled += () => cancelledCount++;
                coordinator.RecordingSessionEnded += () => endedCount++;

                Assert.True(coordinator.BeginReadySession(new PixelRect(100, 100, 320, 240)));
                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                string outputFile = coordinator.ActiveOutputFilePathForTesting!;
                string tempDir = coordinator.ActiveTempDirectoryForTesting!;

                Task cancelTask1 = coordinator.CancelSessionAsync();
                Task cancelTask2 = coordinator.CancelSessionAsync();

                // 取消进行中必须继续保持互斥活跃、幂等、不提前删临时目录、不提前派发结束回调
                Assert.True(coordinator.IsSessionActive);
                Assert.False(coordinator.BeginReadySession(new PixelRect(100, 100, 320, 240)));
                Assert.Equal(1, client1.CancelCalls);
                Assert.True(File.Exists(outputFile));
                Assert.True(Directory.Exists(tempDir));
                Assert.Equal(0, cancelledCount);
                Assert.Equal(0, endedCount);

                client1.CompleteCancel();
                client1.CompleteDisposeAsync();
                PumpUntil(dispatcher, () => cancelTask1.IsCompleted && cancelTask2.IsCompleted);

                Assert.False(coordinator.IsSessionActive);
                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
                Assert.Equal(1, cancelledCount);
                Assert.Equal(1, endedCount);
                Assert.Equal(1, client1.AsyncDisposeCalls);
                Assert.Equal(0, client1.SyncDisposeCalls);
                Assert.False(File.Exists(outputFile));
                Assert.False(Directory.Exists(tempDir));

                // 取消期间调用 Dispose()：同步强杀正在取消的子进程，且异步取消恢复后绝不派发僵尸回调
                AsyncControlRecordingClient client2 = new();
                int disposedCancelledCount = 0;
                int disposedEndedCount = 0;
                RecordingSessionCoordinator disposableCoord = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => client2,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: workTempDir,
                    tryExcludeFromCapture: static (_, _) => true);
                disposableCoord.SessionCancelled += () => disposedCancelledCount++;
                disposableCoord.RecordingSessionEnded += () => disposedEndedCount++;

                Assert.True(disposableCoord.BeginReadySession(new PixelRect(100, 100, 320, 240)));
                Assert.True(disposableCoord.StartRecordingAsync().GetAwaiter().GetResult());
                Task inflightCancel = disposableCoord.CancelSessionAsync();
                Assert.Equal(0, client2.SyncDisposeCalls);

                disposableCoord.Dispose();
                Assert.Equal(1, client2.SyncDisposeCalls);
                Assert.Equal(1, disposedEndedCount);

                client2.CompleteCancel();
                client2.CompleteDisposeAsync();
                PumpUntil(dispatcher, () => inflightCancel.IsCompleted);
                Assert.Equal(0, disposedCancelledCount);
                Assert.Equal(1, disposedEndedCount);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public void StartRecordingAsync_WhilePending_StaysReadyBlocksStopAndPreservesErrorCode()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_fix2");
        string outputDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                RecordingPreferences prefs = new() { OutputDirectory = outputDir };
                AsyncControlRecordingClient pendingStartClient = new() { HoldStartPending = true };

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => pendingStartClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: Path.Combine(tempRoot, "work"),
                    tryExcludeFromCapture: static (_, _) => true);

                Assert.True(coordinator.BeginReadySession(new PixelRect(100, 100, 320, 240)));
                Task<bool> startTask = coordinator.StartRecordingAsync();

                // 启动子进程完成前仍保持 Ready 态、禁用开始按钮并拦截 Stop 与格式切换
                Assert.Equal(RecordingSessionState.Ready, coordinator.State);
                Assert.False(coordinator.ControlBarWindow!.StartRecordButtonControl.IsEnabled);
                Assert.False(coordinator.SetFormat(RecordingFormat.Gif));

                coordinator.StopRecordingAsync().GetAwaiter().GetResult();
                Assert.Equal(0, pendingStartClient.StopCalls);
                Assert.Equal(RecordingSessionState.Ready, coordinator.State);

                pendingStartClient.CompleteStart();
                PumpUntil(dispatcher, () => startTask.IsCompleted);
                Assert.True(startTask.GetAwaiter().GetResult());
                Assert.Equal(RecordingSessionState.Recording, coordinator.State);
                Assert.True(coordinator.ControlBarWindow!.IsRecordingPanelVisible);

                Task cancelTask = coordinator.CancelSessionAsync();
                pendingStartClient.CompleteCancel();
                pendingStartClient.CompleteDisposeAsync();
                PumpUntil(dispatcher, () => cancelTask.IsCompleted);

                // StartAsync 抛出 RecordingOperationException 时透传结构化 ErrorCode 而非退化为 Unknown
                AsyncControlRecordingClient failingClient = new()
                {
                    StartException = new RecordingOperationException(
                        RecordingErrorCode.MediaFeaturePackMissing,
                        "缺少媒体功能包")
                };
                RecordingSessionFailureInfo? failure = null;
                using RecordingSessionCoordinator failCoord = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => failingClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: Path.Combine(tempRoot, "work2"),
                    tryExcludeFromCapture: static (_, _) => true);
                failCoord.SessionFailed += info => failure = info;

                Assert.True(failCoord.BeginReadySession(new PixelRect(100, 100, 320, 240)));
                Task<bool> failedStart = failCoord.StartRecordingAsync();
                failingClient.CompleteDisposeAsync();
                PumpUntil(dispatcher, () => failedStart.IsCompleted);

                Assert.False(failedStart.GetAwaiter().GetResult());
                Assert.NotNull(failure);
                Assert.Equal(RecordingErrorCode.MediaFeaturePackMissing, failure!.ErrorCode);
                Assert.True(failure.CanFallbackToGif);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public void TerminalCompletion_AwaitsDisposeAsyncBeforeDeletingTempDirectoryWithoutSyncKill()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_fix3");
        string outputDir = Path.Combine(tempRoot, "out");
        string workTempDir = Path.Combine(tempRoot, "work");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                RecordingPreferences prefs = new() { OutputDirectory = outputDir };
                AsyncControlRecordingClient client = new();
                RecordingCompletedInfo? completed = null;

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => client,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: workTempDir,
                    tryExcludeFromCapture: static (_, _) => true);
                coordinator.RecordingCompleted += info => completed = info;

                Assert.True(coordinator.BeginReadySession(new PixelRect(100, 100, 320, 240)));
                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                string tempDir = coordinator.ActiveTempDirectoryForTesting!;
                Assert.True(Directory.Exists(tempDir));

                client.EmitCompleted(elapsedMs: 1800, bytes: 1024);

                // 终态必须走异步 DisposeAsync 优雅等待退出，不得同步强杀，且在 DisposeAsync 完成前不抢删临时目录
                Assert.Equal(0, client.SyncDisposeCalls);
                Assert.Equal(1, client.AsyncDisposeCalls);
                Assert.True(Directory.Exists(tempDir));
                Assert.True(coordinator.IsSessionActive);
                Assert.Null(completed);

                client.CompleteDisposeAsync();
                PumpUntil(dispatcher, () => completed is not null);

                Assert.False(Directory.Exists(tempDir));
                Assert.False(coordinator.IsSessionActive);
                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
                Assert.Equal(1, clipboard.SetFileDropListCalls);
                Assert.Equal(0, clipboard.SetImageCalls);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public void CompletionToast_HandlesDragExceptionRecoversCountdownAndResetsDragArmed()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_fix4");
        string mediaPath = Path.Combine(tempRoot, "demo.mp4");
        File.WriteAllBytes(mediaPath, [0x00, 0x00, 0x00, 0x18]);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(_ =>
            {
                RecordingCompletedInfo info = new(
                    OutputFilePath: mediaPath,
                    Format: RecordingFormat.Mp4,
                    Width: 640,
                    Height: 360,
                    ElapsedMs: 2500,
                    FileSizeBytes: 51200,
                    UsedHardwareEncoder: true,
                    CopiedToClipboard: true,
                    SourceWindowTitle: "Demo",
                    SourceProcessName: "demo.exe",
                    TargetMonitor: RecordingUiTestHelpers.Primary150);

                RecordingCompletionToastWindow toast = new(
                    info,
                    copyFileAction: _ => true,
                    openLocationAction: _ => { });

                int dragCalls = 0;
                toast.DoDragDropOverrideForTesting = _ =>
                {
                    dragCalls++;
                    throw Marshal.GetExceptionForHR(unchecked((int)0x80040100))!;
                };
                toast.IsMouseOverOverrideForTesting = () => false;

                try
                {
                    toast.PresentNoActivate(new PixelRect(1500, 860, 354, 140));
                    toast.SimulateHoverEnterForTesting();
                    Assert.True(toast.IsHoverPausedForTesting);
                    Assert.False(toast.IsAutoCloseTimerEnabled);

                    // 拖放抛 COMException 不得逃逸，且窗外松手（MouseLeave 被吞）后应按真实 IsMouseOver 恢复倒计时
                    Assert.Equal(DragDropEffects.None, toast.TriggerFileDragDropForTesting());
                    Assert.Equal(1, dragCalls);
                    Assert.Contains("拖拽", toast.DisplayedStatus, StringComparison.Ordinal);
                    Assert.False(toast.IsHoverPausedForTesting);
                    Assert.True(toast.IsAutoCloseTimerEnabled);

                    // 窗外松键（MouseMove 左键已松）必须复位 _isDragArmed
                    toast.SimulateDragArmForTesting(new Point(10, 10));
                    Assert.True(toast.IsDragArmedForTesting);
                    toast.SimulateDragAreaMoveForTesting(new Point(12, 12), isLeftButtonPressed: false);
                    Assert.False(toast.IsDragArmedForTesting);

                    // 离开胶囊（MouseLeave）必须复位 _isDragArmed，防止后续按住左键划入误触发拖拽
                    toast.SimulateDragArmForTesting(new Point(10, 10));
                    toast.SimulateHoverLeaveForTesting();
                    Assert.False(toast.IsDragArmedForTesting);
                    toast.SimulateDragAreaMoveForTesting(new Point(80, 80), isLeftButtonPressed: true);
                    Assert.Equal(1, dragCalls);
                }
                finally
                {
                    toast.CloseToast();
                }
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    private static void PumpUntil(Dispatcher dispatcher, Func<bool> condition, int timeoutMs = 3000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            RecordingUiTestHelpers.PumpDispatcher(dispatcher);
            Thread.Sleep(5);
        }

        Assert.True(condition(), "Timed out waiting for async dispatcher completion.");
    }

    private sealed class AsyncControlRecordingClient : IRecordingSessionClient
    {
        private readonly TaskCompletionSource _startTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<RecordingWorkerEvent> _cancelTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposeAsyncTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<RecordingWorkerEvent> _terminalTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event Action<RecordingWorkerEvent>? EventReceived;
        public event Action<RecordingWorkerEvent>? Ready;
        public event Action<RecordingWorkerEvent>? Progress;
        event Action<RecordingWorkerEvent>? IRecordingSessionClient.AudioLevel { add { } remove { } }
        public event Action<RecordingWorkerEvent>? EncodingProgress;
        public event Action<RecordingWorkerEvent>? Completed;
        public event Action<RecordingWorkerEvent>? Cancelled;
        public event Action<RecordingWorkerEvent>? Error;

        public Task<RecordingWorkerEvent> CompletionTask => _terminalTcs.Task;
        public bool HoldStartPending { get; set; }
        public Exception? StartException { get; set; }
        public int StopCalls { get; private set; }
        public int CancelCalls { get; private set; }
        public int SyncDisposeCalls { get; private set; }
        public int AsyncDisposeCalls { get; private set; }
        private RecordingStartRequest? _request;

        public Task StartAsync(RecordingStartRequest request, CancellationToken cancellationToken = default)
        {
            _request = request;
            if (StartException is not null)
            {
                return Task.FromException(StartException);
            }

            if (!string.IsNullOrWhiteSpace(request.OutputFilePath))
            {
                string? dir = Path.GetDirectoryName(request.OutputFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllBytes(request.OutputFilePath, [0x01, 0x02]);
            }

            if (!string.IsNullOrWhiteSpace(request.TempDirectory))
            {
                Directory.CreateDirectory(request.TempDirectory);
                File.WriteAllBytes(Path.Combine(request.TempDirectory, "tmp.bin"), [0xAA]);
            }

            return HoldStartPending ? _startTcs.Task : Task.CompletedTask;
        }

        public Task<RecordingWorkerEvent> StopAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            return _terminalTcs.Task;
        }

        public Task<RecordingWorkerEvent> CancelAsync(CancellationToken cancellationToken = default)
        {
            CancelCalls++;
            return _cancelTcs.Task;
        }

        public void CompleteStart() => _startTcs.TrySetResult();

        public void CompleteCancel()
        {
            RecordingWorkerEvent evt = RecordingWorkerEvent.CreateCancelled();
            _ = _terminalTcs.TrySetResult(evt);
            _ = _cancelTcs.TrySetResult(evt);
        }

        public void CompleteDisposeAsync() => _disposeAsyncTcs.TrySetResult();

        public void EmitCompleted(long elapsedMs, long bytes)
        {
            string path = _request?.OutputFilePath ?? string.Empty;
            RecordingWorkerEvent evt = RecordingWorkerEvent.CreateCompleted(path, elapsedMs, 30, 0, bytes, true);
            _ = _terminalTcs.TrySetResult(evt);
            Completed?.Invoke(evt);
            EventReceived?.Invoke(evt);
            _ = Ready;
            _ = Progress;
            _ = EncodingProgress;
            _ = Cancelled;
            _ = Error;
        }

        public ValueTask DisposeAsync()
        {
            AsyncDisposeCalls++;
            return new ValueTask(_disposeAsyncTcs.Task);
        }

        public void Dispose()
        {
            SyncDisposeCalls++;
            _ = _terminalTcs.TrySetResult(RecordingWorkerEvent.CreateCancelled());
        }
    }
}
