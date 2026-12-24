using System.Windows;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class SettingsWindowCallbacksAndTrayTests
{
    [Fact]
    public void SettingsWindow_CapturePinboardAndPrivacyPages_DispatchAllCallbacksAccurately()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                CurrentQueueCount = 2,
                ActivePinCount = 4,
                DockedPinCount = 1,
                ClickThroughPinCount = 2,
                SavedSnapshotPinCount = 3
            });

            SettingsWindow window = new(host.Bridge);
            try
            {
                window.Show();

                // 1. 连拍与长截图页签
                window.NavigateTo(SettingsNavigationSection.Capture);
                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);

                capture.LayoutHorizontalRadio.IsChecked = true;
                Assert.Equal(CollageLayout.Horizontal, host.LastQueuePreferences?.CollageLayout);

                capture.StepBadgesToggle.IsChecked = false;
                Assert.False(host.LastQueuePreferences?.ShowCollageStepBadges);

                capture.PathAtMentionRadio.IsChecked = true;
                Assert.Equal(AiPathFormatMode.AtMention, host.LastQueuePreferences?.PathFormatMode);

                capture.AutoClearQueueToggle.IsChecked = true;
                Assert.True(host.LastQueuePreferences?.ClearQueueAfterDelivery);

                Click(capture.ShowQueueDockButton);
                Click(capture.ClearQueueButton);
                Assert.Equal(1, host.ShowQueueDockCount);
                Assert.Equal(1, host.ClearQueueCount);

                capture.ScrollSlowRadio.IsChecked = true;
                Assert.Equal(AutoScrollSpeedPreset.Slow, host.LastScrollingPreferences?.SpeedPreset);
                Assert.Contains("慢速", capture.ScrollSpeedSceneTitleText.Text, StringComparison.Ordinal);

                capture.ScrollFastRadio.IsChecked = true;
                Assert.Equal(AutoScrollSpeedPreset.Fast, host.LastScrollingPreferences?.SpeedPreset);
                Assert.Contains("快速", capture.ScrollSpeedSceneTitleText.Text, StringComparison.Ordinal);

                // 2. 活贴图与工作台页签
                window.NavigateTo(SettingsNavigationSection.Pinboard);
                PinboardSettingsView pinboard = Assert.IsType<PinboardSettingsView>(window.CurrentPinboardView);

                pinboard.AutoSaveWorkspaceToggle.IsChecked = true;
                Assert.True(host.LastPinPreferences?.AutoSaveWorkspaceOnExit);

                Click(pinboard.DockAllPinsButton);
                Click(pinboard.UndockAllPinsButton);
                Click(pinboard.DisableClickThroughButton);
                Click(pinboard.SaveWorkspaceButton);
                Click(pinboard.RestoreWorkspaceButton);
                Click(pinboard.ClearWorkspaceButton);

                Assert.Equal(1, host.DockAllPinsCount);
                Assert.Equal(1, host.UndockAllPinsCount);
                Assert.Equal(1, host.DisableClickThroughCount);
                Assert.Equal(1, host.SaveWorkspaceCount);
                Assert.Equal(1, host.RestoreWorkspaceCount);
                Assert.Equal(1, host.ClearWorkspaceCount);

                // 3. 智能脱敏与隐私页签（6 项独立开关）
                window.NavigateTo(SettingsNavigationSection.Privacy);
                PrivacySettingsView privacy = Assert.IsType<PrivacySettingsView>(window.CurrentPrivacyView);

                privacy.ApiKeyToggle.IsChecked = false;
                Assert.False(host.LastPrivacyPreferences?.DetectApiKeyOrToken);

                privacy.EmailToggle.IsChecked = false;
                Assert.False(host.LastPrivacyPreferences?.DetectEmail);

                privacy.PhoneToggle.IsChecked = false;
                Assert.False(host.LastPrivacyPreferences?.DetectPhoneNumber);

                privacy.IpToggle.IsChecked = false;
                Assert.False(host.LastPrivacyPreferences?.DetectIpAddress);

                privacy.IdCardToggle.IsChecked = false;
                Assert.False(host.LastPrivacyPreferences?.DetectIdCard);

                privacy.AccountAndServerToggle.IsChecked = true;
                Assert.True(host.LastPrivacyPreferences?.DetectAccountAndServerFields);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_ExternalStateChangedRefreshesLiveAndCloseUnsubscribesAndResetsRecording()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                CurrentQueueCount = 1,
                ActivePinCount = 1,
                DockedPinCount = 0,
                ClickThroughPinCount = 0,
                SavedSnapshotPinCount = 0
            });

            SettingsWindow window = new(host.Bridge);
            window.Show();
            Assert.True(host.Bridge.HasStateChangedSubscribers);

            window.NavigateTo(SettingsNavigationSection.Pinboard);
            PinboardSettingsView pinboard = Assert.IsType<PinboardSettingsView>(window.CurrentPinboardView);
            Assert.Equal("1", pinboard.ActivePinCountText.Text);
            Assert.False(pinboard.UndockAllPinsButton.IsEnabled);

            // 外部状态变更 -> 触发 StateChanged 实时刷新 UI 计数与按钮启用态
            host.Snapshot = host.Snapshot with
            {
                ActivePinCount = 6,
                DockedPinCount = 3,
                ClickThroughPinCount = 2,
                SavedSnapshotPinCount = 5
            };
            host.Bridge.NotifyStateChanged();

            Assert.Equal("6", pinboard.ActivePinCountText.Text);
            Assert.Equal("3", pinboard.DockedPinCountText.Text);
            Assert.Equal("2", pinboard.ClickThroughPinCountText.Text);
            Assert.Equal("5", pinboard.SavedSnapshotPinCountText.Text);
            Assert.True(pinboard.UndockAllPinsButton.IsEnabled);
            Assert.True(pinboard.DisableClickThroughButton.IsEnabled);

            // 切回常规页并进入热键录制态，直接关窗 -> 必须强制复位录制态为 false 并彻底取消事件订阅
            window.NavigateTo(SettingsNavigationSection.General);
            GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);
            Click(general.RecordHotkeyButton);
            Assert.True(general.IsRecordingHotkey);
            Assert.True(host.RecordingModeChanges[^1]);

            window.Close();

            Assert.False(host.Bridge.HasStateChangedSubscribers);
            Assert.False(host.Bridge.HasRecordedGlobalHotkeySubscribers);
            Assert.False(host.RecordingModeChanges[^1]);

            int readsAfterClose = host.SnapshotReadCount;
            host.Bridge.NotifyStateChanged();
            Assert.Equal(readsAfterClose, host.SnapshotReadCount);
        });
    }

    [Fact]
    public void SettingsWindow_HotkeyRecorder_ForwardsInterceptedGlobalHotkeysRejectsAltF4AndResetsModifierPromptOnKeyUp()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                CaptureHotkey = HotkeyBinding.DefaultF1,
                IsCaptureHotkeyRegistered = true
            });

            SettingsWindow window = new(host.Bridge);
            try
            {
                window.Show();
                Assert.True(host.Bridge.HasRecordedGlobalHotkeySubscribers);
                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);

                // 1. 修饰键按下与松开：实时刷新并在全部松开后复位默认提示文案
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                Assert.Equal("请按下组合键 · Esc 取消", general.RecordHotkeyButton.Content);

                Assert.True(general.ProcessRecordedKeyInput(Key.LeftCtrl, ModifierKeys.Control));
                Assert.Equal("Ctrl+... · Esc 取消", general.RecordHotkeyButton.Content);

                Assert.True(general.ProcessRecordedKeyInput(Key.LeftShift, ModifierKeys.Control | ModifierKeys.Shift));
                Assert.Equal("Ctrl+Shift+... · Esc 取消", general.RecordHotkeyButton.Content);

                Assert.True(general.ProcessRecordedKeyUp(Key.LeftShift, ModifierKeys.Control));
                Assert.True(general.IsRecordingHotkey);
                Assert.Equal("Ctrl+... · Esc 取消", general.RecordHotkeyButton.Content);

                Assert.True(general.ProcessRecordedKeyUp(Key.LeftCtrl, ModifierKeys.None));
                Assert.True(general.IsRecordingHotkey);
                Assert.Equal("请按下组合键 · Esc 取消", general.RecordHotkeyButton.Content);

                // 2. 录制态按 Alt+F4：必须被拦截，不能写入/注册系统关窗快捷键
                Assert.True(general.ProcessRecordedKeyInput(Key.F4, ModifierKeys.Alt));
                Assert.False(general.IsRecordingHotkey);
                Assert.False(host.RecordingModeChanges[^1]);
                Assert.Empty(host.AppliedHotkeys);
                Assert.Equal(Visibility.Visible, general.HotkeyFeedbackBorder.Visibility);
                Assert.Contains("Alt+F4", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 3. 录制态按下当前已注册的截屏热键（WM_HOTKEY 路径）：转发至设置窗并沿用当前热键不卡死
                Click(general.RecordHotkeyButton);
                Assert.True(App.TryInterceptGlobalHotkeyDuringRecording(isRecording: true, HotkeyBinding.DefaultF1, host.Bridge));
                Assert.False(general.IsRecordingHotkey);
                Assert.False(host.RecordingModeChanges[^1]);
                Assert.Empty(host.AppliedHotkeys);
                Assert.Contains("F1", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 4. 录制态按下内置贴图热键 F3 / Shift+F3 / Alt+F3（WM_HOTKEY 路径）：全部拦截转发并弹出内置冲突红框提示
                HotkeyBinding[] builtinPinHotkeys =
                [
                    HotkeyBinding.DefaultPinF3,
                    HotkeyBinding.DefaultTogglePinVisibilityShiftF3,
                    HotkeyBinding.DefaultDisablePinClickThroughAltF3
                ];

                foreach (HotkeyBinding pinHotkey in builtinPinHotkeys)
                {
                    Click(general.RecordHotkeyButton);
                    Assert.True(general.IsRecordingHotkey);
                    Assert.True(App.TryInterceptGlobalHotkeyDuringRecording(isRecording: true, pinHotkey, host.Bridge));
                    Assert.False(general.IsRecordingHotkey);
                    Assert.False(host.RecordingModeChanges[^1]);
                    Assert.Empty(host.AppliedHotkeys);
                    Assert.Equal(Visibility.Visible, general.HotkeyFeedbackBorder.Visibility);
                    Assert.Contains("F3", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);
                }

                // 5. 非录制态时全局热键拦截助手放行正常业务动作
                Assert.False(App.TryInterceptGlobalHotkeyDuringRecording(isRecording: false, HotkeyBinding.DefaultPinF3, host.Bridge));
            }
            finally
            {
                window.Close();
            }

            Assert.False(host.Bridge.HasRecordedGlobalHotkeySubscribers);
        });
    }

    [Fact]
    public void SettingsWindow_EscapeKeyWhenNotRecording_ClosesWindowImmediately()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot());
            SettingsWindow window = new(host.Bridge);
            bool closed = false;
            window.Closed += (_, _) => closed = true;

            window.Show();
            PresentationSource source = PresentationSource.FromVisual(window);
            Assert.NotNull(source);

            KeyEventArgs escArgs = new(Keyboard.PrimaryDevice, source, 0, Key.Escape)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            window.RaiseEvent(escArgs);

            Assert.True(closed);
            Assert.False(host.Bridge.HasStateChangedSubscribers);
        });
    }

    [Fact]
    public void CreateSlimTrayMenuItems_ContainsSettingsAndHighFrequencyActionsWithoutRemovedSubMenus()
    {
        bool settingsOpened = false;
        TrayMenuItem pinWorkspace = App.CreatePinWorkspaceTrayMenuItem(
            activePinCount: 1,
            savedSnapshotItemCount: 2,
            autoSaveWorkspaceOnExit: false,
            onSaveWorkspace: static () => { },
            onRestoreWorkspace: static () => { },
            onClearWorkspaceSnapshot: static () => { },
            onToggleAutoSaveOnExit: static () => { });
        TrayMenuItem ocrMenu = TrayMenuItem.SubMenu("离线 OCR 引擎", []);
        TrayMenuItem privilegeItem = App.CreatePrivilegeTrayMenuItem(
            isProcessElevated: false,
            canRestartExecutable: true,
            onRestartAsAdministrator: static () => { },
            onRestartAsStandardUser: static () => { });

        List<TrayMenuItem> items = App.CreateSlimTrayMenuItems(
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Failed(isConflict: true, 1409),
            livePinItems: [],
            queuedItems: 2,
            pinWorkspaceItem: pinWorkspace,
            ocrItem: ocrMenu,
            privilegeItem: privilegeItem,
            onTriggerCapture: static () => { },
            onPinFromClipboard: static () => { },
            onRebindPinHotkey: static () => { },
            onShowQueueDock: static () => { },
            onClearQueue: static () => { },
            onOpenSettings: () => settingsOpened = true,
            onExit: static () => { });

        string[] texts = items.Where(i => !i.IsSeparator).Select(i => i.Text).ToArray();

        TrayMenuItem captureItem = Assert.Single(items, i => i.Text == "截屏");
        Assert.Equal("F1", captureItem.ShortcutText);
        Assert.Equal("IconCaptureCropGeometry", captureItem.IconKey);
        Assert.True(captureItem.RequiresDwmFlushBeforeInvoke);

        TrayMenuItem pinItem = Assert.Single(items, i => i.Text.StartsWith("贴图剪贴板", StringComparison.Ordinal));
        Assert.Equal("F3", pinItem.ShortcutText);
        Assert.Equal("IconPinGeometry", pinItem.IconKey);
        Assert.False(pinItem.RequiresDwmFlushBeforeInvoke);

        TrayMenuItem rebindItem = Assert.Single(items, i => i.Text == "重新注册贴图热键");
        Assert.Equal("F3", rebindItem.ShortcutText);

        Assert.Contains("定位悬浮队列胶囊 (2)", texts);
        Assert.Contains("清空连拍队列 (2)", texts);
        Assert.Contains("设置...", texts);
        Assert.Contains("贴图工作台 (1)", texts);
        Assert.Contains("离线 OCR 引擎", texts);
        Assert.Contains("管理员模式重启", texts);
        Assert.Equal("退出", texts[^1]);
        Assert.True(items[^1].IsDanger);
        Assert.Equal("IconPowerExitGeometry", items[^1].IconKey);

        // 确认已收拢进设置中心的 5 个旧顶层配置项彻底移除
        Assert.DoesNotContain("全局热键", texts);
        Assert.DoesNotContain("空闲销毁覆盖窗", texts);
        Assert.DoesNotContain("智能脱敏规则", texts);
        Assert.DoesNotContain(texts, t => t.StartsWith("开机自启", StringComparison.Ordinal));
        Assert.DoesNotContain("打开配置目录", texts);

        TrayMenuItem settingsItem = Assert.Single(items, i => i.Text == "设置...");
        Assert.False(settingsItem.RequiresDwmFlushBeforeInvoke);
        settingsItem.OnClick!.Invoke();
        Assert.True(settingsOpened);
    }

    [Fact]
    public void CreateSlimTrayMenuItems_FoldsLivePinBatchIntoWorkspaceKeepsClickThroughRescueAndRecordingSafetyAtTopLevel()
    {
        bool stopRecordingCalled = false;
        bool disableClickThroughCalled = false;
        bool toggleVisibilityCalled = false;
        bool closeAllPinsCalled = false;
        bool saveWorkspaceCalled = false;

        List<TrayMenuItem> livePinItems = App.CreateLivePinTrayMenuItems(
            activePinCount: 3,
            clickThroughCount: 1,
            dockedPinCount: 1,
            areAllHidden: false,
            onToggleVisibility: () => toggleVisibilityCalled = true,
            onDisableAllClickThrough: () => disableClickThroughCalled = true,
            onDockAllPins: static () => { },
            onUndockAllPins: static () => { },
            onEnqueueAllPins: static () => { },
            onCloseAllPins: () => closeAllPinsCalled = true);

        TrayMenuItem pinWorkspace = App.CreatePinWorkspaceTrayMenuItem(
            activePinCount: 3,
            savedSnapshotItemCount: 1,
            autoSaveWorkspaceOnExit: false,
            onSaveWorkspace: () => saveWorkspaceCalled = true,
            onRestoreWorkspace: static () => { },
            onClearWorkspaceSnapshot: static () => { },
            onToggleAutoSaveOnExit: static () => { });

        IReadOnlyList<TrayMenuItem> recordingItems = App.CreateRecordingTrayMenuItems(
            RecordingSessionState.Recording,
            onStopRecording: () => stopRecordingCalled = true,
            onCancelRecording: static () => { });

        List<TrayMenuItem> items = App.CreateSlimTrayMenuItems(
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Bound,
            livePinItems: livePinItems,
            queuedItems: 0,
            pinWorkspaceItem: pinWorkspace,
            ocrItem: TrayMenuItem.SubMenu("离线 OCR 引擎", []),
            privilegeItem: App.CreatePrivilegeTrayMenuItem(false, true, static () => { }, static () => { }),
            onTriggerCapture: static () => { },
            onPinFromClipboard: static () => { },
            onRebindPinHotkey: static () => { },
            onShowQueueDock: static () => { },
            onClearQueue: static () => { },
            onOpenSettings: static () => { },
            onExit: static () => { },
            recordingItems: recordingItems);

        string[] topLevelLabels = items.Where(i => !i.IsSeparator).Select(i => i.Text).ToArray();

        // 1. 录屏停止/取消与解除穿透安全兜底入口在一级菜单清晰可达
        Assert.Equal("停止当前录屏", topLevelLabels[0]);
        Assert.Equal("取消当前录屏", topLevelLabels[1]);
        Assert.Contains("解除全部贴图穿透 (1)", topLevelLabels);

        // 2. 其余 5 个贴图批量操作绝不摊平在一级菜单，全部折叠进「贴图工作台 (3)」子菜单顶部
        Assert.DoesNotContain("隐藏全部贴图 (3)", topLevelLabels);
        Assert.DoesNotContain("全部贴边收纳 (2)", topLevelLabels);
        Assert.DoesNotContain("全部展开贴边 (1)", topLevelLabels);
        Assert.DoesNotContain("全部贴图打包入队 (3 张)", topLevelLabels);
        Assert.DoesNotContain("关闭全部贴图 (3)", topLevelLabels);

        TrayMenuItem mergedWorkspace = Assert.Single(items, i => i.Text == "贴图工作台 (3)");
        Assert.Equal("隐藏全部贴图 (3)", mergedWorkspace.Children[0].Text);
        Assert.Equal("全部贴边收纳 (2)", mergedWorkspace.Children[1].Text);
        Assert.Equal("全部展开贴边 (1)", mergedWorkspace.Children[2].Text);
        Assert.Equal("全部贴图打包入队 (3 张)", mergedWorkspace.Children[3].Text);
        Assert.Equal("关闭全部贴图 (3)", mergedWorkspace.Children[4].Text);
        Assert.True(mergedWorkspace.Children[5].IsSeparator);
        Assert.Equal("保存当前贴图工作台 (3)", mergedWorkspace.Children[6].Text);

        items.Single(i => i.Text == "停止当前录屏").OnClick!.Invoke();
        items.Single(i => i.Text == "解除全部贴图穿透 (1)").OnClick!.Invoke();
        mergedWorkspace.Children[0].OnClick!.Invoke();
        mergedWorkspace.Children[4].OnClick!.Invoke();
        mergedWorkspace.Children[6].OnClick!.Invoke();

        Assert.True(stopRecordingCalled);
        Assert.True(disableClickThroughCalled);
        Assert.True(toggleVisibilityCalled);
        Assert.True(closeAllPinsCalled);
        Assert.True(saveWorkspaceCalled);
    }
}
