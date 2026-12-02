using System.Windows.Controls;
using System.Windows.Shapes;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Scrolling;

public sealed class ScrollingCaptureCoordinatorTests
{
    private static readonly PixelRect StandardSelection = new(320, 220, 420, 300);

    private static ScrollingCaptureOptions CreateFastOptions(int maxNoChange = 3) => new()
    {
        ManualPollInterval = TimeSpan.FromSeconds(30),
        AutoScrollStepInterval = TimeSpan.FromSeconds(30),
        AutoScrollPostWheelWait = TimeSpan.Zero,
        UserMouseMoveBrakeThresholdPixels = 12,
        StitchOptions = new ScrollStitchOptions { MaxConsecutiveNoChangeFrames = maxNoChange }
    };

    [Fact]
    public void StartSession_CreatesClickThroughOuterFrameAndNonActivatingPanelOutsideSelection()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 1200);
            FakeScrollInputService input = new();
            int dwmFlushes = 0;

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(),
                dispatcher,
                flushDwmAction: () => dwmFlushes++,
                delayAsync: static (_, _) => Task.CompletedTask);

            Assert.True(coordinator.StartSession(StandardSelection));
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(ScrollingCaptureState.ManualReady, coordinator.State);
            Assert.True(dwmFlushes >= 1);
            Assert.Equal(1, coordinator.AcceptedFramesCount);
            Assert.Equal(420, coordinator.TotalWidth);
            Assert.Equal(300, coordinator.TotalHeight);
            Assert.Equal(0, capture.LiveFrames);

            // 1. 校验镂空穿透框窗样式与外扩物理矩形（绝不向内缩进覆盖选区）
            ScrollRegionFrameWindow frame = Assert.IsType<ScrollRegionFrameWindow>(coordinator.FrameWindow);
            Assert.True(frame.IsVisible);
            Assert.False(frame.IsActive);
            Assert.True(frame.HasClickThroughExtendedStyle);
            Assert.Equal(StandardSelection.Left - 3, frame.OuterPhysicalBounds.Left);
            Assert.Equal(StandardSelection.Top - 3, frame.OuterPhysicalBounds.Top);
            Assert.Equal(StandardSelection.Right + 3, frame.OuterPhysicalBounds.Right);
            Assert.Equal(StandardSelection.Bottom + 3, frame.OuterPhysicalBounds.Bottom);

            // 2. 校验非激活控制/预览面板样式、零遮挡选区与 16x16 矢量图标出口
            ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            Assert.True(panel.IsVisible);
            Assert.False(panel.ShowActivated);
            Assert.False(panel.IsActive);
            Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(panel.WindowHandle));
            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(panel.WindowHandle, out PixelRect actualPanelRect));
            Assert.False(ScrollOverlayPlacementMath.Intersects(actualPanelRect, StandardSelection));
            Assert.True(panel.HasPreviewImage);
            Assert.Contains("420 × 300", panel.MetricsLabel, StringComparison.Ordinal);

            Assert.Equal(6, panel.ActionButtons.Count);
            foreach (Button button in panel.ActionButtons)
            {
                Assert.False(string.IsNullOrWhiteSpace(button.ToolTip as string));
                Path icon = Assert.IsType<Path>(button.Content);
                Assert.NotNull(icon.Data);
                Assert.Equal(16.0, icon.Width);
                Assert.Equal(16.0, icon.Height);
            }

            coordinator.CancelSession();
            Assert.False(coordinator.IsSessionActive);
            Assert.Null(coordinator.FrameWindow);
            Assert.Null(coordinator.ControlPanelWindow);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void ManualAndAutoModes_StitchContinuouslyAndManualNoChangeNeverAutoCloses()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 1400);
            FakeScrollInputService input = new();
            input.OnWheelSent = _ => capture.AdvanceScrollBy(120, StandardSelection.Height);

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(maxNoChange: 3),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            Assert.True(coordinator.StartSession(StandardSelection));

            // 手动模式连续停顿 5 次（超过 MaxConsecutiveNoChangeFrames=3）：绝不可自动结束或误报触底
            for (int i = 0; i < 5; i++)
            {
                Assert.False(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
                Assert.True(coordinator.IsSessionActive);
                Assert.Equal(ScrollingCaptureState.ManualReady, coordinator.State);
            }

            // 手动滚动 140px -> 实时拼接成功
            capture.AdvanceScrollBy(140, StandardSelection.Height);
            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(2, coordinator.AcceptedFramesCount);
            Assert.Equal(440, coordinator.TotalHeight);

            // 切换到自动滚动 -> 移动光标至选区安全中心并连续发送滚轮脉冲拼接
            Assert.True(coordinator.StartAutoScroll());
            Assert.True(coordinator.IsAutoScrolling);
            Assert.Equal(1, input.SetCursorCalls);

            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(2, input.WheelCalls);
            Assert.True(input.LastWheelDelta < 0);
            Assert.Equal(4, coordinator.AcceptedFramesCount);
            Assert.Equal(680, coordinator.TotalHeight);

            // 再次点击切换暂停 -> 回归手动模式且不关闭窗口
            coordinator.ToggleAutoScroll();
            Assert.False(coordinator.IsAutoScrolling);
            Assert.Equal(ScrollingCaptureState.ManualReady, coordinator.State);
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);

            coordinator.CancelSession();
        });
    }

    [Fact]
    public void AutoScroll_UserMovesMouseBeyondThreshold_ImmediatelyBrakesWithoutStealingMouse()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 1200);
            FakeScrollInputService input = new();
            input.OnWheelSent = _ => capture.AdvanceScrollBy(100, StandardSelection.Height);

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            Assert.True(coordinator.StartSession(StandardSelection));
            Assert.True(coordinator.StartAutoScroll());
            Assert.Equal(1, input.SetCursorCalls);
            Assert.True(input.TryGetPhysicalCursorPosition(out int cx, out int cy));

            // 模拟用户主动移动鼠标 15px（超过 12px 阈值）
            input.MoveUserCursorTo(cx + 15, cy);

            Assert.False(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(ScrollingCaptureState.PausedByUserMouseMove, coordinator.State);
            Assert.False(coordinator.IsAutoScrolling);
            Assert.Equal(0, input.WheelCalls);
            Assert.Equal(1, input.SetCursorCalls);
            Assert.True(coordinator.IsSessionActive);

            // 刹车后用户仍可继续手动补滚并自动恢复手动滚动状态
            capture.AdvanceScrollBy(110, StandardSelection.Height);
            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(ScrollingCaptureState.ManualReady, coordinator.State);
            Assert.Equal(2, coordinator.AcceptedFramesCount);

            coordinator.CancelSession();
        });
    }

    [Fact]
    public void AutoScroll_BottomReached_PausesAndKeepsWindowOpenForUserConfirmation()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 420);
            FakeScrollInputService input = new();
            input.OnWheelSent = _ => capture.AdvanceScrollBy(120, StandardSelection.Height);

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(maxNoChange: 3),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            Assert.True(coordinator.StartSession(StandardSelection));
            Assert.True(coordinator.StartAutoScroll());

            // 第 1 步滚动到页底（300 -> 420）
            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(420, coordinator.TotalHeight);
            Assert.True(coordinator.IsAutoScrolling);

            // 随后连续 3 次自动滚动均无变化 -> 触发触底自动刹车，但不自动关闭会话或窗口
            for (int i = 0; i < 3; i++)
            {
                _ = coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult();
            }

            Assert.Equal(ScrollingCaptureState.BottomReached, coordinator.State);
            Assert.False(coordinator.IsAutoScrolling);
            Assert.True(coordinator.IsBottomReached);
            Assert.True(coordinator.IsSessionActive);
            Assert.NotNull(coordinator.ControlPanelWindow);
            Assert.True(coordinator.ControlPanelWindow.IsVisible);
            Assert.Equal("已触底", coordinator.ControlPanelWindow.StatusTitle);

            coordinator.CancelSession();
        });
    }

    [Fact]
    public void CaptureFailure_OnStartOrLiveStep_AlwaysDisposesFrameAndKeepsLiveDibsZero()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 900) { ThrowWhenReadingPixels = true };
            FakeScrollInputService input = new();
            int endedEvents = 0;

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                CreateFastOptions(),
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            coordinator.ScrollingSessionEnded += () => endedEvents++;

            // 1. 首帧分配后读像素异常 -> ICapturedFrame 必须在 finally 释放且窗口未泄漏，触发结束通知
            Assert.Throws<InvalidOperationException>(() => coordinator.StartSession(StandardSelection));
            Assert.False(coordinator.IsSessionActive);
            Assert.Null(coordinator.FrameWindow);
            Assert.Null(coordinator.ControlPanelWindow);
            Assert.Equal(1, endedEvents);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            // 2. 正常启动后在自动滚动途中抓帧异常 -> 立即暂停自动滚动、通知异常且零帧泄漏
            capture.ThrowWhenReadingPixels = false;
            Assert.True(coordinator.StartSession(StandardSelection));
            Assert.True(coordinator.StartAutoScroll());

            Exception? reported = null;
            coordinator.OperationFailed += ex => reported = ex;
            capture.ThrowWhenReadingPixels = true;

            Assert.False(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.NotNull(reported);
            Assert.False(coordinator.IsAutoScrolling);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            coordinator.CancelSession();
            Assert.Equal(2, endedEvents);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }
}
