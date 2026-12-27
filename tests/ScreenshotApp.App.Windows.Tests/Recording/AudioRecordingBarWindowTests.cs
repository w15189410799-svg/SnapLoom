using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class AudioRecordingBarWindowTests
{
    [Fact]
    public void AudioRecordingBar_PrimaryButtonsShareIdenticalLeftSlotWidthAndCharcoalTheme()
    {
        RecordingUiTestHelpers.RunOnStaThread(_ =>
        {
            StubAudioBarCallbacks callbacks = new();
            AudioRecordingBarWindow bar = new(callbacks, static (_, _) => true);
            try
            {
                // 1. 预备态「开始内录」与录制态「停止内录」严格锁定在各自控制行第 0 位且尺寸/左边距完全一致
                Assert.Same(bar.StartAudioRecordButtonControl, bar.ReadyControlsPanelControl.Children[0]);
                Assert.Same(bar.StopAudioRecordButtonControl, bar.RecordingControlsPanelControl.Children[0]);
                Assert.Equal("● 开始内录", bar.StartAudioRecordButtonControl.Content as string);
                Assert.Equal("■ 停止内录", bar.StopAudioRecordButtonControl.Content as string);

                Assert.Equal(96.0, bar.StartAudioRecordButtonControl.Width);
                Assert.Equal(bar.StartAudioRecordButtonControl.Width, bar.StopAudioRecordButtonControl.Width);
                Assert.Equal(26.0, bar.StartAudioRecordButtonControl.Height);
                Assert.Equal(bar.StartAudioRecordButtonControl.Height, bar.StopAudioRecordButtonControl.Height);
                Assert.Equal(0.0, bar.StartAudioRecordButtonControl.Margin.Left);
                Assert.Equal(bar.StartAudioRecordButtonControl.Margin.Left, bar.StopAudioRecordButtonControl.Margin.Left);

                // 2. Antigravity 中性炭黑视觉一致性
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
    public void AudioRecordingBar_AppliesStealthStylesSmoothsAudioLevelsResetsOnCloseAndSupportsQuickWavFallback()
    {
        RecordingUiTestHelpers.RunOnStaThread(_ =>
        {
            List<(nint Hwnd, bool Exclude)> excludeCalls = [];
            StubAudioBarCallbacks callbacks = new();
            AudioRecordingBarWindow bar = new(
                callbacks,
                tryExcludeFromCapture: (hwnd, exclude) =>
                {
                    excludeCalls.Add((hwnd, exclude));
                    return true;
                });

            try
            {
                // 1. 缺 MFP 时显示警告与「改用 WAV」快捷按钮，禁用开始按钮
                bar.UpdateSnapshot(new AudioRecordingBarSnapshot(
                    State: RecordingSessionState.Ready,
                    Format: RecordingFormat.M4a,
                    ElapsedMs: 0,
                    EncodingPercent: 0,
                    MissingMediaFeaturePack: true,
                    IsAacAvailable: false,
                    NoticeText: "当前系统缺少 Windows 媒体功能包，暂无法录 M4A，可一键改用无损 WAV。",
                    IsNoticeWarning: true,
                    CanStartRecording: false,
                    ShowSwitchToWavAction: true));
                bar.PresentNoActivate(new PixelRect(600, 900, 320, 64));

                Assert.NotEqual(nint.Zero, bar.WindowHandle);
                Assert.True(bar.HasNoActivateToolWindowStyle);
                Assert.True(bar.IsExcludedFromCapture);
                Assert.Contains(excludeCalls, c => c.Hwnd == bar.WindowHandle && c.Exclude);
                Assert.True(bar.IsReadyPanelVisible);
                Assert.False(bar.StartAudioRecordButtonControl.IsEnabled);
                Assert.True(bar.IsNoticeVisible);
                Assert.True(bar.IsSwitchToWavNoticeVisible);

                // 点击「改用 WAV」快捷按钮触发回调
                bar.SwitchToWavNoticeButtonControl.RaiseEvent(
                    new RoutedEventArgs(Button.ClickEvent, bar.SwitchToWavNoticeButtonControl));
                Assert.Equal(RecordingFormat.Wav, callbacks.LastSwitchedFormat);

                // 2. 进入录制态并验证 20Hz 电平柱上升、温和下落平滑与编码态归零
                bar.UpdateSnapshot(new AudioRecordingBarSnapshot(
                    State: RecordingSessionState.Recording,
                    Format: RecordingFormat.Wav,
                    ElapsedMs: 18_000,
                    EncodingPercent: 0,
                    MissingMediaFeaturePack: true,
                    IsAacAvailable: false,
                    NoticeText: null,
                    IsNoticeWarning: false,
                    CanStartRecording: true,
                    ShowSwitchToWavAction: false));

                Assert.True(bar.IsRecordingPanelVisible);
                Assert.Equal("00:18", bar.DisplayedTimer);
                Assert.Equal("WAV", bar.DisplayedRecordingFormat);
                Assert.Equal(8, bar.LevelBarCount);

                bar.UpdateAudioLevel(rms: 0.65f, peak: 0.90f);
                double peakCenterScale = bar.GetLevelBarScaleY(3);
                Assert.True(peakCenterScale > AudioRecordingBarWindow.IdleLevelBarScale + 0.35);

                // 静音输入后应温和下落，而不是单帧生硬掉回基线
                bar.UpdateAudioLevel(rms: 0f, peak: 0f);
                double afterOneDecay = bar.GetLevelBarScaleY(3);
                Assert.True(afterOneDecay < peakCenterScale);
                Assert.True(afterOneDecay > AudioRecordingBarWindow.IdleLevelBarScale + 0.15);

                // 离开录制态进入编码态自动归零电平柱
                bar.UpdateSnapshot(new AudioRecordingBarSnapshot(
                    State: RecordingSessionState.Encoding,
                    Format: RecordingFormat.Wav,
                    ElapsedMs: 18_000,
                    EncodingPercent: 50,
                    MissingMediaFeaturePack: true,
                    IsAacAvailable: false,
                    NoticeText: null,
                    IsNoticeWarning: false,
                    CanStartRecording: false,
                    ShowSwitchToWavAction: false));

                Assert.True(bar.IsEncodingPanelVisible);
                Assert.Equal("正在保存 WAV 50%...", bar.DisplayedEncodingStatus);
                for (int i = 0; i < bar.LevelBarCount; i++)
                {
                    Assert.Equal(AudioRecordingBarWindow.IdleLevelBarScale, bar.GetLevelBarScaleY(i), precision: 3);
                }
            }
            finally
            {
                bar.CloseForDisposal();
            }

            // 3. 关窗后所有电平柱归零，无原生资源泄漏
            for (int i = 0; i < bar.LevelBarCount; i++)
            {
                Assert.Equal(AudioRecordingBarWindow.IdleLevelBarScale, bar.GetLevelBarScaleY(i), precision: 3);
            }

            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    private sealed class StubAudioBarCallbacks : IAudioRecordingBarCallbacks
    {
        public RecordingFormat? LastSwitchedFormat { get; private set; }

        public void RequestStartRecording() { }

        public void RequestStopRecording() { }

        public void RequestCancelSession() { }

        public void RequestSwitchFormat(RecordingFormat format) => LastSwitchedFormat = format;

        public void CommitDraggedBarBounds(PixelRect draggedBounds) { }

        public void AlignBarAfterLayout(PixelRect actualBounds) { }

        public void HandleBarClosedExternally(AudioRecordingBarWindow closedWindow) { }
    }
}
