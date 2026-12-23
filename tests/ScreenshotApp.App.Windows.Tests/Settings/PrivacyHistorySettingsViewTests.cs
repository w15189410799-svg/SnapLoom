using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class PrivacyHistorySettingsViewTests
{
    [Fact]
    public void PrivacyAndHistoryTab_TitleSwitchesLimitsExcludedProcessesAndInlineClear_WorkEndToEnd()
    {
        RunOnStaThread(() =>
        {
            AppSettingsSnapshot snapshot = new()
            {
                AppVersion = "1.8.0",
                HistoryPreferences = new HistoryPreferences
                {
                    Enabled = true,
                    MaxItems = 100,
                    MaxTotalMegabytes = 150,
                    SkipSensitiveWindows = true,
                    ExcludedProcessNames = ["ExistingVault.exe"]
                },
                HistoryStats = new HistoryStats(TotalCount: 3, PinnedCount: 1, TotalBytes: 2 * 1024 * 1024 + 512 * 1024),
                HistoryDirectoryPath = @"C:\Users\Demo\AppData\Local\ScreenshotApp\history",
                HistoryRemainingPauseDuration = TimeSpan.FromMinutes(12)
            };

            List<HistoryPreferences> updatedHistoryPrefs = [];
            int openGalleryCount = 0;
            int openDirectoryCount = 0;
            int resumeCount = 0;
            int clearAllCount = 0;

            SettingsWindowBridge? bridge = null;
            bridge = CreateHistorySettingsBridge(
                getSnapshot: () => snapshot,
                updateHistoryPreferences: prefs =>
                {
                    updatedHistoryPrefs.Add(prefs);
                    snapshot = snapshot with { HistoryPreferences = prefs };
                    bridge!.NotifyStateChanged();
                },
                openHistoryGallery: () => openGalleryCount++,
                openHistoryDirectory: () => openDirectoryCount++,
                resumeHistoryRecording: () =>
                {
                    resumeCount++;
                    snapshot = snapshot with { HistoryRemainingPauseDuration = TimeSpan.Zero };
                    bridge!.NotifyStateChanged();
                },
                clearAllHistory: () =>
                {
                    clearAllCount++;
                    snapshot = snapshot with { HistoryStats = new HistoryStats(0, 0, 0L) };
                    bridge!.NotifyStateChanged();
                });

            SettingsWindow window = new(bridge, SettingsNavigationSection.Privacy);
            try
            {
                window.Show();

                // 1. 验证 7 页签导航与「隐私与历史」标题更新
                Assert.Equal(7, window.NavigationStack.Children.OfType<RadioButton>().Count());
                Assert.Equal("隐私与历史", window.PageTitleText.Text);
                Assert.Equal("v1.8.0", window.VersionBadgeText.Text);

                PrivacySettingsView privacy = Assert.IsType<PrivacySettingsView>(window.CurrentPrivacyView);
                HistorySettingsSection history = Assert.IsType<HistorySettingsSection>(privacy.HistorySection);

                // 2. 验证实时统计、暂停横幅与「立即恢复」
                Assert.Equal("3 条 · 2.5 MB", history.HistoryStatsSummaryText.Text);
                Assert.Equal("（收藏 1 条）", history.HistoryPinnedSummaryText.Text);
                Assert.Equal(Visibility.Visible, history.HistoryPauseBanner.Visibility);
                Assert.Contains("12", history.HistoryPauseRemainingText.Text, StringComparison.Ordinal);

                Click(history.ResumeHistoryButton);
                Assert.Equal(1, resumeCount);
                Assert.Equal(Visibility.Collapsed, history.HistoryPauseBanner.Visibility);
                Assert.Equal("已启用", history.HistoryStatusTagText.Text);

                // 3. 切换总开关 & 条数/空间上限分档
                history.HistoryEnabledToggle.IsChecked = false;
                Assert.False(updatedHistoryPrefs[^1].Enabled);
                Assert.Equal("已关闭", history.HistoryStatusTagText.Text);

                history.HistoryEnabledToggle.IsChecked = true;
                Assert.True(updatedHistoryPrefs[^1].Enabled);

                history.MaxItems50Radio.IsChecked = true;
                Assert.Equal(50, updatedHistoryPrefs[^1].MaxItems);

                history.MaxSize250Radio.IsChecked = true;
                Assert.Equal(250, updatedHistoryPrefs[^1].MaxTotalMegabytes);

                // 4. 敏感窗口总开关 + 自定义排除进程（路径剥离、回车添加、去重、逐项移除）
                history.SkipSensitiveWindowsToggle.IsChecked = false;
                Assert.False(updatedHistoryPrefs[^1].SkipSensitiveWindows);
                history.SkipSensitiveWindowsToggle.IsChecked = true;
                Assert.True(updatedHistoryPrefs[^1].SkipSensitiveWindows);

                PresentationSource source = PresentationSource.FromVisual(window)!;
                history.ExcludedProcessInputBox.Text = @"  C:\Program Files\Bank\MyBankApp.exe  ";
                KeyEventArgs enterArgs = new(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.KeyDownEvent
                };
                history.ExcludedProcessInputBox.RaiseEvent(enterArgs);
                Assert.True(enterArgs.Handled);
                Assert.Equal(["ExistingVault.exe", "MyBankApp.exe"], updatedHistoryPrefs[^1].ExcludedProcessNames);
                Assert.Equal(string.Empty, history.ExcludedProcessInputBox.Text);

                // 重复添加（忽略大小写）被拦截，不重复写配置
                int prefCountBeforeDuplicate = updatedHistoryPrefs.Count;
                history.ExcludedProcessInputBox.Text = "mybankapp.exe";
                Click(history.AddExcludedProcessButton);
                Assert.Equal(prefCountBeforeDuplicate, updatedHistoryPrefs.Count);
                Assert.Equal(Visibility.Visible, history.ExcludedProcessFeedbackText.Visibility);
                Assert.Contains("已在排除列表中", history.ExcludedProcessFeedbackText.Text, StringComparison.Ordinal);

                // 强制布局生成排除列表胶囊按钮并点击移除 MyBankApp.exe
                history.UpdateLayout();
                Button? removeBtn = FindButtonByTag(history.ExcludedProcessesItemsControl, "MyBankApp.exe");
                Assert.NotNull(removeBtn);
                Click(removeBtn!);
                Assert.Equal(["ExistingVault.exe"], updatedHistoryPrefs[^1].ExcludedProcessNames);

                // 5. 快捷动作：打开历史窗口 / 打开历史目录
                Click(history.OpenHistoryGalleryButton);
                Click(history.OpenHistoryDirectoryButton);
                Assert.Equal(1, openGalleryCount);
                Assert.Equal(1, openDirectoryCount);

                // 6. 就地内联二次确认一键焚毁（绝不弹模态框）
                Assert.Equal(Visibility.Collapsed, history.ClearAllConfirmPanel.Visibility);
                Click(history.ClearAllHistoryButton);
                Assert.Equal(Visibility.Visible, history.ClearAllConfirmPanel.Visibility);
                Assert.Equal(0, clearAllCount);

                // 点击取消折叠且不焚毁
                Click(history.CancelClearAllHistoryButton);
                Assert.Equal(Visibility.Collapsed, history.ClearAllConfirmPanel.Visibility);
                Assert.Equal(0, clearAllCount);

                // 再次点击并确认焚毁 -> 统计立即刷新为 0 条 · 0.0 MB，按钮自动禁用
                Click(history.ClearAllHistoryButton);
                Click(history.ConfirmClearAllHistoryButton);
                Assert.Equal(1, clearAllCount);
                Assert.Equal(Visibility.Collapsed, history.ClearAllConfirmPanel.Visibility);
                Assert.Equal("0 条 · 0.0 MB", history.HistoryStatsSummaryText.Text);
                Assert.Equal("（收藏 0 条）", history.HistoryPinnedSummaryText.Text);
                Assert.False(history.ClearAllHistoryButton.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    internal static SettingsWindowBridge CreateHistorySettingsBridge(
        Func<AppSettingsSnapshot> getSnapshot,
        Func<HotkeyBinding, (bool Succeeded, string Message)>? tryApplyCaptureHotkey = null,
        Action<bool>? setCaptureHotkeyRecordingMode = null,
        Action<HistoryPreferences>? updateHistoryPreferences = null,
        Func<HotkeyBinding?, (bool Succeeded, string Message)>? tryApplyHistoryHotkey = null,
        Func<(bool Succeeded, string Message)>? tryRebindHistoryHotkey = null,
        Action? openHistoryGallery = null,
        Action? openHistoryDirectory = null,
        Action? resumeHistoryRecording = null,
        Action? clearAllHistory = null)
    {
        return new SettingsWindowBridge
        {
            GetSnapshot = getSnapshot,
            TryApplyCaptureHotkey = tryApplyCaptureHotkey ?? (static _ => (true, "已生效")),
            SetCaptureHotkeyRecordingMode = setCaptureHotkeyRecordingMode,
            SetIdleDestroyTimeout = static _ => { },
            DestroyWarmWindowsNow = static () => { },
            SetStartupEnabled = static _ => (true, null),
            TogglePrivilegeMode = static () => { },
            OpenConfigDirectory = static () => { },
            UpdateQueuePreferences = static _ => { },
            ShowQueueDock = static () => { },
            ClearQueue = static () => { },
            UpdateScrollingPreferences = static _ => { },
            UpdatePinPreferences = static _ => { },
            SavePinWorkspace = static () => { },
            RestorePinWorkspace = static () => { },
            ClearPinWorkspace = static () => { },
            DockAllPins = static () => { },
            UndockAllPins = static () => { },
            DisableAllPinClickThrough = static () => { },
            UpdatePrivacyPreferences = static _ => { },
            UpdateHistoryPreferences = updateHistoryPreferences,
            TryApplyHistoryHotkey = tryApplyHistoryHotkey,
            TryRebindHistoryHotkey = tryRebindHistoryHotkey,
            OpenHistoryGallery = openHistoryGallery,
            OpenHistoryDirectory = openHistoryDirectory,
            ResumeHistoryRecording = resumeHistoryRecording,
            ClearAllHistory = clearAllHistory
        };
    }

    private static Button? FindButtonByTag(DependencyObject root, string expectedTag)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button &&
                button.Tag is string tag &&
                string.Equals(tag, expectedTag, StringComparison.OrdinalIgnoreCase))
            {
                return button;
            }

            Button? nested = FindButtonByTag(child, expectedTag);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
