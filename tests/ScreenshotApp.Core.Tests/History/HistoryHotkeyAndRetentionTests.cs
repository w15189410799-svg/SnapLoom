using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.History;

public sealed class HistoryHotkeyAndRetentionTests
{
    [Fact]
    public void HistoryPreferences_OpenHistoryHotkey_DefaultsNullNormalizesAndRoundTrips()
    {
        HistoryPreferences defaults = new();
        Assert.Null(defaults.OpenHistoryHotkey);

        HistoryPreferences normalizedValid = new HistoryPreferences
        {
            OpenHistoryHotkey = new HotkeyConfig
            {
                Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
                VirtualKey = HotkeyBinding.VirtualKeyH,
                DisplayName = string.Empty
            }
        }.Normalize();

        Assert.NotNull(normalizedValid.OpenHistoryHotkey);
        Assert.Equal("Ctrl+Shift+H", normalizedValid.OpenHistoryHotkey.DisplayName);

        // 非法或危险热键必须归 null，绝不可错误回退为 F1。
        HotkeyConfig[] invalidCandidates =
        [
            new HotkeyConfig { Modifiers = HotkeyModifiers.None, VirtualKey = 0 },
            new HotkeyConfig { Modifiers = HotkeyModifiers.None, VirtualKey = 0x41 }, // 裸 A
            new HotkeyConfig { Modifiers = HotkeyModifiers.Alt, VirtualKey = 0x73 },  // Alt+F4
            new HotkeyConfig { Modifiers = HotkeyModifiers.None, VirtualKey = HotkeyBinding.VirtualKeyF3 },
            new HotkeyConfig { Modifiers = HotkeyModifiers.Shift, VirtualKey = HotkeyBinding.VirtualKeyF3 },
            new HotkeyConfig { Modifiers = HotkeyModifiers.Alt, VirtualKey = HotkeyBinding.VirtualKeyF3 }
        ];

        foreach (HotkeyConfig invalid in invalidCandidates)
        {
            HistoryPreferences normalized = new HistoryPreferences { OpenHistoryHotkey = invalid }.Normalize();
            Assert.Null(normalized.OpenHistoryHotkey);
        }

        // 值语义相等性与 HashCode 必须包含 OpenHistoryHotkey。
        HistoryPreferences withCtrlShiftH = normalizedValid;
        HistoryPreferences sameCopy = new HistoryPreferences
        {
            OpenHistoryHotkey = HotkeyConfig.FromHotkeyBinding(HotkeyBinding.CtrlShiftH)
        }.Normalize();
        HistoryPreferences unbound = new HistoryPreferences().Normalize();

        Assert.Equal(withCtrlShiftH, sameCopy);
        Assert.Equal(withCtrlShiftH.GetHashCode(), sameCopy.GetHashCode());
        Assert.NotEqual(withCtrlShiftH, unbound);

        // 磁盘往返与旧版 config.json 向后兼容验证。
        string tempDir = Path.Combine(Path.GetTempPath(), $"snaploom_hist_hk_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string cfgPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(cfgPath);

            AppConfig saved = AppConfig.CreateDefault() with { History = withCtrlShiftH };
            Assert.True(store.TrySave(saved, out _));
            AppConfig reloaded = store.Load().Config;
            Assert.Equal("Ctrl+Shift+H", reloaded.History.OpenHistoryHotkey?.DisplayName);

            File.WriteAllText(cfgPath, """{"schemaVersion":1,"history":{"enabled":true,"maxItems":80}}""");
            AppConfig legacy = store.Load().Config;
            Assert.Null(legacy.History.OpenHistoryHotkey);
            Assert.Equal(80, legacy.History.MaxItems);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsHotkeyValidator_BidirectionalConflictAndHistoryRules_WorkAccurately()
    {
        HotkeyBinding captureF1 = HotkeyBinding.DefaultF1;
        HotkeyBinding historyCtrlShiftH = HotkeyBinding.CtrlShiftH;

        // 合法历史热键（含 Ctrl+Tab 安全组合）
        SettingsHotkeyValidationResult ctrlTab = SettingsHotkeyValidator.ValidateHistoryHotkey(
            HotkeyModifiers.Control,
            0x09,
            captureF1);
        Assert.True(ctrlTab.IsValid);
        Assert.Equal("Ctrl+Tab", ctrlTab.Binding?.DisplayName);

        // 历史热键与截屏热键撞键 -> 拦截
        SettingsHotkeyValidationResult historyCollidesCapture = SettingsHotkeyValidator.ValidateHistoryHotkey(
            captureF1.Modifiers,
            captureF1.VirtualKey,
            captureF1);
        Assert.False(historyCollidesCapture.IsValid);
        Assert.Contains("截屏热键", historyCollidesCapture.ErrorMessage, StringComparison.Ordinal);

        // 历史热键与内置贴图热键 / 系统高危键撞键 -> 拦截
        Assert.False(SettingsHotkeyValidator.ValidateHistoryHotkey(HotkeyModifiers.None, HotkeyBinding.VirtualKeyF3, captureF1).IsValid);
        Assert.False(SettingsHotkeyValidator.ValidateHistoryHotkey(HotkeyModifiers.Shift, HotkeyBinding.VirtualKeyF3, captureF1).IsValid);
        Assert.False(SettingsHotkeyValidator.ValidateHistoryHotkey(HotkeyModifiers.Alt, HotkeyBinding.VirtualKeyF3, captureF1).IsValid);
        Assert.False(SettingsHotkeyValidator.ValidateHistoryHotkey(HotkeyModifiers.Alt, 0x09, captureF1).IsValid);
        Assert.False(SettingsHotkeyValidator.ValidateHistoryHotkey(HotkeyModifiers.Alt, 0x73, captureF1).IsValid);

        // 截屏热键与已启用历史热键双向撞键 -> 拦截
        SettingsHotkeyValidationResult captureCollidesHistory = SettingsHotkeyValidator.ValidateCaptureHotkey(
            historyCtrlShiftH.Modifiers,
            historyCtrlShiftH.VirtualKey,
            historyCtrlShiftH);
        Assert.False(captureCollidesHistory.IsValid);
        Assert.Contains("历史热键", captureCollidesHistory.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Shift+H", captureCollidesHistory.ErrorMessage, StringComparison.Ordinal);

        // 不撞键且保持旧 2 参签名向后兼容
        Assert.True(SettingsHotkeyValidator.ValidateCaptureHotkey(HotkeyModifiers.Alt, HotkeyBinding.VirtualKeyA, historyCtrlShiftH).IsValid);
        Assert.True(SettingsHotkeyValidator.ValidateCaptureHotkey(HotkeyModifiers.Alt, HotkeyBinding.VirtualKeyA).IsValid);
    }

    [Fact]
    public void DiskHistoryStore_UpdateRetentionLimits_PrunesUnpinnedImmediatelyAndPreservesPinned()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"snaploom_prune_{Guid.NewGuid():N}");
        try
        {
            DiskHistoryStore store = new(tempDir);

            // 目录尚不存在时调低上限，绝不预建目录
            int emptyEvicted = store.UpdateRetentionLimits(new HistoryRetentionLimits(20, 50L * 1024 * 1024));
            Assert.Equal(0, emptyEvicted);
            Assert.False(Directory.Exists(tempDir));

            DateTimeOffset t0 = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
            HistoryEntry[] entries = new HistoryEntry[5];
            for (int i = 0; i < 5; i++)
            {
                byte[] png = CreateUniqueSolidPng(32, 32, (byte)(20 + i * 40), (byte)(100 + i * 20), (byte)(200 - i * 30));
                HistoryStoreWriteResult write = store.RecordCapture(
                    new HistoryStoreWriteRequest(png, 32, 32, HistoryDeliveryKind.Clipboard, CapturedAtUtc: t0.AddMinutes(i)));
                Assert.True(write.Succeeded);
                entries[i] = write.Entry!;
            }

            // 将最旧条目 entries[0] 设为收藏保护项
            Assert.NotNull(store.SetPinned(entries[0].Id, true));

            // 将 MaxItems 调低至 3：应淘汰 entries[1] 与 entries[2]（最旧的非收藏项），保留收藏项 entries[0] 和最新的 entries[3]、entries[4]
            int evicted = store.UpdateRetentionLimits(new HistoryRetentionLimits(MaxItems: 3, MaxTotalBytes: 100L * 1024 * 1024));
            Assert.Equal(2, evicted);

            IReadOnlyList<HistoryEntry> remaining = store.Query();
            Assert.Equal(3, remaining.Count);
            Assert.Contains(remaining, e => e.Id == entries[0].Id && e.IsPinned);
            Assert.Contains(remaining, e => e.Id == entries[3].Id);
            Assert.Contains(remaining, e => e.Id == entries[4].Id);
            Assert.DoesNotContain(remaining, e => e.Id == entries[1].Id || e.Id == entries[2].Id);

            // 被淘汰条目的磁盘媒体文件已一并清理
            Assert.True(store.TryGetImagePath(entries[1], out string evictedImg1));
            Assert.False(File.Exists(evictedImg1));
            Assert.True(store.TryGetImagePath(entries[0], out string pinnedImg0));
            Assert.True(File.Exists(pinnedImg0));

            // 调低字节上限（只够放 2 条）时继续淘汰非收藏的 entries[3]，仍保留收藏项 entries[0]
            long twoEntryBudget = entries[0].TotalBytesLength + entries[4].TotalBytesLength;
            int byteEvicted = store.UpdateRetentionLimits(new HistoryRetentionLimits(MaxItems: 10, MaxTotalBytes: twoEntryBudget));
            Assert.Equal(1, byteEvicted);

            IReadOnlyList<HistoryEntry> afterBytePrune = store.Query();
            Assert.Equal(2, afterBytePrune.Count);
            Assert.Contains(afterBytePrune, e => e.Id == entries[0].Id);
            Assert.Contains(afterBytePrune, e => e.Id == entries[4].Id);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DiskHistoryStore_RecordCaptureWithDefaultLimits_ReadsUpdatedLimitsUnderLockConcurrently()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"snaploom_concurrent_limits_{Guid.NewGuid():N}");
        try
        {
            DiskHistoryStore store = new(tempDir, defaultLimits: new HistoryRetentionLimits(MaxItems: 50, MaxTotalBytes: 150L * 1024 * 1024));
            DateTimeOffset baseTime = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

            using CancellationTokenSource stopCts = new();
            Task updater = Task.Run(() =>
            {
                int step = 0;
                while (!stopCts.IsCancellationRequested)
                {
                    int items = (step++ % 2 == 0) ? 4 : 6;
                    _ = store.UpdateRetentionLimits(new HistoryRetentionLimits(items, 100L * 1024 * 1024), pruneImmediately: true);
                }
            });

            for (int i = 0; i < 16; i++)
            {
                byte[] png = CreateUniqueSolidPng(24, 24, (byte)((i * 15) % 256), (byte)((i * 31) % 256), (byte)((i * 47) % 256));
                HistoryStoreWriteResult write = store.RecordCapture(
                    new HistoryStoreWriteRequest(png, 24, 24, HistoryDeliveryKind.Clipboard, CapturedAtUtc: baseTime.AddSeconds(i * 5)),
                    limits: null);
                Assert.True(write.Succeeded);
            }

            stopCts.Cancel();
            await updater;

            // 最终收紧默认上限至 3 条后，紧接一次无显式 limits 的 RecordCapture 必须在锁内生效最新默认上限（总条数 <= 3）。
            _ = store.UpdateRetentionLimits(new HistoryRetentionLimits(MaxItems: 3, MaxTotalBytes: 100L * 1024 * 1024), pruneImmediately: false);
            byte[] finalPng = CreateUniqueSolidPng(24, 24, 250, 10, 125);
            HistoryStoreWriteResult finalWrite = store.RecordCapture(
                new HistoryStoreWriteRequest(finalPng, 24, 24, HistoryDeliveryKind.Clipboard, CapturedAtUtc: baseTime.AddMinutes(5)),
                limits: null);
            Assert.True(finalWrite.Succeeded);
            Assert.Equal(3, store.GetStats().TotalCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] CreateUniqueSolidPng(int width, int height, byte r, byte g, byte b)
    {
        byte[] bgra = new byte[width * height * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = b;
            bgra[i + 1] = g;
            bgra[i + 2] = r;
            bgra[i + 3] = 255;
        }

        CapturedImage image = new(new PixelRect(0, 0, width, height), width, height, width * 4, bgra);
        return ImageCodec.EncodePng(image);
    }
}
