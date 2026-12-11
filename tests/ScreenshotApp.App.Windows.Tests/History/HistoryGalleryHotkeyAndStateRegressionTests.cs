using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.History.HistoryGallerySearchAndReplayTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryGalleryHotkeyAndStateRegressionTests
{
    [Fact]
    public void GlobalPinHotkey_AndSearchDebounceShortcuts_FlushPendingSearchAndSwallowEmptyActiveWindow()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                FakeClock clock = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryEntry alpha = SeedEntry(store, clock, 100, 80, 20, 120, 220, "Alpha Report", "Code.exe");
                clock.Advance(TimeSpan.FromMinutes(1));
                HistoryEntry beta = SeedEntry(store, clock, 100, 80, 220, 80, 20, "Beta Notes", "notepad.exe");

                List<(string Action, string Id, bool Bypass)> calls = [];
                HistoryWindowBridge bridge = CreateTrackedBridge(store, calls);

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);
                Assert.Equal(beta.Id, window.SelectedItem?.EntryId);

                // Blocker #6：搜索防抖 80ms 内直接按 Enter，必须先同步刷新搜索再复制 Alpha（绝不误复制 Beta）
                _ = window.SearchTextBox.Focus();
                PresentationSource source = PresentationSource.FromVisual(window)!;
                window.SearchTextBox.Text = "Alpha";
                RaisePreviewKey(window, source, Key.Enter);
                Assert.Single(calls);
                Assert.Equal(("copy", alpha.Id, true), calls[0]);

                // Blocker #2：全局 F3 转发在防抖期内先刷新搜索并贴图过滤结果；命中空列表时仍吞键绝不回退贴剪贴板
                window.SearchTextBox.Text = "Beta";
                Assert.True(App.TryDispatchGlobalPinHotkeyToHistoryGallery(
                    isRecordingCaptureHotkey: false,
                    isScrollingActive: false,
                    isOverlayActive: false,
                    historyWindow: window,
                    isWindowActiveOverrideForTesting: true));
                Assert.Equal(2, calls.Count);
                Assert.Equal(("pin", beta.Id, true), calls[1]);

                window.SearchTextBox.Text = "NoSuchKeywordXYZ";
                Assert.True(App.TryDispatchGlobalPinHotkeyToHistoryGallery(
                    false, false, false, window, isWindowActiveOverrideForTesting: true));
                Assert.Equal(2, calls.Count);

                // 覆盖层/滚动会话/热键录制或浮窗未激活时，返回 false 放行给原链路
                Assert.False(App.TryDispatchGlobalPinHotkeyToHistoryGallery(true, false, false, window, true));
                Assert.False(App.TryDispatchGlobalPinHotkeyToHistoryGallery(false, true, false, window, true));
                Assert.False(App.TryDispatchGlobalPinHotkeyToHistoryGallery(false, false, true, window, true));
                Assert.False(App.TryDispatchGlobalPinHotkeyToHistoryGallery(false, false, false, window, false));

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                Assert.False(App.TryDispatchGlobalPinHotkeyToHistoryGallery(false, false, false, window, true));
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void InFlightOcrAndCustomCli_RetriggerSwitchAndClose_NeverThrowObjectDisposedException()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                FakeClock clock = new(new DateTimeOffset(2026, 12, 11, 9, 30, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                _ = SeedEntry(store, clock, 80, 60, 10, 110, 210, "Item A", "a.exe");
                clock.Advance(TimeSpan.FromMinutes(1));
                _ = SeedEntry(store, clock, 80, 60, 210, 110, 10, "Item B", "b.exe");

                TaskCompletionSource<bool> ocrEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<bool> ocrRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<bool> cliEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<bool> cliRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
                List<Exception> unexpectedErrors = [];

                CustomActionConfig cliAction = new()
                {
                    Id = "cli-cts",
                    Name = "慢脚本",
                    Executable = "cmd.exe",
                    Arguments = ["/c", "echo", "{file}"],
                    Enabled = true,
                    TargetScope = CustomActionTargetScope.Single
                };

                HistoryWindowBridge bridge = CreateTrackedBridge(
                    store,
                    calls: [],
                    cliActions: [cliAction],
                    runCliAsync: async (_, _, bypass, ct) =>
                    {
                        Assert.True(bypass);
                        cliEntered.TrySetResult(true);
                        await cliRelease.Task.ConfigureAwait(false);
                        try
                        {
                            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            _ = linked.Token.IsCancellationRequested;
                        }
                        catch (ObjectDisposedException ex)
                        {
                            unexpectedErrors.Add(ex);
                        }

                        ct.ThrowIfCancellationRequested();
                        return new HistoryActionOutcome(true, "ok");
                    },
                    runOcrAsync: async (entry, ct) =>
                    {
                        _ = entry;
                        ocrEntered.TrySetResult(true);
                        await ocrRelease.Task.ConfigureAwait(false);
                        try
                        {
                            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            bool cancelled = linked.Token.IsCancellationRequested;
                            _ = cancelled;
                        }
                        catch (ObjectDisposedException ex)
                        {
                            unexpectedErrors.Add(ex);
                        }

                        ct.ThrowIfCancellationRequested();
                        return new HistoryOcrOutcome(true, "ok", "ok");
                    });

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                Task ocrTask = window.TriggerExtractOcrAsync();
                Task cliTask = window.TriggerRunCustomActionAsync(cliAction);
                WaitUntilCompleted(dispatcher, Task.WhenAll(ocrEntered.Task, cliEntered.Task));

                // 在途期间切选条目并直接关窗（触发取消），绝不能提前 Dispose CTS
                window.HistoryListBox.SelectedIndex = 1;
                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                // 放行在途后台回调执行 CreateLinkedTokenSource(ct)，断言 0 ObjectDisposedException
                ocrRelease.TrySetResult(true);
                cliRelease.TrySetResult(true);
                WaitUntilCompleted(dispatcher, Task.WhenAll(ocrTask, cliTask));

                Assert.Empty(unexpectedErrors);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void OcrStateMachine_SurvivesBridgeRefresh_StaleCancelDoesNotCorruptNewOcr_AndInternalCancelRecoversButton()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                FakeClock clock = new(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryEntry e1 = SeedEntry(store, clock, 80, 60, 40, 140, 240, "Entry 1", "a.exe");
                clock.Advance(TimeSpan.FromMinutes(1));
                HistoryEntry e2 = SeedEntry(store, clock, 80, 60, 240, 140, 40, "Entry 2", "b.exe");

                int callSeq = 0;
                TaskCompletionSource<HistoryOcrOutcome> call1Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<HistoryOcrOutcome> call2Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<HistoryOcrOutcome> call3Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

                HistoryWindowBridge bridge = CreateTrackedBridge(
                    store,
                    calls: [],
                    runOcrAsync: async (entry, ct) =>
                    {
                        int seq = Interlocked.Increment(ref callSeq);
                        if (seq == 1)
                        {
                            return await call1Tcs.Task.ConfigureAwait(false);
                        }

                        if (seq == 2)
                        {
                            await call2Tcs.Task.ConfigureAwait(false);
                            ct.ThrowIfCancellationRequested();
                            return new HistoryOcrOutcome(true, "stale", "stale");
                        }

                        if (seq == 3)
                        {
                            return await call3Tcs.Task.ConfigureAwait(false);
                        }

                        throw new OperationCanceledException("Simulated internal OCR timeout");
                    });

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);
                Assert.Equal(e2.Id, window.SelectedItem?.EntryId);

                // 场景 A：OCR 运行期间桥接状态刷新重建全部 VM，完成后绝不永久卡死且正确展示已提取文本
                Task ocr1 = window.TriggerExtractOcrAsync();
                Assert.True(window.IsRunningOcr);
                Assert.False(window.ExtractOcrButton.IsEnabled);

                bridge.NotifyStateChanged();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                HistoryEntry updatedE2 = store.UpdateOcrText(e2.Id, "已刷新后仍命中文字")!;
                call1Tcs.SetResult(new HistoryOcrOutcome(true, "已刷新后仍命中文字", "已提取", updatedE2));
                WaitUntilCompleted(dispatcher, ocr1);

                Assert.False(window.IsRunningOcr);
                Assert.True(window.ExtractOcrButton.IsEnabled);
                Assert.Equal("已刷新后仍命中文字", window.SelectedItem?.OcrText);
                Assert.Equal(Visibility.Visible, window.OcrTextBox.Visibility);

                // 场景 B：在途 OCR #2 切选 e1 并立即发起 OCR #3，旧任务迟到取消绝不冲掉 OCR #3 运行态
                Task ocr2 = window.TriggerExtractOcrAsync();
                window.HistoryListBox.SelectedIndex = 1;
                Assert.Equal(e1.Id, window.SelectedItem?.EntryId);

                Task ocr3 = window.TriggerExtractOcrAsync();
                Assert.True(window.IsRunningOcr);
                Assert.False(window.ExtractOcrButton.IsEnabled);

                call2Tcs.SetResult(new HistoryOcrOutcome(false, string.Empty, "cancelled"));
                WaitUntilCompleted(dispatcher, ocr2);
                Assert.True(window.IsRunningOcr);
                Assert.False(window.ExtractOcrButton.IsEnabled);

                HistoryEntry updatedE1 = store.UpdateOcrText(e1.Id, "条目1新文字")!;
                call3Tcs.SetResult(new HistoryOcrOutcome(true, "条目1新文字", "已提取", updatedE1));
                WaitUntilCompleted(dispatcher, ocr3);
                Assert.False(window.IsRunningOcr);
                Assert.True(window.ExtractOcrButton.IsEnabled);

                // 场景 C：同条目内部超时抛 OperationCanceledException，按钮必须立刻恢复可用
                Task ocr4 = window.TriggerExtractOcrAsync();
                WaitUntilCompleted(dispatcher, ocr4);
                Assert.False(window.IsRunningOcr);
                Assert.True(window.ExtractOcrButton.IsEnabled);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    internal static HistoryWindowBridge CreateTrackedBridge(
        DiskHistoryStore store,
        List<(string Action, string Id, bool Bypass)> calls,
        IReadOnlyList<CustomActionConfig>? cliActions = null,
        Func<HistoryEntry, CustomActionConfig, bool, CancellationToken, Task<HistoryActionOutcome>>? runCliAsync = null,
        Func<HistoryEntry, CancellationToken, Task<HistoryOcrOutcome>>? runOcrAsync = null) => new()
        {
            QueryEntries = q => store.Query(q),
            GetStats = () => store.GetStats(),
            IsHistoryEnabled = () => true,
            GetRemainingPauseDuration = () => TimeSpan.Zero,
            ReadThumbnailBytes = e => App.ReadHistoryThumbnailBytesCore(store, e),
            ReadImageBytes = e => App.ReadHistoryImageBytesCore(store, e),
            PauseHistoryFor15Minutes = static () => { },
            ResumeHistory = static () => { },
            SetPinned = (id, p) => store.SetPinned(id, p),
            DeleteEntry = id => store.DeleteEntry(id),
            ClearAllHistory = () => store.ClearAll(),
            CopyImage = (e, bypass) => { calls.Add(("copy", e.Id, bypass)); return new(true, "已复制"); },
            PinImage = (e, bypass) => { calls.Add(("pin", e.Id, bypass)); return new(true, "已贴图"); },
            EnqueueImage = (e, bypass) => { calls.Add(("enqueue", e.Id, bypass)); return new(true, "已入队"); },
            BeautifyImage = (e, bypass) => { calls.Add(("beautify", e.Id, bypass)); return new(true, "已美化"); },
            GetEnabledSingleCustomActions = () => cliActions ?? [],
            RunCustomActionAsync = runCliAsync,
            RecognizeAndSaveOcrAsync = runOcrAsync,
            CopyText = static _ => true,
            RevealInExplorer = static _ => new(true, "已定位")
        };

    private static void RaisePreviewKey(UIElement target, PresentationSource source, Key key)
    {
        KeyEventArgs args = new(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        target.RaiseEvent(args);
    }
}
