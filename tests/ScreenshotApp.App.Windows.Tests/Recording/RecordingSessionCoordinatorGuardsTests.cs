using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecordingSessionCoordinatorGuardsTests
{
    [Fact]
    public void MissingMediaFeaturePack_ReadyStateShowsNoticeAndAllowsOneClickSwitchToGif()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_mfp_ready");
        string outputDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                FakeRecordingSessionClient fakeClient = new();
                RecordingPreferences prefs = new() { DefaultFormat = RecordingFormat.Mp4, OutputDirectory = outputDir };

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.MissingMediaPackProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: Path.Combine(tempRoot, "work"),
                    tryExcludeFromCapture: static (_, _) => true);

                coordinator.PreferencesChanged += updated => prefs = updated;

                Assert.True(coordinator.BeginReadySession(new PixelRect(100, 100, 320, 240)));
                RecordingControlBarWindow bar = coordinator.ControlBarWindow!;
                Assert.True(bar.IsNoticeVisible);
                Assert.True(bar.IsSwitchToGifNoticeVisible);
                Assert.False(bar.StartRecordButtonControl.IsEnabled);
                Assert.False(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                Assert.Equal(0, fakeClient.StartCalls);

                // 一键点击「改用 GIF」后可照常录制
                bar.SwitchToGifNoticeButtonControl.RaiseEvent(
                    new RoutedEventArgs(Button.ClickEvent, bar.SwitchToGifNoticeButtonControl));
                Assert.Equal(RecordingFormat.Gif, coordinator.SelectedFormat);
                Assert.True(bar.StartRecordButtonControl.IsEnabled);
                Assert.False(bar.IsSwitchToGifNoticeVisible);

                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                Assert.Equal(RecordingSessionState.Recording, coordinator.State);
                Assert.Equal(RecordingFormat.Gif, fakeClient.LastStartRequest!.Format);

                coordinator.CancelSessionAsync().GetAwaiter().GetResult();
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Theory]
    [InlineData(RecordingErrorCode.MediaFeaturePackMissing, true)]
    [InlineData(RecordingErrorCode.WorkerCrashed, false)]
    public void WorkerErrorEvents_UnlockMutualExclusionAndCleanPartialArtifacts(
        RecordingErrorCode errorCode,
        bool expectedCanFallbackToGif)
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir($"rec_err_{errorCode}");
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
                RecordingSessionFailureInfo? failure = null;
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

                coordinator.SessionFailed += info => failure = info;
                coordinator.RecordingSessionEnded += () => endedCount++;

                Assert.True(coordinator.BeginReadySession(new PixelRect(120, 120, 320, 240)));
                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                string? partialOutput = coordinator.ActiveOutputFilePathForTesting;
                string? sessionTemp = coordinator.ActiveTempDirectoryForTesting;

                fakeClient.EmitError(errorCode, $"Simulated {errorCode}");

                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
                Assert.False(coordinator.IsSessionActive);
                Assert.Equal(1, endedCount);
                Assert.NotNull(failure);
                Assert.Equal(errorCode, failure!.ErrorCode);
                Assert.Equal(expectedCanFallbackToGif, failure.CanFallbackToGif);
                Assert.False(File.Exists(partialOutput));
                Assert.False(Directory.Exists(sessionTemp));
                Assert.Equal(0, clipboard.SetFileDropListCalls);

                // 确认互斥锁已完全释放，允许立即发起新会话
                Assert.True(coordinator.BeginReadySession(new PixelRect(120, 120, 320, 240)));
                coordinator.CancelSessionAsync().GetAwaiter().GetResult();
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public void ActiveRecordingSession_BlocksOverlayAndScrollingStartsAndExposesTrayFallbackItems()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            RecordingFakeClipboardService clipboard = new();
            FakeScrollingCaptureService capture = new(600, 1200);
            FakeScrollInputService scrollInput = new();
            EmptyWindowDetectorStub detector = new();

            using RecordingSessionCoordinator recordingCoordinator = new(
                monitors,
                clipboard,
                () => new RecordingPreferences(),
                () => new ExportPreferences(),
                clientFactory: () => new FakeRecordingSessionClient(),
                mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                dispatcher: dispatcher,
                flushDwmAction: static () => { },
                tryExcludeFromCapture: static (_, _) => true);

            using OverlayCoordinator overlayCoordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            overlayCoordinator.CanStartCaptureGuard = () => !recordingCoordinator.IsSessionActive;

            using ScrollingCaptureCoordinator scrollingCoordinator = new(
                monitors,
                capture,
                scrollInput,
                dispatcher: dispatcher,
                flushDwmAction: static () => { });
            scrollingCoordinator.CanStartSessionGuard = () => !recordingCoordinator.IsSessionActive;

            // 空闲态托盘录屏兜底项完全隐藏
            Assert.Empty(App.CreateRecordingTrayMenuItems(RecordingSessionState.Idle, static () => { }, static () => { }));

            Assert.True(recordingCoordinator.BeginReadySession(new PixelRect(100, 100, 320, 240)));
            Assert.True(recordingCoordinator.IsSessionActive);

            // 录屏活跃期拦截 Overlay 与滚动长截图启动，且全局忙碌守卫返回 true
            Assert.False(overlayCoordinator.StartCaptureSession());
            Assert.False(scrollingCoordinator.StartSession(new PixelRect(100, 100, 320, 240)));
            Assert.True(App.IsLivePinGlobalActionBlockedByActiveSession(
                isOverlaySessionActive: false,
                isScrollingSessionActive: false,
                isRecordingSessionActive: true));

            // 录制态托盘兜底项同时提供「停止当前录屏」与「取消当前录屏」
            IReadOnlyList<TrayMenuItem> recordingMenu = App.CreateRecordingTrayMenuItems(
                RecordingSessionState.Recording,
                static () => { },
                static () => { });
            Assert.Equal(2, recordingMenu.Count);
            Assert.Equal("停止当前录屏", recordingMenu[0].Text);
            Assert.Equal("取消当前录屏", recordingMenu[1].Text);

            // 预备/编码态托盘兜底项提供「取消当前录屏」
            IReadOnlyList<TrayMenuItem> readyMenu = App.CreateRecordingTrayMenuItems(
                RecordingSessionState.Ready,
                static () => { },
                static () => { });
            Assert.Single(readyMenu);
            Assert.Equal("取消当前录屏", readyMenu[0].Text);

            recordingCoordinator.CancelSessionAsync().GetAwaiter().GetResult();

            // 结束后立即解除拦截
            Assert.True(overlayCoordinator.StartCaptureSession());
            overlayCoordinator.CancelSession();
        });
    }

    private sealed class EmptyWindowDetectorStub : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }
}
