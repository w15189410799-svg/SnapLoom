using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class OverlayCoordinatorTests
{
    private static readonly MonitorInfo PrimaryMonitor = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1280, 800),
        new PixelRect(0, 0, 1280, 760),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo LeftLowerSecondary = new(
        @"\\.\DISPLAY2",
        new PixelRect(-960, 260, 960, 540),
        new PixelRect(-960, 260, 960, 500),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void StartAndCancelOrConfirm_DisposesAllFramesAndKeepsLiveDibsZero()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new(new PixelRect(100, 100, 400, 300));
            FakeTimeProvider clock = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions { IdleDestroyTimeout = TimeSpan.FromMinutes(5) },
                dispatcher,
                clock);

            int cancelledCount = 0;
            SelectionCompletedInfo? completed = null;
            coordinator.SessionCancelled += () => cancelledCount++;
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(1, capture.LiveFrames);

            coordinator.CancelSession();
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(1, cancelledCount);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);

            // 热复用并确认选区
            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(1, capture.LiveFrames);
            coordinator.HandlePointerMove(150, 150);
            coordinator.HandleLeftButtonDown(150, 150);
            coordinator.HandleLeftButtonUp(150, 150);
            coordinator.HandleConfirmKey();

            Assert.False(coordinator.IsSessionActive);
            Assert.NotNull(completed);
            Assert.Equal(new PixelRect(100, 100, 400, 300), completed.PhysicalSelection);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void StartCaptureSession_WhenSecondMonitorCaptureThrows_DisposesFirstFrameAndLeavesInactive()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor, LeftLowerSecondary);
            TrackingCaptureService capture = new() { ThrowOnCaptureNumber = 2 };
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.Throws<InvalidOperationException>(() => coordinator.StartCaptureSession());

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(1, capture.TotalCreated);
            Assert.Equal(1, capture.TotalDisposed);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(OverlayPoolState.Cold, coordinator.PoolState);
        });
    }

    [Fact]
    public void ExternalCloseOfOverlayWindow_IsInterceptedCancelsSessionReleasesFramesAndAllowsRestart()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            int cancelled = 0;
            coordinator.SessionCancelled += () => cancelled++;

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(1, capture.LiveFrames);
            OverlayWindow window = Assert.Single(coordinator.OverlayWindows);

            // 模拟用户按 Alt+F4 或外部发送 WM_CLOSE 触发 Close()
            window.Close();

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(1, cancelled);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);
            Assert.Equal(1, coordinator.CachedOverlayWindowCount);

            // 再次唤起必须正常工作，绝不永久卡死或抛 InvalidOperationException
            Assert.True(coordinator.StartCaptureSession());
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(1, capture.LiveFrames);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void IdleTimerEarlyTick_ReschedulesRemainingAndDestroysOnceMonotonicDeadlineReached()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();
            FakeTimeProvider clock = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions { IdleDestroyTimeout = TimeSpan.FromMinutes(5) },
                dispatcher,
                clock);

            int destroyedEvents = 0;
            coordinator.WarmPoolDestroyed += () => destroyedEvents++;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.CancelSession();
            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);
            Assert.True(coordinator.IsIdleTimerRunning);

            // 定时器提前 10ms 触发 -> 不应销毁，但必须按剩余 10ms 重新启动定时器而非永久停掉
            clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromMilliseconds(10));
            coordinator.SimulateIdleTimerTickForTesting();

            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);
            Assert.Equal(1, coordinator.CachedOverlayWindowCount);
            Assert.Equal(0, destroyedEvents);
            Assert.True(coordinator.IsIdleTimerRunning);
            Assert.Equal(TimeSpan.FromMilliseconds(10), coordinator.CurrentIdleTimerInterval);

            // 再推进 10ms 并触发 -> 立即销毁至 Cold
            clock.Advance(TimeSpan.FromMilliseconds(10));
            coordinator.SimulateIdleTimerTickForTesting();

            Assert.Equal(OverlayPoolState.Cold, coordinator.PoolState);
            Assert.Equal(0, coordinator.CachedOverlayWindowCount);
            Assert.Equal(1, destroyedEvents);
            Assert.False(coordinator.IsIdleTimerRunning);
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void UpdatingIdleDestroyTimeoutWhileWarmHidden_DeductsElapsedAndDestroysImmediatelyIfExceeded()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();
            FakeTimeProvider clock = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions { IdleDestroyTimeout = TimeSpan.FromMinutes(5) },
                dispatcher,
                clock);

            int destroyedEvents = 0;
            coordinator.WarmPoolDestroyed += () => destroyedEvents++;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.CancelSession();

            // 空闲 3 分钟后延长为 10 分钟 -> 定时器应设为 7 分钟
            clock.Advance(TimeSpan.FromMinutes(3));
            coordinator.IdleDestroyTimeout = TimeSpan.FromMinutes(10);

            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);
            Assert.True(coordinator.IsIdleTimerRunning);
            Assert.Equal(TimeSpan.FromMinutes(7), coordinator.CurrentIdleTimerInterval);

            // 缩短为 1 分钟（已超过 3 分钟空闲）-> 立即销毁至 Cold
            coordinator.IdleDestroyTimeout = TimeSpan.FromMinutes(1);

            Assert.Equal(OverlayPoolState.Cold, coordinator.PoolState);
            Assert.Equal(0, coordinator.CachedOverlayWindowCount);
            Assert.Equal(1, destroyedEvents);
            Assert.False(coordinator.IsIdleTimerRunning);
        });
    }

    [Fact]
    public void DisplayTopologyChangedWhileWarmHidden_DestroysWarmPoolToCold()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            int destroyedEvents = 0;
            coordinator.WarmPoolDestroyed += () => destroyedEvents++;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.CancelSession();
            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);

            coordinator.HandleDisplayTopologyChangedForTesting();

            Assert.Equal(OverlayPoolState.Cold, coordinator.PoolState);
            Assert.Equal(0, coordinator.CachedOverlayWindowCount);
            Assert.Equal(1, destroyedEvents);
        });
    }

    [Fact]
    public void MultiMonitorStart_PresentsInactiveFirstSetsShowActivatedFalseAndAssignsUniqueLShapedBadgeOwner()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor, LeftLowerSecondary);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(2, coordinator.OverlayWindows.Count);
            Assert.All(coordinator.OverlayWindows, static w => Assert.False(w.ShowActivated));
            Assert.Equal(2, coordinator.LastPresentationOrder.Count);

            // 非活跃副屏先展示，活跃屏最后展示激活（防止副屏抢焦点）
            Assert.NotEqual(coordinator.LastPresentationOrder[0], coordinator.LastPresentationOrder[1]);

            // 拉出左上角落在 L 形虚空 (-300, 50) 且跨越双屏的选区 -> 必须有且仅有 1 块显示器显示尺寸浮标
            coordinator.HandleLeftButtonDown(-300, 50);
            coordinator.HandlePointerMove(300, 450);
            coordinator.HandleLeftButtonUp(300, 450);

            int badgeVisibleCount = coordinator.OverlayWindows.Count(static w => w.IsSizeBadgeVisible);
            Assert.Equal(1, badgeVisibleCount);
            Assert.True(coordinator.OverlayWindows[0].IsSizeBadgeVisible);
            Assert.False(coordinator.OverlayWindows[1].IsSizeBadgeVisible);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void SingleShotOutcomes_CopySaveAndPin_CropExactPixelsAndKeepLiveDibsZero()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(PrimaryMonitor, LeftLowerSecondary);
            TrackingCaptureService capture = new() { FillDistinctColorPerMonitor = true };
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            List<SelectionCompletedInfo> results = [];
            coordinator.SelectionCompleted += results.Add;

            // 1. Copy (Enter / Ctrl+C) — 跨越左副屏与主屏的负坐标选区
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(-20, 300);
            coordinator.HandlePointerMove(19, 319);
            coordinator.HandleLeftButtonUp(19, 319);
            coordinator.HandleCopySelection();

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            SelectionCompletedInfo copyInfo = Assert.Single(results);
            Assert.Equal(SelectionOutcomeKind.CopyToClipboard, copyInfo.Outcome);
            Assert.Equal(new PixelRect(-20, 300, 40, 20), copyInfo.PhysicalSelection);
            Assert.Equal(40, copyInfo.Image.Width);
            Assert.Equal(20, copyInfo.Image.Height);

            // 左半 (-20..0) 来自第 2 块显示器（蓝色 B=220），右半 (0..20) 来自主屏（红色 R=210）
            ReadOnlySpan<byte> pixels = copyInfo.Image.GetPixelBytes();
            Assert.Equal(220, pixels[0]); // (0, 0) B channel from secondary monitor
            int rightPixelIdx = 25 * 4;
            Assert.Equal(210, pixels[rightPixelIdx + 2]); // (25, 0) R channel from primary monitor

            // 2. Save (Ctrl+S)
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(199, 149);
            coordinator.HandleLeftButtonUp(199, 149);
            coordinator.HandleSaveSelection();

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(SelectionOutcomeKind.SaveAsPng, results[^1].Outcome);
            Assert.Equal(100, results[^1].Image.Width);
            Assert.Equal(50, results[^1].Image.Height);

            // 3. Pin (F3)
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(50, 60);
            coordinator.HandlePointerMove(129, 119);
            coordinator.HandleLeftButtonUp(129, 119);
            coordinator.HandlePinSelection();

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(SelectionOutcomeKind.PinToScreen, results[^1].Outcome);
            Assert.Equal(new PixelRect(50, 60, 80, 60), results[^1].Image.SourceBounds);
        });
    }

    [Fact]
    public void PickColor_SamplesCurrentPixelExitsSessionAndReleasesFrames()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new() { FillDistinctColorPerMonitor = true };
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            ColorPickedInfo? picked = null;
            coordinator.ColorPicked += info => picked = info;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandlePointerMove(120, 120);
            coordinator.HandleToggleColorFormat(); // 切到 RGB
            coordinator.HandlePickColor();

            // Snipaste 经典手感：按 C 取色后立即退出截屏并释放所有抓屏帧
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            Assert.NotNull(picked);
            Assert.Equal(120, picked.PhysicalX);
            Assert.Equal(120, picked.PhysicalY);
            Assert.Equal(210, picked.R);
            Assert.Equal(40, picked.G);
            Assert.Equal(30, picked.B);
            Assert.Equal("RGB(210, 40, 30)", picked.FormattedColor);
        });
    }

    [Fact]
    public void ActionToolbar_ShowsOnlyWhenSelectedOnSingleOwnerAndHidesDuringMove()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor, LeftLowerSecondary);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.True(coordinator.StartCaptureSession());
            // HoverDetect 态不显示工具栏
            Assert.All(coordinator.OverlayWindows, static w => Assert.False(w.IsActionToolbarVisible));

            // 拖拽拉出跨越双屏的选区：拖拽期间不显示，松手进入 Selected 后仅右下角归属屏（主屏索引 0）显示
            coordinator.HandleLeftButtonDown(-200, 400);
            coordinator.HandlePointerMove(300, 600);
            Assert.All(coordinator.OverlayWindows, static w => Assert.False(w.IsActionToolbarVisible));

            coordinator.HandleLeftButtonUp(300, 600);
            Assert.Equal(1, coordinator.OverlayWindows.Count(static w => w.IsActionToolbarVisible));
            Assert.True(coordinator.OverlayWindows[0].IsActionToolbarVisible);
            Assert.False(coordinator.OverlayWindows[1].IsActionToolbarVisible);
            Assert.False(coordinator.OverlayWindows[0].ActionToolbarPlacement.IsEmpty);

            // 开始内部拖动选区 -> 自动隐藏工具栏避免遮挡
            coordinator.HandleLeftButtonDown(100, 500);
            Assert.All(coordinator.OverlayWindows, static w => Assert.False(w.IsActionToolbarVisible));

            // 松手 -> 重新显示
            coordinator.HandleLeftButtonUp(120, 510);
            Assert.Equal(1, coordinator.OverlayWindows.Count(static w => w.IsActionToolbarVisible));

            coordinator.CancelSession();
            Assert.All(coordinator.OverlayWindows, static w => Assert.False(w.IsActionToolbarVisible));
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void EndSession_WhenCropThrows_HidesOverlaysReleasesAllFramesAndAllowsRestart()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(1, capture.LiveFrames);

            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(299, 249);
            coordinator.HandleLeftButtonUp(299, 249);

            // 在确认选区进入 ImageCropper.Crop 前一刻注入故障 -> 必须仍退出会话、隐藏窗口、释放全部帧且不卡死
            capture.FailPixelReads = true;
            Assert.Throws<InvalidOperationException>(() => coordinator.HandleCopySelection());

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);
            Assert.All(coordinator.OverlayWindows, static w => Assert.False(w.IsVisible));

            // 异常恢复后可正常开启下一轮截屏会话
            capture.FailPixelReads = false;
            Assert.True(coordinator.StartCaptureSession());
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(1, capture.LiveFrames);
            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void AnnotationMode_SnipasteSemantics_LocksSelectionSupportsUndoRedoAndHandlesEscRightClick()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new() { FillDistinctColorPerMonitor = true };
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(299, 259);
            coordinator.HandleLeftButtonUp(299, 259);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.True(overlay.IsActionToolbarVisible);
            Assert.False(overlay.IsAnnotationStyleBarVisible);

            // 激活矩形标注工具 -> 显示二级属性条，锁定选区
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            Assert.True(overlay.IsAnnotationStyleBarVisible);
            Assert.True(coordinator.ActiveAnnotations.IsAnnotationModeActive);

            // 在选区内拖拽绘制矩形而非移动选区
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(220, 200);
            coordinator.HandleLeftButtonUp(220, 200);
            Assert.Single(coordinator.ActiveAnnotations.CommittedItems);

            // 标注态内双击不得触发复制退出
            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;
            coordinator.HandleLeftDoubleClick(150, 150);
            Assert.True(coordinator.IsSessionActive);
            Assert.Null(completed);

            // 标注态内 Undo / Redo 正常工作
            coordinator.HandleUndoAnnotation();
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);
            coordinator.HandleRedoAnnotation();
            Assert.Single(coordinator.ActiveAnnotations.CommittedItems);

            // 切到文字标注：Esc 仅取消当前文字草稿而不退出截屏；再按一次 Esc 退出截屏
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleLeftButtonDown(140, 150);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.True(overlay.IsInlineTextEditorVisible);

            coordinator.HandleUpdateTextDraft("临时草稿");
            coordinator.HandleEscape();
            Assert.True(coordinator.IsSessionActive);
            Assert.False(coordinator.ActiveAnnotations.IsEditingText);
            Assert.False(overlay.IsInlineTextEditorVisible);

            // 右键退出当前标注工具回到选区微调态
            coordinator.HandleRightButtonClick();
            Assert.True(coordinator.IsSessionActive);
            Assert.False(coordinator.ActiveAnnotations.IsAnnotationModeActive);
            Assert.False(overlay.IsAnnotationStyleBarVisible);

            // 非文字态按 Esc 直接退出截屏并释放帧
            coordinator.HandleEscape();
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void EnqueueSelection_BakesAnnotationsAndOrdersCaptureLifecycleEventsWithZeroLiveDibs()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new() { FillDistinctColorPerMonitor = true };
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            List<string> eventOrder = [];
            SelectionCompletedInfo? enqueued = null;
            coordinator.BeforeScreenCapture += () => eventOrder.Add("BeforeCapture");
            coordinator.SelectionCompleted += info =>
            {
                enqueued = info;
                eventOrder.Add($"Completed:{info.Outcome}");
            };
            coordinator.CaptureSessionEnded += () => eventOrder.Add("SessionEnded");

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(339, 259);
            coordinator.HandleLeftButtonUp(339, 259);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 1. 绿色矩形框
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleLeftButtonDown(110, 110);
            coordinator.HandlePointerMove(190, 160);
            coordinator.HandleLeftButtonUp(190, 160);

            // 2. 琥珀色箭头（先拖动 6px 短箭头触发真实 WPF OnRender，再拉长并提交）
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Arrow);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Amber);
            coordinator.HandleLeftButtonDown(210, 130);
            coordinator.HandlePointerMove(216, 130);
            RenderOverlayCanvas(overlay.CanvasElement);
            coordinator.HandlePointerMove(310, 130);
            coordinator.HandleLeftButtonUp(310, 130);

            // 3. 马赛克打码并触发真实 WPF OnRender
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Mosaic);
            coordinator.HandleLeftButtonDown(120, 180);
            coordinator.HandlePointerMove(138, 180);
            RenderOverlayCanvas(overlay.CanvasElement);
            coordinator.HandleLeftButtonUp(138, 180);

            // 4. 白色文字草稿（不按 Enter 直接 Space 入队，应自动提交并烘焙到导出图中）
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleSetAnnotationColor(AnnotationColor.White);
            coordinator.HandleLeftButtonDown(180, 190);
            coordinator.HandleUpdateTextDraft("AutoCommit");
            RenderOverlayCanvas(overlay.CanvasElement);

            coordinator.HandleEnqueueSelection();

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(["BeforeCapture", "Completed:EnqueueToStaging", "SessionEnded"], eventOrder);

            Assert.NotNull(enqueued);
            Assert.Equal(SelectionOutcomeKind.EnqueueToStaging, enqueued.Outcome);
            Assert.Equal(240, enqueued.Image.Width);
            Assert.Equal(160, enqueued.Image.Height);

            ReadOnlySpan<byte> pixels = enqueued.Image.GetPixelBytes();
            int stride = enqueued.Image.Stride;

            // 校验矩形框顶边 (140, 111) -> 局部 (40, 11) 为绿色
            (byte rr, byte rg, byte rb) = ReadImageRgb(pixels, stride, 40, 11);
            Assert.True(rg > 170 && rr < 80 && rb < 120, $"Expected baked green border pixel, got ({rr},{rg},{rb})");

            // 校验箭头轴心 (285, 130) -> 局部 (185, 30) 为琥珀黄
            (byte ar, byte ag, byte ab) = ReadImageRgb(pixels, stride, 185, 30);
            Assert.True(ar > 200 && ag > 120 && ab < 50, $"Expected baked amber arrow pixel, got ({ar},{ag},{ab})");

            // 校验自动提交的白色文字区域（局部 x=80..235, y=90..150）确实烘焙出大量白色像素
            int bakedTextWhitePixels = 0;
            for (int y = 90; y < 150; y++)
            {
                for (int x = 80; x < 235; x++)
                {
                    (byte tr, byte tg, byte tb) = ReadImageRgb(pixels, stride, x, y);
                    if (tr > 220 && tg > 220 && tb > 220)
                    {
                        bakedTextWhitePixels++;
                    }
                }
            }

            Assert.True(bakedTextWhitePixels > 30, $"Expected auto-committed text white pixels > 30, got {bakedTextWhitePixels}");
        });
    }

    [Fact]
    public void CrossMonitorTextEditing_IsolatesImeBlocksOtherMonitorShortcutsAndHandlesMouseCaptureLoss()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor, LeftLowerSecondary);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(2, coordinator.OverlayWindows.Count);

            OverlayWindow primaryWindow = coordinator.OverlayWindows[0];
            OverlayWindow secondaryWindow = coordinator.OverlayWindows[1];

            // 覆盖窗根级显式关闭 IME，仅内联文字输入框开启 IME
            Assert.False(InputMethod.GetIsInputMethodEnabled(primaryWindow));
            Assert.False(InputMethod.GetIsInputMethodEnabled(secondaryWindow));
            Assert.True(InputMethod.GetIsInputMethodEnabled(primaryWindow.InlineTextBoxControl));
            Assert.True(InputMethod.GetIsInputMethodEnabled(secondaryWindow.InlineTextBoxControl));

            // 拉出跨屏选区：主屏持有工具栏，在负坐标副屏开启文字输入
            coordinator.HandleLeftButtonDown(-300, 350);
            coordinator.HandlePointerMove(300, 550);
            coordinator.HandleLeftButtonUp(300, 550);

            Assert.True(primaryWindow.IsActionToolbarVisible);
            Assert.False(secondaryWindow.IsActionToolbarVisible);

            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleLeftButtonDown(-200, 420);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.True(secondaryWindow.IsInlineTextEditorVisible);
            Assert.False(primaryWindow.IsInlineTextEditorVisible);

            // 点击主屏工具栏切换颜色/字号 -> 副屏文字草稿保持激活且属性更新
            coordinator.HandleSetAnnotationColor(AnnotationColor.Blue);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.Equal(AnnotationColor.Blue, coordinator.ActiveAnnotations.ActiveTextDraft!.Color);

            // 主屏（非文字框所在屏）在文字编辑态下收到 C / Space 按键时必须拦截，不得误触取色退出或入队
            int pickedCount = 0;
            int completedCount = 0;
            coordinator.ColorPicked += _ => pickedCount++;
            coordinator.SelectionCompleted += _ => completedCount++;

            KeyEventArgs keyC = CreatePreviewKeyDownArgs(primaryWindow, Key.C);
            primaryWindow.RaiseEvent(keyC);
            Assert.True(keyC.Handled);

            KeyEventArgs keySpace = CreatePreviewKeyDownArgs(primaryWindow, Key.Space);
            primaryWindow.RaiseEvent(keySpace);
            Assert.True(keySpace.Handled);

            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(0, pickedCount);
            Assert.Equal(0, completedCount);

            // 切到矩形绘制途中触发 LostMouseCapture -> 必须干净取消未完成笔画，不卡死在 IsDrawing=true
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            coordinator.HandleLeftButtonDown(-250, 400);
            coordinator.HandlePointerMove(-150, 460);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);

            coordinator.HandleMouseCaptureLost();
            Assert.False(coordinator.ActiveAnnotations.IsDrawing);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void OverlayWindow_ExecuteUiActionSafely_ReportsCropExceptionWithoutCrashingProcess()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Exception? reported = null;
            coordinator.OperationFailed += ex => reported = ex;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(220, 180);
            coordinator.HandleLeftButtonUp(220, 180);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            capture.FailPixelReads = true;

            overlay.ExecuteUiActionSafely(coordinator.HandleCopySelection);

            Assert.IsType<InvalidOperationException>(reported);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void OverlayWindow_MouseDragAnnotations_CommitWhenReleaseMouseCaptureRaisesLostMouseCapture()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new() { FillDistinctColorPerMonitor = true };
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            bool captured = false;
            (int X, int Y) cursor = (0, 0);
            overlay.IsMouseCapturedOverrideForTesting = () => captured;
            overlay.CaptureMouseOverrideForTesting = () =>
            {
                captured = true;
                return true;
            };
            overlay.ReleaseMouseCaptureOverrideForTesting = () =>
            {
                if (!captured)
                {
                    return;
                }

                captured = false;
                // 精确模拟真实 WPF ReleaseMouseCapture() 同步触发 LostMouseCapture 路由事件
                overlay.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                {
                    RoutedEvent = Mouse.LostMouseCaptureEvent
                });
            };
            overlay.PhysicalCursorResolverForTesting = _ => cursor;

            void RaiseLeftDown(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent
                });
            }

            void RaiseMove(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                {
                    RoutedEvent = UIElement.MouseMoveEvent
                });
            }

            void RaiseLeftUp(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent
                });
            }

            void RaiseRightUp(int x, int y)
            {
                cursor = (x, y);
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = UIElement.MouseRightButtonUpEvent
                });
            }

            // 1. 选区拖拽松手（故意不先 Move 到最终松手坐标，验证使用松手精确坐标提交）
            RaiseLeftDown(100, 100);
            Assert.True(captured);
            RaiseMove(260, 220);
            RaiseLeftUp(399, 319);
            Assert.False(captured);
            Assert.True(overlay.IsActionToolbarVisible);

            // 2. 矩形框工具拖拽松手 -> 同步 LostMouseCapture 不得误取消，必须成功提交
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            RaiseLeftDown(120, 120);
            Assert.True(captured);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);
            RaiseMove(220, 190);
            RaiseLeftUp(220, 190);
            Assert.False(captured);
            Assert.False(coordinator.ActiveAnnotations.IsDrawing);
            Assert.IsType<RectangleAnnotation>(Assert.Single(coordinator.ActiveAnnotations.CommittedItems));

            // 3. 箭头工具拖拽松手 -> 必须成功提交
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Arrow);
            RaiseLeftDown(130, 210);
            RaiseMove(280, 250);
            RaiseLeftUp(280, 250);
            Assert.False(captured);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.IsType<ArrowAnnotation>(coordinator.ActiveAnnotations.CommittedItems[1]);

            // 4. 马赛克工具拖拽松手 -> 必须成功提交
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Mosaic);
            RaiseLeftDown(150, 260);
            RaiseMove(210, 270);
            RaiseLeftUp(210, 270);
            Assert.False(captured);
            Assert.Equal(3, coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.IsType<MosaicAnnotation>(coordinator.ActiveAnnotations.CommittedItems[2]);

            // 5. 绘制中按右键取消 -> 仅取消当前这一笔并释放捕获，不得退出当前标注工具
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            RaiseLeftDown(140, 140);
            RaiseMove(200, 180);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);
            RaiseRightUp(200, 180);
            Assert.False(captured);
            Assert.False(coordinator.ActiveAnnotations.IsDrawing);
            Assert.Equal(AnnotationTool.Rectangle, coordinator.ActiveAnnotations.ActiveTool);
            Assert.Equal(3, coordinator.ActiveAnnotations.CommittedItems.Count);

            // 6. 绘制途中外部意外丢捕获（不走 LeftButtonUp）-> 仍须干净取消未完成笔画，绝不卡死
            RaiseLeftDown(140, 140);
            RaiseMove(200, 180);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);
            captured = false;
            overlay.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = Mouse.LostMouseCaptureEvent
            });
            Assert.False(coordinator.ActiveAnnotations.IsDrawing);
            Assert.Equal(3, coordinator.ActiveAnnotations.CommittedItems.Count);

            // 确认最终导出选区精确使用第 1 步松手坐标 (100,100,300x220)
            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;
            coordinator.HandleCopySelection();
            Assert.NotNull(completed);
            Assert.Equal(new PixelRect(100, 100, 300, 220), completed.PhysicalSelection);
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void StartCaptureSession_BlankDesktopAndFullscreenWallpaper_ShowsNoSnapBorderOrSizeBadge()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new();
            PixelRect appWindow = new(240, 180, 420, 300);
            // 符合真实 Z-order：前景独立应用窗在前，底层全屏壁纸窗在后
            FakeWindowDetector detector = new(appWindow, PrimaryMonitor.PhysicalBounds);

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 光标移到桌面空白处（仅命中全屏壁纸窗）-> 不吸附全屏，不显示尺寸浮标与工具栏
            coordinator.HandlePointerMove(40, 40);
            Assert.False(overlay.IsSizeBadgeVisible);
            Assert.False(overlay.IsActionToolbarVisible);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 移入独立可见窗口 -> 正常吸附并显示尺寸浮标
            coordinator.HandlePointerMove(320, 240);
            Assert.True(overlay.IsSizeBadgeVisible);
            RenderOverlayCanvas(overlay.CanvasElement);

            // 移回桌面空白处 -> 清除吸附框与浮标，绝不恢复全屏蓝框
            coordinator.HandlePointerMove(40, 40);
            Assert.False(overlay.IsSizeBadgeVisible);
            Assert.False(overlay.IsActionToolbarVisible);

            // 在 HoverDetect 空白处短单击 -> 选中当前显示器全屏并浮现底部工具条
            coordinator.HandleLeftButtonDown(40, 40);
            coordinator.HandleLeftButtonUp(40, 40);
            Assert.True(overlay.IsActionToolbarVisible);
            Assert.True(overlay.IsSizeBadgeVisible);

            // 右键取消回到悬停态 -> 重新恢复无全屏蓝框与无尺寸浮标
            coordinator.HandleRightButtonClick();
            Assert.False(overlay.IsActionToolbarVisible);
            Assert.False(overlay.IsSizeBadgeVisible);

            // 已有局部选区后，在选区外空白处短单击 -> 退回悬停态，不得误选成全屏
            coordinator.HandleLeftButtonDown(200, 200);
            coordinator.HandlePointerMove(420, 360);
            coordinator.HandleLeftButtonUp(420, 360);
            Assert.True(overlay.IsActionToolbarVisible);

            coordinator.HandleLeftButtonDown(40, 40);
            coordinator.HandleLeftButtonUp(40, 40);
            Assert.False(overlay.IsActionToolbarVisible);
            Assert.False(overlay.IsSizeBadgeVisible);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void BeforeScreenCapture_WhenCaptureThrows_StillInvokesCaptureSessionEnded()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(PrimaryMonitor);
            TrackingCaptureService capture = new() { ThrowOnCaptureNumber = 1 };
            FakeWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                new FakeTimeProvider());

            int beforeCount = 0;
            int endedCount = 0;
            coordinator.BeforeScreenCapture += () => beforeCount++;
            coordinator.CaptureSessionEnded += () => endedCount++;

            Assert.Throws<InvalidOperationException>(() => coordinator.StartCaptureSession());

            Assert.Equal(1, beforeCount);
            Assert.Equal(1, endedCount);
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    private static void RenderOverlayCanvas(OverlayCanvasElement canvas)
    {
        double w = canvas.Width > 0 ? canvas.Width : 320.0;
        double h = canvas.Height > 0 ? canvas.Height : 240.0;
        canvas.Measure(new Size(w, h));
        canvas.Arrange(new Rect(0, 0, w, h));
        RenderTargetBitmap rtb = new(320, 240, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(canvas);
    }

    private static (byte R, byte G, byte B) ReadImageRgb(ReadOnlySpan<byte> pixels, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (pixels[idx + 2], pixels[idx + 1], pixels[idx]);
    }

    private static KeyEventArgs CreatePreviewKeyDownArgs(Visual target, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(target)!;
        return new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
    }

    private static void RunOnStaThread(Action<Dispatcher> testBody)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                testBody(dispatcher);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() =>
            ScreenshotApp.Platform.Windows.Monitors.MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }

    private sealed class FakeWindowDetector(params PixelRect[] bounds) : IWindowDetector
    {
        private readonly IReadOnlyList<PixelRect> _bounds = bounds;

        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => _bounds;
    }

    private sealed class TrackingCaptureService : IScreenCaptureService
    {
        private int _callCount;
        private int _liveFrames;
        private int _totalCreated;
        private int _totalDisposed;

        public int? ThrowOnCaptureNumber { get; init; }

        public bool FillDistinctColorPerMonitor { get; init; }

        public bool FailPixelReads { get; set; }

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public int TotalCreated => Volatile.Read(ref _totalCreated);

        public int TotalDisposed => Volatile.Read(ref _totalDisposed);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            int call = Interlocked.Increment(ref _callCount);
            if (ThrowOnCaptureNumber == call)
            {
                throw new InvalidOperationException($"Simulated capture failure on call #{call}.");
            }

            Interlocked.Increment(ref _totalCreated);
            Interlocked.Increment(ref _liveFrames);
            return new FakeCapturedFrame(physicalRegion, OnFrameDisposed, FillDistinctColorPerMonitor, () => FailPixelReads);
        }

        private void OnFrameDisposed()
        {
            Interlocked.Decrement(ref _liveFrames);
            Interlocked.Increment(ref _totalDisposed);
        }

        private sealed class FakeCapturedFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;
            private readonly Action _onDisposed;
            private readonly Func<bool> _shouldFailPixelRead;
            private int _disposed;

            public FakeCapturedFrame(PixelRect bounds, Action onDisposed, bool fillDistinctColor, Func<bool> shouldFailPixelRead)
            {
                Bounds = bounds;
                _onDisposed = onDisposed;
                _shouldFailPixelRead = shouldFailPixelRead;
                _pixels = new byte[bounds.Width * bounds.Height * 4];

                if (fillDistinctColor)
                {
                    bool isPrimary = bounds.Left >= 0;
                    byte b = isPrimary ? (byte)30 : (byte)220;
                    byte g = isPrimary ? (byte)40 : (byte)50;
                    byte r = isPrimary ? (byte)210 : (byte)20;

                    for (int i = 0; i < _pixels.Length; i += 4)
                    {
                        _pixels[i] = b;
                        _pixels[i + 1] = g;
                        _pixels[i + 2] = r;
                        _pixels[i + 3] = 255;
                    }
                }
            }

            public PixelRect Bounds { get; }

            public int Width => Bounds.Width;

            public int Height => Bounds.Height;

            public int Stride => Bounds.Width * 4;

            public ReadOnlySpan<byte> GetPixelBytes()
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_shouldFailPixelRead())
                {
                    throw new InvalidOperationException("Simulated crop failure reading frame pixels.");
                }

                return _pixels;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _onDisposed();
                }
            }
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _timestampTicks = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestampTicks;

        public void Advance(TimeSpan delta) => _timestampTicks += delta.Ticks;
    }
}
