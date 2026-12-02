using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class OverlayEntryFeedbackTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    private static readonly MonitorInfo LeftSecondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(-1280, 280, 1280, 800),
        new PixelRect(-1280, 280, 1280, 760),
        96,
        96,
        IsPrimary: false);

    [Fact]
    public void EnterCaptureState_ShowsEntryIdleLightDimImmediateMagnifierAndBottomLeftHintWithoutFullScreenBlueBox()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150, LeftSecondary100);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            // 故意提供处于 L 型多屏虚空区的物理光标坐标，验证进入瞬间回退钳位至最近显示器并立即可见放大镜
            coordinator.InitialCursorProviderForTesting = static () => (true, -300, 100);

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(2, coordinator.OverlayWindows.Count);

            OverlayWindow primaryOverlay = coordinator.OverlayWindows[0];
            OverlayWindow secondaryOverlay = coordinator.OverlayWindows[1];

            // 1. 均匀轻暗幕浓度显著低于选中态四周暗幕，且不画全屏兜底蓝框
            Assert.True(OverlayCanvasElement.EntryIdleDimAlpha < OverlayCanvasElement.ActiveSelectionDimAlpha);
            Assert.True(primaryOverlay.CanvasElement.IsEntryIdleDimActive);
            Assert.True(secondaryOverlay.CanvasElement.IsEntryIdleDimActive);

            // 2. 光标落入最近屏后，有且仅有一块屏立即可见 11x11 放大镜与左下角快捷键提示浮层，且绝不显示全屏尺寸浮标
            int magnifierVisibleCount = coordinator.OverlayWindows.Count(static w => w.CanvasElement.IsMagnifierVisibleForCurrentState);
            int hintVisibleCount = coordinator.OverlayWindows.Count(static w => w.CanvasElement.IsEntryShortcutHintVisibleForCurrentState);
            Assert.Equal(1, magnifierVisibleCount);
            Assert.Equal(1, hintVisibleCount);
            Assert.False(primaryOverlay.IsSizeBadgeVisible);
            Assert.False(secondaryOverlay.IsSizeBadgeVisible);
            Assert.Contains("单击窗口/全屏", OverlayCanvasElement.EntryShortcutHintText, StringComparison.Ordinal);

            // 3. 覆盖层矢量画布关闭强像素吸附并启用标准抗锯齿，消除画笔毛边
            Assert.False(primaryOverlay.CanvasElement.SnapsToDevicePixels);
            Assert.Equal(EdgeMode.Unspecified, RenderOptions.GetEdgeMode(primaryOverlay.CanvasElement));

            // 4. 开始拖拽并锁定选区后：切换为标准选区暗幕，左下角进入态提示自动隐藏
            coordinator.HandleLeftButtonDown(200, 180);
            coordinator.HandlePointerMove(640, 480);
            Assert.False(primaryOverlay.CanvasElement.IsEntryIdleDimActive);
            Assert.False(primaryOverlay.CanvasElement.IsEntryShortcutHintVisibleForCurrentState);
            Assert.False(secondaryOverlay.CanvasElement.IsEntryShortcutHintVisibleForCurrentState);

            coordinator.HandleLeftButtonUp(640, 480);
            Assert.False(primaryOverlay.CanvasElement.IsEntryShortcutHintVisibleForCurrentState);

            coordinator.CancelSession();
        });
    }

    [Fact]
    public void BlankClickAndDoubleClickOnNegativeSecondary_SelectsFullscreenWithToolbarAndConfirmsFullMonitorImage()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150, LeftSecondary100);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            coordinator.InitialCursorProviderForTesting = static () => (true, -640, 600);

            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            OverlayWindow primaryOverlay = coordinator.OverlayWindows[0];
            OverlayWindow secondaryOverlay = coordinator.OverlayWindows[1];

            // 悬停在负坐标副屏空白处：无蓝框、无尺寸浮标、无工具条
            Assert.True(secondaryOverlay.CanvasElement.IsEntryIdleDimActive);
            Assert.False(secondaryOverlay.IsSizeBadgeVisible);
            Assert.False(secondaryOverlay.IsActionToolbarVisible);

            // 空白处左键短单击 -> 选中负坐标副屏全屏，正常浮现底部工具条并隐藏进入态提示
            coordinator.HandleLeftButtonDown(-640, 600);
            coordinator.HandleLeftButtonUp(-640, 600);

            Assert.False(secondaryOverlay.CanvasElement.IsEntryIdleDimActive);
            Assert.False(secondaryOverlay.CanvasElement.IsEntryShortcutHintVisibleForCurrentState);
            Assert.False(primaryOverlay.IsActionToolbarVisible);
            Assert.True(secondaryOverlay.IsActionToolbarVisible);
            Assert.True(secondaryOverlay.IsSizeBadgeVisible);
            Assert.False(secondaryOverlay.ActionToolbarPlacement.IsEmpty);
            Assert.True(secondaryOverlay.ActionToolbarPlacement.Bottom <= LeftSecondary100.PhysicalBounds.Height);

            // 再双击该全屏选区 -> 立即确认复制整块负坐标副屏图像
            coordinator.HandleLeftDoubleClick(-640, 600);
            Assert.False(coordinator.IsSessionActive);
            Assert.NotNull(completed);
            Assert.Equal(LeftSecondary100.PhysicalBounds, completed.PhysicalSelection);
            Assert.Equal(LeftSecondary100.PhysicalBounds.Width, completed.Image.Width);
            Assert.Equal(LeftSecondary100.PhysicalBounds.Height, completed.Image.Height);
        });
    }

    [Fact]
    public void ComputeEntryShortcutHintRect_StaysBottomLeftNormallyAndDodgesMagnifierToTopLeft()
    {
        // 光标/放大镜在屏幕中上方 -> 提示浮层稳居左下角
        Rect normal = OverlayCanvasElement.ComputeEntryShortcutHintRect(
            canvasWidth: 1280.0,
            canvasHeight: 720.0,
            pillWidth: 320.0,
            pillHeight: 28.0,
            magnifierBounds: new Rect(500.0, 260.0, 132.0, 188.0));
        Assert.Equal(16.0, normal.X);
        Assert.Equal(720.0 - 28.0 - 16.0, normal.Y);

        // 放大镜落入左下角与提示重叠 -> 自动平滑避让至左上角
        Rect dodged = OverlayCanvasElement.ComputeEntryShortcutHintRect(
            canvasWidth: 1280.0,
            canvasHeight: 720.0,
            pillWidth: 320.0,
            pillHeight: 28.0,
            magnifierBounds: new Rect(40.0, 520.0, 132.0, 188.0));
        Assert.Equal(16.0, dodged.X);
        Assert.Equal(16.0, dodged.Y);
    }

    [Fact]
    public void FormatClipboardPinFailureNotice_CoversAllFailureKindsWithActionableMessages()
    {
        foreach (ClipboardImageFailureKind kind in Enum.GetValues<ClipboardImageFailureKind>())
        {
            if (kind == ClipboardImageFailureKind.None)
            {
                continue;
            }

            ClipboardImageReadResult result = ClipboardImageReadResult.Failure(kind, ["PNG", "CF_DIB"]);
            (string title, string message) = App.FormatClipboardPinFailureNotice(result);
            Assert.False(string.IsNullOrWhiteSpace(title));
            Assert.False(string.IsNullOrWhiteSpace(message));
        }

        ClipboardImageReadResult decodeFail = ClipboardImageReadResult.Failure(ClipboardImageFailureKind.None, ["PNG"]);
        (string decodeTitle, string decodeMsg) = App.FormatClipboardPinFailureNotice(decodeFail, "corrupt PNG stream");
        Assert.Contains("解析失败", decodeTitle, StringComparison.Ordinal);
        Assert.Contains("corrupt PNG stream", decodeMsg, StringComparison.Ordinal);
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

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }

    private sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }

    private sealed class SimpleCaptureService : IScreenCaptureService
    {
        public ICapturedFrame CaptureRegion(PixelRect physicalRegion) => new SolidFrame(physicalRegion);

        private sealed class SolidFrame(PixelRect bounds) : ICapturedFrame
        {
            private readonly byte[] _pixels = new byte[bounds.Width * bounds.Height * 4];

            public PixelRect Bounds { get; } = bounds;

            public int Width => Bounds.Width;

            public int Height => Bounds.Height;

            public int Stride => Bounds.Width * 4;

            public ReadOnlySpan<byte> GetPixelBytes() => _pixels;

            public void Dispose()
            {
            }
        }
    }
}
