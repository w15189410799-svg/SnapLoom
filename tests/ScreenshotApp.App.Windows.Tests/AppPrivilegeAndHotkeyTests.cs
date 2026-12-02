using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests;

public sealed class AppPrivilegeAndHotkeyTests
{
    private const int Win32NotifyIconTipMaxChars = 127;

    [Fact]
    public void TryAcquireSingleInstanceMutexCore_DowngradeHandoffPollsThroughUnauthorizedAccessUntilReleased()
    {
        int attempts = 0;
        long fakeElapsedMs = 0;
        int sleepCount = 0;
        FakeDisposable ownedHandle = new();

        bool acquired = App.TryAcquireSingleInstanceMutexCore(
            isRestartHandoff: true,
            maxWaitMs: App.HandoffMutexWaitMaxMs,
            pollIntervalMs: App.HandoffPollIntervalMs,
            tryCreateOwnedMutex: () =>
            {
                attempts++;
                if (attempts <= 3)
                {
                    // 模拟旧 High IL 管理员实例尚未释放命名互斥锁，新 Medium IL 实例收到 UnauthorizedAccessException。
                    throw new UnauthorizedAccessException("High IL mutex still held.");
                }

                return ownedHandle;
            },
            sleepAction: ms =>
            {
                sleepCount++;
                fakeElapsedMs += ms;
            },
            elapsedMillisecondsProvider: () => fakeElapsedMs,
            out IDisposable? acquiredMutex);

        Assert.True(acquired);
        Assert.Same(ownedHandle, acquiredMutex);
        Assert.Equal(4, attempts);
        Assert.Equal(3, sleepCount);
    }

    [Fact]
    public void TryAcquireSingleInstanceMutexCore_NonHandoffSecondaryInstanceExitsImmediatelyOnUnauthorizedAccess()
    {
        int attempts = 0;
        int sleepCount = 0;

        bool acquired = App.TryAcquireSingleInstanceMutexCore(
            isRestartHandoff: false,
            maxWaitMs: App.HandoffMutexWaitMaxMs,
            pollIntervalMs: App.HandoffPollIntervalMs,
            tryCreateOwnedMutex: () =>
            {
                attempts++;
                throw new UnauthorizedAccessException("Elevated instance already running.");
            },
            sleepAction: _ => sleepCount++,
            elapsedMillisecondsProvider: () => 0,
            out IDisposable? acquiredMutex);

        Assert.False(acquired);
        Assert.Null(acquiredMutex);
        Assert.Equal(1, attempts);
        Assert.Equal(0, sleepCount);
    }

    [Fact]
    public void TryAcquireSingleInstanceMutexCore_ElevationHandoffPollsUntilReleasedAndHonorsTimeout()
    {
        int attempts = 0;
        long fakeElapsedMs = 0;
        FakeDisposable ownedHandle = new();

        bool acquired = App.TryAcquireSingleInstanceMutexCore(
            isRestartHandoff: true,
            maxWaitMs: 500,
            pollIntervalMs: 50,
            tryCreateOwnedMutex: () =>
            {
                attempts++;
                return attempts >= 3 ? ownedHandle : null;
            },
            sleepAction: ms => fakeElapsedMs += ms,
            elapsedMillisecondsProvider: () => fakeElapsedMs,
            out IDisposable? acquiredMutex);

        Assert.True(acquired);
        Assert.Same(ownedHandle, acquiredMutex);
        Assert.Equal(3, attempts);

        long timeoutElapsedMs = 0;
        int timeoutAttempts = 0;
        bool timedOut = App.TryAcquireSingleInstanceMutexCore(
            isRestartHandoff: true,
            maxWaitMs: 150,
            pollIntervalMs: 50,
            tryCreateOwnedMutex: () =>
            {
                timeoutAttempts++;
                return null;
            },
            sleepAction: ms => timeoutElapsedMs += ms,
            elapsedMillisecondsProvider: () => timeoutElapsedMs,
            out IDisposable? none);

        Assert.False(timedOut);
        Assert.Null(none);
        Assert.Equal(4, timeoutAttempts);
    }

