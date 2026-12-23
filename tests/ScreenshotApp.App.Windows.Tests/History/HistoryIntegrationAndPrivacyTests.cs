using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.App.Windows.Tests.Pinning;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryIntegrationAndPrivacyTests
{
    [Fact]
    public void PinSmartRedaction_NeverWritesRawOcrTextToHistory_WhileRedactedExportOverwritesAndActiveOcrWritesBack()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryPreferences prefs = new() { Enabled = true };
                using HistoryCoordinator coordinator = new(store, () => prefs, clock);

                int ocrCallCount = 0;
                FakeOcrService fakeOcr = new((_, _) =>
                {
                    ocrCallCount++;
                    if (ocrCallCount == 1)
                    {
                        // 第 1 次为智能脱敏扫描未打码原图：包含真实手机号原文，严禁写入历史索引
                        OcrLine secretLine = new(
                            "电话 13812345678",
                            [
                                new OcrWord("电话", new PixelRect(8, 12, 30, 18)),
                                new OcrWord("13812345678", new PixelRect(44, 12, 96, 18))
                            ],
                            new PixelRect(8, 12, 132, 18));
                        return Task.FromResult(OcrRecognitionResult.Success("zh-CN", [secretLine]));
                    }

                    // 第 2 次为用户对已烘焙脱敏成图主动取字：仅含脱敏后可见摘要
                    OcrLine safeLine = new(
                        "公开标题 脱敏完成",
                        [new OcrWord("公开标题 脱敏完成", new PixelRect(8, 40, 110, 18))],
                        new PixelRect(8, 40, 110, 18));
                    return Task.FromResult(OcrRecognitionResult.Success("zh-CN", [safeLine]));
                });

                using PinWindowManager manager = new(
                    new PinWindowLiveAnnotationsTestSupport.FakeMonitorService(Primary100),
                    copyImageAction: _ => true,
                    ocrService: fakeOcr,
                    copyTextAction: _ => true,
                    privacyPreferencesProvider: () => new PrivacyPreferences(),
                    pinDeliveredHandler: (win, img, kind, redactions) =>
                        _ = coordinator.TryEnqueuePinSecondaryDelivery(new HistoryPinDeliveryInput(
                            img, kind, win.HistoryBinding, win.SourceWindowTitle, win.SourceProcessName, RedactionCount: redactions)),
                    pinActiveTextExtractedHandler: (win, text) =>
                        _ = coordinator.TryEnqueueActiveOcrTextUpdate(win.HistoryBinding, text));

                CapturedImage rawImage = CreatePatternImage(180, 90);
                HistoryPinBinding binding = new();
                PinWindow pin = manager.PinAtSelection(rawImage, null, "Customer Info", "Code.exe", binding);
                Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                    rawImage, HistoryDeliveryKind.Pin, "Customer Info", "Code.exe", PinBinding: binding)));

                // 1. 触发智能脱敏 -> 必须打码，且绝不把 "13812345678" 写入历史 OCR
                Assert.True(pin.EnterAnnotationEditMode());
                Task smartRedactTask = pin.SmartRedactAsync();
                FlushUntil(dispatcher, () => smartRedactTask.IsCompleted);
                Assert.True(pin.CountCurrentRedactions() >= 1);

                pin.ExitAnnotationEditMode(commitPending: true);

                // 2. 二次脱敏后复制导出 -> 覆写原历史条目且 OCR 仍为 null
                clock.Advance(TimeSpan.FromSeconds(15));
                Assert.True(pin.CopyImage());

                // 3. 随后用户主动对已烘焙成图点击取字 -> 仅回写安全文本
                Task extractTask = pin.ExtractTextAsync();
                FlushUntil(dispatcher, () => extractTask.IsCompleted);

                Assert.True(coordinator.FlushAndStop());
                HistoryEntry entry = Assert.Single(store.GetEntries());
                Assert.True(entry.IsRedacted);
                Assert.True(entry.RedactionCount >= 1);
                Assert.Equal(HistoryDeliveryKind.Pin | HistoryDeliveryKind.Clipboard, entry.DeliveryKinds);
                Assert.Equal("公开标题脱敏完成", entry.OcrText);
                Assert.DoesNotContain("13812345678", entry.OcrText ?? string.Empty);

                pin.Close();
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void PinSmartRedactionOnly_NeverWritesOcrTextToHistoryIndex()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 4, 17, 5, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryPreferences prefs = new() { Enabled = true };
                using HistoryCoordinator coordinator = new(store, () => prefs, clock);

                bool activeOcrCallbackInvoked = false;
                FakeOcrService fakeOcr = new((_, _) =>
                {
                    OcrLine secretLine = new(
                        "API_KEY=sk-live-secret99999999",
                        [new OcrWord("API_KEY=sk-live-secret99999999", new PixelRect(8, 12, 160, 18))],
                        new PixelRect(8, 12, 160, 18));
                    return Task.FromResult(OcrRecognitionResult.Success("en-US", [secretLine]));
                });

                using PinWindowManager manager = new(
                    new PinWindowLiveAnnotationsTestSupport.FakeMonitorService(Primary100),
                    ocrService: fakeOcr,
                    copyTextAction: _ => true,
                    privacyPreferencesProvider: () => new PrivacyPreferences(),
                    pinActiveTextExtractedHandler: (_, _) => activeOcrCallbackInvoked = true);

                CapturedImage rawImage = CreatePatternImage(180, 90);
                HistoryPinBinding binding = new();
                PinWindow pin = manager.PinAtSelection(rawImage, null, "Secrets", "Code.exe", binding);
                Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                    rawImage, HistoryDeliveryKind.Pin, "Secrets", "Code.exe", PinBinding: binding)));

                Assert.True(pin.EnterAnnotationEditMode());
                Task smartRedactTask = pin.SmartRedactAsync();
                FlushUntil(dispatcher, () => smartRedactTask.IsCompleted);
                pin.ExitAnnotationEditMode(commitPending: true);

                Assert.True(coordinator.FlushAndStop());
                Assert.False(activeOcrCallbackInvoked);

                HistoryEntry entry = Assert.Single(store.GetEntries());
                Assert.Null(entry.OcrText);
                Assert.Null(entry.OcrUpdatedAtUtc);

                pin.Close();
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void ScrollingCaptureCoordinator_CapturesForegroundTitleAndProcessWithFallback()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            Scrolling.FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(320, 900);
            FakeScrollInputService input = new();
            ScrollingCaptureOptions options = new()
            {
                ManualPollInterval = TimeSpan.FromSeconds(30),
                AutoScrollStepInterval = TimeSpan.FromSeconds(30),
                AutoScrollPostWheelWait = TimeSpan.Zero,
                StitchOptions = new ScrollStitchOptions { MaxConsecutiveNoChangeFrames = 3 }
            };

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                options,
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            coordinator.ForegroundWindowHandleProviderForTesting = () => new nint(0x2222);
            coordinator.WindowTitleResolverForTesting = _ => "API 文档 - Microsoft\u200B Edge";
            coordinator.WindowProcessNameResolverForTesting = _ => @"C:\Edge\msedge.exe";

            ScrollingCaptureCompletedInfo? completed = null;
            coordinator.ScrollingCompleted += info => completed = info;

            Assert.True(coordinator.StartSession(new PixelRect(200, 150, 320, 240)));
            Assert.Equal("API 文档 - Microsoft Edge", coordinator.CapturedSourceWindowTitle);
            Assert.Equal("msedge.exe", coordinator.CapturedSourceProcessName);

            Assert.True(coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));
            Assert.NotNull(completed);
            Assert.Equal("API 文档 - Microsoft Edge", completed.SourceWindowTitle);
            Assert.Equal("msedge.exe", completed.SourceProcessName);
            Assert.Equal(string.Empty, coordinator.CapturedSourceWindowTitle);
            Assert.Equal(string.Empty, coordinator.CapturedSourceProcessName);

            // 验证前景窗探测为空时平滑回退到覆盖层交接的来源上下文
            coordinator.WindowTitleResolverForTesting = _ => string.Empty;
            coordinator.WindowProcessNameResolverForTesting = _ => null;
            completed = null;

            Assert.True(coordinator.StartSession(
                new PixelRect(200, 150, 320, 240),
                fallbackSourceWindowTitle: "Fallback Doc",
                fallbackSourceProcessName: "Code.exe"));
            Assert.True(coordinator.CompleteAndExport(ScrollingCaptureExportKind.PinToScreen));

            Assert.NotNull(completed);
            Assert.Equal("Fallback Doc", completed.SourceWindowTitle);
            Assert.Equal("Code.exe", completed.SourceProcessName);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void CreateHistoryTrayMenuItems_AndSlimTrayMenu_ExposePauseResumeAndClearCleanly()
    {
        bool pausedClicked = false;
        bool resumedClicked = false;
        bool clearedClicked = false;

        List<TrayMenuItem> activeItems = App.CreateHistoryTrayMenuItems(
            historyEnabled: true,
            remainingPauseDuration: TimeSpan.Zero,
            storedCount: 0,
            onPauseHistory: () => pausedClicked = true,
            onResumeHistory: () => resumedClicked = true,
            onClearHistory: () => clearedClicked = true);

        TrayMenuItem activeManagement = Assert.Single(activeItems);
        Assert.Equal("历史管理", activeManagement.Text);
        Assert.Equal(2, activeManagement.Children.Count);
        Assert.Equal("暂停历史记录 (15 分钟)", activeManagement.Children[0].Text);
        Assert.True(activeManagement.Children[0].IsEnabled);
        Assert.Equal("清空截屏历史", activeManagement.Children[1].Text);
        Assert.False(activeManagement.Children[1].IsEnabled);

        activeManagement.Children[0].OnClick!.Invoke();
        Assert.True(pausedClicked);

        List<TrayMenuItem> pausedItems = App.CreateHistoryTrayMenuItems(
            historyEnabled: true,
            remainingPauseDuration: TimeSpan.FromMinutes(11.2),
            storedCount: 7,
            onPauseHistory: static () => { },
            onResumeHistory: () => resumedClicked = true,
            onClearHistory: () => clearedClicked = true);

        TrayMenuItem pausedManagement = Assert.Single(pausedItems);
        Assert.Equal("历史管理 (已暂停)", pausedManagement.Text);
        Assert.Equal("恢复历史记录 (剩余 12 分钟)", pausedManagement.Children[0].Text);
        Assert.Equal("清空截屏历史 (7)", pausedManagement.Children[1].Text);
        Assert.True(pausedManagement.Children[1].IsEnabled);

        pausedManagement.Children[0].OnClick!.Invoke();
        pausedManagement.Children[1].OnClick!.Invoke();
        Assert.True(resumedClicked);
        Assert.True(clearedClicked);

        List<TrayMenuItem> slimMenu = App.CreateSlimTrayMenuItems(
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
            historyItems: pausedItems);

        string[] labels = slimMenu.Where(i => !i.IsSeparator).Select(i => i.Text).ToArray();
        Assert.Contains("历史管理 (已暂停)", labels);
        Assert.DoesNotContain("恢复历史记录 (剩余 12 分钟)", labels);
        Assert.DoesNotContain("清空截屏历史 (7)", labels);
        Assert.Equal("退出", labels[^1]);

        TrayMenuItem slimPausedSub = Assert.Single(slimMenu, i => i.Text == "历史管理 (已暂停)");
        Assert.Equal("恢复历史记录 (剩余 12 分钟)", slimPausedSub.Children[0].Text);
        Assert.Equal("清空截屏历史 (7)", slimPausedSub.Children[1].Text);
    }
}
