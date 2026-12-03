using System.IO;
using System.Windows;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Hotkeys;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class GeneralSettingsHotkeyRebindTests
{
    [Fact]
    public void GeneralSettingsView_AllFourHotkeysConflict_ShowsIndividualRetryButtonsAndRebindsIndependently()
    {
        RunOnStaThread(() =>
        {
            AppSettingsSnapshot snapshot = new()
            {
                CaptureHotkey = new HotkeyBinding(HotkeyModifiers.Control, 0x09, "Ctrl+Tab"),
                IsCaptureHotkeyRegistered = false,
                IsPinHotkeyRegistered = false,
                IsPinVisibilityHotkeyRegistered = false,
                IsDisableClickThroughHotkeyRegistered = false
            };

            int captureCalls = 0;
            int pinCalls = 0;
            int pinVisCalls = 0;
            int disableCtCalls = 0;
            bool nextPinVisSucceeds = false;

            SettingsWindowBridge? bridge = null;
            bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => snapshot,
                TryApplyCaptureHotkey = static _ => (true, string.Empty),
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
                TryRebindCaptureHotkey = () =>
                {
                    captureCalls++;
                    snapshot = snapshot with { IsCaptureHotkeyRegistered = true };
                    bridge!.NotifyStateChanged();
                    return (true, "已成功重新注册全局截屏热键 Ctrl+Tab。");
                },
                TryRebindPinHotkey = () =>
                {
                    pinCalls++;
                    snapshot = snapshot with { IsPinHotkeyRegistered = true };
                    bridge!.NotifyStateChanged();
                    return (true, "已成功重新注册贴图热键 F3。");
                },
                TryRebindPinVisibilityHotkey = () =>
                {
                    pinVisCalls++;
                    if (nextPinVisSucceeds)
                    {
                        snapshot = snapshot with { IsPinVisibilityHotkeyRegistered = true };
                        bridge!.NotifyStateChanged();
                        return (true, "已成功重新注册贴图显隐热键 Shift+F3。");
                    }

                    bridge!.NotifyStateChanged();
                    return (false, "贴图显隐热键 Shift+F3 仍被占用。");
                },
                TryRebindDisablePinClickThroughHotkey = () =>
                {
                    disableCtCalls++;
                    snapshot = snapshot with { IsDisableClickThroughHotkeyRegistered = true };
                    bridge!.NotifyStateChanged();
                    return (true, "已成功重新注册解除穿透热键 Alt+F3。");
                }
            };

            SettingsWindow window = new(bridge, SettingsNavigationSection.General);
            try
            {
                window.Show();
                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);

                // 初始 4 项均冲突 -> 4 个重试注册按钮全部可见
                Assert.Equal(Visibility.Visible, general.RebindCaptureHotkeyButton.Visibility);
                Assert.Equal(Visibility.Visible, general.RebindPinHotkeyButton.Visibility);
                Assert.Equal(Visibility.Visible, general.RebindPinVisibilityHotkeyButton.Visibility);
                Assert.Equal(Visibility.Visible, general.RebindDisableClickThroughHotkeyButton.Visibility);

                // 1. 仅重试 Shift+F3（仍冲突）：仅触发 Shift+F3 回调，按钮保持可见且展示反馈
                Click(general.RebindPinVisibilityHotkeyButton);
                Assert.Equal(1, pinVisCalls);
                Assert.Equal(0, captureCalls + pinCalls + disableCtCalls);
                Assert.Equal(Visibility.Visible, general.RebindPinVisibilityHotkeyButton.Visibility);
                Assert.Equal(Visibility.Visible, general.HotkeyFeedbackBorder.Visibility);
                Assert.Contains("Shift+F3", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 2. 重试顶部截屏热键成功：仅顶部按钮隐藏，其他 3 项维持冲突态不被误动
                Click(general.RebindCaptureHotkeyButton);
                Assert.Equal(1, captureCalls);
                Assert.Equal(Visibility.Collapsed, general.RebindCaptureHotkeyButton.Visibility);
                Assert.Equal("已就绪", general.CaptureHotkeyStatusText.Text);
                Assert.Equal(Visibility.Visible, general.RebindPinHotkeyButton.Visibility);
                Assert.Equal(Visibility.Visible, general.RebindPinVisibilityHotkeyButton.Visibility);
                Assert.Equal(Visibility.Visible, general.RebindDisableClickThroughHotkeyButton.Visibility);

                // 3. 逐项重试 F3、Shift+F3、Alt+F3 成功 -> 全部已就绪且 4 个按钮均自动隐藏（零视觉噪音）
                Click(general.RebindPinHotkeyButton);
                Assert.Equal(1, pinCalls);
                Assert.Equal(Visibility.Collapsed, general.RebindPinHotkeyButton.Visibility);

                nextPinVisSucceeds = true;
                Click(general.RebindPinVisibilityHotkeyButton);
                Assert.Equal(2, pinVisCalls);
                Assert.Equal(Visibility.Collapsed, general.RebindPinVisibilityHotkeyButton.Visibility);

                Click(general.RebindDisableClickThroughHotkeyButton);
                Assert.Equal(1, disableCtCalls);
                Assert.Equal(Visibility.Collapsed, general.RebindDisableClickThroughHotkeyButton.Visibility);

                Assert.Equal("已就绪", general.PinHotkeyStatusText.Text);
                Assert.Equal("已就绪", general.PinVisibilityHotkeyStatusText.Text);
                Assert.Equal("已就绪", general.DisableClickThroughHotkeyStatusText.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void GeneralSettingsView_AllHotkeysReady_HidesAllFourRetryButtons()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                IsCaptureHotkeyRegistered = true,
                IsPinHotkeyRegistered = true,
                IsPinVisibilityHotkeyRegistered = true,
                IsDisableClickThroughHotkeyRegistered = true
            });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.General);
            try
            {
                window.Show();
                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);

                Assert.Equal(Visibility.Collapsed, general.RebindCaptureHotkeyButton.Visibility);
                Assert.Equal(Visibility.Collapsed, general.RebindPinHotkeyButton.Visibility);
                Assert.Equal(Visibility.Collapsed, general.RebindPinVisibilityHotkeyButton.Visibility);
                Assert.Equal(Visibility.Collapsed, general.RebindDisableClickThroughHotkeyButton.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void TryRebindCaptureHotkeyCore_AfterConflictSwitch_PersistsNewHotkeyOnSuccessAndSkipsIfAlreadyBound()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_RebindPersist_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            JsonAppConfigStore store = new(Path.Combine(tempDir, "config.json"));
            Assert.True(store.TrySave(AppConfig.CreateDefault(), out _));

            // 模拟：启动时 F1 冲突，用户在设置页切换为 Ctrl+Tab（同样被占用，此时仅内存更新、磁盘仍为 F1）。
            HotkeyBinding pendingNewHotkey = new(HotkeyModifiers.Control, 0x09, "Ctrl+Tab");
            bool? observedPersistFlag = null;
            int bindCalls = 0;
            int notifyCalls = 0;

            (bool succeeded, string message) = App.TryRebindCaptureHotkeyCore(
                currentHotkey: pendingNewHotkey,
                isAlreadyRegistered: false,
                tryBindWithPersistFlag: (binding, persistOnSuccess) =>
                {
                    bindCalls++;
                    observedPersistFlag = persistOnSuccess;
                    if (persistOnSuccess)
                    {
                        AppConfig current = store.Load().Config;
                        Assert.True(store.TrySave(current with { CaptureHotkey = HotkeyConfig.FromHotkeyBinding(binding) }, out _));
                    }

                    return true;
                },
                getBindState: () => HotkeyBindState.Bound,
                notifyStateChanged: () => notifyCalls++);

            Assert.True(succeeded);
            Assert.Contains("Ctrl+Tab", message, StringComparison.Ordinal);
            Assert.Equal(1, bindCalls);
            Assert.Equal(1, notifyCalls);
            Assert.True(observedPersistFlag);

            // 重启读取 config.json 必须保留新热键 Ctrl+Tab，绝不静默回退旧热键 F1。
            HotkeyBinding reloaded = store.Load().Config.CaptureHotkey.ToHotkeyBinding();
            Assert.Equal(pendingNewHotkey, reloaded);

            // 若当前已就绪，再次调用重试必须直接跳过绑定（绝不误解绑已就绪热键）。
            (bool alreadyOk, _) = App.TryRebindCaptureHotkeyCore(
                currentHotkey: pendingNewHotkey,
                isAlreadyRegistered: true,
                tryBindWithPersistFlag: (_, _) => { bindCalls++; return true; },
                getBindState: () => HotkeyBindState.Bound,
                notifyStateChanged: () => notifyCalls++);

            Assert.True(alreadyOk);
            Assert.Equal(1, bindCalls);
            Assert.Equal(2, notifyCalls);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
