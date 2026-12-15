using System.IO;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecordingSessionCoordinatorTests
{
    [Fact]
    public void BeginReadySession_CrossMonitorSelection_CropsToLargestMonitorAndAlignsEven()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150, RecordingUiTestHelpers.RightSecondary100);
            RecordingFakeClipboardService clipboard = new();
            RecordingPreferences prefs = new();

            using RecordingSessionCoordinator coordinator = new(
                monitors,
                clipboard,
                () => prefs,
                () => new ExportPreferences(),
                clientFactory: () => new FakeRecordingSessionClient(),
                mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                dispatcher: dispatcher,
                flushDwmAction: static () => { },
                tryExcludeFromCapture: static (_, _) => true);

            // 跨主屏(1920px 宽)与副屏：主屏覆盖 301x201，副屏仅覆盖 100x201 -> 应裁剪至主屏并偶数对齐为 300x200
            PixelRect crossMonitorRect = new(1619, 100, 401, 201);
            Assert.True(coordinator.BeginReadySession(crossMonitorRect, "DemoWindow", "demo.exe"));
            Assert.Equal(RecordingSessionState.Ready, coordinator.State);
            Assert.True(coordinator.WasCrossMonitorCropped);
            Assert.Equal(new RecordingRegion(1619, 100, 300, 200), coordinator.ActiveRegion);
            Assert.NotNull(coordinator.FrameWindow);
            Assert.NotNull(coordinator.ControlBarWindow);
            Assert.True(coordinator.ControlBarWindow!.IsNoticeVisible);
            Assert.Contains("跨屏", coordinator.ControlBarWindow.DisplayedNotice, StringComparison.Ordinal);

            coordinator.CancelSessionAsync().GetAwaiter().GetResult();
            Assert.Equal(RecordingSessionState.Idle, coordinator.State);
            Assert.Null(coordinator.FrameWindow);
            Assert.Null(coordinator.ControlBarWindow);
        });
    }

    [Fact]
    public void BeginReadySession_TooSmallSelection_RejectsWithoutCreatingWindows()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            RecordingFakeClipboardService clipboard = new();
            string? rejectedTitle = null;
            string? rejectedMessage = null;

            using RecordingSessionCoordinator coordinator = new(
                monitors,
                clipboard,
                () => new RecordingPreferences(),
                () => new ExportPreferences(),
                clientFactory: () => new FakeRecordingSessionClient(),
                mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                dispatcher: dispatcher,
                flushDwmAction: static () => { });

            coordinator.SelectionRejected += (t, m) =>
            {
                rejectedTitle = t;
                rejectedMessage = m;
            };

            // 15x15 对齐偶数后为 14x14 < 16px，必须温和拦截且不弹出任何窗口
            Assert.False(coordinator.BeginReadySession(new PixelRect(100, 100, 15, 15)));
            Assert.Equal(RecordingSessionState.Idle, coordinator.State);
            Assert.False(coordinator.IsSessionActive);
            Assert.Null(coordinator.FrameWindow);
            Assert.Null(coordinator.ControlBarWindow);
            Assert.False(string.IsNullOrWhiteSpace(rejectedTitle));
            Assert.Contains("16×16", rejectedMessage, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ReadyState_SwitchFormatAndCursor_PersistsPreferences()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            RecordingFakeClipboardService clipboard = new();
            RecordingPreferences currentPrefs = new() { DefaultFormat = RecordingFormat.Mp4, CaptureCursor = true };
            List<RecordingPreferences> persisted = [];

            using RecordingSessionCoordinator coordinator = new(
                monitors,
                clipboard,
                () => currentPrefs,
                () => new ExportPreferences(),
                clientFactory: () => new FakeRecordingSessionClient(),
                mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                dispatcher: dispatcher,
                flushDwmAction: static () => { },
                tryExcludeFromCapture: static (_, _) => true);

            coordinator.PreferencesChanged += updated =>
            {
                currentPrefs = updated;
                persisted.Add(updated);
            };

            Assert.True(coordinator.BeginReadySession(new PixelRect(100, 100, 320, 240)));
            Assert.Equal(RecordingFormat.Mp4, coordinator.SelectedFormat);
            Assert.True(coordinator.CaptureCursor);

            Assert.True(coordinator.SetFormat(RecordingFormat.Gif));
            Assert.Equal(RecordingFormat.Gif, coordinator.SelectedFormat);
            Assert.Single(persisted);
            Assert.Equal(RecordingFormat.Gif, persisted[0].DefaultFormat);

            coordinator.ToggleCaptureCursor();
            Assert.False(coordinator.CaptureCursor);
            Assert.Equal(2, persisted.Count);
            Assert.False(persisted[1].CaptureCursor);
            Assert.Equal("光标 关", coordinator.ControlBarWindow!.CursorToggleButtonControl.Content as string);

            coordinator.CancelSessionAsync().GetAwaiter().GetResult();
        });
    }

    [Fact]
    public void FullLifecycle_ReadyToCompleted_WritesOnlyFileDropListSkipsHistoryAndCleansTempDir()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_full");
        string outputDir = Path.Combine(tempRoot, "out");
        string workTempDir = Path.Combine(tempRoot, "work");
        string historyDir = Path.Combine(tempRoot, "history");
        Directory.CreateDirectory(outputDir);
        DateTimeOffset fixedTime = new(2026, 6, 15, 14, 30, 0, TimeSpan.FromHours(8));

        try
        {
            // 预先制造同名文件，验证防重名自动递增为 _1.mp4
            string collidingFile = Path.Combine(outputDir, "SnapLoom_Rec_20260615_143000.mp4");
            File.WriteAllBytes(collidingFile, [0x11, 0x22]);

            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                DiskHistoryStore historyStore = new(historyDir);
                FakeRecordingSessionClient fakeClient = new() { AutoCompleteOnStop = false };
                RecordingPreferences prefs = new()
                {
                    DefaultFormat = RecordingFormat.Mp4,
                    Mp4Fps = 30,
                    Mp4Quality = 78,
                    CaptureCursor = true,
                    OutputDirectory = outputDir
                };

                RecordingCompletedInfo? completed = null;
                int endedCount = 0;

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: workTempDir,
                    clock: () => fixedTime,
                    tryExcludeFromCapture: static (_, _) => true);

                coordinator.RecordingCompleted += info => completed = info;
                coordinator.RecordingSessionEnded += () => endedCount++;

                Assert.True(coordinator.BeginReadySession(new PixelRect(100, 120, 641, 361), "Browser", "msedge.exe"));
                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                Assert.Equal(RecordingSessionState.Recording, coordinator.State);
                Assert.Equal(RecordingSessionState.Recording, coordinator.FrameWindow!.CurrentVisualState);

                string? sessionTempDir = coordinator.ActiveTempDirectoryForTesting;
                Assert.NotNull(sessionTempDir);
                Assert.True(Directory.Exists(sessionTempDir));

                fakeClient.EmitProgress(elapsedMs: 4200, frames: 126);
                Assert.Equal("00:04", coordinator.ControlBarWindow!.DisplayedTimer);

                Task stopTask = coordinator.StopRecordingAsync();
                Assert.Equal(RecordingSessionState.Encoding, coordinator.State);
                Assert.Null(coordinator.FrameWindow); // 进入编码态立即隐藏/销毁高亮框

                fakeClient.EmitEncodingProgress(72);
                Assert.Contains("72%", coordinator.ControlBarWindow!.DisplayedEncodingStatus, StringComparison.Ordinal);

                fakeClient.EmitCompleted(elapsedMs: 4200, bytes: 2048);
                stopTask.GetAwaiter().GetResult();

                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
                Assert.Equal(1, endedCount);
                Assert.NotNull(completed);
                Assert.EndsWith("SnapLoom_Rec_20260615_143000_1.mp4", completed!.OutputFilePath, StringComparison.Ordinal);
                Assert.True(File.Exists(completed.OutputFilePath));
                Assert.True(completed.CopiedToClipboard);

                // 剪贴板红线：仅写 SetFileDropList，严禁混写 CF_DIB / PNG
                Assert.Equal(1, clipboard.SetFileDropListCalls);
                Assert.Equal([completed.OutputFilePath], clipboard.LastFileDropList);
                Assert.Equal(0, clipboard.SetImageCalls);
                Assert.Equal(0, clipboard.SetImagePngCalls);

                // 历史库物理隔离红线：静图历史库 0 写入
                Assert.Equal(0, historyStore.GetStats().TotalCount);

                // 临时目录彻底清理无残留
                Assert.False(Directory.Exists(sessionTempDir));
                Assert.Equal(0, GdiResourceTracker.LiveDIBs);
                Assert.False(MediaResourceTracker.HasAnyLiveResources);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Theory]
    [InlineData(RecordingSessionState.Ready)]
    [InlineData(RecordingSessionState.Recording)]
    [InlineData(RecordingSessionState.Encoding)]
    public void CancelSession_InAllThreeActiveStates_DeletesPartialsAndRestoresIdle(RecordingSessionState targetState)
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir($"rec_cancel_{targetState}");
        string outputDir = Path.Combine(tempRoot, "out");
        string workTempDir = Path.Combine(tempRoot, "work");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                FakeRecordingSessionClient fakeClient = new() { AutoCompleteOnStop = false };
                RecordingPreferences prefs = new() { OutputDirectory = outputDir };
                int cancelledCount = 0;
                int endedCount = 0;

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: workTempDir,
                    tryExcludeFromCapture: static (_, _) => true);

                coordinator.SessionCancelled += () => cancelledCount++;
                coordinator.RecordingSessionEnded += () => endedCount++;

                Assert.True(coordinator.BeginReadySession(new PixelRect(80, 80, 320, 240)));
                string? outputFile = null;
                string? tempDir = null;

                if (targetState is RecordingSessionState.Recording or RecordingSessionState.Encoding)
                {
                    Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                    outputFile = coordinator.ActiveOutputFilePathForTesting;
                    tempDir = coordinator.ActiveTempDirectoryForTesting;
                    Assert.True(File.Exists(outputFile));
                    Assert.True(Directory.Exists(tempDir));
                }

                if (targetState == RecordingSessionState.Encoding)
                {
                    fakeClient.EmitEncodingProgress(35);
                    Assert.Equal(RecordingSessionState.Encoding, coordinator.State);
                }

                coordinator.CancelSessionAsync().GetAwaiter().GetResult();

                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
                Assert.False(coordinator.IsSessionActive);
                Assert.Null(coordinator.FrameWindow);
                Assert.Null(coordinator.ControlBarWindow);
                Assert.Equal(1, cancelledCount);
                Assert.Equal(1, endedCount);
                Assert.Equal(0, clipboard.SetFileDropListCalls);

                if (outputFile is not null)
                {
                    Assert.False(File.Exists(outputFile));
                }

                if (tempDir is not null)
                {
                    Assert.False(Directory.Exists(tempDir));
                }
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }
}
