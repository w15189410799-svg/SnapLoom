using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class AudioCompletionToastAndTrayTests
{
    [Fact]
    public void CompletionToast_AdaptsM4aAndWavBadgeTitleMetricsAndActionsWithoutBreakingMp4()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("audio_toast");
        string m4aPath = Path.Combine(tempRoot, "SnapLoom_Audio_20261227_103045.m4a");
        string wavPath = Path.Combine(tempRoot, "SnapLoom_Audio_20261227_103100.wav");
        string mp4Path = Path.Combine(tempRoot, "SnapLoom_Rec_20261227_103110.mp4");
        File.WriteAllBytes(m4aPath, new byte[294_912]);
        File.WriteAllBytes(wavPath, new byte[1_572_864]);
        File.WriteAllBytes(mp4Path, new byte[2048]);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(_ =>
            {
                List<string> copiedPaths = [];
                List<string> copiedFiles = [];

                // 1. M4A 完成胶囊：徽章 M4A、标题「系统内录已完成」、摘要「00:18 · 288 KB」（不含 0×0 / 0fps）
                RecordingCompletedInfo m4aInfo = new(
                    OutputFilePath: m4aPath,
                    Format: RecordingFormat.M4a,
                    Width: 0,
                    Height: 0,
                    ElapsedMs: 18_000,
                    FileSizeBytes: 294_912,
                    UsedHardwareEncoder: false,
                    CopiedToClipboard: true,
                    SourceWindowTitle: string.Empty,
                    SourceProcessName: string.Empty,
                    TargetMonitor: RecordingUiTestHelpers.Primary150);

                RecordingCompletionToastWindow m4aToast = new(
                    m4aInfo,
                    copyFileAction: p => { copiedFiles.Add(p); return true; },
                    openLocationAction: _ => { },
                    copyPathAction: p => { copiedPaths.Add(p); return true; });
                try
                {
                    m4aToast.PresentNoActivate(new PixelRect(1400, 860, 360, 140));
                    Assert.Equal("M4A", m4aToast.DisplayedFormatBadge);
                    Assert.Equal("系统内录已完成", m4aToast.DisplayedTitle);
                    Assert.Equal("00:18 · 288 KB", m4aToast.DisplayedMetrics);
                    Assert.DoesNotContain("0×0", m4aToast.DisplayedMetrics, StringComparison.Ordinal);
                    Assert.DoesNotContain("fps", m4aToast.DisplayedMetrics, StringComparison.OrdinalIgnoreCase);

                    m4aToast.CopyPathButtonControl.RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent, m4aToast.CopyPathButtonControl));
                    m4aToast.CopyFileButtonControl.RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent, m4aToast.CopyFileButtonControl));
                    Assert.Equal([m4aPath], copiedPaths);
                    Assert.Equal([m4aPath], copiedFiles);
                }
                finally
                {
                    m4aToast.CloseToast();
                }

                // 2. WAV 完成胶囊：徽章 WAV、标题「系统内录已完成」、摘要「01:05 · 1.50 MB」
                RecordingCompletedInfo wavInfo = m4aInfo with
                {
                    OutputFilePath = wavPath,
                    Format = RecordingFormat.Wav,
                    ElapsedMs = 65_000,
                    FileSizeBytes = 1_572_864
                };
                RecordingCompletionToastWindow wavToast = new(
                    wavInfo,
                    copyFileAction: _ => true,
                    openLocationAction: _ => { },
                    copyPathAction: _ => true);
                try
                {
                    wavToast.PresentNoActivate(new PixelRect(1400, 860, 360, 140));
                    Assert.Equal("WAV", wavToast.DisplayedFormatBadge);
                    Assert.Equal("系统内录已完成", wavToast.DisplayedTitle);
                    Assert.Equal("01:05 · 1.50 MB", wavToast.DisplayedMetrics);
                }
                finally
                {
                    wavToast.CloseToast();
                }

                // 3. MP4 保持「录屏已完成」标题与既有指标格式
                RecordingCompletedInfo mp4Info = m4aInfo with
                {
                    OutputFilePath = mp4Path,
                    Format = RecordingFormat.Mp4,
                    Width = 800,
                    Height = 600,
                    ElapsedMs = 4200,
                    FileSizeBytes = 512_000
                };
                RecordingCompletionToastWindow mp4Toast = new(
                    mp4Info,
                    copyFileAction: _ => true,
                    openLocationAction: _ => { });
                try
                {
                    mp4Toast.PresentNoActivate(new PixelRect(1400, 860, 360, 140));
                    Assert.Equal("MP4", mp4Toast.DisplayedFormatBadge);
                    Assert.Equal("录屏已完成", mp4Toast.DisplayedTitle);
                    Assert.Equal("4.2s · 500 KB", mp4Toast.DisplayedMetrics);
                }
                finally
                {
                    mp4Toast.CloseToast();
                }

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
    public void AudioRecordingHotkeyController_SupportsToggleConflictRollbackRebindAndSessionGuard()
    {
        HotkeyBinding captureKey = HotkeyBinding.DefaultF1;
        HotkeyBinding historyKey = HotkeyBinding.CtrlShiftH;
        HotkeyBinding audioA = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'A', "Ctrl+Alt+A");
        HotkeyBinding audioB = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'S', "Ctrl+Alt+S");

        bool otherSessionActive = false;
        bool failNextAudioB = true;
        int toggleCalls = 0;
        HotkeyConfig? persisted = null;
        int notifyCount = 0;

        using AudioRecordingHotkeyController controller = new(
            hotkeyServiceProvider: () => null,
            captureHotkeyProvider: () => captureKey,
            historyHotkeyProvider: () => historyKey,
            tryForwardRecordedHotkey: _ => false,
            isOtherSessionActive: () => otherSessionActive,
            triggerAudioRecordingToggle: () => toggleCalls++,
            persistAudioRecordingHotkey: cfg => persisted = cfg,
            notifyStateChanged: () => notifyCount++,
            customRegistrar: (mods, vk, _, _) =>
            {
                if (failNextAudioB && mods == audioB.Modifiers && vk == audioB.VirtualKey)
                {
                    throw new HotkeyRegistrationException(mods, vk, win32ErrorCode: 1409, isConflict: true, message: "conflict");
                }

                return new DummyDisposable();
            });

        // 1. 绑定与历史热键冲突 -> 直接拦截不注册
        (bool conflictHistOk, string conflictHistMsg) = controller.TryApply(historyKey);
        Assert.False(conflictHistOk);
        Assert.Contains("本地历史热键", conflictHistMsg, StringComparison.Ordinal);

        // 2. 绑定合法热键 Ctrl+Alt+A -> 成功并持久化
        (bool okA, _) = controller.TryApply(audioA);
        Assert.True(okA);
        Assert.True(controller.IsRegistered);
        Assert.Equal("Ctrl+Alt+A", persisted?.DisplayName);

        // 3. 触发热键：空闲时执行 toggle；其他会话活跃时静默忽略
        controller.HandleHotkeyTriggered();
        Assert.Equal(1, toggleCalls);
        otherSessionActive = true;
        controller.HandleHotkeyTriggered();
        Assert.Equal(1, toggleCalls);
        otherSessionActive = false;

        // 4. 改绑冲突热键 Ctrl+Alt+S -> 自动回滚保留原热键 Ctrl+Alt+A
        (bool okB, string msgB) = controller.TryApply(audioB);
        Assert.False(okB);
        Assert.Contains("已保留原热键 Ctrl+Alt+A", msgB, StringComparison.Ordinal);
        Assert.True(controller.IsRegistered);
        Assert.Equal("Ctrl+Alt+A", controller.CurrentBinding?.DisplayName);

        // 5. 启动冲突降级 -> 释放占用后原地 TryRebind 成功
        controller.InitializeFromConfig(HotkeyConfig.FromHotkeyBinding(audioB));
        Assert.True(controller.IsConflict);
        failNextAudioB = false;
        (bool rebindOk, _) = controller.TryRebind();
        Assert.True(rebindOk);
        Assert.True(controller.IsRegistered);
        Assert.Equal("Ctrl+Alt+S", persisted?.DisplayName);

        // 6. 清除热键
        (bool clearOk, _) = controller.TryApply(null);
        Assert.True(clearOk);
        Assert.Null(controller.CurrentBinding);
        Assert.Null(persisted);
        Assert.True(notifyCount > 0);
    }

    [Fact]
    public void AudioRecordingTrayMenuItems_ExposeIdleEntryAndActiveStopCancelControls()
    {
        HotkeyBinding hotkey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'A', "Ctrl+Alt+A");

        // 1. 空闲态：展示「录制系统声音」（带音量图标、零 DwmFlush 等待、携带热键文案）
        IReadOnlyList<TrayMenuItem> idleItems = App.CreateAudioRecordingTrayMenuItems(
            RecordingSessionState.Idle,
            hotkey,
            HotkeyBindState.Bound,
            onStartAudioRecording: static () => { },
            onStopAudioRecording: static () => { },
            onCancelAudioRecording: static () => { });
        TrayMenuItem idleEntry = Assert.Single(idleItems);
        Assert.Equal("录制系统声音", idleEntry.Text);
        Assert.Equal("IconVolumeOnGeometry", idleEntry.IconKey);
        Assert.Equal("Ctrl+Alt+A", idleEntry.ShortcutText);
        Assert.False(idleEntry.RequiresDwmFlushBeforeInvoke);

        // 2. 录制态：展示「停止系统内录」与危险色「取消系统内录」，并置顶于完整托盘菜单
        IReadOnlyList<TrayMenuItem> recordingItems = App.CreateAudioRecordingTrayMenuItems(
            RecordingSessionState.Recording,
            hotkey,
            HotkeyBindState.Bound,
            onStartAudioRecording: static () => { },
            onStopAudioRecording: static () => { },
            onCancelAudioRecording: static () => { });
        Assert.Equal(2, recordingItems.Count);
        Assert.Equal("停止系统内录", recordingItems[0].Text);
        Assert.Equal("取消系统内录", recordingItems[1].Text);
        Assert.True(recordingItems[1].IsDanger);

        List<TrayMenuItem> fullMenu = App.CreateSlimTrayMenuItems(
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Bound,
            livePinItems: [],
            queuedItems: 0,
            pinWorkspaceItem: TrayMenuItem.SubMenu("贴图工作台", []),
            ocrItem: TrayMenuItem.SubMenu("OCR", []),
            privilegeItem: TrayMenuItem.Command("管理员模式重启", static () => { }),
            onTriggerCapture: static () => { },
            onPinFromClipboard: static () => { },
            onRebindPinHotkey: static () => { },
            onShowQueueDock: static () => { },
            onClearQueue: static () => { },
            onOpenSettings: static () => { },
            onExit: static () => { },
            audioRecordingItems: recordingItems);
        Assert.Equal("停止系统内录", fullMenu[0].Text);
        Assert.Equal("取消系统内录", fullMenu[1].Text);
        Assert.True(fullMenu[2].IsSeparator);

        // 3. Ready / Encoding 态：仅展示「取消系统内录」
        IReadOnlyList<TrayMenuItem> readyItems = App.CreateAudioRecordingTrayMenuItems(
            RecordingSessionState.Ready,
            hotkey,
            HotkeyBindState.Bound,
            onStartAudioRecording: static () => { },
            onStopAudioRecording: static () => { },
            onCancelAudioRecording: static () => { });
        Assert.Single(readyItems);
        Assert.Equal("取消系统内录", readyItems[0].Text);
    }

    private sealed class DummyDisposable : IDisposable
    {
        public void Dispose() { }
    }
}