    [Fact]
    public void RegisterHotkeyWithRetry_RetriesOnlyAtStartupAndFailsImmediatelyOnManualOrNonConflict()
    {
        Assert.Equal(HotkeyRegistrationMode.ColdStart, App.ResolveStartupHotkeyRegistrationMode(isRestartHandoff: false));
        Assert.Equal(HotkeyRegistrationMode.RestartHandoff, App.ResolveStartupHotkeyRegistrationMode(isRestartHandoff: true));

        // 托盘菜单手动切换/一键重绑：遇冲突单次即时返回，绝不在 UI 线程 Sleep 阻塞
        int manualAttempts = 0;
        int manualSleeps = 0;
        _ = Assert.Throws<HotkeyRegistrationException>(() => App.RegisterHotkeyWithRetry(
            () =>
            {
                manualAttempts++;
                throw new HotkeyRegistrationException(HotkeyModifiers.None, 0x72, 1409, isConflict: true, "Conflict");
            },
            HotkeyRegistrationMode.Manual,
            bindingDisplayName: "F3",
            isProcessElevated: true,
            sleepAction: _ => manualSleeps++));

        Assert.Equal(1, manualAttempts);
        Assert.Equal(0, manualSleeps);

        // 冷启动瞬时冲突：第 3 次成功
        int coldAttempts = 0;
        int coldSleeps = 0;
        FakeDisposable coldReg = new();
        IDisposable coldResult = App.RegisterHotkeyWithRetry(
            () =>
            {
                coldAttempts++;
                if (coldAttempts < 3)
                {
                    throw new HotkeyRegistrationException(HotkeyModifiers.None, 0x72, 1409, isConflict: true, "Conflict");
                }

                return coldReg;
            },
            HotkeyRegistrationMode.ColdStart,
            bindingDisplayName: "F3",
            isProcessElevated: false,
            sleepAction: _ => coldSleeps++);

        Assert.Same(coldReg, coldResult);
        Assert.Equal(3, coldAttempts);
        Assert.Equal(2, coldSleeps);

        // 权限交接持续冲突直到达到交接上限
        int handoffAttempts = 0;
        int handoffSleeps = 0;
        _ = Assert.Throws<HotkeyRegistrationException>(() => App.RegisterHotkeyWithRetry(
            () =>
            {
                handoffAttempts++;
                throw new HotkeyRegistrationException(HotkeyModifiers.None, 0x72, 1409, isConflict: true, "Conflict");
            },
            HotkeyRegistrationMode.RestartHandoff,
            bindingDisplayName: "F3",
            isProcessElevated: false,
            sleepAction: _ => handoffSleeps++));

        Assert.Equal(App.HandoffHotkeyRetryCount, handoffAttempts);
        Assert.Equal(App.HandoffHotkeyRetryCount - 1, handoffSleeps);

        // 非冲突错误立即抛出，不浪费等待时间
        int nonConflictAttempts = 0;
        int nonConflictSleeps = 0;
        _ = Assert.Throws<HotkeyRegistrationException>(() => App.RegisterHotkeyWithRetry(
            () =>
            {
                nonConflictAttempts++;
                throw new HotkeyRegistrationException(HotkeyModifiers.None, 0x72, 87, isConflict: false, "Invalid param");
            },
            HotkeyRegistrationMode.RestartHandoff,
            bindingDisplayName: "F3",
            isProcessElevated: true,
            sleepAction: _ => nonConflictSleeps++));

        Assert.Equal(1, nonConflictAttempts);
        Assert.Equal(0, nonConflictSleeps);
    }

    [Fact]
    public void CreatePrivilegeTrayMenuItem_ElevatedIsClickableDowngradeAndStandardIsClickableElevation()
    {
        bool elevateInvoked = false;
        bool downgradeInvoked = false;

        TrayMenuItem elevatedItem = App.CreatePrivilegeTrayMenuItem(
            isProcessElevated: true,
            canRestartExecutable: true,
            onRestartAsAdministrator: () => elevateInvoked = true,
            onRestartAsStandardUser: () => downgradeInvoked = true);

        Assert.Equal("切换回普通模式 (退出管理员重启)", elevatedItem.Text);
        Assert.True(elevatedItem.IsEnabled);
        Assert.False(elevatedItem.IsChecked);
        elevatedItem.OnClick!.Invoke();
        Assert.True(downgradeInvoked);
        Assert.False(elevateInvoked);

        TrayMenuItem elevatedDisabledInDotnet = App.CreatePrivilegeTrayMenuItem(
            isProcessElevated: true,
            canRestartExecutable: false,
            onRestartAsAdministrator: static () => { },
            onRestartAsStandardUser: static () => { });
        Assert.False(elevatedDisabledInDotnet.IsEnabled);

        TrayMenuItem standardItem = App.CreatePrivilegeTrayMenuItem(
            isProcessElevated: false,
            canRestartExecutable: true,
            onRestartAsAdministrator: () => elevateInvoked = true,
            onRestartAsStandardUser: static () => { });

        Assert.Equal("以管理员身份重启 (支持管理员窗口热键)", standardItem.Text);
        Assert.True(standardItem.IsEnabled);
        standardItem.OnClick!.Invoke();
        Assert.True(elevateInvoked);
    }

