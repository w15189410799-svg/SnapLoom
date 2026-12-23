using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryGallerySearchAndReplayTests
{
    [Fact]
    public void SearchFilterChips_Shortcuts_ReplayActions_AllPassBypassHistoryTrue_AndOcrWritesBackSearchable()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);

                HistoryEntry e1 = SeedEntry(store, clock, 120, 80, 30, 120, 210, "VS Code - Program.cs", "Code.exe", isRedacted: false, redactionCount: 0);
                clock.Advance(TimeSpan.FromMinutes(1));
                HistoryEntry e2 = SeedEntry(store, clock, 140, 90, 200, 60, 40, "账单明细 隐私脱敏", "chrome.exe", isRedacted: true, redactionCount: 2);
                _ = store.SetPinned(e2.Id, isPinned: true);

                List<(string Action, string EntryId, bool BypassHistory)> replayCalls = [];
                List<string> copiedTexts = [];
                List<string> revealedIds = [];
                CustomActionConfig cliAction = new()
                {
                    Id = "cli-1",
                    Name = "本地脚本",
                    Executable = "cmd.exe",
                    Arguments = ["/c", "echo", "{file}"],
                    Enabled = true,
                    TargetScope = CustomActionTargetScope.Single
                };

                FakeOcrService fakeOcr = new((_, _) =>
                {
                    OcrLine line = new(
                        "发票编号 INV-9527",
                        [new OcrWord("发票编号 INV-9527", new PixelRect(4, 4, 80, 16))],
                        new PixelRect(4, 4, 80, 16));
                    return Task.FromResult(OcrRecognitionResult.Success("zh-CN", [line]));
                });

                bool isPaused = false;
                TimeSpan pauseRemaining = TimeSpan.Zero;
                HistoryWindowBridge bridge = new()
                {
                    QueryEntries = q => store.Query(q),
                    GetStats = () => store.GetStats(),
                    IsHistoryEnabled = () => true,
                    GetRemainingPauseDuration = () => isPaused ? pauseRemaining : TimeSpan.Zero,
                    ReadThumbnailBytes = entry => App.ReadHistoryThumbnailBytesCore(store, entry),
                    ReadImageBytes = entry => App.ReadHistoryImageBytesCore(store, entry),
                    PauseHistoryFor15Minutes = () => { isPaused = true; pauseRemaining = TimeSpan.FromMinutes(15); },
                    ResumeHistory = () => { isPaused = false; pauseRemaining = TimeSpan.Zero; },
                    SetPinned = (id, pinned) => store.SetPinned(id, pinned),
                    DeleteEntry = id => store.DeleteEntry(id),
                    ClearAllHistory = () => store.ClearAll(),
                    CopyImage = (entry, bypass) =>
                    {
                        replayCalls.Add(("copy", entry.Id, bypass));
                        return new HistoryActionOutcome(true, "已复制");
                    },
                    PinImage = (entry, bypass) =>
                    {
                        replayCalls.Add(("pin", entry.Id, bypass));
                        return new HistoryActionOutcome(true, "已贴图");
                    },
                    EnqueueImage = (entry, bypass) =>
                    {
                        replayCalls.Add(("enqueue", entry.Id, bypass));
                        return new HistoryActionOutcome(true, "已入队");
                    },
                    BeautifyImage = (entry, bypass) =>
                    {
                        replayCalls.Add(("beautify", entry.Id, bypass));
                        return new HistoryActionOutcome(true, "已美化");
                    },
                    GetEnabledSingleCustomActions = () => [cliAction],
                    RunCustomActionAsync = (entry, action, bypass, _) =>
                    {
                        replayCalls.Add(($"cli:{action.Id}", entry.Id, bypass));
                        return Task.FromResult(new HistoryActionOutcome(true, "CLI 完成"));
                    },
                    RecognizeAndSaveOcrAsync = (entry, ct) => App.RecognizeAndSaveHistoryOcrAsyncCore(store, fakeOcr, entry, ct),
                    CopyText = text => { copiedTexts.Add(text); return true; },
                    RevealInExplorer = entry => { revealedIds.Add(entry.Id); return new HistoryActionOutcome(true, "已定位"); }
                };

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                Assert.Equal(2, window.Items.Count);
                Assert.Equal(Visibility.Visible, window.CustomActionsButton.Visibility);

                // 4 筛选芯片联动（收藏 / 已脱敏 / 有文字 / 全部）
                window.FilterPinnedChip.IsChecked = true;
                Assert.Single(window.Items);
                Assert.Equal(e2.Id, window.Items[0].EntryId);

                window.FilterRedactedChip.IsChecked = true;
                Assert.Single(window.Items);
                Assert.Equal(e2.Id, window.Items[0].EntryId);

                window.FilterHasTextChip.IsChecked = true;
                Assert.Empty(window.Items);

                window.FilterAllChip.IsChecked = true;
                Assert.Equal(2, window.Items.Count);

                // 多词检索命中 e1
                window.SearchTextBox.Text = "Code Program";
                window.ExecuteSearchNowForTesting();
                Assert.Single(window.Items);
                Assert.Equal(e1.Id, window.Items[0].EntryId);

                // 单张按需 OCR 回写 DiskHistoryStore.UpdateOcrText 并立即被搜索与「有文字」芯片命中
                Task ocrTask = window.TriggerExtractOcrAsync();
                WaitUntilCompleted(dispatcher, ocrTask);
                Assert.Contains("INV-9527", store.GetEntryById(e1.Id)?.OcrText ?? string.Empty);

                window.SearchTextBox.Text = "INV-9527";
                window.ExecuteSearchNowForTesting();
                Assert.Single(window.Items);
                Assert.Equal(e1.Id, window.Items[0].EntryId);

                window.FilterHasTextChip.IsChecked = true;
                Assert.Single(window.Items);
                Assert.Equal(e1.Id, window.Items[0].EntryId);

                window.CopyOcrTextButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Single(copiedTexts);
                Assert.Contains("INV-9527", copiedTexts[0]);

                // 切回全部，逐项触发复现动作与定位文件，强断言全部 bypassHistory == true
                window.FilterAllChip.IsChecked = true;
                window.SearchTextBox.Text = string.Empty;
                window.ExecuteSearchNowForTesting();
                Assert.Equal(2, window.Items.Count);

                window.TriggerCopySelectedImage();
                window.TriggerPinSelectedImage();
                window.TriggerEnqueueSelectedImage();
                window.TriggerBeautifySelectedImage();
                Task cliTask = window.TriggerRunCustomActionAsync(cliAction);
                WaitUntilCompleted(dispatcher, cliTask);
                window.TriggerRevealSelectedFile();

                Assert.Equal(5, replayCalls.Count);
                Assert.All(replayCalls, call => Assert.True(call.BypassHistory));
                Assert.Equal(["copy", "pin", "enqueue", "beautify", "cli:cli-1"], replayCalls.Select(c => c.Action).ToArray());
                Assert.Single(revealedIds);
                Assert.Equal(2, store.GetStats().TotalCount);

                // 暂停 15 分钟倒计时横幅与恢复
                window.PauseToggleButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(isPaused);
                Assert.True(window.IsPauseBannerVisible);
                window.ResumeFromBannerButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(isPaused);
                Assert.False(window.IsPauseBannerVisible);

                // 内联二次确认焚毁（严禁弹窗；Esc 先收起确认条，再点确认焚毁彻底清空）
                window.ClearAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(window.IsClearConfirmVisible);
                window.CancelClearAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(window.IsClearConfirmVisible);
                Assert.Equal(2, store.GetStats().TotalCount);

                window.ClearAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.ConfirmClearAllButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(window.IsClearConfirmVisible);
                Assert.Equal(0, store.GetStats().TotalCount);
                Assert.Empty(window.Items);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void TrayMenu_IncludesOpenHistoryGalleryTopEntry_AndFoldsPauseAndClearIntoHistorySubMenu()
    {
        bool openClicked = false;
        bool pauseClicked = false;
        bool clearClicked = false;
        List<TrayMenuItem> historyItems = App.CreateHistoryTrayMenuItems(
            historyEnabled: true,
            remainingPauseDuration: TimeSpan.Zero,
            storedCount: 3,
            onPauseHistory: () => pauseClicked = true,
            onResumeHistory: static () => { },
            onClearHistory: () => clearClicked = true,
            onOpenHistory: () => openClicked = true);

        Assert.Equal(2, historyItems.Count);
        Assert.Equal("历史记录...", historyItems[0].Text);
        Assert.True(historyItems[0].IsEnabled);
        Assert.Empty(historyItems[0].Children);
        historyItems[0].OnClick!.Invoke();
        Assert.True(openClicked);

        TrayMenuItem managementSubMenu = historyItems[1];
        Assert.Equal("历史管理", managementSubMenu.Text);
        Assert.Equal(2, managementSubMenu.Children.Count);
        Assert.Equal("暂停历史记录 (15 分钟)", managementSubMenu.Children[0].Text);
        Assert.Equal("清空截屏历史 (3)", managementSubMenu.Children[1].Text);

        List<TrayMenuItem> slim = App.CreateSlimTrayMenuItems(
            HotkeyBinding.DefaultF1,
            HotkeyBindState.Bound,
            HotkeyBindState.Bound,
            livePinItems: [],
            queuedItems: 0,
            pinWorkspaceItem: TrayMenuItem.SubMenu("贴图工作台", []),
            ocrItem: TrayMenuItem.SubMenu("离线 OCR 引擎", []),
            privilegeItem: TrayMenuItem.Command("管理员模式重启", static () => { }),
            onTriggerCapture: static () => { },
            onPinFromClipboard: static () => { },
            onRebindPinHotkey: static () => { },
            onShowQueueDock: static () => { },
            onClearQueue: static () => { },
            onOpenSettings: static () => { },
            onExit: static () => { },
            historyItems: historyItems);

        string[] labels = slim.Where(i => !i.IsSeparator).Select(i => i.Text).ToArray();
        Assert.Contains("历史记录...", labels);
        Assert.Contains("历史管理", labels);
        Assert.DoesNotContain("暂停历史记录 (15 分钟)", labels);
        Assert.DoesNotContain("清空截屏历史 (3)", labels);

        TrayMenuItem slimHistorySub = Assert.Single(slim, i => i.Text == "历史管理");
        slimHistorySub.Children[0].OnClick!.Invoke();
        slimHistorySub.Children[1].OnClick!.Invoke();
        Assert.True(pauseClicked);
        Assert.True(clearClicked);
    }

    internal static HistoryEntry SeedEntry(
        DiskHistoryStore store,
        TimeProvider clock,
        int width,
        int height,
        byte r,
        byte g,
        byte b,
        string title,
        string processName,
        bool isRedacted = false,
        int redactionCount = 0)
    {
        CapturedImage img = CreateSolidImage(width, height, r, g, b);
        byte[] png = ImageCodec.EncodePng(img);
        HistoryStoreWriteResult result = store.RecordCapture(new HistoryStoreWriteRequest(
            PngBytes: png,
            Width: width,
            Height: height,
            DeliveryKinds: HistoryDeliveryKind.Clipboard,
            SourceWindowTitle: title,
            SourceProcessName: processName,
            IsRedacted: isRedacted,
            RedactionCount: redactionCount,
            CapturedAtUtc: clock.GetUtcNow()));
        Assert.True(result.Succeeded);
        Assert.NotNull(result.Entry);
        return result.Entry!;
    }

    internal static void PumpDispatcher(Dispatcher dispatcher, DispatcherPriority priority = DispatcherPriority.Background)
    {
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(
            priority,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    internal static void WaitUntilCompleted(Dispatcher dispatcher, Task task, int timeoutMs = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            PumpDispatcher(dispatcher, DispatcherPriority.Background);
            Thread.Sleep(10);
        }

        PumpDispatcher(dispatcher, DispatcherPriority.Background);
        Assert.True(task.IsCompleted, "Timed out waiting for async UI task completion.");
        task.GetAwaiter().GetResult();
    }
}
