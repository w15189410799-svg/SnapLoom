using System.IO;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecordingControlBarAnchorTests
{
    [Fact]
    public void RecordingControlBar_PrimaryButtonsShareIdenticalLeftSlotWidthAndCharcoalTheme()
    {
        RecordingUiTestHelpers.RunOnStaThread(_ =>
        {
            StubCallbacks callbacks = new();
            RecordingControlBarWindow bar = new(callbacks, static (_, _) => true);
            try
            {
                // 1. 预备态「开始录制」与录制态「停止录制」必须均锁定在各自控制行第 0 位且尺寸/左边距完全一致
                Assert.Same(bar.StartRecordButtonControl, bar.ReadyControlsPanelControl.Children[0]);
                Assert.Same(bar.StopRecordButtonControl, bar.RecordingControlsPanelControl.Children[0]);
                Assert.Equal("● 开始录制", bar.StartRecordButtonControl.Content as string);
                Assert.Equal("■ 停止录制", bar.StopRecordButtonControl.Content as string);

                Assert.Equal(96.0, bar.StartRecordButtonControl.Width);
                Assert.Equal(bar.StartRecordButtonControl.Width, bar.StopRecordButtonControl.Width);
                Assert.Equal(26.0, bar.StartRecordButtonControl.Height);
                Assert.Equal(bar.StartRecordButtonControl.Height, bar.StopRecordButtonControl.Height);
                Assert.Equal(0.0, bar.StartRecordButtonControl.Margin.Left);
                Assert.Equal(bar.StartRecordButtonControl.Margin.Left, bar.StopRecordButtonControl.Margin.Left);

                // 2. 容器底色与边线收口为 Antigravity 中性炭黑风格
                Assert.Equal(
                    Color.FromArgb(0xF2, 0x11, 0x11, 0x14),
                    Assert.IsType<SolidColorBrush>(bar.ControlBarRootBorderControl.Background).Color);
                Assert.Equal(
                    Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF),
                    Assert.IsType<SolidColorBrush>(bar.ControlBarRootBorderControl.BorderBrush).Color);
            }
            finally
            {
                bar.CloseForDisposal();
            }

            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void RecordingSessionCoordinator_StateTransitionsPreserveAnchorXYAndClampOnlyWhenOffScreen()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_anchor");
        string outputDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                FakeRecordingSessionClient fakeClient = new() { AutoCompleteOnStop = false };
                RecordingPreferences prefs = new()
                {
                    DefaultFormat = RecordingFormat.Mp4,
                    Mp4Fps = 30,
                    OutputDirectory = outputDir
                };

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: Path.Combine(tempRoot, "work"),
                    tryExcludeFromCapture: static (_, _) => true);

                // 选区较宽使控制条初始定位在选区下方右对齐；未拖动情况下切换为更窄的录制态，左上角 X/Y 严禁重新右对齐跳动
                Assert.True(coordinator.BeginReadySession(new PixelRect(200, 120, 1100, 500)));
                RecordingControlBarWindow bar = coordinator.ControlBarWindow!;
                bar.UpdateLayout();
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect readyRect));

                // 1. Ready -> Recording（宽度收缩）：左上角 (X, Y) 严格保持原地不动
                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                bar.UpdateLayout();
                ((IRecordingControlBarCallbacks)coordinator).AlignControlBarAfterLayout(
                    new PixelRect(readyRect.X, readyRect.Y, Math.Max(120, readyRect.Width - 110), readyRect.Height));
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect recordingRect));
                Assert.Equal(readyRect.X, recordingRect.X);
                Assert.Equal(readyRect.Y, recordingRect.Y);

                // 2. Recording -> Encoding（宽度再变）：仍原地锚定不跳动
                Task stopTask = coordinator.StopRecordingAsync();
                bar.UpdateLayout();
                ((IRecordingControlBarCallbacks)coordinator).AlignControlBarAfterLayout(
                    new PixelRect(recordingRect.X, recordingRect.Y, Math.Max(120, recordingRect.Width - 40), recordingRect.Height));
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect encodingRect));
                Assert.Equal(readyRect.X, encodingRect.X);
                Assert.Equal(readyRect.Y, encodingRect.Y);

                // 3. 若尺寸扩展超过显示器右边界，仅做防出屏最小夹紧
                int rightOverflowX = RecordingUiTestHelpers.Primary150.WorkAreaBounds.Right - 100;
                ((IRecordingControlBarCallbacks)coordinator).AlignControlBarAfterLayout(
                    new PixelRect(rightOverflowX, encodingRect.Y, 320, encodingRect.Height));
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect clampedRect));
                Assert.Equal(RecordingUiTestHelpers.Primary150.WorkAreaBounds.Right - 320, clampedRect.X);
                Assert.Equal(encodingRect.Y, clampedRect.Y);

                fakeClient.EmitCompleted(elapsedMs: 1200, bytes: 1024);
                stopTask.GetAwaiter().GetResult();
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public void SystemAudioToggle_Mp4VisibilityGifHidePersistenceAacGuardAndRuntimeNotice_WorkEndToEnd()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_sysaudio_ui");
        string outputDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                FakeRecordingSessionClient fakeClient = new() { AutoCompleteOnStop = false };
                RecordingPreferences prefs = new()
                {
                    DefaultFormat = RecordingFormat.Mp4,
                    Mp4Fps = 30,
                    CaptureSystemAudio = false,
                    OutputDirectory = outputDir
                };

                List<RecordingPreferences> savedPrefs = [];
                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: Path.Combine(tempRoot, "work"),
                    tryExcludeFromCapture: static (_, _) => true);
                coordinator.PreferencesChanged += updated =>
                {
                    prefs = updated;
                    savedPrefs.Add(updated);
                };

                Assert.True(coordinator.BeginReadySession(new PixelRect(200, 120, 800, 480)));
                RecordingControlBarWindow bar = coordinator.ControlBarWindow!;
                bar.UpdateLayout();

                // 1. MP4 默认关闭系统内录，按钮可见且可用
                Assert.Equal(Visibility.Visible, bar.SystemAudioToggleButtonControl.Visibility);
                Assert.True(bar.SystemAudioToggleButtonControl.IsEnabled);
                Assert.False(coordinator.CaptureSystemAudio);

                // 2. 切换开启系统内录并持久化记住
                coordinator.ToggleCaptureSystemAudio();
                Assert.True(coordinator.CaptureSystemAudio);
                Assert.True(prefs.CaptureSystemAudio);
                Assert.Contains(savedPrefs, p => p.CaptureSystemAudio);

                // 3. 切到 GIF 自动隐藏按钮，切回 MP4 保持记忆
                Assert.True(coordinator.SetFormat(RecordingFormat.Gif));
                Assert.Equal(Visibility.Collapsed, bar.SystemAudioToggleButtonControl.Visibility);
                Assert.True(coordinator.CaptureSystemAudio);

                Assert.True(coordinator.SetFormat(RecordingFormat.Mp4));
                Assert.Equal(Visibility.Visible, bar.SystemAudioToggleButtonControl.Visibility);
                Assert.True(coordinator.CaptureSystemAudio);

                // 4. 启动 MP4 录制：传递 CaptureSystemAudio=true、显示「MP4 · 30fps · 内录」，主按钮首位 96px 且锚定零位移
                bar.UpdateLayout();
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect readyRect));
                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                Assert.NotNull(fakeClient.LastStartRequest);
                Assert.True(fakeClient.LastStartRequest!.CaptureSystemAudio);
                Assert.Equal("MP4 · 30fps · 内录", bar.DisplayedRecordingMeta);
                Assert.Same(bar.StopRecordButtonControl, bar.RecordingControlsPanelControl.Children[0]);
                Assert.Equal(96.0, bar.StopRecordButtonControl.Width);

                bar.UpdateLayout();
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect recordingRect));
                Assert.Equal(readyRect.X, recordingRect.X);
                Assert.Equal(readyRect.Y, recordingRect.Y);

                // 5. 录制期收到设备热插拔 AudioNotice 弱提示自动展示
                fakeClient.EmitAudioLevel(500, 0f, 0f, "系统音频设备已断开或变更，已切换静音保底并尝试自动重连…");
                RecordingUiTestHelpers.PumpDispatcher(dispatcher);
                Assert.True(bar.IsNoticeVisible);
                Assert.Contains("静音保底", bar.DisplayedNotice, StringComparison.Ordinal);

                Task stopTask = coordinator.StopRecordingAsync();
                fakeClient.EmitCompleted(elapsedMs: 1200, bytes: 2048);
                stopTask.GetAwaiter().GetResult();
            });

            // 6. 无 AAC 编码器时按钮置灰禁用并展示中文 Tooltip，启动 MP4 强制 CaptureSystemAudio=false
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                FakeRecordingSessionClient fakeClient = new() { AutoCompleteOnStop = false };
                RecordingPreferences prefs = new()
                {
                    DefaultFormat = RecordingFormat.Mp4,
                    CaptureSystemAudio = true,
                    OutputDirectory = outputDir
                };

                using RecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbeWithoutAac,
                    dispatcher: dispatcher,
                    flushDwmAction: static () => { },
                    tempRootDirectory: Path.Combine(tempRoot, "work2"),
                    tryExcludeFromCapture: static (_, _) => true);

                Assert.True(coordinator.BeginReadySession(new PixelRect(100, 100, 640, 360)));
                RecordingControlBarWindow bar = coordinator.ControlBarWindow!;
                Assert.Equal(Visibility.Visible, bar.SystemAudioToggleButtonControl.Visibility);
                Assert.False(bar.SystemAudioToggleButtonControl.IsEnabled);
                Assert.Contains("AAC", bar.SystemAudioToggleButtonControl.ToolTip as string, StringComparison.Ordinal);

                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                Assert.False(fakeClient.LastStartRequest!.CaptureSystemAudio);
                Assert.Equal("MP4 · 30fps", bar.DisplayedRecordingMeta);

                Task stopTask = coordinator.StopRecordingAsync();
                fakeClient.EmitCompleted(elapsedMs: 800, bytes: 1024);
                stopTask.GetAwaiter().GetResult();
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    private sealed class StubCallbacks : IRecordingControlBarCallbacks
    {
        public void RequestStartRecording() { }

        public void RequestStopRecording() { }

        public void RequestCancelSession() { }

        public void RequestSwitchFormat(RecordingFormat format) { }

        public void RequestToggleCaptureCursor() { }

        public void RequestToggleCaptureSystemAudio() { }

        public void CommitDraggedControlBarBounds(PixelRect draggedBounds) { }

        public void AlignControlBarAfterLayout(PixelRect actualBounds) { }

        public void HandleControlBarClosedExternally(RecordingControlBarWindow closedWindow) { }
    }
}
