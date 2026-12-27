using System.Windows;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class AudioRecordingSettingsSectionTests
{
    [Fact]
    public void RecordingSettingsSection_StandaloneAudioFormatHotkeyRecorderConflictRebindAndTabCancel_WorkEndToEnd()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            bool isRecordingGlobalFlag = false;
            List<RecordingPreferences> savedPrefs = [];
            List<HotkeyBinding?> appliedHotkeys = [];
            int rebindCalls = 0;

            AppSettingsSnapshot snapshot = new()
            {
                CaptureHotkey = HotkeyBinding.DefaultF1,
                IsCaptureHotkeyRegistered = true,
                HistoryPreferences = new HistoryPreferences
                {
                    OpenHistoryHotkey = HotkeyConfig.FromHotkeyBinding(HotkeyBinding.CtrlShiftH)
                },
                IsHistoryHotkeyRegistered = true,
                RecordingPreferences = new RecordingPreferences
                {
                    DefaultAudioOnlyFormat = RecordingFormat.M4a,
                    AudioRecordingHotkey = null
                },
                RecordingEnvironment = new RecordingEnvironmentSnapshot(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: true,
                    IsAacAvailable: true,
                    DiagnosticSummary: "H.264 + AAC 就绪"),
                IsAudioRecordingHotkeyRegistered = false,
                IsAudioRecordingHotkeyConflict = false
            };

            SettingsWindowBridge? bridge = null;
            bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => snapshot,
                TryApplyCaptureHotkey = _ => (true, "ok"),
                SetCaptureHotkeyRecordingMode = active => isRecordingGlobalFlag = active,
                SetIdleDestroyTimeout = _ => { },
                DestroyWarmWindowsNow = () => { },
                SetStartupEnabled = _ => (true, null),
                TogglePrivilegeMode = () => { },
                OpenConfigDirectory = () => { },
                UpdateQueuePreferences = _ => { },
                ShowQueueDock = () => { },
                ClearQueue = () => { },
                UpdateScrollingPreferences = _ => { },
                UpdatePinPreferences = _ => { },
                SavePinWorkspace = () => { },
                RestorePinWorkspace = () => { },
                ClearPinWorkspace = () => { },
                DockAllPins = () => { },
                UndockAllPins = () => { },
                DisableAllPinClickThrough = () => { },
                UpdatePrivacyPreferences = _ => { },
                UpdateRecordingPreferences = prefs =>
                {
                    savedPrefs.Add(prefs);
                    snapshot = snapshot with { RecordingPreferences = prefs };
                    bridge!.NotifyStateChanged();
                },
                TryApplyAudioRecordingHotkey = binding =>
                {
                    appliedHotkeys.Add(binding);
                    if (binding is null)
                    {
                        snapshot = snapshot with
                        {
                            RecordingPreferences = snapshot.RecordingPreferences with { AudioRecordingHotkey = null },
                            IsAudioRecordingHotkeyRegistered = false,
                            IsAudioRecordingHotkeyConflict = false
                        };
                        bridge!.NotifyStateChanged();
                        return (true, "已清除独立系统内录全局热键。");
                    }

                    bool simulateConflict = binding.Value.VirtualKey == 'K';
                    snapshot = snapshot with
                    {
                        RecordingPreferences = snapshot.RecordingPreferences with
                        {
                            AudioRecordingHotkey = HotkeyConfig.FromHotkeyBinding(binding.Value)
                        },
                        IsAudioRecordingHotkeyRegistered = !simulateConflict,
                        IsAudioRecordingHotkeyConflict = simulateConflict
                    };
                    bridge!.NotifyStateChanged();
                    return simulateConflict
                        ? (false, $"热键 {binding.Value.DisplayName} 已被占用")
                        : (true, $"已生效：系统内录全局热键已设为 {binding.Value.DisplayName}。");
                },
                TryRebindAudioRecordingHotkey = () =>
                {
                    rebindCalls++;
                    snapshot = snapshot with
                    {
                        IsAudioRecordingHotkeyRegistered = true,
                        IsAudioRecordingHotkeyConflict = false
                    };
                    bridge!.NotifyStateChanged();
                    return (true, "已成功重新注册。");
                }
            };

            SettingsWindow window = new(bridge, SettingsNavigationSection.Capture);
            try
            {
                window.Show();
                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                RecordingSettingsSection section = Assert.IsType<RecordingSettingsSection>(capture.RecordingSection);

                // 1. 默认格式 M4A，切换至 WAV 即时持久化
                Assert.True(section.AudioFormatM4aRadio.IsChecked);
                Assert.Equal("未绑定", section.AudioHotkeyBadgeText.Text);
                Assert.False(section.ClearAudioHotkeyButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, section.RebindAudioHotkeyButton.Visibility);

                section.AudioFormatWavRadio.IsChecked = true;
                Assert.Equal(RecordingFormat.Wav, savedPrefs[^1].DefaultAudioOnlyFormat);

                // 2. 点击「录制热键」-> 按下与历史热键冲突的 Ctrl+Shift+H -> 直接报错不调用 TryApply
                Click(section.RecordAudioHotkeyButton);
                Assert.True(section.IsRecordingAudioHotkey);
                Assert.True(isRecordingGlobalFlag);
                Assert.True(section.ProcessRecordedAudioKeyInput(Key.H, ModifierKeys.Control | ModifierKeys.Shift));
                Assert.False(section.IsRecordingAudioHotkey);
                Assert.False(isRecordingGlobalFlag);
                Assert.Empty(appliedHotkeys);
                Assert.Contains("本地历史热键", section.AudioHotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 3. 再次录制并模拟全局热键拦截 Ctrl+Alt+K -> 冲突态显示「注册冲突」与「重试注册」按钮
                Click(section.RecordAudioHotkeyButton);
                Assert.True(section.IsRecordingAudioHotkey);
                HotkeyBinding conflictKey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'K', "Ctrl+Alt+K");
                bridge.ForwardInterceptedGlobalHotkey(conflictKey);
                Assert.False(section.IsRecordingAudioHotkey);
                Assert.Equal("Ctrl+Alt+K", section.AudioHotkeyBadgeText.Text);
                Assert.Equal("注册冲突", section.AudioHotkeyStatusText.Text);
                Assert.Equal(Visibility.Visible, section.RebindAudioHotkeyButton.Visibility);
                Assert.True(section.ClearAudioHotkeyButton.IsEnabled);

                // 4. 点击「重试注册」-> 恢复已就绪态
                Click(section.RebindAudioHotkeyButton);
                Assert.Equal(1, rebindCalls);
                Assert.Equal("已就绪", section.AudioHotkeyStatusText.Text);
                Assert.Equal(Visibility.Collapsed, section.RebindAudioHotkeyButton.Visibility);

                // 5. 开启录制态后切换到 General 页 -> 自动取消录制态并关闭全局拦截标志，不干扰其他页签
                Click(section.RecordAudioHotkeyButton);
                Assert.True(section.IsRecordingAudioHotkey);
                Assert.True(isRecordingGlobalFlag);
                window.NavigateTo(SettingsNavigationSection.General);
                Assert.False(section.IsRecordingAudioHotkey);
                Assert.False(isRecordingGlobalFlag);

                // 6. 切回 Capture 页点击「清除热键」
                window.NavigateTo(SettingsNavigationSection.Capture);
                Click(section.ClearAudioHotkeyButton);
                Assert.Equal("未绑定", section.AudioHotkeyBadgeText.Text);
                Assert.Null(snapshot.RecordingPreferences.AudioRecordingHotkey);
                Assert.False(section.ClearAudioHotkeyButton.IsEnabled);
            }
            finally
            {
                window.Close();
            }

            Assert.False(isRecordingGlobalFlag);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }
}
