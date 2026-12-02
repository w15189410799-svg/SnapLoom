using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Scrolling;

public sealed class ScrollingCaptureReviewerRegressionTests
{
    private static readonly PixelRect StandardSelection = new(320, 220, 420, 300);

    private static ScrollingCaptureOptions CreateFastOptions(int maxFailures = 3) => new()
    {
        ManualPollInterval = TimeSpan.FromSeconds(30),
        AutoScrollStepInterval = TimeSpan.FromSeconds(30),
        AutoScrollPostWheelWait = TimeSpan.Zero,
        MaxConsecutiveCaptureFailures = maxFailures
    };

    [Fact]
    public void CompleteAndExport_WhenCompleteThrows_ResumesSessionEndedAndControlButtonDoesNotCrashUi()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 900);
            FakeScrollInputService input = new();
            int endedCount = 0;
            List<Exception> reportedErrors = [];

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            coordinator.ScrollingSessionEnded += () => endedCount++;
            coordinator.OperationFailed += reportedErrors.Add;
            coordinator.CompleteSessionOverrideForTesting = static _ => throw new InvalidOperationException("Simulated final assembly failure.");

            // 1. 直接调用 CompleteAndExport 抛异常 -> 仍必须关闭双窗并触发 ScrollingSessionEnded 恢复队列胶囊
            Assert.True(coordinator.StartSession(StandardSelection));
            Assert.Throws<InvalidOperationException>(() => coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));
            Assert.False(coordinator.IsSessionActive);
            Assert.Null(coordinator.FrameWindow);
            Assert.Null(coordinator.ControlPanelWindow);
            Assert.Equal(1, endedCount);

            // 2. 通过控制条按钮安全包装执行导出抛异常 -> 捕获并上报 OperationFailed，不崩溃 WPF UI 线程，且照常触发 ScrollingSessionEnded
            Assert.True(coordinator.StartSession(StandardSelection));
            ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            panel.ExecuteUiActionSafely(() => _ = coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));

            Assert.Single(reportedErrors);
            Assert.IsType<InvalidOperationException>(reportedErrors[0]);
            Assert.False(coordinator.IsSessionActive);
            Assert.Null(coordinator.FrameWindow);
            Assert.Null(coordinator.ControlPanelWindow);
            Assert.Equal(2, endedCount);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void ExternalCloseOfControlPanelWindow_CancelsSessionAndDestroysBothWindowsCleanly()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 900);
            FakeScrollInputService input = new();
            int cancelledCount = 0;
            int endedCount = 0;

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            coordinator.SessionCancelled += () => cancelledCount++;
            coordinator.ScrollingSessionEnded += () => endedCount++;

            Assert.True(coordinator.StartSession(StandardSelection));
            ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            ScrollRegionFrameWindow frame = Assert.IsType<ScrollRegionFrameWindow>(coordinator.FrameWindow);
            nint panelHwnd = panel.WindowHandle;
            nint frameHwnd = frame.WindowHandle;
            Assert.True(panel.IsVisible);
            Assert.True(frame.IsVisible);
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(panelHwnd, out _));
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(frameHwnd, out _));

            // 模拟外部 WM_CLOSE 关闭控制面板窗口 -> 不得重入 Close() 留僵尸窗，双窗真实 HWND 必须均已销毁且会话结束
            panel.Close();

            Assert.False(panel.IsVisible);
            Assert.False(Win32WindowHelper.TryGetWindowPhysicalRect(panelHwnd, out _));
            Assert.False(frame.IsVisible);
            Assert.False(Win32WindowHelper.TryGetWindowPhysicalRect(frameHwnd, out _));
            Assert.False(coordinator.IsSessionActive);
            Assert.Null(coordinator.ControlPanelWindow);
            Assert.Null(coordinator.FrameWindow);
            Assert.Equal(1, cancelledCount);
            Assert.Equal(1, endedCount);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinFitted_UltraTallScrollingImageOnNegativeSecondary_StaysOnSecondaryFitsWorkAreaAndZoomsWithoutJump()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(_ =>
        {
            FakeMonitorService monitors = new(
                ScrollingCaptureTestHelpers.Primary150,
                ScrollingCaptureTestHelpers.LeftSecondary100);
            using PinWindowManager pinManager = new(monitors);

            // 模拟副屏 (-1500, 300, 420x480) 滚动拼出的 420x10000 超长图：SourceBounds 高度为 10000
            PixelRect originalSelection = new(-1500, 300, 420, 480);
            PixelRect stitchedSourceBounds = new(-1500, 300, 420, 10_000);
            byte[] pixels = new byte[420 * 10_000 * 4];
            CapturedImage tallImage = new(stitchedSourceBounds, 420, 10_000, 420 * 4, pixels);

            PinWindow pin = pinManager.PinFitted(tallImage, originalSelection);
            PixelRect secWork = ScrollingCaptureTestHelpers.LeftSecondary100.WorkAreaBounds;

            // 必须落在负坐标副屏工作区内，绝不能因 SourceBounds.Height/2 越界而错贴到主屏，且高度不超出工作区
            Assert.True(pin.CurrentPhysicalBounds.Left >= secWork.Left);
            Assert.True(pin.CurrentPhysicalBounds.Right <= secWork.Right);
            Assert.True(pin.CurrentPhysicalBounds.Top >= secWork.Top);
            Assert.True(pin.CurrentPhysicalBounds.Bottom <= secWork.Bottom);
            Assert.True(pin.CurrentScale < PinWindowMath.MinScale);

            double initialScale = pin.CurrentScale;
            int centerX = pin.CurrentPhysicalBounds.Left + (pin.CurrentPhysicalBounds.Width / 2);
            int centerY = pin.CurrentPhysicalBounds.Top + (pin.CurrentPhysicalBounds.Height / 2);

            // 首滚缩小绝不能跳升到 0.20；首滚放大应平滑增大
            pin.ApplyWheelZoom(-1, centerX, centerY);
            Assert.Equal(initialScale, pin.CurrentScale, precision: 4);

            pin.ApplyWheelZoom(+1, centerX, centerY);
            Assert.True(pin.CurrentScale > initialScale);
        });
    }

    [Fact]
    public void CaptureExclusion_AppliesWdaOnModernOsAndHidesOverlappingPanelOnLegacyFallback()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            PixelRect fullscreenSel = ScrollingCaptureTestHelpers.Primary150.WorkAreaBounds;
            FakeScrollingCaptureService capture = new(fullscreenSel.Width, fullscreenSel.Height + 300);
            FakeScrollInputService input = new();

            // 1. 现代系统默认启用 WDA_EXCLUDEFROMCAPTURE（双窗与真实 HWND 状态一致）
            using (ScrollingCaptureCoordinator modernCoord = new(
                monitors,
                capture,
                input,
                CreateFastOptions(),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask))
            {
                Assert.True(modernCoord.StartSession(StandardSelection));
                ScrollRegionFrameWindow frame = Assert.IsType<ScrollRegionFrameWindow>(modernCoord.FrameWindow);
                ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(modernCoord.ControlPanelWindow);

                Assert.Equal(Win32WindowHelper.IsExcludedFromCapture(frame.WindowHandle), frame.IsExcludedFromCapture);
                Assert.Equal(Win32WindowHelper.IsExcludedFromCapture(panel.WindowHandle), panel.IsExcludedFromCapture);
                modernCoord.CancelSession();
            }

            // 2. 旧版系统降级（WDA 返回 false）+ 单屏近全屏选区（FallbackInside 重叠）：
            // 必须显示防污染警告提示，且抓帧瞬间临时隐藏重叠控制条并在抓帧后无焦点恢复
            bool? panelVisibleDuringCapture = null;
            ScrollingCaptureCoordinator? activeCoord = null;
            IScreenCaptureService observingCapture = new CallbackCaptureWrapper(capture, () =>
            {
                if (activeCoord?.ControlPanelWindow is { } p)
                {
                    panelVisibleDuringCapture = p.IsVisible;
                }
            });

            using ScrollingCaptureCoordinator legacyCoord = new(
                monitors,
                observingCapture,
                input,
                CreateFastOptions(),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);
            legacyCoord.TryExcludeFromCaptureOverrideForTesting = static _ => false;
            activeCoord = legacyCoord;

            Assert.True(legacyCoord.StartSession(fullscreenSel));
            ScrollControlPanelWindow legacyPanel = Assert.IsType<ScrollControlPanelWindow>(legacyCoord.ControlPanelWindow);
            Assert.True(legacyCoord.IsCaptureOverlapWarningActive);
            Assert.Contains("防截入", legacyPanel.StatusHint, StringComparison.Ordinal);

            capture.AdvanceScrollBy(120, fullscreenSel.Height);
            Assert.True(legacyCoord.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.False(panelVisibleDuringCapture);
            Assert.True(legacyPanel.IsVisible);
            Assert.False(legacyPanel.IsActive);

            legacyCoord.CancelSession();
        });
    }

    [Fact]
    public void ConsecutiveCaptureFailures_DeduplicatesErrorsStopsPollingAtThresholdAndKeepsSessionExportable()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 900);
            FakeScrollInputService input = new();
            List<Exception> errors = [];

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(maxFailures: 3),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            coordinator.OperationFailed += errors.Add;

            Assert.True(coordinator.StartSession(StandardSelection));
            Assert.True(coordinator.IsPollingActive);

            // 模拟锁屏 / UAC 导致连续 5 次抓帧失败：仅上报 1 次错误通知，第 3 次后停止轮询并进入采集暂停态
            capture.ThrowOnCapture = true;
            for (int i = 0; i < 5; i++)
            {
                Assert.False(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            }

            Assert.Single(errors);
            Assert.Equal(ScrollingCaptureState.PausedByCaptureError, coordinator.State);
            Assert.False(coordinator.IsPollingActive);
            Assert.True(coordinator.IsSessionActive);
            Assert.NotNull(coordinator.ControlPanelWindow);
            Assert.Equal("采集暂停", coordinator.ControlPanelWindow.StatusTitle);

            // 会话内已有首帧仍可正常完成导出且零帧泄漏
            ScrollingCaptureCompletedInfo? completed = null;
            coordinator.ScrollingCompleted += info => completed = info;
            Assert.True(coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));
            Assert.NotNull(completed?.StitchResult.Image);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void LegacyOverlapCriticalBand_TwoLineHintTransition_ConvergesWithoutAsyncLayoutOscillation()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            PixelRect workArea = ScrollingCaptureTestHelpers.Primary150.WorkAreaBounds;
            const string twoLineHint = "系统提示测试文案：模拟旧版环境两行长状态提示以验证异步重排收敛";

            // 先测量当前宿主机 DPI 下控制条 1 行与 2 行真实物理尺寸，确保任何 DPI 下精准命中临界带
            int panelPhysW;
            int singleLinePhysH;
            int twoLinePhysH;
            {
                FakeScrollingCaptureService probeCapture = new(420, 900);
                using ScrollingCaptureCoordinator probeCoord = new(
                    monitors,
                    probeCapture,
                    new FakeScrollInputService(),
                    CreateFastOptions(maxFailures: 1),
                    dispatcher,
                    flushDwmAction: static () => { },
                    delayAsync: static (_, _) => Task.CompletedTask);
                Assert.True(probeCoord.StartSession(StandardSelection));
                ScrollControlPanelWindow probePanel = Assert.IsType<ScrollControlPanelWindow>(probeCoord.ControlPanelWindow);
                PumpDispatcher(dispatcher, probePanel);
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(probePanel.WindowHandle, out PixelRect rect1));
                panelPhysW = rect1.Width;
                singleLinePhysH = rect1.Height;

                probeCoord.BaseStatusHintOverrideForTesting = twoLineHint;
                probeCapture.ThrowOnCapture = true;
                _ = probeCoord.RunCaptureStepForTestingAsync().GetAwaiter().GetResult();
                PumpDispatcher(dispatcher, probePanel);
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(probePanel.WindowHandle, out PixelRect rect2));
                twoLinePhysH = rect2.Height;
                Assert.True(twoLinePhysH > singleLinePhysH);

                probeCoord.CancelSession();
            }

            // 场景 A：自动停靠临界带（左右和底边均无法容下面板，仅顶部空间刚好夹在 1 行与 2 行高度之间）
            int criticalTopSpace = singleLinePhysH + Math.Max(1, (twoLinePhysH - singleLinePhysH) / 2);
            Assert.True(criticalTopSpace >= singleLinePhysH && criticalTopSpace < twoLinePhysH);
            PixelRect autoCriticalSelection = new(
                workArea.Left,
                workArea.Top + criticalTopSpace,
                workArea.Width,
                workArea.Height - criticalTopSpace);

            FakeScrollingCaptureService autoCapture = new(autoCriticalSelection.Width, autoCriticalSelection.Height + 400);
            using (ScrollingCaptureCoordinator autoCoord = new(
                monitors,
                autoCapture,
                new FakeScrollInputService(),
                CreateFastOptions(maxFailures: 1),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask))
            {
                autoCoord.TryExcludeFromCaptureOverrideForTesting = static _ => false;
                Assert.True(autoCoord.StartSession(autoCriticalSelection));

                ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(autoCoord.ControlPanelWindow);
                PumpDispatcher(dispatcher, panel);
                Assert.False(autoCoord.IsCaptureOverlapWarningActive);

                // 切入 2 行状态提示 -> 撑高退入 FallbackInside 触发 1 行防截入警示 -> 多轮异步布局泵必须收敛零振荡
                autoCoord.BaseStatusHintOverrideForTesting = twoLineHint;
                autoCapture.ThrowOnCapture = true;
                Assert.False(autoCoord.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
                for (int i = 0; i < 3; i++)
                {
                    PumpDispatcher(dispatcher, panel);
                }

                Assert.True(autoCoord.IsCaptureOverlapWarningActive);
                Assert.Contains("防截入", panel.StatusHint, StringComparison.Ordinal);

                int settledUpdates = panel.SnapshotUpdateCountForTesting;
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(panel.WindowHandle, out PixelRect settledRect));
                for (int i = 0; i < 6; i++)
                {
                    PumpDispatcher(dispatcher, panel);
                }

                Assert.Equal(settledUpdates, panel.SnapshotUpdateCountForTesting);
                Assert.True(autoCoord.IsCaptureOverlapWarningActive);
                Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(panel.WindowHandle, out PixelRect afterRect));
                Assert.Equal(settledRect, afterRect);

                // 恢复正常 1 行状态文案（ManualReady）后，应解除防截入警示并回归非重叠停靠
                autoCoord.BaseStatusHintOverrideForTesting = null;
                autoCapture.ThrowOnCapture = false;
                autoCapture.AdvanceScrollBy(120, autoCriticalSelection.Height);
                Assert.True(autoCoord.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
                for (int i = 0; i < 3; i++)
                {
                    PumpDispatcher(dispatcher, panel);
                }

                Assert.False(autoCoord.IsCaptureOverlapWarningActive);
                Assert.DoesNotContain("防截入", panel.StatusHint, StringComparison.Ordinal);

                autoCoord.CancelSession();
            }

            // 场景 B：用户手动拖拽至选区正上方临界带（1 行不重叠，2 行向下撑开压入选区）
            PixelRect dragTargetSelection = new(240, singleLinePhysH + 80, 520, 380);
            FakeScrollingCaptureService dragCapture = new(dragTargetSelection.Width, dragTargetSelection.Height + 400);
            using (ScrollingCaptureCoordinator dragCoord = new(
                monitors,
                dragCapture,
                new FakeScrollInputService(),
                CreateFastOptions(maxFailures: 1),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask))
            {
                dragCoord.TryExcludeFromCaptureOverrideForTesting = static _ => false;
                Assert.True(dragCoord.StartSession(dragTargetSelection));

                ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(dragCoord.ControlPanelWindow);
                PumpDispatcher(dispatcher, panel);

                // 手拖至选区正上方仅留 2px 缝隙：1 行高度刚好不重叠，2 行撑开必然相交
                int criticalDragY = dragTargetSelection.Top - singleLinePhysH - 2;
                dragCoord.CommitUserDraggedPanelBounds(new PixelRect(dragTargetSelection.Left + 20, criticalDragY, panelPhysW, singleLinePhysH));
                PumpDispatcher(dispatcher, panel);
                Assert.False(dragCoord.IsCaptureOverlapWarningActive);

                dragCoord.BaseStatusHintOverrideForTesting = twoLineHint;
                dragCapture.ThrowOnCapture = true;
                Assert.False(dragCoord.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
                for (int i = 0; i < 3; i++)
                {
                    PumpDispatcher(dispatcher, panel);
                }

                Assert.True(dragCoord.IsCaptureOverlapWarningActive);
                Assert.Contains("防截入", panel.StatusHint, StringComparison.Ordinal);

                int dragSettledUpdates = panel.SnapshotUpdateCountForTesting;
                for (int i = 0; i < 6; i++)
                {
                    PumpDispatcher(dispatcher, panel);
                }

                Assert.Equal(dragSettledUpdates, panel.SnapshotUpdateCountForTesting);
                Assert.True(dragCoord.IsCaptureOverlapWarningActive);

                // 用户按提示将控制条拖离选区至右侧空白 -> 防截入警示立即解除并恢复底层状态提示
                dragCoord.CommitUserDraggedPanelBounds(new PixelRect(dragTargetSelection.Right + 40, dragTargetSelection.Top, panelPhysW, singleLinePhysH));
                for (int i = 0; i < 3; i++)
                {
                    PumpDispatcher(dispatcher, panel);
                }

                Assert.False(dragCoord.IsCaptureOverlapWarningActive);
                Assert.Equal(twoLineHint, panel.StatusHint);

                dragCoord.CancelSession();
            }

            Assert.Equal(0, autoCapture.LiveFrames);
            Assert.Equal(0, dragCapture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void PumpDispatcher(Dispatcher dispatcher, ScrollControlPanelWindow panel)
    {
        panel.UpdateLayout();
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        panel.UpdateLayout();
    }

    private sealed class CallbackCaptureWrapper(IScreenCaptureService inner, Action onBeforeCapture) : IScreenCaptureService
    {
        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            onBeforeCapture();
            return inner.CaptureRegion(physicalRegion);
        }
    }
}
