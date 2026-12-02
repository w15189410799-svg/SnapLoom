using System.IO;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Scrolling;

public sealed class ScrollingCaptureIntegrationTests
{
    private static readonly PixelRect Selection = new(300, 200, 420, 300);

    [Fact]
    public void CompleteAndExport_DispatchesAllOutcomesAndIntegratesWithStagingQueueDock()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            string tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotApp_ScrollTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
                FakeScrollingCaptureService capture = new(420, 1000);
                FakeScrollInputService input = new();
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController stagingQueue = new(store);
                QueueDeliveryService deliveryService = new(stagingQueue, store, new NoOpClipboardService());
                using QueueDockManager dockManager = new(stagingQueue, deliveryService, monitors, dispatcher, static () => { });

                ScrollingCaptureOptions options = new()
                {
                    ManualPollInterval = TimeSpan.FromSeconds(30),
                    AutoScrollStepInterval = TimeSpan.FromSeconds(30),
                    AutoScrollPostWheelWait = TimeSpan.Zero
                };

                using ScrollingCaptureCoordinator coordinator = new(
                    monitors,
                    capture,
                    input,
                    options,
                    dispatcher,
                    flushDwmAction: static () => { },
                    delayAsync: static (_, _) => Task.CompletedTask);

                List<string> lifecycleLog = [];
                ScrollingCaptureCompletedInfo? lastCompleted = null;
                coordinator.BeforeScrollingCapture += () =>
                {
                    lifecycleLog.Add("Before");
                    dockManager.SuspendForCapture();
                };
                coordinator.ScrollingCompleted += info =>
                {
                    lifecycleLog.Add($"Completed:{info.ExportKind}");
                    Assert.Null(coordinator.FrameWindow);
                    Assert.Null(coordinator.ControlPanelWindow);
                    lastCompleted = info;
                    if (info.ExportKind == ScrollingCaptureExportKind.EnqueueToStaging && info.StitchResult.Image is { } img)
                    {
                        Assert.True(dockManager.TryEnqueue(img, out _));
                    }
                };
                coordinator.ScrollingSessionEnded += () =>
                {
                    lifecycleLog.Add("Ended");
                    dockManager.ResumeAfterCapture();
                };

                // 1. 验证四种导出分流（Copy / Save / Pin / Enqueue）均产出正确拼接图
                ScrollingCaptureExportKind[] kinds =
                [
                    ScrollingCaptureExportKind.CopyToClipboard,
                    ScrollingCaptureExportKind.SaveAsPng,
                    ScrollingCaptureExportKind.PinToScreen,
                    ScrollingCaptureExportKind.EnqueueToStaging
                ];

                foreach (ScrollingCaptureExportKind kind in kinds)
                {
                    capture.ScrollOffsetY = 0;
                    lastCompleted = null;
                    lifecycleLog.Clear();

                    Assert.True(coordinator.StartSession(Selection));
                    Assert.True(dockManager.IsCaptureSuspended);
                    Assert.False(dockManager.IsDockVisible);

                    capture.AdvanceScrollBy(150, Selection.Height);
                    Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
                    Assert.Equal(450, coordinator.TotalHeight);

                    Assert.True(coordinator.CompleteAndExport(kind));
                    Assert.NotNull(lastCompleted);
                    Assert.Equal(kind, lastCompleted.ExportKind);
                    Assert.NotNull(lastCompleted.StitchResult.Image);
                    Assert.Equal(420, lastCompleted.StitchResult.Width);
                    Assert.Equal(450, lastCompleted.StitchResult.Height);
                    Assert.Equal(["Before", $"Completed:{kind}", "Ended"], lifecycleLog);
                }

