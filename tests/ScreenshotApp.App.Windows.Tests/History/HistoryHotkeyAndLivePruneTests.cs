using System.IO;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Hotkeys;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryHotkeyAndLivePruneTests
{
    [Fact]
    public void HistoryHotkeyController_StartupApplyConflictRollbackRebindAndGuards_WorkDeterministically()
    {
        FakeHotkeyService hotkeyService = new();
        HotkeyBinding captureHotkey = HotkeyBinding.DefaultF1;
        bool isRecording = false;
        bool isCaptureOrScrollingActive = false;
        int openGalleryCalls = 0;
        int notifyCalls = 0;
        List<HotkeyBinding> interceptedRecorded = [];
        List<HotkeyConfig?> persistedConfigs = [];

        using HistoryHotkeyController controller = new(
            hotkeyServiceProvider: () => hotkeyService,
            captureHotkeyProvider: () => captureHotkey,
            tryForwardRecordedHotkey: binding =>
            {
                if (!isRecording)
                {
                    return false;
                }

                interceptedRecorded.Add(binding);
                return true;
            },
            isCaptureOrScrollingActive: () => isCaptureOrScrollingActive,
            openHistoryGallery: () => openGalleryCalls++,
            persistHistoryHotkey: cfg => persistedConfigs.Add(cfg),
            notifyStateChanged: () => notifyCalls++);

        // 1. 默认未配置（null）启动：零 Register 调用
        controller.InitializeFromConfig(null);
        Assert.Equal(0, hotkeyService.RegisterAttempts);
        Assert.Null(controller.CurrentBinding);
        Assert.False(controller.IsRegistered);
        Assert.False(controller.IsConflict);

        // 2. 启动配置了 Ctrl+Shift+H 但被外部占用：绝不崩溃，记录冲突态供原地重试
        hotkeyService.ConflictingKeys.Add((HotkeyBinding.CtrlShiftH.Modifiers, HotkeyBinding.CtrlShiftH.VirtualKey));
        controller.InitializeFromConfig(HotkeyConfig.FromHotkeyBinding(HotkeyBinding.CtrlShiftH));
        Assert.Equal(1, hotkeyService.RegisterAttempts);
        Assert.Equal(HotkeyBinding.CtrlShiftH, controller.CurrentBinding);
        Assert.False(controller.IsRegistered);
        Assert.True(controller.IsConflict);

        // 3. 外部释放后点击原地「重试注册」-> 成功并同步持久化
        hotkeyService.ConflictingKeys.Clear();
        (bool rebindOk, string rebindMsg) = controller.TryRebind();
        Assert.True(rebindOk);
        Assert.Contains("Ctrl+Shift+H", rebindMsg, StringComparison.Ordinal);
        Assert.True(controller.IsRegistered);
        Assert.False(controller.IsConflict);
        Assert.Equal("Ctrl+Shift+H", persistedConfigs[^1]?.DisplayName);

        // 4. 已就绪时再次调用 TryRebind -> 直接返回就绪，绝不误解绑或重复注册
        int attemptsBeforeNoopRebind = hotkeyService.RegisterAttempts;
        int activeBeforeNoopRebind = hotkeyService.ActiveRegistrations.Count;
        (bool alreadyOk, _) = controller.TryRebind();
        Assert.True(alreadyOk);
        Assert.Equal(attemptsBeforeNoopRebind, hotkeyService.RegisterAttempts);
        Assert.Equal(activeBeforeNoopRebind, hotkeyService.ActiveRegistrations.Count);

        // 5. 尝试绑定与截屏热键 F1 或内置 F3 冲突的组合 -> 拦截且保留原 Ctrl+Shift+H
        (bool collideCaptureOk, string collideCaptureMsg) = controller.TryApply(HotkeyBinding.DefaultF1);
        Assert.False(collideCaptureOk);
        Assert.Contains("截屏热键", collideCaptureMsg, StringComparison.Ordinal);
        Assert.Equal(HotkeyBinding.CtrlShiftH, controller.CurrentBinding);
        Assert.True(controller.IsRegistered);

        (bool collidePinOk, _) = controller.TryApply(HotkeyBinding.DefaultPinF3);
        Assert.False(collidePinOk);
        Assert.Equal(HotkeyBinding.CtrlShiftH, controller.CurrentBinding);

        // 6. 尝试切换为被系统占用的 Ctrl+Tab -> 注册失败自动回滚保留原热键 Ctrl+Shift+H
        HotkeyBinding ctrlTab = new(HotkeyModifiers.Control, 0x09, "Ctrl+Tab");
        hotkeyService.ConflictingKeys.Add((ctrlTab.Modifiers, ctrlTab.VirtualKey));
        int persistCountBeforeRollback = persistedConfigs.Count;
        (bool switchFailOk, string switchFailMsg) = controller.TryApply(ctrlTab);
        Assert.False(switchFailOk);
        Assert.Contains("已保留原热键 Ctrl+Shift+H", switchFailMsg, StringComparison.Ordinal);
        Assert.Equal(HotkeyBinding.CtrlShiftH, controller.CurrentBinding);
        Assert.True(controller.IsRegistered);
        Assert.Equal(persistCountBeforeRollback, persistedConfigs.Count);
        Assert.Single(hotkeyService.ActiveRegistrations);

        // 7. 触发防打断规则：录制态转发不弹历史窗；截屏/长截图活跃态静默跳过；桌面空闲态正常唤起
        isRecording = true;
        hotkeyService.SimulateTrigger(HotkeyBinding.CtrlShiftH);
        Assert.Equal(0, openGalleryCalls);
        Assert.Equal([HotkeyBinding.CtrlShiftH], interceptedRecorded);

        isRecording = false;
        isCaptureOrScrollingActive = true;
        hotkeyService.SimulateTrigger(HotkeyBinding.CtrlShiftH);
        Assert.Equal(0, openGalleryCalls);

        isCaptureOrScrollingActive = false;
        hotkeyService.SimulateTrigger(HotkeyBinding.CtrlShiftH);
        Assert.Equal(1, openGalleryCalls);

        // 8. 清除解绑（传 null）-> 注销热键并持久化 null
        (bool clearOk, _) = controller.TryApply(null);
        Assert.True(clearOk);
        Assert.Null(controller.CurrentBinding);
        Assert.False(controller.IsRegistered);
        Assert.False(controller.IsConflict);
        Assert.Empty(hotkeyService.ActiveRegistrations);
        Assert.Null(persistedConfigs[^1]);
        Assert.True(notifyCalls > 0);
    }

    [Fact]
    public void ReleaseHotkeysForHandoffCore_DisposesHistoryHotkeySoReplacementInstanceCanBindImmediately()
    {
        FakeHotkeyService sharedOsHotkeyTable = new();
        HotkeyBinding captureHotkey = HotkeyBinding.DefaultF1;
        HotkeyConfig configuredHistory = HotkeyConfig.FromHotkeyBinding(HotkeyBinding.CtrlShiftH);

        using HistoryHotkeyController outgoingInstance = new(
            hotkeyServiceProvider: () => sharedOsHotkeyTable,
            captureHotkeyProvider: () => captureHotkey,
            tryForwardRecordedHotkey: static _ => false,
            isCaptureOrScrollingActive: static () => false,
            openHistoryGallery: static () => { },
            persistHistoryHotkey: static _ => { },
            notifyStateChanged: static () => { });

        outgoingInstance.InitializeFromConfig(configuredHistory);
        Assert.True(outgoingInstance.IsRegistered);
        Assert.Single(sharedOsHotkeyTable.ActiveRegistrations);

        // 交接释放前，新实例尝试绑定同一历史热键必定遇到冲突。
        using HistoryHotkeyController incomingBeforeRelease = new(
            hotkeyServiceProvider: () => sharedOsHotkeyTable,
            captureHotkeyProvider: () => captureHotkey,
            tryForwardRecordedHotkey: static _ => false,
            isCaptureOrScrollingActive: static () => false,
            openHistoryGallery: static () => { },
            persistHistoryHotkey: static _ => { },
            notifyStateChanged: static () => { });
        incomingBeforeRelease.InitializeFromConfig(configuredHistory);
        Assert.False(incomingBeforeRelease.IsRegistered);
        Assert.True(incomingBeforeRelease.IsConflict);

        // 提权/降权交接释放全部热键（含可选历史热键）。
        int captureDisposed = 0;
        int pinDisposed = 0;
        int livePinDisposed = 0;
        App.ReleaseHotkeysForHandoffCore(
            disposeCaptureHotkey: () => captureDisposed++,
            disposePinHotkey: () => pinDisposed++,
            disposeLivePinHotkeys: () => livePinDisposed++,
            disposeHistoryHotkey: outgoingInstance.Dispose);

        Assert.Equal(1, captureDisposed);
        Assert.Equal(1, pinDisposed);
        Assert.Equal(1, livePinDisposed);
        Assert.False(outgoingInstance.IsRegistered);
        Assert.Empty(sharedOsHotkeyTable.ActiveRegistrations);

        // 释放交接后，新实例立即一次成功注册原历史热键。
        using HistoryHotkeyController incomingAfterRelease = new(
            hotkeyServiceProvider: () => sharedOsHotkeyTable,
            captureHotkeyProvider: () => captureHotkey,
            tryForwardRecordedHotkey: static _ => false,
            isCaptureOrScrollingActive: static () => false,
            openHistoryGallery: static () => { },
            persistHistoryHotkey: static _ => { },
            notifyStateChanged: static () => { });
        incomingAfterRelease.InitializeFromConfig(configuredHistory);

        Assert.True(incomingAfterRelease.IsRegistered);
        Assert.False(incomingAfterRelease.IsConflict);
        Assert.Equal(HotkeyBinding.CtrlShiftH, incomingAfterRelease.CurrentBinding);
        Assert.Single(sharedOsHotkeyTable.ActiveRegistrations);
    }

    [Fact]
    public void HistoryCoordinator_LowerLimitsPrunesPreservingPinned_AndDisableDoesNotDeleteExisting()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"snaploom_coord_prune_{Guid.NewGuid():N}");
        try
        {
            HistoryPreferences prefs = new()
            {
                Enabled = true,
                MaxItems = 100,
                MaxTotalMegabytes = 150
            };
            int stateChangedCalls = 0;

            DiskHistoryStore store = new(tempDir, defaultLimits: HistoryRetentionLimits.FromPreferences(prefs));
            using HistoryCoordinator coordinator = new(
                store,
                preferencesProvider: () => prefs,
                stateChanged: () => Interlocked.Increment(ref stateChangedCalls));

            DateTimeOffset baseTime = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
            HistoryEntry[] seeded = new HistoryEntry[25];
            for (int i = 0; i < seeded.Length; i++)
            {
                byte[] png = CreateUniquePng(24, 24, (byte)((i * 11) % 256), (byte)((i * 23) % 256), (byte)((i * 37) % 256));
                HistoryStoreWriteResult res = store.RecordCapture(
                    new HistoryStoreWriteRequest(png, 24, 24, HistoryDeliveryKind.Clipboard, CapturedAtUtc: baseTime.AddSeconds(i * 10)));
                Assert.True(res.Succeeded);
                seeded[i] = res.Entry!;
            }

            // 收藏最旧的第 0 条
            Assert.NotNull(store.SetPinned(seeded[0].Id, true));
            Assert.Equal(25, store.GetStats().TotalCount);

            // 1. 关闭 Enabled 且不调低上限：仅停后续入库，绝不删已有历史
            prefs = prefs with { Enabled = false };
            int evictedWhenDisabled = coordinator.ApplyRetentionLimits(prefs, pruneImmediately: false);
            Assert.Equal(0, evictedWhenDisabled);
            Assert.Equal(25, store.GetStats().TotalCount);

            // 2. 调低 MaxItems 至 20（合法最小夹紧值）并即时剪枝：淘汰 5 条最旧非收藏项，保留收藏项 seeded[0]
            int callsBeforePrune = stateChangedCalls;
            prefs = prefs with { Enabled = true, MaxItems = 20 };
            int evicted = coordinator.ApplyRetentionLimits(prefs, pruneImmediately: true);
            Assert.Equal(5, evicted);
            Assert.Equal(20, store.GetStats().TotalCount);
            Assert.Equal(1, store.GetStats().PinnedCount);
            Assert.True(stateChangedCalls > callsBeforePrune);

            IReadOnlyList<HistoryEntry> afterPrune = store.Query();
            Assert.Contains(afterPrune, e => e.Id == seeded[0].Id && e.IsPinned);
            Assert.DoesNotContain(afterPrune, e => e.Id == seeded[1].Id);
            Assert.Contains(afterPrune, e => e.Id == seeded[^1].Id);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] CreateUniquePng(int width, int height, byte r, byte g, byte b)
    {
        byte[] bgra = new byte[width * height * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = b;
            bgra[i + 1] = g;
            bgra[i + 2] = r;
            bgra[i + 3] = 255;
        }

        return ImageCodec.EncodePng(new CapturedImage(new PixelRect(0, 0, width, height), width, height, width * 4, bgra));
    }

    private sealed class FakeHotkeyService : IHotkeyService
    {
        public HashSet<(HotkeyModifiers Modifiers, int VirtualKey)> ConflictingKeys { get; } = [];

        public Dictionary<(HotkeyModifiers Modifiers, int VirtualKey), Action> ActiveRegistrations { get; } = [];

        public int RegisterAttempts { get; private set; }

        public IDisposable Register(HotkeyModifiers modifiers, int virtualKey, Action callback)
        {
            RegisterAttempts++;
            (HotkeyModifiers, int) key = (modifiers, virtualKey);
            if (ConflictingKeys.Contains(key) || ActiveRegistrations.ContainsKey(key))
            {
                throw new HotkeyRegistrationException(modifiers, virtualKey, 1409, isConflict: true, "Conflict");
            }

            ActiveRegistrations[key] = callback;
            return new RegistrationToken(() => ActiveRegistrations.Remove(key));
        }

        public void SimulateTrigger(HotkeyBinding binding)
        {
            if (ActiveRegistrations.TryGetValue((binding.Modifiers, binding.VirtualKey), out Action? cb))
            {
                cb();
            }
        }

        public void Dispose() => ActiveRegistrations.Clear();

        private sealed class RegistrationToken(Action onDispose) : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    onDispose();
                }
            }
        }
    }
}
