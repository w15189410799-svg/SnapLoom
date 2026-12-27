using System.IO;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class AudioRecordingCoordinatorTests
{
    [Fact]
    public void AudioRecordingCoordinator_FullLifecycleLevelMeterAnchorAndPureFileDropDelivery()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("audio_coord_lifecycle");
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
                    DefaultAudioOnlyFormat = RecordingFormat.M4a,
                    MaxAudioDurationSeconds = 1800,
                    OutputDirectory = outputDir
                };

                List<RecordingPreferences> persistedPrefs = [];
                RecordingCompletedInfo? completed = null;
                int beforeCount = 0;
                int endedCount = 0;

                using AudioRecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    cursorPositionProvider: () => (500, 400),
                    dispatcher: dispatcher,
                    tempRootDirectory: Path.Combine(tempRoot, "work"),
                    clock: () => new DateTimeOffset(2026, 12, 27, 10, 30, 45, TimeSpan.FromHours(8)),
                    tryExcludeFromCapture: static (_, _) => true);

                coordinator.BeforeAudioRecordingSession += () => beforeCount++;
                coordinator.AudioRecordingSessionEnded += () => endedCount++;
                coordinator.PreferencesChanged += updated =>
                {
                    prefs = updated;
                    persistedPrefs.Add(updated);
                };
                coordinator.RecordingCompleted += info => completed = info;

                // 1. Idle -> Ready（默认在光标显示器工作区底部居中）
                Assert.True(coordinator.BeginReadySession());
                Assert.Equal(RecordingSessionState.Ready, coordinator.State);
                Assert.Equal(RecordingFormat.M4a, coordinator.SelectedFormat);
                Assert.Equal(1, beforeCount);

                AudioRecordingBarWindow bar = coordinator.BarWindow!;
                bar.UpdateLayout();
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect readyRect));
                Assert.True(readyRect.Bottom <= RecordingUiTestHelpers.Primary150.WorkAreaBounds.Bottom);

                // 2. Ready 态切换 WAV -> M4A，双向持久化 DefaultAudioOnlyFormat
                Assert.True(coordinator.SetFormat(RecordingFormat.Wav));
                Assert.Equal(RecordingFormat.Wav, prefs.DefaultAudioOnlyFormat);
                Assert.True(coordinator.SetFormat(RecordingFormat.M4a));
                Assert.Equal(RecordingFormat.M4a, prefs.DefaultAudioOnlyFormat);
                Assert.Equal(2, persistedPrefs.Count);

                // 3. Ready -> Recording：无 WGC（Region=default），左边缘原地锚定零位移
                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                Assert.Equal(RecordingSessionState.Recording, coordinator.State);
                Assert.NotNull(fakeClient.LastStartRequest);
                Assert.Equal(RecordingFormat.M4a, fakeClient.LastStartRequest!.Format);
                Assert.Equal(default, fakeClient.LastStartRequest.Region);
                Assert.True(fakeClient.LastStartRequest.CaptureSystemAudio);
                Assert.EndsWith(".m4a", fakeClient.LastStartRequest.OutputFilePath, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("SnapLoom_Audio_20261227_103045", fakeClient.LastStartRequest.OutputFilePath, StringComparison.Ordinal);

                bar.UpdateLayout();
                ((IAudioRecordingBarCallbacks)coordinator).AlignBarAfterLayout(
                    new PixelRect(readyRect.X, readyRect.Y, readyRect.Width + 90, readyRect.Height));
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect recordingRect));
                Assert.Equal(readyRect.X, recordingRect.X);
                Assert.Equal(readyRect.Y, recordingRect.Y);

                // 4. 20Hz AudioLevel 实时更新电平柱 + 热插拔静音保底弱提示
                fakeClient.EmitAudioLevel(1200, 0.55f, 0.85f, "系统音频设备已断开，已切换静音保底并尝试自动重连…");
                RecordingUiTestHelpers.PumpDispatcher(dispatcher);
                Assert.True(bar.GetLevelBarScaleY(3) > AudioRecordingBarWindow.IdleLevelBarScale + 0.30);
                Assert.True(bar.IsNoticeVisible);
                Assert.Contains("静音保底", bar.DisplayedNotice, StringComparison.Ordinal);

                // 5. Recording -> Encoding -> Idle：原地锚定、仅超屏最小夹紧、完成后写入纯 CF_HDROP 且销毁窗口
                Task stopTask = coordinator.StopRecordingAsync();
                Assert.Equal(RecordingSessionState.Encoding, coordinator.State);
                int overflowX = RecordingUiTestHelpers.Primary150.WorkAreaBounds.Right - 80;
                ((IAudioRecordingBarCallbacks)coordinator).AlignBarAfterLayout(
                    new PixelRect(overflowX, recordingRect.Y, 260, recordingRect.Height));
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(bar.WindowHandle, out PixelRect clampedRect));
                Assert.Equal(RecordingUiTestHelpers.Primary150.WorkAreaBounds.Right - 260, clampedRect.X);

                string expectedPath = fakeClient.LastStartRequest.OutputFilePath;
                File.WriteAllBytes(expectedPath, new byte[294_912]);
                fakeClient.EmitCompleted(elapsedMs: 18_000, bytes: 294_912);
                stopTask.GetAwaiter().GetResult();
                RecordingUiTestHelpers.PumpDispatcher(dispatcher);

                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
                Assert.Null(coordinator.BarWindow);
                Assert.Equal(1, endedCount);
                Assert.NotNull(completed);
                Assert.Equal(RecordingFormat.M4a, completed!.Format);
                Assert.Equal(0, completed.Width);
                Assert.Equal(0, completed.Height);
                Assert.Equal(18_000, completed.ElapsedMs);
                Assert.True(completed.CopiedToClipboard);
                Assert.Equal(0, clipboard.SetImageCalls);
                Assert.Equal(0, clipboard.SetImagePngCalls);
                Assert.NotNull(clipboard.LastFileDropList);
                Assert.Single(clipboard.LastFileDropList!);
                Assert.Equal(expectedPath, clipboard.LastFileDropList![0]);
                Assert.Equal(0, GdiResourceTracker.LiveDIBs);
                Assert.False(MediaResourceTracker.HasAnyLiveResources);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public void AudioRecordingCoordinator_MissingMediaFeaturePackBlocksM4aAndAllowsImmediateWavFallback()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("audio_coord_mfp_wav");
        string outputDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                FakeRecordingSessionClient fakeClient = new() { AutoCompleteOnStop = true };
                RecordingPreferences prefs = new()
                {
                    DefaultAudioOnlyFormat = RecordingFormat.M4a,
                    OutputDirectory = outputDir
                };

                using AudioRecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => prefs,
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.MissingMediaPackProbe,
                    cursorPositionProvider: () => (300, 300),
                    dispatcher: dispatcher,
                    tempRootDirectory: Path.Combine(tempRoot, "work"),
                    tryExcludeFromCapture: static (_, _) => true);
                coordinator.PreferencesChanged += updated => prefs = updated;

                Assert.True(coordinator.BeginReadySession());
                AudioRecordingBarWindow bar = coordinator.BarWindow!;

                // 缺 MFP 时 M4A 不可录，显示警告与「改用 WAV」快捷按钮
                Assert.False(bar.StartAudioRecordButtonControl.IsEnabled);
                Assert.True(bar.IsNoticeVisible);
                Assert.True(bar.IsSwitchToWavNoticeVisible);
                Assert.False(coordinator.StartRecordingAsync().GetAwaiter().GetResult());

                // 切 WAV 后立即可录且正常结束
                Assert.True(coordinator.SetFormat(RecordingFormat.Wav));
                Assert.True(bar.StartAudioRecordButtonControl.IsEnabled);
                Assert.False(bar.IsSwitchToWavNoticeVisible);
                Assert.Equal(RecordingFormat.Wav, prefs.DefaultAudioOnlyFormat);

                Assert.True(coordinator.StartRecordingAsync().GetAwaiter().GetResult());
                Assert.Equal(RecordingFormat.Wav, fakeClient.LastStartRequest!.Format);
                Assert.EndsWith(".wav", fakeClient.LastStartRequest.OutputFilePath, StringComparison.OrdinalIgnoreCase);

                coordinator.StopRecordingAsync().GetAwaiter().GetResult();
                RecordingUiTestHelpers.PumpDispatcher(dispatcher);
                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public void AudioRecordingCoordinator_EnforcesMutualExclusionGuardHotkeyToggleAndCleanCancel()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("audio_coord_guard_cancel");
        string outputDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(outputDir);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
            {
                FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
                RecordingFakeClipboardService clipboard = new();
                FakeRecordingSessionClient fakeClient = new() { AutoCompleteOnStop = false };
                bool otherSessionActive = true;
                int cancelledCount = 0;

                using AudioRecordingSessionCoordinator coordinator = new(
                    monitors,
                    clipboard,
                    () => new RecordingPreferences { DefaultAudioOnlyFormat = RecordingFormat.Wav, OutputDirectory = outputDir },
                    () => new ExportPreferences(),
                    clientFactory: () => fakeClient,
                    mediaFoundationProbe: () => RecordingUiTestHelpers.HealthyMediaProbe,
                    cursorPositionProvider: () => (400, 400),
                    dispatcher: dispatcher,
                    tempRootDirectory: Path.Combine(tempRoot, "work"),
                    tryExcludeFromCapture: static (_, _) => true);
                coordinator.CanStartSessionGuard = () => !otherSessionActive;
                coordinator.SessionCancelled += () => cancelledCount++;

                // 1. 四向互斥：其他会话（截屏/长截图/区域录屏）活跃时严禁启动
                Assert.False(coordinator.BeginReadySession());
                Assert.False(coordinator.HandleHotkeyToggle());
                Assert.Equal(RecordingSessionState.Idle, coordinator.State);

                // 2. 释放互斥后热键三连：Idle -> Ready -> Recording -> 取消清理临时目录与半成品
                otherSessionActive = false;
                Assert.True(coordinator.HandleHotkeyToggle());
                Assert.Equal(RecordingSessionState.Ready, coordinator.State);

                Assert.True(coordinator.HandleHotkeyToggle());
                RecordingUiTestHelpers.PumpDispatcher(dispatcher);
                Assert.Equal(RecordingSessionState.Recording, coordinator.State);

                string? tempDir = coordinator.ActiveTempDirectoryForTesting;
                string? partialPath = coordinator.ActiveOutputFilePathForTesting;
                Assert.False(string.IsNullOrWhiteSpace(tempDir));
                Assert.False(string.IsNullOrWhiteSpace(partialPath));
                File.WriteAllBytes(partialPath!, [1, 2, 3, 4]);

                coordinator.CancelSessionAsync().GetAwaiter().GetResult();
                RecordingUiTestHelpers.PumpDispatcher(dispatcher);

                Assert.Equal(RecordingSessionState.Idle, coordinator.State);
                Assert.Equal(1, cancelledCount);
                Assert.False(File.Exists(partialPath!));
                Assert.False(Directory.Exists(tempDir!));
                Assert.Equal(0, GdiResourceTracker.LiveDIBs);
                Assert.False(MediaResourceTracker.HasAnyLiveResources);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }
}
