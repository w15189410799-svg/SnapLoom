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

    private sealed class StubCallbacks : IRecordingControlBarCallbacks
    {
        public void RequestStartRecording() { }

        public void RequestStopRecording() { }

        public void RequestCancelSession() { }

        public void RequestSwitchFormat(RecordingFormat format) { }

        public void RequestToggleCaptureCursor() { }

        public void CommitDraggedControlBarBounds(PixelRect draggedBounds) { }

        public void AlignControlBarAfterLayout(PixelRect actualBounds) { }

        public void HandleControlBarClosedExternally(RecordingControlBarWindow closedWindow) { }
    }
}
