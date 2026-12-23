using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class SettingsWindowTests
{
    [Fact]
    public void SettingsWindow_NavigatesAcrossFourPagesAndRendersInitialSnapshotAccurately()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                AppVersion = "1.4.1",
                CaptureHotkey = HotkeyBinding.CtrlShiftA,
                IsCaptureHotkeyRegistered = true,
                IsPinHotkeyRegistered = false,
                IsPinVisibilityHotkeyRegistered = true,
                IsDisableClickThroughHotkeyRegistered = false,
                IdleDestroyTimeoutMinutes = 10,
                HasIdleTimeoutCliOverride = false,
                CachedWarmOverlayCount = 2,
                IsStartupEnabled = true,
                IsProcessElevated = true,
                CanTogglePrivilege = true,
                ConfigDirectoryPath = @"C:\Users\Demo\AppData\Roaming\ScreenshotApp",
                QueuePreferences = new QueuePreferences
                {
                    CollageLayout = CollageLayout.GridTwoColumn,
                    ShowCollageStepBadges = false,
                    PathFormatMode = AiPathFormatMode.AtMention,
                    ClearQueueAfterDelivery = true
                },
                CurrentQueueCount = 3,
                ScrollingPreferences = new ScrollingPreferences { SpeedPreset = AutoScrollSpeedPreset.Fast },
                PinPreferences = new PinPreferences { AutoSaveWorkspaceOnExit = true },
                ActivePinCount = 5,
                DockedPinCount = 2,
                ClickThroughPinCount = 1,
                SavedSnapshotPinCount = 4,
                PrivacyPreferences = new PrivacyPreferences
                {
                    DetectApiKeyOrToken = true,
                    DetectEmail = false,
                    DetectPhoneNumber = true,
                    DetectIpAddress = false,
                    DetectIdCard = true,
                    DetectAccountAndServerFields = true
                }
            });

            SettingsWindow window = new(host.Bridge);
            try
            {
                window.Show();
                Assert.Equal("v1.4.1", window.VersionBadgeText.Text);
                Assert.Equal(SettingsNavigationSection.General, window.ActiveSection);

                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);
                Assert.Equal("Ctrl+Shift+A", general.CurrentHotkeyBadgeText.Text);
                Assert.Equal("已就绪", general.CaptureHotkeyStatusText.Text);
                Assert.Same(Brushes.Transparent, general.CaptureHotkeyStatusBadge.Background);
                Assert.Equal(Visibility.Visible, general.CaptureHotkeyStatusDot.Visibility);
                Assert.Equal("注册冲突", general.PinHotkeyStatusText.Text);
                Assert.NotSame(Brushes.Transparent, general.PinHotkeyStatusBadge.Background);
                Assert.Equal(Visibility.Collapsed, general.PinHotkeyStatusDot.Visibility);
                Assert.Equal("已就绪", general.PinVisibilityHotkeyStatusText.Text);
                Assert.Equal(Visibility.Visible, general.PinVisibilityHotkeyStatusDot.Visibility);
                Assert.Equal("注册冲突", general.DisableClickThroughHotkeyStatusText.Text);
                Assert.Equal(Visibility.Collapsed, general.DisableClickThroughHotkeyStatusDot.Visibility);
                Assert.True(general.StartupToggle.IsChecked);
                Assert.Contains("管理员", general.PrivilegeStatusText.Text, StringComparison.Ordinal);
                Assert.Equal("切换回普通模式", general.PrivilegeToggleButton.Content);
                Assert.True(general.Idle10MinRadio.IsChecked);
                Assert.Contains("2", general.CachedWarmOverlayText.Text, StringComparison.Ordinal);
                Assert.True(general.DestroyWarmWindowsButton.IsEnabled);

                // 切换至「连拍与长截图」
                window.NavCaptureButton.IsChecked = true;
                Assert.Equal(SettingsNavigationSection.Capture, window.ActiveSection);
                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                Assert.True(capture.LayoutGridRadio.IsChecked);
                Assert.False(capture.StepBadgesToggle.IsChecked);
                Assert.True(capture.PathAtMentionRadio.IsChecked);
                Assert.True(capture.AutoClearQueueToggle.IsChecked);
                Assert.Contains("3", capture.CurrentQueueCountText.Text, StringComparison.Ordinal);
                Assert.True(capture.ShowQueueDockButton.IsEnabled);
                Assert.True(capture.ClearQueueButton.IsEnabled);
                Assert.True(capture.ScrollFastRadio.IsChecked);

                // 切换至「活贴图工作台」
                window.NavPinboardButton.IsChecked = true;
                Assert.Equal(SettingsNavigationSection.Pinboard, window.ActiveSection);
                PinboardSettingsView pinboard = Assert.IsType<PinboardSettingsView>(window.CurrentPinboardView);
                Assert.Equal("5", pinboard.ActivePinCountText.Text);
                Assert.Equal("2", pinboard.DockedPinCountText.Text);
                Assert.Equal("1", pinboard.ClickThroughPinCountText.Text);
                Assert.Equal("4", pinboard.SavedSnapshotPinCountText.Text);
                Assert.True(pinboard.AutoSaveWorkspaceToggle.IsChecked);
                Assert.True(pinboard.DockAllPinsButton.IsEnabled);
                Assert.True(pinboard.UndockAllPinsButton.IsEnabled);
                Assert.True(pinboard.DisableClickThroughButton.IsEnabled);
                Assert.True(pinboard.SaveWorkspaceButton.IsEnabled);
                Assert.True(pinboard.RestoreWorkspaceButton.IsEnabled);
                Assert.True(pinboard.ClearWorkspaceButton.IsEnabled);

                // 切换至「智能脱敏隐私」
                window.NavPrivacyButton.IsChecked = true;
                Assert.Equal(SettingsNavigationSection.Privacy, window.ActiveSection);
                PrivacySettingsView privacy = Assert.IsType<PrivacySettingsView>(window.CurrentPrivacyView);
                Assert.True(privacy.ApiKeyToggle.IsChecked);
                Assert.False(privacy.EmailToggle.IsChecked);
                Assert.True(privacy.PhoneToggle.IsChecked);
                Assert.False(privacy.IpToggle.IsChecked);
                Assert.True(privacy.IdCardToggle.IsChecked);
                Assert.True(privacy.AccountAndServerToggle.IsChecked);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_GeneralPage_PresetsRecorderAndSystemControlsInvokeBridgeSafely()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                CaptureHotkey = HotkeyBinding.DefaultF1,
                IsCaptureHotkeyRegistered = true,
                IdleDestroyTimeoutMinutes = 5,
                CachedWarmOverlayCount = 1,
                IsStartupEnabled = false,
                CanTogglePrivilege = true
            });

            SettingsWindow window = new(host.Bridge);
            try
            {
                window.Show();
                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);

                // 1. 一键预设按钮
                Click(general.PresetAltAButton);
                Assert.Equal(HotkeyBinding.AltA, Assert.Single(host.AppliedHotkeys));

                // 2. 自定义热键录制：单独修饰键等待 -> 裸键 A 拒绝并恢复热键
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                Assert.Equal([true], host.RecordingModeChanges);
                Assert.Equal("请按下组合键 · Esc 取消", general.RecordHotkeyButton.Content);

                Assert.True(general.ProcessRecordedKeyInput(Key.LeftCtrl, ModifierKeys.Control));
                Assert.True(general.IsRecordingHotkey);

                Assert.True(general.ProcessRecordedKeyInput(Key.A, ModifierKeys.None));
                Assert.False(general.IsRecordingHotkey);
                Assert.Equal([true, false], host.RecordingModeChanges);
                Assert.Single(host.AppliedHotkeys);
                Assert.Equal(Visibility.Visible, general.HotkeyFeedbackBorder.Visibility);

                // 3. 录制内置冲突键 Shift+F3：拦截且不调用 TryApplyCaptureHotkey
                Click(general.RecordHotkeyButton);
                Assert.True(general.ProcessRecordedKeyInput(Key.F3, ModifierKeys.Shift));
                Assert.False(general.IsRecordingHotkey);
                Assert.Single(host.AppliedHotkeys);
                Assert.Contains("F3", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 4. 录制合法键但 Win32 绑定冲突：内联警告且保留原热键
                host.NextHotkeyApplyResult = (false, "热键 Ctrl+Alt+S 已被其他软件占用，已保留原热键 Alt+A。");
                Click(general.RecordHotkeyButton);
                Assert.True(general.ProcessRecordedKeyInput(Key.S, ModifierKeys.Control | ModifierKeys.Alt));
                Assert.False(general.IsRecordingHotkey);
                Assert.Equal("Ctrl+Alt+S", host.AppliedHotkeys[^1].DisplayName);
                Assert.Contains("已被其他软件占用", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);

                // 5. 录制合法键成功
                host.NextHotkeyApplyResult = (true, "已生效：Ctrl+Alt+S");
                Click(general.RecordHotkeyButton);
                Assert.True(general.ProcessRecordedKeyInput(Key.S, ModifierKeys.Control | ModifierKeys.Alt));
                Assert.False(general.IsRecordingHotkey);
                Assert.Equal("Ctrl+Alt+S", general.CurrentHotkeyBadgeText.Text);

                // 6. 录制中按 Esc 取消不关窗，且恢复热键模式为 false
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                Assert.True(general.ProcessRecordedKeyInput(Key.Escape, ModifierKeys.None));
                Assert.False(general.IsRecordingHotkey);
                Assert.True(window.IsVisible);
                Assert.False(host.RecordingModeChanges[^1]);

                // 7. 录制中切页自动取消录制态
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                window.NavigateTo(SettingsNavigationSection.Capture);
                Assert.False(general.IsRecordingHotkey);
                Assert.False(host.RecordingModeChanges[^1]);

                // 8. 返回常规页验证空闲档位、立即回收、自启失败回滚、权限与配置目录
                window.NavigateTo(SettingsNavigationSection.General);
                general.Idle1MinRadio.IsChecked = true;
                Assert.Equal(TimeSpan.FromMinutes(1), host.LastIdleTimeout);

                Click(general.DestroyWarmWindowsButton);
                Assert.Equal(1, host.DestroyWarmCount);

                host.NextStartupApplyResult = (false, "注册表拒绝访问");
                general.StartupToggle.IsChecked = true;
                Assert.False(general.StartupToggle.IsChecked);
                Assert.Equal(Visibility.Visible, general.StartupFeedbackText.Visibility);

                host.NextStartupApplyResult = (true, null);
                general.StartupToggle.IsChecked = true;
                Assert.True(general.StartupToggle.IsChecked);
                Assert.Equal(Visibility.Collapsed, general.StartupFeedbackText.Visibility);

                Click(general.PrivilegeToggleButton);
                Assert.Equal(1, host.TogglePrivilegeCount);

                Click(general.OpenConfigDirButton);
                Assert.Equal(1, host.OpenConfigDirCount);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_HotkeyRecorder_CapturesCtrlTabCtrlShiftTabAndCtrlSpace_WithoutFocusEscape()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                CaptureHotkey = HotkeyBinding.DefaultF1,
                IsCaptureHotkeyRegistered = true,
                IdleDestroyTimeoutMinutes = 5
            });

            SettingsWindow window = new(host.Bridge);
            try
            {
                window.Show();
                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);
                PresentationSource source = PresentationSource.FromVisual(window)!;

                ModifierKeys simulatedModifiers = ModifierKeys.None;
                general.ModifiersProviderOverride = () => simulatedModifiers;

                // 1. 录制 Ctrl+Tab：Window/Button PreviewKeyDown 必须完整吞掉按键、保留焦点且生效为 Ctrl+Tab
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);

                simulatedModifiers = ModifierKeys.Control;
                KeyEventArgs ctrlTabDown = new(Keyboard.PrimaryDevice, source, 0, Key.Tab)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                general.RecordHotkeyButton.RaiseEvent(ctrlTabDown);

                Assert.True(ctrlTabDown.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);
                Assert.Equal("Ctrl+Tab", general.CurrentHotkeyBadgeText.Text);
                Assert.Equal(HotkeyModifiers.Control, host.AppliedHotkeys[^1].Modifiers);
                Assert.Equal(0x09, host.AppliedHotkeys[^1].VirtualKey);

                // 配对 Tab KeyUp 也必须被吞掉，避免残留副作用
                KeyEventArgs ctrlTabUp = new(Keyboard.PrimaryDevice, source, 0, Key.Tab)
                {
                    RoutedEvent = UIElement.PreviewKeyUpEvent
                };
                general.RecordHotkeyButton.RaiseEvent(ctrlTabUp);
                Assert.True(ctrlTabUp.Handled);

                // 2. 录制 Ctrl+Shift+Tab：同样不切换焦点且显示 Ctrl+Shift+Tab
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                simulatedModifiers = ModifierKeys.Control | ModifierKeys.Shift;
                KeyEventArgs ctrlShiftTabDown = new(Keyboard.PrimaryDevice, source, 0, Key.Tab)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                general.RecordHotkeyButton.RaiseEvent(ctrlShiftTabDown);

                Assert.True(ctrlShiftTabDown.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);
                Assert.Equal("Ctrl+Shift+Tab", general.CurrentHotkeyBadgeText.Text);

                // 3. 录制 Ctrl+Space：PreviewKeyDown 与配对 PreviewKeyUp 均被吞掉，不误触发 Button.Click 重进录制态
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                simulatedModifiers = ModifierKeys.Control;
                KeyEventArgs ctrlSpaceDown = new(Keyboard.PrimaryDevice, source, 0, Key.Space)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                general.RecordHotkeyButton.RaiseEvent(ctrlSpaceDown);

                KeyEventArgs ctrlSpaceUp = new(Keyboard.PrimaryDevice, source, 0, Key.Space)
                {
                    RoutedEvent = UIElement.PreviewKeyUpEvent
                };
                general.RecordHotkeyButton.RaiseEvent(ctrlSpaceUp);

                Assert.True(ctrlSpaceDown.Handled);
                Assert.True(ctrlSpaceUp.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);
                Assert.Equal("Ctrl+Space", general.CurrentHotkeyBadgeText.Text);

                // 4. 录制态按裸 Tab 或高危 Alt+Tab：均完整吞掉、保留焦点、拒绝生效并展示清晰中文反馈
                int countBeforeRejected = host.AppliedHotkeys.Count;

                Click(general.RecordHotkeyButton);
                simulatedModifiers = ModifierKeys.None;
                KeyEventArgs bareTabDown = new(Keyboard.PrimaryDevice, source, 0, Key.Tab)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                general.RecordHotkeyButton.RaiseEvent(bareTabDown);
                Assert.True(bareTabDown.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);
                Assert.Equal(countBeforeRejected, host.AppliedHotkeys.Count);
                Assert.Equal(Visibility.Visible, general.HotkeyFeedbackBorder.Visibility);

                Click(general.RecordHotkeyButton);
                simulatedModifiers = ModifierKeys.Alt;
                KeyEventArgs altTabDown = new(Keyboard.PrimaryDevice, source, 0, Key.Tab)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                general.RecordHotkeyButton.RaiseEvent(altTabDown);
                Assert.True(altTabDown.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);
                Assert.Equal(countBeforeRejected, host.AppliedHotkeys.Count);
                Assert.Contains("Alt+Tab", general.HotkeyFeedbackText.Text, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_HotkeyRecorder_SwallowsPostRecordKeyRepeatsAndInterceptedGlobalHotkeyKeyUp()
    {
        RunOnStaThread(() =>
        {
            MockSettingsHost host = new(new AppSettingsSnapshot
            {
                CaptureHotkey = HotkeyBinding.DefaultF1,
                IsCaptureHotkeyRegistered = true,
                IdleDestroyTimeoutMinutes = 5
            });

            SettingsWindow window = new(host.Bridge);
            try
            {
                window.Show();
                GeneralSettingsView general = Assert.IsType<GeneralSettingsView>(window.CurrentGeneralView);
                PresentationSource source = PresentationSource.FromVisual(window)!;

                ModifierKeys simulatedModifiers = ModifierKeys.None;
                general.ModifiersProviderOverride = () => simulatedModifiers;

                // 1. 录制 Ctrl+Tab 稍长按触发重复 PreviewKeyDown：不穿透焦点，且配对 PreviewKeyUp 仍被吞掉
                Click(general.RecordHotkeyButton);
                simulatedModifiers = ModifierKeys.Control;
                KeyEventArgs tabFirst = new(Keyboard.PrimaryDevice, source, 0, Key.Tab) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(tabFirst);
                Assert.True(tabFirst.Handled);
                Assert.False(general.IsRecordingHotkey);

                KeyEventArgs tabRepeat = new(Keyboard.PrimaryDevice, source, 0, Key.Tab) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(tabRepeat);
                Assert.True(tabRepeat.Handled);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);

                KeyEventArgs tabUp = new(Keyboard.PrimaryDevice, source, 0, Key.Tab) { RoutedEvent = UIElement.PreviewKeyUpEvent };
                general.RecordHotkeyButton.RaiseEvent(tabUp);
                Assert.True(tabUp.Handled);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);

                // 2. 录制 Ctrl+Space 稍长按触发重复 PreviewKeyDown 与尾部 PreviewKeyUp：不误触发 Button.Click 重进录制态
                Click(general.RecordHotkeyButton);
                simulatedModifiers = ModifierKeys.Control;
                KeyEventArgs spaceFirst = new(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(spaceFirst);
                Assert.True(spaceFirst.Handled);
                Assert.False(general.IsRecordingHotkey);

                KeyEventArgs spaceRepeat = new(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(spaceRepeat);
                KeyEventArgs spaceUp = new(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.PreviewKeyUpEvent };
                general.RecordHotkeyButton.RaiseEvent(spaceUp);
                Assert.True(spaceRepeat.Handled);
                Assert.True(spaceUp.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);

                // 3. 全局热键拦截路径（如再次按下当前已生效的 Ctrl+Space）退出录制后，尾部连发与 PreviewKeyUp 均被吞掉
                Click(general.RecordHotkeyButton);
                Assert.True(general.IsRecordingHotkey);
                host.Bridge.ForwardInterceptedGlobalHotkey(new HotkeyBinding(HotkeyModifiers.Control, 0x20, "Ctrl+Space"));
                Assert.False(general.IsRecordingHotkey);

                KeyEventArgs interceptedRepeat = new(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(interceptedRepeat);
                KeyEventArgs interceptedUp = new(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.PreviewKeyUpEvent };
                general.RecordHotkeyButton.RaiseEvent(interceptedUp);
                Assert.True(interceptedRepeat.Handled);
                Assert.True(interceptedUp.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.Same(general.RecordHotkeyButton, Keyboard.FocusedElement);

                // 4. 按 Esc 取消录制稍长按触发重复 PreviewKeyDown：不误关设置窗；松手后再次按 Esc 正常关闭
                Click(general.RecordHotkeyButton);
                simulatedModifiers = ModifierKeys.None;
                KeyEventArgs escFirst = new(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(escFirst);
                Assert.True(escFirst.Handled);
                Assert.False(general.IsRecordingHotkey);
                Assert.True(window.IsVisible);

                KeyEventArgs escRepeat = new(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(escRepeat);
                Assert.True(escRepeat.Handled);
                Assert.True(window.IsVisible);

                KeyEventArgs escUp = new(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyUpEvent };
                general.RecordHotkeyButton.RaiseEvent(escUp);
                Assert.True(escUp.Handled);
                Assert.True(window.IsVisible);

                KeyEventArgs escClose = new(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                general.RecordHotkeyButton.RaiseEvent(escClose);
                Assert.True(escClose.Handled);
                Assert.False(window.IsVisible);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
        });
    }

    internal static void Click(ButtonBase button)
    {
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    internal static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new AggregateException("STA settings test failed.", failure);
        }
    }

    internal sealed class MockSettingsHost
    {
        public AppSettingsSnapshot Snapshot { get; set; }

        public int SnapshotReadCount { get; private set; }

        public List<HotkeyBinding> AppliedHotkeys { get; } = [];

        public List<bool> RecordingModeChanges { get; } = [];

        public (bool Succeeded, string Message) NextHotkeyApplyResult { get; set; } = (true, "已生效");

        public (bool Succeeded, string? Message) NextStartupApplyResult { get; set; } = (true, null);

        public TimeSpan? LastIdleTimeout { get; private set; }

        public int DestroyWarmCount { get; private set; }

        public int TogglePrivilegeCount { get; private set; }

        public int OpenConfigDirCount { get; private set; }

        public QueuePreferences? LastQueuePreferences { get; private set; }

        public int ShowQueueDockCount { get; private set; }

        public int ClearQueueCount { get; private set; }

        public ScrollingPreferences? LastScrollingPreferences { get; private set; }

        public PinPreferences? LastPinPreferences { get; private set; }

        public int SaveWorkspaceCount { get; private set; }

        public int RestoreWorkspaceCount { get; private set; }

        public int ClearWorkspaceCount { get; private set; }

        public int DockAllPinsCount { get; private set; }

        public int UndockAllPinsCount { get; private set; }

        public int DisableClickThroughCount { get; private set; }

        public PrivacyPreferences? LastPrivacyPreferences { get; private set; }

        public SettingsWindowBridge Bridge { get; }

        public MockSettingsHost(AppSettingsSnapshot initialSnapshot)
        {
            Snapshot = initialSnapshot;
            Bridge = new SettingsWindowBridge
            {
                GetSnapshot = () =>
                {
                    SnapshotReadCount++;
                    return Snapshot;
                },
                TryApplyCaptureHotkey = binding =>
                {
                    AppliedHotkeys.Add(binding);
                    if (NextHotkeyApplyResult.Succeeded)
                    {
                        Snapshot = Snapshot with { CaptureHotkey = binding, IsCaptureHotkeyRegistered = true };
                        Bridge!.NotifyStateChanged();
                    }

                    return NextHotkeyApplyResult;
                },
                SetCaptureHotkeyRecordingMode = recording => RecordingModeChanges.Add(recording),
                SetIdleDestroyTimeout = timeout => LastIdleTimeout = timeout,
                DestroyWarmWindowsNow = () => DestroyWarmCount++,
                SetStartupEnabled = enabled =>
                {
                    if (NextStartupApplyResult.Succeeded)
                    {
                        Snapshot = Snapshot with { IsStartupEnabled = enabled };
                    }

                    return NextStartupApplyResult;
                },
                TogglePrivilegeMode = () => TogglePrivilegeCount++,
                OpenConfigDirectory = () => OpenConfigDirCount++,
                UpdateQueuePreferences = prefs =>
                {
                    LastQueuePreferences = prefs;
                    Snapshot = Snapshot with { QueuePreferences = prefs };
                },
                ShowQueueDock = () => ShowQueueDockCount++,
                ClearQueue = () => ClearQueueCount++,
                UpdateScrollingPreferences = prefs =>
                {
                    LastScrollingPreferences = prefs;
                    Snapshot = Snapshot with { ScrollingPreferences = prefs };
                },
                UpdatePinPreferences = prefs =>
                {
                    LastPinPreferences = prefs;
                    Snapshot = Snapshot with { PinPreferences = prefs };
                },
                SavePinWorkspace = () => SaveWorkspaceCount++,
                RestorePinWorkspace = () => RestoreWorkspaceCount++,
                ClearPinWorkspace = () => ClearWorkspaceCount++,
                DockAllPins = () => DockAllPinsCount++,
                UndockAllPins = () => UndockAllPinsCount++,
                DisableAllPinClickThrough = () => DisableClickThroughCount++,
                UpdatePrivacyPreferences = prefs =>
                {
                    LastPrivacyPreferences = prefs;
                    Snapshot = Snapshot with { PrivacyPreferences = prefs };
                }
            };
        }
    }
}