    [Fact]
    public void FormatTrayTooltipAndMenuLabels_ExposePinF3StatusClearlyAndStayWithinWin32TipLimit()
    {
        HotkeyBinding[] captureBindings = [HotkeyBinding.DefaultF1, HotkeyBinding.CtrlShiftA];
        HotkeyBindState[] states =
        [
            HotkeyBindState.Bound,
            HotkeyBindState.Failed(isConflict: true, 1409),
            HotkeyBindState.Failed(isConflict: false, 87)
        ];

        foreach (bool elevated in new[] { false, true })
        {
            foreach (HotkeyBinding capture in captureBindings)
            {
                foreach (HotkeyBindState capState in states)
                {
                    foreach (HotkeyBindState pinState in states)
                    {
                        string tip = App.FormatTrayTooltip(elevated, capture, capState, pinState);
                        Assert.True(tip.Length <= Win32NotifyIconTipMaxChars, $"Tooltip exceeded 127 chars ({tip.Length}): {tip}");
                        Assert.Contains("F3", tip, StringComparison.Ordinal);
                        if (!pinState.IsRegistered)
                        {
                            Assert.Contains(pinState.IsConflict ? "F3 冲突" : "F3 未绑定", tip, StringComparison.Ordinal);
                        }
                    }
                }
            }
        }

        Assert.Equal("贴图剪贴板 (F3)", App.FormatPinActionMenuLabel(HotkeyBindState.Bound));
        Assert.Contains("F3 冲突", App.FormatPinActionMenuLabel(HotkeyBindState.Failed(true, 1409)), StringComparison.Ordinal);
        Assert.Contains("F3 未绑定", App.FormatPinActionMenuLabel(HotkeyBindState.Failed(false, 87)), StringComparison.Ordinal);

        Assert.Contains("已绑定", App.FormatPinHotkeySubMenuLabel(HotkeyBindState.Bound), StringComparison.Ordinal);
        Assert.Contains("重新注册", App.FormatPinHotkeySubMenuLabel(HotkeyBindState.Failed(true, 1409)), StringComparison.Ordinal);
        Assert.Contains("当前冲突", App.FormatPinHotkeySubMenuLabel(HotkeyBindState.Failed(true, 1409)), StringComparison.Ordinal);
    }

    [Fact]
    public void BuildStartupNotification_ReportsDowngradeSuccessAndPreservesHotkeyConflictWarnings()
    {
        // 普通冷启动全正常：静默不打扰
        Assert.Null(App.BuildStartupNotification(
            isRestartHandoff: false,
            isProcessElevated: false,
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Bound));

        // 降权交接全正常：提示已切换回普通模式
        var downgradeOk = App.BuildStartupNotification(
            isRestartHandoff: true,
            isProcessElevated: false,
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Bound);
        Assert.NotNull(downgradeOk);
        Assert.Equal("已切换回普通模式", downgradeOk.Value.Title);
        Assert.Equal(TrayBalloonIcon.Info, downgradeOk.Value.Icon);

        // 提权交接全正常：提示已切换至管理员模式
        var elevateOk = App.BuildStartupNotification(
            isRestartHandoff: true,
            isProcessElevated: true,
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Bound);
        Assert.NotNull(elevateOk);
        Assert.Equal("已切换至管理员模式", elevateOk.Value.Title);
        Assert.Equal(TrayBalloonIcon.Info, elevateOk.Value.Icon);

        // 降权交接但 F3 冲突：必须保留 Warning 告警而不是被模式切换 Info 气泡覆盖
        var downgradeWithPinConflict = App.BuildStartupNotification(
            isRestartHandoff: true,
            isProcessElevated: false,
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Failed(isConflict: true, 1409));
        Assert.NotNull(downgradeWithPinConflict);
        Assert.Equal(TrayBalloonIcon.Warning, downgradeWithPinConflict.Value.Icon);
        Assert.Contains("普通模式", downgradeWithPinConflict.Value.Title, StringComparison.Ordinal);
        Assert.Contains("F3", downgradeWithPinConflict.Value.Message, StringComparison.Ordinal);
    }

    private sealed class FakeDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
