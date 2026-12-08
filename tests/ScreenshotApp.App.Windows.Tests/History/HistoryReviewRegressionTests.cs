using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryReviewRegressionTests
{
    [Fact]
    public void ClearHistory_DuringInFlightConsumerEncode_NeverResurrectsClearedCaptureOnDisk()
    {
        string tempDir = CreateTempDir();
        FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 11, 0, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryPreferences prefs = new() { Enabled = true, HasShownFirstCaptureNotice = false };
            int firstNoticeCount = 0;

            using HistoryCoordinator coordinator = new(
                store,
                () => prefs,
                clock,
                onFirstCaptureStored: _ => Interlocked.Increment(ref firstNoticeCount));

            using ManualResetEventSlim enteredEncodeWindow = new(false);
            using ManualResetEventSlim allowResumeAfterClear = new(false);

            coordinator.BeforeStoreWriteHookForTesting = () =>
            {
                enteredEncodeWindow.Set();
                Assert.True(allowResumeAfterClear.Wait(TimeSpan.FromSeconds(5)));
            };

            HistoryPinBinding pinBinding = new();
            CapturedImage sensitiveImage = CreatePatternImage(64, 48);
            Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                sensitiveImage,
                HistoryDeliveryKind.Pin,
                SourceWindowTitle: "Draft",
                SourceProcessName: "Code.exe",
                PinBinding: pinBinding)));

            // 等待后台消费者完成离锁渲染与 PNG 编码，正好停在写盘锁门前
            Assert.True(enteredEncodeWindow.Wait(TimeSpan.FromSeconds(5)));

            // 此时用户点击「清空截屏历史」
            coordinator.ClearHistory();
            allowResumeAfterClear.Set();

            Assert.True(coordinator.FlushAndStop());

            // 严禁清前在途命令在清空之后写回磁盘、回写 PinBinding 或触发首次落盘提示
            Assert.Empty(store.GetEntries());
            Assert.Null(pinBinding.EntryId);
            Assert.Equal(0, firstNoticeCount);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void PinsCreatedDuringPauseDisabledOrBypassHistory_StayPermanentlyExcludedAfterRecovery()
    {
        string tempDir = CreateTempDir();
        FakeClock clock = new(new DateTimeOffset(2026, 12, 8, 11, 30, 0, TimeSpan.Zero));
        try
        {
            DiskHistoryStore store = new(tempDir, clock);
            HistoryPreferences prefs = new() { Enabled = true };
            using HistoryCoordinator coordinator = new(store, () => prefs, clock);
            CapturedImage img = CreateSolidImage(48, 36, 50, 120, 200);

            // 1. 暂停 15 分钟期间创建的贴图 -> 到期自动恢复后二次导出与主动取字均必须拦截
            coordinator.PauseFor(HistoryCoordinator.DefaultPauseDuration);
            HistoryPinBinding pausedPin = new();
            Assert.False(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img, HistoryDeliveryKind.Pin, "Chrome Incognito", "chrome.exe", PinBinding: pausedPin)));
            Assert.True(pausedPin.IsExcludedFromHistory);

            clock.Advance(TimeSpan.FromMinutes(20));
            Assert.False(coordinator.IsPaused);
            Assert.False(coordinator.TryEnqueuePinSecondaryDelivery(new HistoryPinDeliveryInput(
                img, HistoryDeliveryKind.Clipboard, pausedPin, "Chrome Incognito", "chrome.exe")));
            Assert.False(coordinator.TryEnqueueActiveOcrTextUpdate(pausedPin, "Should Never Write"));

            // 2. 禁用期间创建的贴图 -> 重新开启后二次导出仍必须拦截
            prefs = new HistoryPreferences { Enabled = false };
            HistoryPinBinding disabledPin = new();
            Assert.False(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                img, HistoryDeliveryKind.Pin, "Private Note", "notepad.exe", PinBinding: disabledPin)));
            Assert.True(disabledPin.IsExcludedFromHistory);

            prefs = new HistoryPreferences { Enabled = true };
            Assert.False(coordinator.TryEnqueuePinSecondaryDelivery(new HistoryPinDeliveryInput(
                img, HistoryDeliveryKind.FileSave, disabledPin, "Private Note", "notepad.exe")));

            // 3. bypassHistory: true（Task 46 画廊复现贴图）-> 二次导出仍必须拦截防回环
            HistoryPinBinding bypassPin = new();
            Assert.False(coordinator.TryEnqueueCapture(
                new HistoryCaptureInput(img, HistoryDeliveryKind.Pin, "Gallery Item", "Code.exe", PinBinding: bypassPin),
                bypassHistory: true));
            Assert.True(bypassPin.IsExcludedFromHistory);
            Assert.False(coordinator.TryEnqueuePinSecondaryDelivery(new HistoryPinDeliveryInput(
                img, HistoryDeliveryKind.Queue, bypassPin, "Gallery Item", "Code.exe")));

            Assert.True(coordinator.FlushAndStop());
            Assert.Empty(store.GetEntries());
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void ScrollingCaptureCoordinator_SelfProcessForegroundOrElevatedNullProcess_PreservesAtomicSourceTuple()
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

            // 场景 A：前台仍是本进程自身窗口（如高权限目标拒绝 SetForegroundWindow），必须整体回退至交接上下文，严禁拼出 ("InPrivate", "SnapLoom.exe")
            coordinator.ForegroundWindowHandleProviderForTesting = () => new nint(0x4444);
            coordinator.IsCurrentProcessWindowForTesting = _ => true;
            coordinator.WindowTitleResolverForTesting = _ => string.Empty;
            coordinator.WindowProcessNameResolverForTesting = _ => "SnapLoom.exe";

            ScrollingCaptureCompletedInfo? completed = null;
            coordinator.ScrollingCompleted += info => completed = info;

            Assert.True(coordinator.StartSession(
                new PixelRect(200, 150, 320, 240),
                fallbackSourceWindowTitle: "New Tab - [InPrivate] - Microsoft\u200B Edge",
                fallbackSourceProcessName: "msedge.exe"));
            Assert.True(coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));

            Assert.NotNull(completed);
            Assert.Equal("New Tab - [InPrivate] - Microsoft Edge", completed.SourceWindowTitle);
            Assert.Equal("msedge.exe", completed.SourceProcessName);
            Assert.True(HistoryPrivacyFilter.Evaluate(completed.SourceWindowTitle, completed.SourceProcessName).ShouldSkip);

            // 场景 B：实时前景为高权限外部窗（可读标题但进程名返回 null），严禁拼入旧 fallbackProcessName
            coordinator.IsCurrentProcessWindowForTesting = _ => false;
            coordinator.WindowTitleResolverForTesting = _ => "New Tab - [InPrivate] - Microsoft\u200B Edge";
            coordinator.WindowProcessNameResolverForTesting = _ => null;
            completed = null;

            Assert.True(coordinator.StartSession(
                new PixelRect(200, 150, 320, 240),
                fallbackSourceWindowTitle: "Old Normal Doc",
                fallbackSourceProcessName: "Code.exe"));
            Assert.True(coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));

            Assert.NotNull(completed);
            Assert.Equal("New Tab - [InPrivate] - Microsoft Edge", completed.SourceWindowTitle);
            Assert.Equal(string.Empty, completed.SourceProcessName);
            Assert.True(HistoryPrivacyFilter.Evaluate(completed.SourceWindowTitle, completed.SourceProcessName).ShouldSkip);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }
}
