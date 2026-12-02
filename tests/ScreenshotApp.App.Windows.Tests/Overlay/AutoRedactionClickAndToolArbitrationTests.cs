using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class AutoRedactionClickAndToolArbitrationTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void ActiveToolNone_HoverShowsHandCursorAndClampedPill_ShortClickRemovesAndCtrlZRestores()
    {
        RunOnStaThread(dispatcher =>
        {
            using TestContext ctx = CreateContext(dispatcher);
            Assert.True(ctx.Coordinator.StartCaptureSession());
            SelectRegion(ctx.Coordinator, 200, 180, 760, 460);

            WaitTaskWithDispatcher(ctx.Coordinator.HandleSmartRedactSelectionAsync(), dispatcher);

            MosaicRectAnnotation[] initial = ctx.Coordinator.ActiveAnnotations.CommittedItems
                .OfType<MosaicRectAnnotation>()
                .ToArray();
            Assert.Equal(2, initial.Length);
            Assert.All(initial, m => Assert.True(m.IsAutoRedacted));
            Assert.Equal("密钥", initial[0].AutoRedactionLabel);
            Assert.Equal("邮箱", initial[1].AutoRedactionLabel);

            OverlayWindow overlay = Assert.Single(ctx.Coordinator.OverlayWindows);
            PixelRect emailRect = initial[1].Bounds;
            int hitX = emailRect.Left + (emailRect.Width / 2);
            int hitY = emailRect.Top + (emailRect.Height / 2);

            // 1. 悬停自动脱敏块：光标切为 Hand，渲染微胶囊且严格钳位在显示器逻辑边界 (1280 x 720) 内
            ctx.Coordinator.HandlePointerMove(hitX, hitY);
            Assert.Equal(1, ctx.Coordinator.HoveredAutoRedactedIndex);
            Assert.Equal(Cursors.Hand, overlay.Cursor);

            ForceCanvasRender(overlay.CanvasElement);
            Assert.Equal("邮箱 · 单击取消 · Alt 透视", overlay.CanvasElement.LastAutoRedactionHoverPillText);
            Rect pill = overlay.CanvasElement.LastAutoRedactionHoverPillLogicalBounds;
            Assert.False(pill.IsEmpty);
            Assert.True(pill.Left >= 0 && pill.Right <= 1280.1);
            Assert.True(pill.Top >= 0 && pill.Bottom <= 720.1);

            // 2. 左键短单击（位移 2px < 4px）：原地撤除邮箱脱敏块、弹出恢复提示，密钥块保持不变
            ctx.Coordinator.HandleLeftButtonDown(hitX, hitY);
            ctx.Coordinator.HandlePointerMove(hitX + 2, hitY);
            ctx.Coordinator.HandleLeftButtonUp(hitX + 2, hitY);

            MosaicRectAnnotation remaining = Assert.Single(ctx.Coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>());
            Assert.Equal("密钥", remaining.AutoRedactionLabel);
            Assert.Equal(SensitiveRedactionSummaryFormatter.SingleRedactionRemovedMessage, overlay.TransientFeedbackMessage);
            Assert.Equal(-1, ctx.Coordinator.HoveredAutoRedactedIndex);

            // 3. 单次 Ctrl+Z 原位恢复被删单块；再次 Ctrl+Z 回退整批 AddBatch；Ctrl+Y 完整重做
            ctx.Coordinator.HandleUndoAnnotation();
            Assert.Equal(2, ctx.Coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.Equal(initial[1], ctx.Coordinator.ActiveAnnotations.CommittedItems[1]);

            ctx.Coordinator.HandleUndoAnnotation();
            Assert.Empty(ctx.Coordinator.ActiveAnnotations.CommittedItems);

            ctx.Coordinator.HandleRedoAnnotation();
            Assert.Equal(2, ctx.Coordinator.ActiveAnnotations.CommittedItems.Count);
            ctx.Coordinator.HandleRedoAnnotation();
            Assert.Single(ctx.Coordinator.ActiveAnnotations.CommittedItems);

            ctx.Coordinator.CancelSession();
            Assert.Equal(0, ctx.Capture.LiveFrames);
        });
    }

    [Fact]
    public void ActiveToolNone_DragTransitionsToSelectionPan_DoubleClickNeverCopiesUnredacted_AndResizeHandleWins()
    {
        RunOnStaThread(dispatcher =>
        {
            using TestContext ctx = CreateContext(dispatcher);
            int completedCount = 0;
            ctx.Coordinator.SelectionCompleted += _ => completedCount++;

            Assert.True(ctx.Coordinator.StartCaptureSession());
            SelectRegion(ctx.Coordinator, 200, 180, 760, 460);
            WaitTaskWithDispatcher(ctx.Coordinator.HandleSmartRedactSelectionAsync(), dispatcher);

            MosaicRectAnnotation[] mosaics = ctx.Coordinator.ActiveAnnotations.CommittedItems
                .OfType<MosaicRectAnnotation>()
                .ToArray();
            PixelRect keyRect = mosaics[0].Bounds;
            int hitX = keyRect.Left + (keyRect.Width / 2);
            int hitY = keyRect.Top + (keyRect.Height / 2);

            // 1. 按下命中自动脱敏块后拖拽超阈值 (>= 4px) -> 取消待撤除并平滑转入正常选区平移，绝不误删
            ctx.Coordinator.HandleLeftButtonDown(hitX, hitY);
            ctx.Coordinator.HandlePointerMove(hitX + 24, hitY + 16);
            Assert.Equal(2, ctx.Coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.False(ctx.Coordinator.HasPendingAutoRedactionRemoval);
            ctx.Coordinator.HandleLeftButtonUp(hitX + 24, hitY + 16);
            Assert.Equal(2, ctx.Coordinator.ActiveAnnotations.CommittedItems.Count);

            // 2. 直接在自动脱敏块上触发双击 -> 绝不确认复制退出
            PixelRect emailRect = mosaics[1].Bounds;
            int emailX = emailRect.Left + (emailRect.Width / 2);
            int emailY = emailRect.Top + (emailRect.Height / 2);
            ctx.Coordinator.HandleLeftDoubleClick(emailX, emailY);
            Assert.True(ctx.Coordinator.IsSessionActive);
            Assert.Equal(0, completedCount);

            // 3. 模拟真实连点双击：第 1 下短单击取消脱敏块，紧接第 2 下 ClickCount==2 双击绝不复制未打码图
            ctx.Coordinator.HandleLeftButtonDown(emailX, emailY);
            ctx.Coordinator.HandleLeftButtonUp(emailX, emailY);
            Assert.Single(ctx.Coordinator.ActiveAnnotations.CommittedItems);

            ctx.Coordinator.HandleLeftDoubleClick(emailX, emailY);
            Assert.True(ctx.Coordinator.IsSessionActive);
            Assert.Equal(0, completedCount);

            // 4. 选区 8 边缩放手柄优先于紧贴边缘的自动脱敏块
            ctx.Coordinator.CancelSession();
            Assert.True(ctx.Coordinator.StartCaptureSession());
            SelectRegion(ctx.Coordinator, 200, 180, 760, 460);
            MosaicRectAnnotation edgeAuto = new(
                new PixelRect(200, 180, 120, 30),
                12,
                IsAutoRedacted: true,
                AutoRedactionLabel: "密钥");
            Assert.Equal(1, ctx.Coordinator.ActiveAnnotations.AddCommittedBatch([edgeAuto]));
            OverlayWindow overlay = Assert.Single(ctx.Coordinator.OverlayWindows);

            // 光标落在选区左上角手柄 (201, 181)：保持缩放光标，绝不误删边缘脱敏块
            ctx.Coordinator.HandlePointerMove(201, 181);
            Assert.Equal(-1, ctx.Coordinator.HoveredAutoRedactedIndex);
            Assert.Equal(Cursors.SizeNWSE, overlay.Cursor);
            ctx.Coordinator.HandleLeftButtonDown(201, 181);
            ctx.Coordinator.HandleLeftButtonUp(201, 181);
            Assert.Single(ctx.Coordinator.ActiveAnnotations.CommittedItems);

            ctx.Coordinator.CancelSession();
            Assert.Equal(0, ctx.Capture.LiveFrames);
        });
    }

    [Fact]
    public void DrawingToolsNeverDeleteAutoRedactedBlocks_AndSelectToolPrioritizesUpperVectorAnnotations()
    {
        RunOnStaThread(dispatcher =>
        {
            using TestContext ctx = CreateContext(dispatcher);
            Assert.True(ctx.Coordinator.StartCaptureSession());
            SelectRegion(ctx.Coordinator, 200, 180, 760, 460);
            WaitTaskWithDispatcher(ctx.Coordinator.HandleSmartRedactSelectionAsync(), dispatcher);

            MosaicRectAnnotation[] mosaics = ctx.Coordinator.ActiveAnnotations.CommittedItems
                .OfType<MosaicRectAnnotation>()
                .ToArray();
            PixelRect keyRect = mosaics[0].Bounds;
            PixelRect emailRect = mosaics[1].Bounds;
            int keyX = keyRect.Left + (keyRect.Width / 2);
            int keyY = keyRect.Top + (keyRect.Height / 2);
            OverlayWindow overlay = Assert.Single(ctx.Coordinator.OverlayWindows);

            // 1. 图形绘制工具（Rectangle）下悬停/点击绝不误删自动脱敏块，而是在其上绘制实心矩形
            ctx.Coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            ctx.Coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            ctx.Coordinator.HandlePointerMove(keyX, keyY);
            Assert.Equal(-1, ctx.Coordinator.HoveredAutoRedactedIndex);
            Assert.Equal(Cursors.Cross, overlay.Cursor);

            ctx.Coordinator.HandleLeftButtonDown(keyRect.Left, keyRect.Top);
            ctx.Coordinator.HandlePointerMove(keyRect.Right, keyRect.Bottom);
            ctx.Coordinator.HandleLeftButtonUp(keyRect.Right, keyRect.Bottom);
            Assert.Equal(2, ctx.Coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>().Count());
            Assert.Single(ctx.Coordinator.ActiveAnnotations.CommittedItems.OfType<RectangleAnnotation>());

            // 2. 马赛克绘制工具（Mosaic）下点击绝不误删自动脱敏块
            ctx.Coordinator.HandleSelectAnnotationTool(AnnotationTool.Mosaic);
            ctx.Coordinator.HandlePointerMove(keyX, keyY);
            Assert.Equal(-1, ctx.Coordinator.HoveredAutoRedactedIndex);
            ctx.Coordinator.HandleLeftButtonDown(keyX, keyY);
            ctx.Coordinator.HandleLeftButtonUp(keyX, keyY);
            Assert.Equal(2, ctx.Coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>().Count(m => m.IsAutoRedacted));

            // 3. 选择工具（Select）：命中上层实心矩形时优先选中矢量标注，绝不误删底层自动脱敏块
            ctx.Coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
            ctx.Coordinator.HandlePointerMove(keyX, keyY);
            Assert.Equal(-1, ctx.Coordinator.HoveredAutoRedactedIndex);
            Assert.Equal(Cursors.SizeAll, overlay.Cursor);

            ctx.Coordinator.HandleLeftButtonDown(keyX, keyY);
            ctx.Coordinator.HandleLeftButtonUp(keyX, keyY);
            Assert.IsType<RectangleAnnotation>(ctx.Coordinator.ActiveAnnotations.ActiveAnnotation);
            Assert.Equal(2, ctx.Coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>().Count(m => m.IsAutoRedacted));

            // 4. 选择工具下点击无上层矢量标注覆盖的邮箱自动脱敏块 -> 切 Hand 光标并支持单击撤除
            int emailX = emailRect.Left + (emailRect.Width / 2);
            int emailY = emailRect.Top + (emailRect.Height / 2);
            ctx.Coordinator.HandlePointerMove(emailX, emailY);
            Assert.True(ctx.Coordinator.IsHoveringRemovableAutoRedaction);
            Assert.Equal(Cursors.Hand, overlay.Cursor);

            ctx.Coordinator.HandleLeftButtonDown(emailX, emailY);
            ctx.Coordinator.HandleLeftButtonUp(emailX, emailY);
            _ = Assert.Single(ctx.Coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>(), m => m.IsAutoRedacted);

            ctx.Coordinator.CancelSession();
            Assert.Equal(0, ctx.Capture.LiveFrames);
        });
    }

    internal static void ForceCanvasRender(OverlayCanvasElement canvas)
    {
        canvas.Measure(new Size(canvas.Width, canvas.Height));
        canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
        DrawingVisual visual = new();
        using DrawingContext dc = visual.RenderOpen();
        typeof(UIElement)
            .GetMethod("OnRender", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(canvas, [dc]);
    }

    private static TestContext CreateContext(Dispatcher dispatcher)
    {
        FakeMonitorService monitors = new(Primary150);
        TrackingCaptureService capture = new();
        EmptyWindowDetector detector = new();
        FakeOcrService ocr = new(CreateSensitiveOcrResult());
        OverlayCoordinator coordinator = new(
            monitors,
            capture,
            detector,
            new OverlayLifecycleOptions(),
            dispatcher,
            ocrService: ocr);
        return new TestContext(coordinator, capture);
    }

    private static OcrRecognitionResult CreateSensitiveOcrResult()
    {
        string syntheticApiKeyLine = "API_KEY=" + "sk-proj-" + "1234567890abcdefghijklmnop";
        OcrLine line1 = new(
            syntheticApiKeyLine,
            [new OcrWord(syntheticApiKeyLine, new PixelRect(40, 40, 320, 24))],
            new PixelRect(40, 40, 320, 24));
        OcrLine line2 = new(
            "user@example.com",
            [new OcrWord("user@example.com", new PixelRect(40, 120, 180, 24))],
            new PixelRect(40, 120, 180, 24));
        return OcrRecognitionResult.Success("en-US", [line1, line2]);
    }

    private static void SelectRegion(OverlayCoordinator coordinator, int x1, int y1, int x2, int y2)
    {
        coordinator.HandleLeftButtonDown(x1, y1);
        coordinator.HandlePointerMove(x2, y2);
        coordinator.HandleLeftButtonUp(x2, y2);
    }

    private static void WaitTaskWithDispatcher(Task task, Dispatcher dispatcher)
    {
        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
            return;
        }

        DispatcherFrame frame = new();
        _ = task.ContinueWith(
            _ => dispatcher.BeginInvoke(() => frame.Continue = false),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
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

    private sealed class TestContext(OverlayCoordinator coordinator, TrackingCaptureService capture) : IDisposable
    {
        public OverlayCoordinator Coordinator { get; } = coordinator;

        public TrackingCaptureService Capture { get; } = capture;

        public void Dispose() => Coordinator.Dispose();
    }

    private sealed class FakeOcrService(OcrRecognitionResult result) : IOcrService
    {
        public OcrAvailability GetAvailability() => new(true, "en-US");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(result);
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

    private sealed class TrackingCaptureService : IScreenCaptureService
    {
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            Interlocked.Increment(ref _liveFrames);
            return new TrackingFrame(physicalRegion, () => Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class TrackingFrame(PixelRect bounds, Action onDispose) : ICapturedFrame
        {
            private readonly byte[] _pixels = new byte[bounds.Width * bounds.Height * 4];
            private int _disposed;

            public PixelRect Bounds { get; } = bounds;

            public int Width => Bounds.Width;

            public int Height => Bounds.Height;

            public int Stride => Bounds.Width * 4;

            public ReadOnlySpan<byte> GetPixelBytes() => _pixels;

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
