using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Scrolling;

public sealed class ScrollingSpeedAndHintTests
{
    private static readonly PixelRect Selection = new(320, 220, 420, 300);

    [Fact]
    public void SpeedPreset_InitializesFromPreferencesCyclesLiveDuringAutoScrollAndNotifiesPersistence()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 2400);
            FakeScrollInputService input = new();
            input.OnWheelSent = delta => capture.AdvanceScrollBy(Math.Max(60, Math.Abs(delta) / 2), Selection.Height);

            List<TimeSpan> observedWaits = [];
            List<ScrollingPreferences> persisted = [];

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                options: null,
                dispatcher: dispatcher,
                flushDwmAction: static () => { },
                delayAsync: (delay, _) =>
                {
                    observedWaits.Add(delay);
                    return Task.CompletedTask;
                },
                initialPreferences: new ScrollingPreferences { SpeedPreset = AutoScrollSpeedPreset.Slow });

            coordinator.PreferencesChanged += persisted.Add;

            Assert.Equal(AutoScrollSpeedPreset.Slow, coordinator.SpeedPreset);
            Assert.True(coordinator.StartSession(Selection));

            ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            Assert.False(panel.IsActive);
            Assert.True(Win32WindowHelper.HasNoActivateToolWindowStyle(panel.WindowHandle));
            Assert.False(panel.SpeedPresetButtonControl.Focusable);
            Assert.Equal("慢", panel.SpeedPresetLabel);
            Assert.Contains("慢速", panel.SpeedPresetButtonControl.ToolTip as string ?? string.Empty, StringComparison.Ordinal);
            Assert.True(panel.MeasureActionButtonsRowDesiredWidth() <= panel.PanelInnerAvailableWidth);

            // 1. 慢速档开启自动滚动并执行一拍
            Assert.True(coordinator.StartAutoScroll());
            Assert.Equal(AutoScrollSpeedProfiles.Slow.StepInterval, coordinator.CurrentPollInterval);
            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(AutoScrollSpeedProfiles.Slow.WheelDelta, input.LastWheelDelta);
            Assert.Equal(AutoScrollSpeedProfiles.Slow.PostWheelWait, observedWaits[^1]);

            // 2. 自动滚动期间实时循环切换至标准档 -> 立即更新定时器节拍、按钮文案与持久化回调
            panel.ExecuteUiActionSafely(coordinator.CycleAutoScrollSpeedPreset);
            Assert.Equal(AutoScrollSpeedPreset.Normal, coordinator.SpeedPreset);
            Assert.Equal("标", panel.SpeedPresetLabel);
            Assert.Contains("标准", panel.SpeedPresetButtonControl.ToolTip as string ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(AutoScrollSpeedProfiles.Normal.StepInterval, coordinator.CurrentPollInterval);
            Assert.Single(persisted);
            Assert.Equal(AutoScrollSpeedPreset.Normal, persisted[^1].SpeedPreset);
            Assert.False(panel.IsActive);

            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(AutoScrollSpeedProfiles.Normal.WheelDelta, input.LastWheelDelta);
            Assert.Equal(AutoScrollSpeedProfiles.Normal.PostWheelWait, observedWaits[^1]);

            // 3. 再次切换至快速档 -> 更大滚轮增量与更短等待/节拍立即生效
            panel.ExecuteUiActionSafely(coordinator.CycleAutoScrollSpeedPreset);
            Assert.Equal(AutoScrollSpeedPreset.Fast, coordinator.SpeedPreset);
            Assert.Equal("快", panel.SpeedPresetLabel);
            Assert.Contains("快速", panel.SpeedPresetButtonControl.ToolTip as string ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(AutoScrollSpeedProfiles.Fast.StepInterval, coordinator.CurrentPollInterval);
            Assert.Equal(2, persisted.Count);
            Assert.Equal(AutoScrollSpeedPreset.Fast, persisted[^1].SpeedPreset);

            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(AutoScrollSpeedProfiles.Fast.WheelDelta, input.LastWheelDelta);
            Assert.Equal(AutoScrollSpeedProfiles.Fast.PostWheelWait, observedWaits[^1]);

            // 4. 再点一次循环回慢速档
            panel.ExecuteUiActionSafely(coordinator.CycleAutoScrollSpeedPreset);
            Assert.Equal(AutoScrollSpeedPreset.Slow, coordinator.SpeedPreset);
            Assert.Equal("慢", panel.SpeedPresetLabel);
            Assert.Equal(AutoScrollSpeedProfiles.Slow.StepInterval, coordinator.CurrentPollInterval);
            Assert.Equal(3, persisted.Count);
            Assert.Equal(AutoScrollSpeedPreset.Slow, persisted[^1].SpeedPreset);
            Assert.False(panel.IsActive);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void SkipNoticeHints_LowTextureAndUnmatchedSkipped_ShowFriendlyHintWithoutClosingAndClearOnRecovery()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollInputService input = new();

            byte[] doc = ScrollingCaptureTestHelpers.CreateSyntheticScrollDocument(Selection.Width, 1200, seed: 303);
            byte[] frame0 = SliceRows(doc, Selection.Width, 0, Selection.Height);
            byte[] solidWhite = CreateSolidBgra(Selection.Width, Selection.Height, 255, 255, 255);
            byte[] unrelatedJump = SliceRows(
                ScrollingCaptureTestHelpers.CreateSyntheticScrollDocument(Selection.Width, Selection.Height, seed: 999),
                Selection.Width,
                0,
                Selection.Height);
            byte[] frameScrolled = SliceRows(doc, Selection.Width, 120, Selection.Height);

            SequenceCaptureService capture = new(
            [
                frame0,        // 首帧
                solidWhite,    // LowTextureSkipped
                frame0,        // NoChange（保留刚才的跳帧提示不被立刻冲掉）
                unrelatedJump, // UnmatchedSkipped
                frameScrolled  // Appended（恢复正常拼接，清除跳帧提示）
            ]);

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                new ScrollingCaptureOptions
                {
                    ManualPollInterval = TimeSpan.FromSeconds(30),
                    AutoScrollStepInterval = TimeSpan.FromSeconds(30),
                    AutoScrollPostWheelWait = TimeSpan.Zero
                },
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            Assert.True(coordinator.StartSession(Selection));
            ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            Assert.Null(coordinator.ActiveSkipNoticeStatus);

            // 1. 纯白低纹理帧 -> 显示低纹理人话引导，会话保持活跃
            Assert.False(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(ScrollStitchFrameStatus.LowTextureSkipped, coordinator.ActiveSkipNoticeStatus);
            Assert.Contains("纹理偏少", panel.StatusHint, StringComparison.Ordinal);
            Assert.Contains("慢速", panel.StatusHint, StringComparison.Ordinal);

            // 2. 紧随其后的静止帧 NoChange -> 不把提示冲掉，方便用户看清引导
            Assert.False(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(ScrollStitchFrameStatus.LowTextureSkipped, coordinator.ActiveSkipNoticeStatus);
            Assert.Contains("纹理偏少", panel.StatusHint, StringComparison.Ordinal);

            // 3. 画面跳变 UnmatchedSkipped -> 切换为放慢滚动提示，绝不弹窗或关闭会话
            Assert.False(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(ScrollStitchFrameStatus.UnmatchedSkipped, coordinator.ActiveSkipNoticeStatus);
            Assert.Contains("变化过快", panel.StatusHint, StringComparison.Ordinal);
            Assert.Contains("放慢滚动", panel.StatusHint, StringComparison.Ordinal);

            // 4. 恢复正常下滚 120px -> 精准拼接并自动清除跳帧警示副文案
            Assert.True(coordinator.RunCaptureStepForTestingAsync().GetAwaiter().GetResult());
            Assert.Equal(2, coordinator.AcceptedFramesCount);
            Assert.Equal(Selection.Height + 120, coordinator.TotalHeight);
            Assert.Null(coordinator.ActiveSkipNoticeStatus);
            Assert.DoesNotContain("变化过快", panel.StatusHint, StringComparison.Ordinal);
            Assert.Contains("直接滚轮", panel.StatusHint, StringComparison.Ordinal);
            Assert.DoesNotContain("翻页", panel.StatusHint, StringComparison.Ordinal);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void StatusHintText_UsesWrappingWithoutEllipsisRemovesPageDownWordingAndAdaptsPanelHeightWithoutClipping()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(420, 1200);
            FakeScrollInputService input = new();

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                new ScrollingCaptureOptions
                {
                    ManualPollInterval = TimeSpan.FromSeconds(30),
                    AutoScrollStepInterval = TimeSpan.FromSeconds(30),
                    AutoScrollPostWheelWait = TimeSpan.Zero
                },
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            // 选区靠右下放置，测试控制条初始布局及高度变化后重新对齐仍完全在工作区内无裁切
            PixelRect bottomNearSelection = new(200, 1180, 420, 320);
            Assert.True(coordinator.StartSession(bottomNearSelection));

            ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            TextBlock hintBlock = panel.StatusHintTextControl;

            // 1. 校验 XAML 属性：自然换行且严禁省略号截断，默认提示不再含“翻页”误导词
            Assert.Equal(TextWrapping.Wrap, hintBlock.TextWrapping);
            Assert.Equal(TextTrimming.None, hintBlock.TextTrimming);
            Assert.DoesNotContain("翻页", panel.StatusHint, StringComparison.Ordinal);
            Assert.Contains("滚轮", panel.StatusHint, StringComparison.Ordinal);
            Assert.Contains("滚动条", panel.StatusHint, StringComparison.Ordinal);
            Assert.Contains("自动滚动", panel.StatusHint, StringComparison.Ordinal);

            // 2. 校验所有内置状态文案与黄色警示文案在 276px 面板内均 <= 2 行完整展示
            double lineHeight = double.IsNaN(hintBlock.LineHeight) ? 15.0 : hintBlock.LineHeight;
            double maxTwoLinesHeight = (lineHeight * 2.0) + 4.0;
            string[] allBuiltInHints =
            [
                "直接滚轮 / 拖滚动条，或点下方自动滚动",
                "移动鼠标或点暂停即可交还控制权",
                "检测到鼠标移动已刹车，可继续手动滚动",
                "连续抓帧失败（锁屏/UAC），恢复后可重试或导出",
                "已触底暂停，可导出或继续手动补滚",
                "已达安全高度/像素上限，请导出",
                "系统不支持防截入，请将控制条拖出选区",
                "画面纹理偏少，请放慢滚动或切慢速",
                "画面变化过快或回滚，请放慢滚动或切慢速"
            ];

            foreach (string hint in allBuiltInHints)
            {
                Assert.DoesNotContain("翻页", hint, StringComparison.Ordinal);
                panel.UpdateSnapshot(new ScrollingStatusSnapshot(
                    State: ScrollingCaptureState.ManualReady,
                    StatusTitle: "手动滚动中",
                    StatusHint: hint,
                    TotalWidth: 420,
                    TotalHeight: 320,
                    AcceptedFramesCount: 1,
                    IsAutoScrolling: false,
                    CanStartAutoScroll: true,
                    PreviewThumbnail: null,
                    IsCaptureOverlapWarningActive: false,
                    SpeedPreset: AutoScrollSpeedPreset.Normal,
                    IsSkipNoticeActive: true));
                panel.UpdateLayout();

                Assert.Equal(hint, hintBlock.Text);
                Assert.True(hintBlock.ActualHeight > 0.0 && hintBlock.ActualHeight <= maxTwoLinesHeight,
                    $"Hint '{hint}' measured height {hintBlock.ActualHeight} exceeded two-line limit {maxTwoLinesHeight}.");
            }

            // 3. 验证单行切换到两行折行文案时：控制条高度自适应增长，底部按钮行零裁切且重对齐后完全落在工作区内
            panel.UpdateSnapshot(new ScrollingStatusSnapshot(
                State: ScrollingCaptureState.ManualReady,
                StatusTitle: "手动滚动中",
                StatusHint: "短提示",
                TotalWidth: 420,
                TotalHeight: 320,
                AcceptedFramesCount: 1,
                IsAutoScrolling: false,
                CanStartAutoScroll: true,
                PreviewThumbnail: null,
                IsCaptureOverlapWarningActive: false,
                SpeedPreset: AutoScrollSpeedPreset.Normal,
                IsSkipNoticeActive: false));
            panel.UpdateLayout();
            double singleLineHintHeight = hintBlock.ActualHeight;
            double singleLinePanelHeight = panel.ActualHeight;

            string twoLineWarningHint = "系统不支持防截入，请将控制条拖出选区以免遮挡或影响抓帧";
            panel.UpdateSnapshot(new ScrollingStatusSnapshot(
                State: ScrollingCaptureState.PausedByCaptureError,
                StatusTitle: "采集暂停",
                StatusHint: twoLineWarningHint,
                TotalWidth: 420,
                TotalHeight: 320,
                AcceptedFramesCount: 1,
                IsAutoScrolling: false,
                CanStartAutoScroll: true,
                PreviewThumbnail: null,
                IsCaptureOverlapWarningActive: true,
                SpeedPreset: AutoScrollSpeedPreset.Normal,
                IsSkipNoticeActive: false));
            panel.UpdateLayout();

            double wrappedHintHeight = hintBlock.ActualHeight;
            double wrappedPanelHeight = panel.ActualHeight;
            Assert.True(wrappedHintHeight > singleLineHintHeight);
            Assert.True(wrappedHintHeight <= maxTwoLinesHeight);
            Assert.True(wrappedPanelHeight > singleLinePanelHeight);

            Point buttonsBottomRight = panel.ActionButtonsRowControl.TranslatePoint(
                new Point(panel.ActionButtonsRowControl.ActualWidth, panel.ActionButtonsRowControl.ActualHeight),
                panel.PanelRootBorderControl);
            Assert.True(buttonsBottomRight.Y <= panel.PanelRootBorderControl.ActualHeight + 0.5);
            Assert.True(buttonsBottomRight.X <= panel.PanelRootBorderControl.ActualWidth + 0.5);

            Assert.True(Win32WindowHelper.TryGetWindowPhysicalRect(panel.WindowHandle, out PixelRect actualPanelRect));
            PixelRect workArea = ScrollingCaptureTestHelpers.Primary150.WorkAreaBounds;
            Assert.True(actualPanelRect.Left >= workArea.Left);
            Assert.True(actualPanelRect.Top >= workArea.Top);
            Assert.True(actualPanelRect.Right <= workArea.Right);
            Assert.True(actualPanelRect.Bottom <= workArea.Bottom);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    private static byte[] SliceRows(byte[] doc, int width, int startY, int height)
    {
        int stride = width * 4;
        byte[] result = new byte[stride * height];
        Buffer.BlockCopy(doc, startY * stride, result, 0, result.Length);
        return result;
    }

    private static byte[] CreateSolidBgra(int width, int height, byte b, byte g, byte r)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return pixels;
    }

    private sealed class SequenceCaptureService(IReadOnlyList<byte[]> frames) : IScreenCaptureService
    {
        private int _index;
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            int idx = Math.Min(_index++, frames.Count - 1);
            byte[] pixels = frames[idx];
            Interlocked.Increment(ref _liveFrames);
            return new OwnedFrame(
                physicalRegion,
                physicalRegion.Width,
                physicalRegion.Height,
                physicalRegion.Width * 4,
                pixels,
                () => Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class OwnedFrame(
            PixelRect bounds,
            int width,
            int height,
            int stride,
            byte[] pixels,
            Action onDispose) : ICapturedFrame
        {
            private int _disposed;

            public PixelRect Bounds { get; } = bounds;

            public int Width { get; } = width;

            public int Height { get; } = height;

            public int Stride { get; } = stride;

            public ReadOnlySpan<byte> GetPixelBytes() => pixels;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    onDispose();
                }
            }
        }
    }
}
