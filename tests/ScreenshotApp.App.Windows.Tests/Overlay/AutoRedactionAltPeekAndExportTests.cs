using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class AutoRedactionAltPeekAndExportTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void AltPeek_TogglesOnPressReleaseDeactivatedAndSessionEnd_AndLeavesManualMosaicSolid()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SplitColorCaptureService capture = new(splitX: 300);
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 760, 460);
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            PresentationSource? source = PresentationSource.FromVisual(overlay);
            Assert.NotNull(source);

            // 1. 无自动脱敏块时按 Alt 不开启透视，但仍拦截单纯 Alt 防 WPF 菜单抢焦点
            KeyEventArgs altWithoutBlocks = new(Keyboard.PrimaryDevice, source, 0, Key.LeftAlt)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            overlay.RaiseEvent(altWithoutBlocks);
            Assert.True(altWithoutBlocks.Handled);
            Assert.False(coordinator.IsAutoRedactionPeekActive);

            // 添加 2 块自动脱敏马赛克 + 1 块手动马赛克
            MosaicRectAnnotation autoA = new(new PixelRect(240, 220, 120, 24), 12, IsAutoRedacted: true, AutoRedactionLabel: "密钥");
            MosaicRectAnnotation autoB = new(new PixelRect(240, 280, 120, 24), 12, IsAutoRedacted: true, AutoRedactionLabel: "邮箱");
            MosaicRectAnnotation manual = new(new PixelRect(440, 220, 100, 24), 12, IsAutoRedacted: false);
            Assert.Equal(3, coordinator.ActiveAnnotations.AddCommittedBatch([autoA, autoB, manual]));

            // 2. 按住 LeftAlt -> 开启透视，预览渲染跳过 2 块自动脱敏块填充、保留 1 块手动马赛克正常打码
            KeyEventArgs leftAltDown = new(Keyboard.PrimaryDevice, source, 0, Key.LeftAlt)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            overlay.RaiseEvent(leftAltDown);
            Assert.True(leftAltDown.Handled);
            Assert.True(coordinator.IsAutoRedactionPeekActive);
            Assert.True(overlay.CanvasElement.IsAutoRedactionPeekActive);

            AutoRedactionClickAndToolArbitrationTests.ForceCanvasRender(overlay.CanvasElement);
            Assert.Equal(2, overlay.CanvasElement.LastRenderedPeekBlockCount);
            Assert.Equal(1, overlay.CanvasElement.LastRenderedSolidMosaicBlockCount);

            // 3. 松开 LeftAlt -> 立即关闭透视，3 块马赛克全部恢复正常打码
            overlay.IsAltPressedOverrideForTesting = () => false;
            KeyEventArgs leftAltUp = new(Keyboard.PrimaryDevice, source, 0, Key.LeftAlt)
            {
                RoutedEvent = UIElement.PreviewKeyUpEvent
            };
            overlay.RaiseEvent(leftAltUp);
            Assert.True(leftAltUp.Handled);
            Assert.False(coordinator.IsAutoRedactionPeekActive);

            AutoRedactionClickAndToolArbitrationTests.ForceCanvasRender(overlay.CanvasElement);
            Assert.Equal(0, overlay.CanvasElement.LastRenderedPeekBlockCount);
            Assert.Equal(3, overlay.CanvasElement.LastRenderedSolidMosaicBlockCount);

            // 4. RightAlt 开启后覆盖窗失焦（Deactivated）-> 立即自动复位关闭透视，绝不卡死
            overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.RightAlt)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            });
            Assert.True(coordinator.IsAutoRedactionPeekActive);

            coordinator.HandleOverlayWindowDeactivated();
            Assert.False(coordinator.IsAutoRedactionPeekActive);
            Assert.False(overlay.CanvasElement.IsAutoRedactionPeekActive);

            // 5. 文字编辑态下严禁开启透视
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleLeftButtonDown(500, 320);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            coordinator.SetAutoRedactionPeekActive(true);
            Assert.False(coordinator.IsAutoRedactionPeekActive);
            coordinator.HandleCancelTextEdit();
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text); // 退回 None

            // 6. 开启透视后取消会话 -> 自动复位透视且 LiveFrames == 0
            coordinator.SetAutoRedactionPeekActive(true);
            Assert.True(coordinator.IsAutoRedactionPeekActive);
            coordinator.CancelSession();
            Assert.False(coordinator.IsAutoRedactionPeekActive);
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void ExportDuringAltPeek_BakesAllUnremovedAutoRedactedMosaicsWithZeroLeakAndZeroOverlayResidue()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            // 在选区 x=200..400 内，以 splitX=264 将底图分成左红(220,20,20)与右蓝(20,20,220)
            SplitColorCaptureService capture = new(splitX: 264);
            EmptyWindowDetector detector = new();

            SelectionCompletedInfo? completed = null;
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 200, 399, 319);

            // 严格对齐 16px 马赛克网格 [256..272) 且中线恰好跨 splitX=264，使该格均值混合红+蓝为约 R=120,G=20,B=120
            MosaicRectAnnotation autoBlock = new(
                new PixelRect(256, 240, 16, 16),
                BlockSize: 16,
                IsAutoRedacted: true,
                AutoRedactionLabel: "密钥");
            Assert.Equal(1, coordinator.ActiveAnnotations.AddCommittedBatch([autoBlock]));

            // 同时激活鼠标悬停微标签与 Alt 透视预览
            coordinator.HandlePointerMove(262, 248);
            coordinator.SetAutoRedactionPeekActive(true);
            Assert.True(coordinator.IsHoveringRemovableAutoRedaction);
            Assert.True(coordinator.IsAutoRedactionPeekActive);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            AutoRedactionClickAndToolArbitrationTests.ForceCanvasRender(overlay.CanvasElement);
            Assert.Equal(1, overlay.CanvasElement.LastRenderedPeekBlockCount);
            Assert.Equal("密钥 · 单击取消 · Alt 透视", overlay.CanvasElement.LastAutoRedactionHoverPillText);

            // 在透视与悬停同时激活期间直接导出复制 -> 导出图必须 100% 烘焙马赛克，绝无原文泄露或虚线框/微胶囊残留
            coordinator.HandleCopySelection();

            Assert.False(coordinator.IsSessionActive);
            Assert.False(coordinator.IsAutoRedactionPeekActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.NotNull(completed);

            CapturedImage exported = completed.Image;
            ReadOnlySpan<byte> outPixels = exported.GetPixelBytes();

            // 1. 自动脱敏块内部像素 (local x=60, y=48 => global 260, 248) 必须是红蓝均值马赛克，绝非原始纯红 (R=220,B=20)
            int insideIdx = ((48 * exported.Width) + 60) * 4;
            Assert.InRange(outPixels[insideIdx], 100, 140);     // B
            Assert.InRange(outPixels[insideIdx + 2], 100, 140); // R

            // 2. 自动脱敏块正上方紧邻区域（悬停微胶囊原本绘制的位置，local x=60, y=28）必须 1:1 为原底图纯红，零交互残留
            int abovePillAreaIdx = ((28 * exported.Width) + 60) * 4;
            Assert.Equal(20, outPixels[abovePillAreaIdx]);      // B
            Assert.Equal(20, outPixels[abovePillAreaIdx + 1]);  // G
            Assert.Equal(220, outPixels[abovePillAreaIdx + 2]); // R

            // 3. 右侧块外区域 (local x=140, y=48 => global 340, 248) 必须 1:1 为原底图纯蓝，零虚线框残留
            int outsideRightIdx = ((48 * exported.Width) + 140) * 4;
            Assert.Equal(220, outPixels[outsideRightIdx]);     // B
            Assert.Equal(20, outPixels[outsideRightIdx + 1]);  // G
            Assert.Equal(20, outPixels[outsideRightIdx + 2]);  // R
        });
    }

    [Fact]
    public void SelectionMovedOrShrunk_ClipsHoverOutlineAndPeekPlaceholderToSelectionAndSkipsOutOfSelectionBlocks()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SplitColorCaptureService capture = new(splitX: 300);
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            // 初始选区 [200..500) x [200..400)，放入自动脱敏块 [240..360) x [240..270)
            SelectRegion(coordinator, 200, 200, 499, 399);
            MosaicRectAnnotation autoBlock = new(
                new PixelRect(240, 240, 120, 30),
                BlockSize: 12,
                IsAutoRedacted: true,
                AutoRedactionLabel: "密钥");
            Assert.Equal(1, coordinator.ActiveAnnotations.AddCommittedBatch([autoBlock]));
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 1. 将选区向右平移 +100px -> 新选区 [300..600) x [200..400)，脱敏块仅 [300..360) 落在选区内，[240..300) 位于暗幕区
            for (int i = 0; i < 10; i++)
            {
                coordinator.HandleNudge(10, 0);
            }

            // 悬停选区内可见右半部分 (330, 255) 并开启 Alt 透视
            coordinator.HandlePointerMove(330, 255);
            coordinator.SetAutoRedactionPeekActive(true);
            Assert.Equal(0, coordinator.HoveredAutoRedactedIndex);

            AutoRedactionClickAndToolArbitrationTests.ForceCanvasRender(overlay.CanvasElement);

            // 150% DPI (scale = 1.5)：选区左边界 300px -> 逻辑 200.0；右边界 360px -> 逻辑 240.0；严禁越过 200.0 画进暗幕区
            double expectedClippedLeft = 300.0 / Primary150.ScaleX;
            double expectedClippedRight = 360.0 / Primary150.ScaleX;

            Assert.Equal(1, overlay.CanvasElement.LastRenderedPeekBlockCount);
            Rect peekBounds = overlay.CanvasElement.LastRenderedPeekBlockLogicalBounds;
            Assert.False(peekBounds.IsEmpty);
            Assert.Equal(expectedClippedLeft, peekBounds.Left, precision: 2);
            Assert.Equal(expectedClippedRight, peekBounds.Right, precision: 2);

            Rect hoverBounds = overlay.CanvasElement.LastAutoRedactionHoverOutlineLogicalBounds;
            Assert.False(hoverBounds.IsEmpty);
            Assert.Equal(expectedClippedLeft, hoverBounds.Left, precision: 2);
            Assert.Equal(expectedClippedRight, hoverBounds.Right, precision: 2);
            Assert.Equal("密钥 · 单击取消 · Alt 透视", overlay.CanvasElement.LastAutoRedactionHoverPillText);

            // 2. 继续向右平移 +100px -> 新选区 [400..700) x [200..400)，自动脱敏块 [240..360) 完全移出选区
            for (int i = 0; i < 10; i++)
            {
                coordinator.HandleNudge(10, 0);
            }

            coordinator.HandlePointerMove(330, 255);
            Assert.Equal(-1, coordinator.HoveredAutoRedactedIndex);

            // Alt 透视开启时，完全移出选区的块不得无效绘制或计入 LastRenderedPeekBlockCount
            AutoRedactionClickAndToolArbitrationTests.ForceCanvasRender(overlay.CanvasElement);
            Assert.Equal(0, overlay.CanvasElement.LastRenderedPeekBlockCount);
            Assert.True(overlay.CanvasElement.LastRenderedPeekBlockLogicalBounds.IsEmpty);
            Assert.True(overlay.CanvasElement.LastAutoRedactionHoverOutlineLogicalBounds.IsEmpty);

            // 关闭 Alt 透视回到普通打码渲染时，完全移出选区的块同样不得计入 LastRenderedSolidMosaicBlockCount
            coordinator.SetAutoRedactionPeekActive(false);
            AutoRedactionClickAndToolArbitrationTests.ForceCanvasRender(overlay.CanvasElement);
            Assert.Equal(0, overlay.CanvasElement.LastRenderedSolidMosaicBlockCount);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    private static void SelectRegion(OverlayCoordinator coordinator, int x1, int y1, int x2, int y2)
    {
        coordinator.HandleLeftButtonDown(x1, y1);
        coordinator.HandlePointerMove(x2, y2);
        coordinator.HandleLeftButtonUp(x2, y2);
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

    private sealed class SplitColorCaptureService(int splitX) : IScreenCaptureService
    {
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            Interlocked.Increment(ref _liveFrames);
            return new SplitColorFrame(physicalRegion, splitX, () => Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class SplitColorFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;
            private readonly Action _onDispose;
            private int _disposed;

            public SplitColorFrame(PixelRect bounds, int splitX, Action onDispose)
            {
                Bounds = bounds;
                _onDispose = onDispose;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
                for (int y = 0; y < bounds.Height; y++)
                {
                    int rowOffset = y * bounds.Width * 4;
                    for (int x = 0; x < bounds.Width; x++)
                    {
                        int gx = bounds.Left + x;
                        bool isLeft = gx < splitX;
                        int idx = rowOffset + (x * 4);
                        _pixels[idx] = isLeft ? (byte)20 : (byte)220;     // B
                        _pixels[idx + 1] = 20;                            // G
                        _pixels[idx + 2] = isLeft ? (byte)220 : (byte)20; // R
                        _pixels[idx + 3] = 255;                           // A
                    }
                }
            }

            public PixelRect Bounds { get; }

            public int Width => Bounds.Width;

            public int Height => Bounds.Height;

            public int Stride => Bounds.Width * 4;

            public ReadOnlySpan<byte> GetPixelBytes() => _pixels;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _onDispose();
                }
            }
        }
    }
}