                // 2. 入队导出完成后队列胶囊自动恢复并展示刚入队的长图
                Assert.False(dockManager.IsCaptureSuspended);
                Assert.Equal(1, dockManager.QueueCount);
                Assert.True(dockManager.IsDockVisible);
                Assert.Equal(0, capture.LiveFrames);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            }
            finally
            {
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                    // 忽略临时目录清理异常。
                }
            }
        });
    }

    [Fact]
    public void OverlayToScrollingHandoff_ReleasesFrozenFramesKeepsDockSuspendedAndEnforcesMutualExclusion()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService overlayCapture = new(2560, 1600, seed: 11);
            FakeScrollingCaptureService scrollCapture = new(420, 900, seed: 19);
            FakeScrollInputService scrollInput = new();
            EmptyWindowDetector windowDetector = new();

            int dockSuspendCount = 0;
            int dockResumeCount = 0;

            using OverlayCoordinator overlay = new(
                monitors,
                overlayCapture,
                windowDetector,
                new OverlayLifecycleOptions(),
                dispatcher);
            using ScrollingCaptureCoordinator scrolling = new(
                monitors,
                scrollCapture,
                scrollInput,
                new ScrollingCaptureOptions
                {
                    ManualPollInterval = TimeSpan.FromSeconds(30),
                    AutoScrollStepInterval = TimeSpan.FromSeconds(30),
                    AutoScrollPostWheelWait = TimeSpan.Zero
                },
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            overlay.CanStartCaptureGuard = () => !scrolling.IsSessionActive;
            scrolling.CanStartSessionGuard = () => !overlay.IsSessionActive;

            overlay.BeforeScreenCapture += () => dockSuspendCount++;
            overlay.CaptureSessionEnded += () =>
            {
                if (!scrolling.IsSessionActive)
                {
                    dockResumeCount++;
                }
            };
            scrolling.BeforeScrollingCapture += () => dockSuspendCount++;
            scrolling.ScrollingSessionEnded += () =>
            {
                if (!overlay.IsSessionActive)
                {
                    dockResumeCount++;
                }
            };
            overlay.ScrollingCaptureRequested += rect =>
            {
                // 交接进入长截图瞬间，覆盖层冻结帧必须已全部释放（LiveFrames=0）
                Assert.False(overlay.IsSessionActive);
                Assert.Equal(0, overlayCapture.LiveFrames);
                Assert.True(scrolling.StartSession(rect));
            };

            // 1. 覆盖层启动期间禁止并发启动长截图
            Assert.True(overlay.StartCaptureSession());
            Assert.False(scrolling.StartSession(Selection));

            // 2. 框选并添加静态标注后触发长截图 -> 覆盖层立即退场释放冻结帧，长截图启动且队列保持挂起未提前恢复
            overlay.HandleLeftButtonDown(Selection.Left, Selection.Top);
            overlay.HandlePointerMove(Selection.Right - 1, Selection.Bottom - 1);
            overlay.HandleLeftButtonUp(Selection.Right - 1, Selection.Bottom - 1);
            overlay.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            overlay.HandleScrollingCaptureSelection();

            Assert.False(overlay.IsSessionActive);
            Assert.True(scrolling.IsSessionActive);
            Assert.Equal(Selection, scrolling.SelectionRect);
            Assert.Equal(0, overlayCapture.LiveFrames);
            Assert.Equal(0, scrollCapture.LiveFrames);
            Assert.Equal(0, dockResumeCount);
            Assert.True(dockSuspendCount >= 2);

            // 3. 长截图进行中再次触发覆盖层（F1 / 托盘截屏）必须被互斥守卫安全拦截
            Assert.False(overlay.StartCaptureSession());
            Assert.True(scrolling.IsSessionActive);

            // 4. 取消长截图后恢复队列并重新允许覆盖层启动
            scrolling.CancelSession();
            Assert.False(scrolling.IsSessionActive);
            Assert.Equal(1, dockResumeCount);
            Assert.True(overlay.StartCaptureSession());
            overlay.CancelSession();
            Assert.Equal(0, overlayCapture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void AutoScroll_LimitReached_PausesDisablesAutoScrollAndStillAllowsCleanExport()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 1200);
            FakeScrollInputService input = new();
            input.OnWheelSent = _ => capture.AdvanceScrollBy(200, Selection.Height);

            ScrollingCaptureOptions options = new()
            {
                ManualPollInterval = TimeSpan.FromSeconds(30),
                AutoScrollStepInterval = TimeSpan.FromSeconds(30),
                AutoScrollPostWheelWait = TimeSpan.Zero,
                StitchOptions = new ScrollStitchOptions { MaxTotalHeight = 420 }
            };

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                options,
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            Assert.True(coordinator.StartSession(Selection));
            Assert.True(coordinator.StartAutoScroll());

            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(ScrollingCaptureState.LimitReached, coordinator.State);
            Assert.True(coordinator.IsLimitReached);
            Assert.False(coordinator.IsAutoScrolling);
            Assert.Equal(420, coordinator.TotalHeight);
            Assert.NotNull(coordinator.ControlPanelWindow);
            Assert.Equal("已达上限", coordinator.ControlPanelWindow.StatusTitle);
            Assert.False(coordinator.ControlPanelWindow.IsAutoScrollButtonEnabled);
            Assert.False(coordinator.StartAutoScroll());

            ScrollingCaptureCompletedInfo? completed = null;
            coordinator.ScrollingCompleted += info => completed = info;
            Assert.True(coordinator.CompleteAndExport(ScrollingCaptureExportKind.CopyToClipboard));
            Assert.NotNull(completed);
            Assert.Equal(ScrollStitchCompletionStatus.CompletedAtLimit, completed.StitchResult.Status);
            Assert.Equal(420, completed.StitchResult.Height);
        });
    }

    private sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }

    private sealed class NoOpClipboardService : IClipboardService
    {
        public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes) => true;

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes) => true;

        public bool SetText(string text) => true;

        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }
}
