using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.PrivacyHistorySettingsViewTests;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class HistorySettingsHotkeyAndLifecycleTests
{
    [Fact]
    public void HistorySettingsSection_PresetRecordCtrlTabConflictRetryAndClear_WorkWithoutFocusEscape()
    {
        RunOnStaThread(() =>
        {
            AppSettingsSnapshot snapshot = new()
            {
                CaptureHotkey = HotkeyBinding.DefaultF1,
                IsCaptureHotkeyRegistered = true,
                HistoryPreferences = new HistoryPreferences { OpenHistoryHotkey = null },
                IsHistoryHotkeyRegistered = false,
                IsHistoryHotkeyConflict = false
            };

            List<HotkeyBinding?> appliedHistoryHotkeys = [];
            List<bool> recordingChanges = [];
            bool nextApplyConflict = false;
            int rebindCalls = 0;

            SettingsWindowBridge? bridge = null;
            bridge = CreateHistorySettingsBridge(
                getSnapshot: () => snapshot,
                setCaptureHotkeyRecordingMode: r => recordingChanges.Add(r),
                tryApplyHistoryHotkey: binding =>
                {
                    appliedHistoryHotkeys.Add(binding);
                    if (binding is null)
                    {
                        snapshot = snapshot with
                        {
                            HistoryPreferences = snapshot.HistoryPreferences with { OpenHistoryHotkey = null },
                            IsHistoryHotkeyRegistered = false,
                            IsHistoryHotkeyConflict = false
                        };
                        bridge!.NotifyStateChanged();
                        return (true, "已清除本地历史全局热键。");
                    }

                    if (nextApplyConflict)
                    {
                        snapshot = snapshot with
                        {
                            HistoryPreferences = snapshot.HistoryPreferences with { OpenHistoryHotkey = HotkeyConfig.FromHotkeyBinding(binding.Value) },
                            IsHistoryHotkeyRegistered = false,
                            IsHistoryHotkeyConflict = true
                        };
                        bridge!.NotifyStateChanged();
                        return (false, $"热键 {binding.Value.DisplayName} 已被其他软件占用。");
                    }

                    snapshot = snapshot with
                    {
                        HistoryPreferences = snapshot.HistoryPreferences with { OpenHistoryHotkey = HotkeyConfig.FromHotkeyBinding(binding.Value) },
                        IsHistoryHotkeyRegistered = true,
                        IsHistoryHotkeyConflict = false
                    };
                    bridge!.NotifyStateChanged();
                    return (true, $"已生效：历史全局热键已设为 {binding.Value.DisplayName}。");
                },
                tryRebindHistoryHotkey: () =>
                {
                    rebindCalls++;
                    snapshot = snapshot with
                    {
                        IsHistoryHotkeyRegistered = true,
                        IsHistoryHotkeyConflict = false
                    };
                    bridge!.NotifyStateChanged();
                    return (true, "已成功重新注册本地历史热键。");
                });

            SettingsWindow window = new(bridge, SettingsNavigationSection.Privacy);
            try
            {
                window.Show();
                PrivacySettingsView privacy = Assert.IsType<PrivacySettingsView>(window.CurrentPrivacyView);
                HistorySettingsSection history = Assert.IsType<HistorySettingsSection>(privacy.HistorySection);
                PresentationSource source = PresentationSource.FromVisual(window)!;

                ModifierKeys simulatedModifiers = ModifierKeys.None;
                history.ModifiersProviderOverride = () => simulatedModifiers;

                // 1. 默认未绑定态
                Assert.Equal("未绑定", history.HistoryHotkeyBadgeText.Text);
                Assert.Equal("未绑定", history.HistoryHotkeyStatusText.Text);
                Assert.False(history.ClearHistoryHotkeyButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, history.RebindHistoryHotkeyButton.Visibility);

                // 2. 点击预设 Ctrl+Shift+H -> 生效就绪
                Click(history.PresetCtrlShiftHButton);
                Assert.Equal(HotkeyBinding.CtrlShiftH, appliedHistoryHotkeys[^1]);
                Assert.Equal("Ctrl+Shift+H", history.HistoryHotkeyBadgeText.Text);
                Assert.Equal("已就绪", history.HistoryHotkeyStatusText.Text);
                Assert.True(history.ClearHistoryHotkeyButton.IsEnabled);

                // 3. 录制 Ctrl+Tab：吞掉 PreviewKeyDown 与配对 PreviewKeyUp，防焦点逃逸
                Click(history.RecordHistoryHotkeyButton);
                Assert.True(history.IsRecordingHotkey);
                Assert.True(recordingChanges[^1]);
                Assert.Same(history.RecordHistoryHotkeyButton, Keyboard.FocusedElement);

                simulatedModifiers = ModifierKeys.Control;
                KeyEventArgs tabDown = new(Keyboard.PrimaryDevice, source, 0, Key.Tab) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                history.RecordHistoryHotkeyButton.RaiseEvent(tabDown);
                KeyEventArgs tabUp = new(Keyboard.PrimaryDevice, source, 0, Key.Tab) { RoutedEvent = UIElement.PreviewKeyUpEvent };
                history.RecordHistoryHotkeyButton.RaiseEvent(tabUp);

                Assert.True(tabDown.Handled);
                Assert.True(tabUp.Handled);
                Assert.False(history.IsRecordingHotkey);
                Assert.False(recordingChanges[^1]);
                Assert.Same(history.RecordHistoryHotkeyButton, Keyboard.FocusedElement);
                Assert.Equal("Ctrl+Tab", history.HistoryHotkeyBadgeText.Text);

                // 4. 录制与截屏热键（F1）撞键 -> 拦截且不调用 TryApplyHistoryHotkey
                int applyCountBeforeCollision = appliedHistoryHotkeys.Count;
                Click(history.RecordHistoryHotkeyButton);
                simulatedModifiers = ModifierKeys.None;
                Assert.True(history.ProcessRecordedKeyInput(Key.F1, ModifierKeys.None));
                Assert.False(history.IsRecordingHotkey);
                Assert.Equal(applyCountBeforeCollision, appliedHistoryHotkeys.Count);
                Assert.Contains("截屏热键", history.HistoryHotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 5. 录制中按 Esc 取消不关窗
                Click(history.RecordHistoryHotkeyButton);
                Assert.True(history.IsRecordingHotkey);
                KeyEventArgs escDown = new(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                history.RecordHistoryHotkeyButton.RaiseEvent(escDown);
                Assert.True(escDown.Handled);
                Assert.False(history.IsRecordingHotkey);
                Assert.True(window.IsVisible);

                // 6. 冲突态显示「注册冲突」与原地「重试注册」，点击重试恢复就绪
                nextApplyConflict = true;
                Click(history.PresetCtrlShiftHButton);
                Assert.Equal("注册冲突", history.HistoryHotkeyStatusText.Text);
                Assert.Equal(Visibility.Visible, history.RebindHistoryHotkeyButton.Visibility);

                Click(history.RebindHistoryHotkeyButton);
                Assert.Equal(1, rebindCalls);
                Assert.Equal("已就绪", history.HistoryHotkeyStatusText.Text);
                Assert.Equal(Visibility.Collapsed, history.RebindHistoryHotkeyButton.Visibility);

                // 7. 切至常规页尝试录制与历史热键相同的 Ctrl+Shift+H -> 双向拦截
                window.NavigateTo(SettingsNavigationSection.General);
                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);
                Click(general.RecordHotkeyButton);
                Assert.True(general.ProcessRecordedKeyInput(Key.H, ModifierKeys.Control | ModifierKeys.Shift));
                Assert.False(general.IsRecordingHotkey);
                Assert.Contains("历史热键", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 8. 返回隐私与历史页点击「清除热键」-> 回到未绑定
                window.NavigateTo(SettingsNavigationSection.Privacy);
                Click(history.ClearHistoryHotkeyButton);
                Assert.Null(appliedHistoryHotkeys[^1]);
                Assert.Equal("未绑定", history.HistoryHotkeyBadgeText.Text);
                Assert.Equal("未绑定", history.HistoryHotkeyStatusText.Text);
                Assert.False(history.ClearHistoryHotkeyButton.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_CloseWhileRecordingHistoryHotkey_CleansRecordingSubscriptionsAndReleasesMemory()
    {
        List<bool> recordingChanges = [];
        AppSettingsSnapshot snapshot = new()
        {
            HistoryPreferences = new HistoryPreferences { ExcludedProcessNames = ["Vault.exe", "Bank.exe"] }
        };
        SettingsWindowBridge bridge = CreateHistorySettingsBridge(
            getSnapshot: () => snapshot,
            setCaptureHotkeyRecordingMode: r => recordingChanges.Add(r),
            tryApplyHistoryHotkey: static _ => (true, "OK"));

        WeakReference<SettingsWindow>? weakWindow = null;
        WeakReference<HistorySettingsSection>? weakSection = null;

        RunOnStaThread(() =>
        {
            (weakWindow, weakSection) = OpenRecordAndClosePrivacySettingsWindow(bridge);

            // 关窗后必须立即退出录制态并彻底解除全部桥接订阅
            Assert.False(recordingChanges[^1]);
            Assert.False(bridge.HasStateChangedSubscribers);
            Assert.False(bridge.HasRecordedGlobalHotkeySubscribers);

            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            for (int i = 0; i < 6; i++)
            {
                dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                ForceFullGc();
            }
        });

        TryDisconnectAllUiaProviders();
        for (int i = 0; i < 10; i++)
        {
            ForceFullGc();
            if (!weakWindow!.TryGetTarget(out _) && !weakSection!.TryGetTarget(out _))
            {
                break;
            }

            Thread.Sleep(20);
        }

        Assert.False(weakWindow!.TryGetTarget(out _), "SettingsWindow should be garbage collected after closing.");
        Assert.False(weakSection!.TryGetTarget(out _), "HistorySettingsSection should be garbage collected after closing.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<SettingsWindow> WindowRef, WeakReference<HistorySettingsSection> SectionRef)
        OpenRecordAndClosePrivacySettingsWindow(SettingsWindowBridge bridge)
    {
        SettingsWindow window = new(bridge, SettingsNavigationSection.Privacy);
        window.Show();
        PrivacySettingsView privacy = Assert.IsType<PrivacySettingsView>(window.CurrentPrivacyView);
        HistorySettingsSection section = Assert.IsType<HistorySettingsSection>(privacy.HistorySection);
        Click(section.RecordHistoryHotkeyButton);
        Assert.True(section.IsRecordingHotkey);

        WeakReference<SettingsWindow> windowRef = new(window);
        WeakReference<HistorySettingsSection> sectionRef = new(section);
        window.Close();

        Assert.Null(window.CurrentPrivacyView);
        Assert.Null(privacy.HistorySection);
        return (windowRef, sectionRef);
    }

    private static void ForceFullGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static void TryDisconnectAllUiaProviders()
    {
        try
        {
            _ = UiaDisconnectAllProviders();
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    private static extern int UiaDisconnectAllProviders();
}
