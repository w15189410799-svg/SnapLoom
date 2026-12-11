using System.IO;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class SelectionBeautifyCaptureFreezeTests
{
    [Fact]
    public void SelectionBeautify_FreezesPausedDisabledAndPrivacyStateAtCaptureMoment()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_SelBeautifyFreeze_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunOnStaThread(dispatcher =>
            {
                _ = dispatcher;
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                HistoryPreferences prefs = new() { Enabled = true };
                DiskHistoryStore store = new(tempDir);
                using HistoryCoordinator history = new(store, () => prefs);

                List<PinQueueEnqueueContext?> pushedContexts = [];
                using PinWindowManager pinManager = new(
                    new FakeMonitorService(Primary100),
                    copyImageAction: _ => true,
                    beautifyDeliveredHandler: (title, proc, binding, img, kind, redactionCount) =>
                        _ = App.TryRecordBeautifyDeliveryCore(history, title, proc, binding, img, kind, redactionCount: redactionCount),
                    saveImageWithResultAction: (img, owner) =>
                    {
                        if (owner is BeautifyPreviewWindow bw)
                        {
                            _ = App.TryRecordBeautifyDeliveryCore(
                                history,
                                bw.SourceWindowTitle,
                                bw.SourceProcessName,
                                bw.SourceHistoryBinding,
                                img,
                                HistoryDeliveryKind.Beautify | HistoryDeliveryKind.FileSave,
                                redactionCount: bw.SourceRedactionCount);
                        }

                        return true;
                    },
                    pushToQueueWithContextAction: (_, ctx) =>
                    {
                        pushedContexts.Add(ctx);
                        return true;
                    });

                // 1. 托盘暂停 15 分钟期间截屏按 B 进美化预览：立刻冻结排除态；即使恢复历史后再复制/保存/入队也不落盘
                history.PauseFor(TimeSpan.FromMinutes(15));
                HistoryPinBinding? pausedBinding = App.CreateSelectionBeautifyHistoryBindingCore(
                    history,
                    prefs,
                    "Chrome Incognito Tab",
                    "chrome.exe");
                Assert.NotNull(pausedBinding);
                Assert.True(pausedBinding.IsExcludedFromHistory);

                BeautifyPreviewWindow pausedWin = pinManager.OpenBeautifyWindowForImage(
                    CreateSolidImage(new PixelRect(0, 0, 100, 60), r: 180, g: 60, b: 60),
                    sourceWindowTitle: "Chrome Incognito Tab",
                    sourceProcessName: "chrome.exe",
                    sourceHistoryBinding: pausedBinding,
                    sourceRedactionCount: 1);

                history.Resume();
                Assert.False(history.IsPaused);

                Assert.True(pausedWin.CopyBeautifiedImage());
                Assert.True(pausedWin.SaveBeautifiedImage());
                Assert.True(pausedWin.PushBeautifiedImageToQueue());
                PinQueueEnqueueContext pushedCtx = Assert.Single(pushedContexts)!;
                Assert.True(pushedCtx.HistoryBinding?.IsExcludedFromHistory);

                // 2. 历史关闭期间截屏按 B：冻结排除态；随后重新开启历史仍不落盘
                prefs = new HistoryPreferences { Enabled = false };
                HistoryPinBinding? disabledBinding = App.CreateSelectionBeautifyHistoryBindingCore(
                    history,
                    prefs,
                    "Notes - Notepad",
                    "notepad.exe");
                Assert.True(disabledBinding?.IsExcludedFromHistory);

                prefs = new HistoryPreferences { Enabled = true };
                BeautifyPreviewWindow disabledWin = pinManager.OpenBeautifyWindowForImage(
                    CreateSolidImage(new PixelRect(0, 0, 90, 60), r: 60, g: 120, b: 180),
                    sourceWindowTitle: "Notes - Notepad",
                    sourceProcessName: "notepad.exe",
                    sourceHistoryBinding: disabledBinding);
                Assert.True(disabledWin.CopyBeautifiedImage());

                // 3. 敏感进程截屏按 B：立即冻结排除态
                HistoryPinBinding? keepassBinding = App.CreateSelectionBeautifyHistoryBindingCore(
                    history,
                    prefs,
                    "Vault - KeePass",
                    "KeePass.exe");
                Assert.True(keepassBinding?.IsExcludedFromHistory);

                // 4. 正常开启且非敏感选区按 B：不冻结排除态；若交付前未暂停则正常入库保留脱敏数；若交付前中途暂停则仍被拦截
                HistoryPinBinding? allowedBinding = App.CreateSelectionBeautifyHistoryBindingCore(
                    history,
                    prefs,
                    "Design.fig - Figma",
                    "Figma.exe");
                Assert.Null(allowedBinding);

                BeautifyPreviewWindow allowedWin = pinManager.OpenBeautifyWindowForImage(
                    CreateSolidImage(new PixelRect(0, 0, 120, 80), r: 40, g: 170, b: 90),
                    sourceWindowTitle: "Design.fig - Figma",
                    sourceProcessName: "Figma.exe",
                    sourceHistoryBinding: allowedBinding,
                    sourceRedactionCount: 3);

                history.PauseFor(TimeSpan.FromMinutes(15));
                Assert.True(allowedWin.CopyBeautifiedImage());
                history.Resume();
                Assert.True(allowedWin.SaveBeautifiedImage());

                Assert.True(history.FlushAndStop());

                IReadOnlyList<HistoryEntry> entries = store.Query(new HistoryQuery());
                HistoryEntry single = Assert.Single(entries);
                Assert.Equal("Figma.exe", single.SourceProcessName);
                Assert.Equal(3, single.RedactionCount);
                Assert.True(single.IsRedacted);
                Assert.Equal(HistoryDeliveryKind.Beautify | HistoryDeliveryKind.FileSave, single.DeliveryKinds);

                pinManager.CloseAll();
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
