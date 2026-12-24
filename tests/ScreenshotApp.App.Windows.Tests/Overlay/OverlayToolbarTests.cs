using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class OverlayToolbarTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PrimaryActionToolbar_Uses16x16VectorIconsWithTooltipsAndDynamicEnqueueBadge()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            int queueCount = 0;
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.StagingQueueCountProvider = () => queueCount;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(200, 180);
            coordinator.HandlePointerMove(640, 480);
            coordinator.HandleLeftButtonUp(640, 480);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.True(overlay.IsActionToolbarVisible);
            Assert.False(overlay.ActionToolbarPlacement.IsEmpty);

            // 全部 24 个主工具条按钮（独立选择工具 + 10 大类标注入口 + 撤销/重做 + 智能脱敏/提取文字/长截图/区域录屏/贴图/美化/保存/快存/入队/取消/确认）必须使用 16x16 矢量 Path 图标并配置非空中文 Tooltip
            IReadOnlyList<Button> primaryButtons = overlay.PrimaryToolbarButtons;
            Assert.Equal(24, primaryButtons.Count);
            Assert.Equal(10, overlay.AnnotationGroupButtons.Count);
            Assert.Equal("放大镜 (0)", overlay.LoupeToolButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconLoupeGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.LoupeToolButtonControl.Content)).Data);
            Assert.Equal("美化出片 (B)", overlay.BeautifyButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconBeautifyGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.BeautifyButtonControl.Content)).Data);
            Assert.Same(overlay.SelectToolButtonControl, primaryButtons[0]);
            Assert.Equal("选择/编辑标注 (V)", overlay.SelectToolButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconSelectCursorGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.SelectToolButtonControl.Content)).Data);

            // 智能脱敏 / 提取文字 / 滚动长截图入口按钮必须使用 16x16 矢量图标并配置深色中文 Tooltip
            Assert.Equal("智能识别并打码敏感信息 (M)", overlay.SmartRedactButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconSmartRedactGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.SmartRedactButtonControl.Content)).Data);
            Assert.Equal("离线提取文字到剪贴板 (O)", overlay.ExtractTextButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconExtractTextGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.ExtractTextButtonControl.Content)).Data);
            Assert.Equal("滚动长截图 (L)", overlay.ScrollingCaptureButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconScrollingCaptureGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.ScrollingCaptureButtonControl.Content)).Data);
            Assert.Equal("区域录屏 MP4/GIF (R)", overlay.RecordingButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconRecordingGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.RecordingButtonControl.Content)).Data);
            Assert.Equal("快速保存到固定目录 (Ctrl+Shift+S)", overlay.QuickSaveButtonControl.ToolTip as string);
            Assert.Same(
                overlay.FindResource("IconQuickSaveFolderGeometry"),
                Assert.IsType<Path>(FindIconPath(overlay.QuickSaveButtonControl.Content)).Data);

            foreach (Button button in primaryButtons)
            {
                Assert.False(button.Content is string, $"Button '{button.Name}' should use vector icon instead of raw text.");

                string? tooltip = button.ToolTip as string;
                Assert.False(string.IsNullOrWhiteSpace(tooltip), $"Button '{button.Name}' must define a descriptive ToolTip.");

                Path? iconPath = FindIconPath(button.Content);
                Assert.NotNull(iconPath);
                Assert.NotNull(iconPath.Data);
                Assert.Equal(16.0, iconPath.Width);
                Assert.Equal(16.0, iconPath.Height);
            }

            // 队列为空时入队角标隐藏
            Assert.False(overlay.IsEnqueueCountBadgeVisible);
            Assert.Equal(string.Empty, overlay.EnqueueCountBadgeText);

            // 队列有图时角标显示精确数量且不破坏矢量图标
            queueCount = 3;
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            Assert.True(overlay.IsEnqueueCountBadgeVisible);
            Assert.Equal("3", overlay.EnqueueCountBadgeText);

            Button enqueueButton = primaryButtons.Single(static b => b.Name == "EnqueueButton");
            Assert.NotNull(FindIconPath(enqueueButton.Content));
            Assert.Contains("3", enqueueButton.ToolTip as string, StringComparison.Ordinal);

            // 复制按钮必须使用双重叠线框矩形图标，且复制与连拍按钮均去色保持透明暗底（无彩色硬填充）
            Button copyButton = primaryButtons.Single(static b => b.Name == "CopyButton");
            Path copyIconPath = Assert.IsType<Path>(FindIconPath(copyButton.Content));
            Geometry expectedOverlapRects = Assert.IsAssignableFrom<Geometry>(overlay.FindResource("IconCopyOverlapRectsGeometry"));
            Geometry legacyClipboardBoard = Assert.IsAssignableFrom<Geometry>(overlay.FindResource("IconCopyClipboardBoardGeometry"));
            Geometry enqueueGeometry = Assert.IsAssignableFrom<Geometry>(overlay.FindResource("IconEnqueueGeometry"));
            Assert.Same(expectedOverlapRects, copyIconPath.Data);
            Assert.NotSame(legacyClipboardBoard, copyIconPath.Data);
            Assert.NotSame(enqueueGeometry, copyIconPath.Data);
            Assert.Equal(1.6, copyIconPath.StrokeThickness);

            Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(copyButton.Background).Color);
            Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(enqueueButton.Background).Color);
            Assert.Equal(
                Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF),
                Assert.IsType<SolidColorBrush>(overlay.EnqueueCountBadgeControl.Background).Color);
            Assert.Equal(
                Color.FromArgb(0xF2, 0x11, 0x11, 0x14),
                Assert.IsType<SolidColorBrush>(overlay.ActionToolbarControl.Background).Color);
            Assert.Equal(
                Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF),
                Assert.IsType<SolidColorBrush>(overlay.ActionToolbarControl.BorderBrush).Color);
            Assert.Equal(
                Color.FromArgb(0xF2, 0x11, 0x11, 0x14),
                Assert.IsType<SolidColorBrush>(overlay.TransientFeedbackBadgeControl.Background).Color);

            // 紧凑图标工具条宽度（24 按钮含角标）保持紧凑不超宽（不超过 780 DIP）
            Assert.True(
                overlay.ActionToolbarPlacement.Width < 780.0,
                $"Expected compact icon toolbar width < 780, got {overlay.ActionToolbarPlacement.Width:0.0}");

            coordinator.CancelSession();
        });
    }

    [Fact]
    public void AnnotationStyleBar_UsesDotPresetIconsAndUpdatesTooltipsAcrossTools()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(180, 160);
            coordinator.HandlePointerMove(620, 440);
            coordinator.HandleLeftButtonUp(620, 440);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 矩形框 -> 三档尺寸按钮使用递增直径圆点并带线宽提示
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            Assert.True(overlay.IsAnnotationStyleBarVisible);
            IReadOnlyList<Button> sizeButtons = overlay.SizePresetButtons;
            Assert.Equal(3, sizeButtons.Count);

            double[] diameters = sizeButtons.Select(static b => Assert.IsType<Ellipse>(b.Content).Width).ToArray();
            Assert.True(diameters[0] < diameters[1] && diameters[1] < diameters[2]);
            Assert.Equal("细线宽", sizeButtons[0].ToolTip);
            Assert.Equal("中线宽", sizeButtons[1].ToolTip);
            Assert.Equal("粗线宽", sizeButtons[2].ToolTip);

            // 切换到马赛克 -> 更新马赛克粒度提示并隐藏色板，圆点图标保持不变
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Mosaic);
            Assert.Equal("细马赛克", sizeButtons[0].ToolTip);
            Assert.Equal("中马赛克", sizeButtons[1].ToolTip);
            Assert.Equal("粗马赛克", sizeButtons[2].ToolTip);
            Assert.False(overlay.IsColorPaletteVisible);
            Assert.All(sizeButtons, static b => Assert.IsType<Ellipse>(b.Content));

            // 切换到文字 -> 更新字号提示并显示色板
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            Assert.Equal("小号字号", sizeButtons[0].ToolTip);
            Assert.Equal("中号字号", sizeButtons[1].ToolTip);
            Assert.Equal("大号字号", sizeButtons[2].ToolTip);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.All(sizeButtons, static b => Assert.IsType<Ellipse>(b.Content));

            // 切换到直线 -> 显示线宽提示、色板及 Shift 锁角提示
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Line);
            Assert.Equal("细线宽", sizeButtons[0].ToolTip);
            Assert.Equal("中线宽", sizeButtons[1].ToolTip);
            Assert.Equal("粗线宽", sizeButtons[2].ToolTip);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.Contains("Shift", overlay.AnnotationHintTextContent, StringComparison.Ordinal);

            // 切换到画笔 -> 显示画笔粗细提示与色板
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Pen);
            Assert.Equal("细画笔", sizeButtons[0].ToolTip);
            Assert.Equal("中画笔", sizeButtons[1].ToolTip);
            Assert.Equal("粗画笔", sizeButtons[2].ToolTip);
            Assert.True(overlay.IsColorPaletteVisible);

            // 切换到记号笔 -> 显示记号笔粗细提示与色板
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Highlighter);
            Assert.Equal("细记号笔", sizeButtons[0].ToolTip);
            Assert.Equal("中记号笔", sizeButtons[1].ToolTip);
            Assert.Equal("粗记号笔", sizeButtons[2].ToolTip);
            Assert.True(overlay.IsColorPaletteVisible);

            // 切换到橡皮擦 -> 显示橡皮大小提示并隐藏色板
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Eraser);
            Assert.Equal("小橡皮", sizeButtons[0].ToolTip);
            Assert.Equal("中橡皮", sizeButtons[1].ToolTip);
            Assert.Equal("大橡皮", sizeButtons[2].ToolTip);
            Assert.False(overlay.IsColorPaletteVisible);
            Assert.All(sizeButtons, static b => Assert.IsType<Ellipse>(b.Content));

            coordinator.CancelSession();
        });
    }

    [Fact]
    public void GroupedToolbarAndSecondaryModeBar_SyncDynamicIconsSubModesAndCompactWidth()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(180, 160);
            coordinator.HandlePointerMove(620, 440);
            coordinator.HandleLeftButtonUp(620, 440);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 1. 图形大类：二级栏展示 5 个 16x16 矢量按钮（矩形/圆角矩形/椭圆 + 空心/实心），主图标与 Tooltip 随子类型/填充实时更新
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            Assert.True(overlay.IsShapeSubModeHostVisible);
            Assert.False(overlay.IsLineSubModeHostVisible);
            Assert.False(overlay.IsRegionDrawModeHostVisible);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.All(overlay.ShapeSubModeButtons, AssertHas16x16VectorIconAndTooltip);

            // 最宽状态（图形描边含 5 子按钮 + 3 线宽 + 6 色板）依然保持紧凑不超宽
            Assert.True(
                overlay.ActionToolbarPlacement.Width < 780.0,
                $"Expected expanded Shape toolbar width < 780, got {overlay.ActionToolbarPlacement.Width:0.0}");

            Button shapeGroupButton = overlay.AnnotationGroupButtons[0];
            coordinator.HandleSetShapeKind(AnnotationShapeKind.RoundedRectangle);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            Assert.Equal(AnnotationTool.RoundedRectangle, coordinator.ActiveAnnotations.ActiveTool);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);
            Assert.Same(
                overlay.FindResource("IconRoundedRectFillGeometry"),
                Assert.IsType<Path>(FindIconPath(shapeGroupButton.Content)).Data);
            Assert.Contains("圆角矩形", shapeGroupButton.ToolTip as string, StringComparison.Ordinal);
            Assert.Contains("实心", shapeGroupButton.ToolTip as string, StringComparison.Ordinal);

            coordinator.HandleSetShapeKind(AnnotationShapeKind.Ellipse);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.Same(
                overlay.FindResource("IconEllipseGeometry"),
                Assert.IsType<Path>(FindIconPath(shapeGroupButton.Content)).Data);

            // 2. 线条大类：二级栏展示箭头/直线，主图标随子类型更新
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
            Assert.True(overlay.IsLineSubModeHostVisible);
            Assert.False(overlay.IsShapeSubModeHostVisible);
            Assert.False(overlay.IsRegionDrawModeHostVisible);
            Assert.All(overlay.LineSubModeButtons, AssertHas16x16VectorIconAndTooltip);

            Button lineGroupButton = overlay.AnnotationGroupButtons[1];
            Assert.Same(
                overlay.FindResource("IconArrowGeometry"),
                Assert.IsType<Path>(FindIconPath(lineGroupButton.Content)).Data);

            coordinator.HandleSetLineKind(AnnotationLineKind.Line);
            Assert.Equal(AnnotationTool.Line, coordinator.ActiveAnnotations.ActiveTool);
            Assert.Same(
                overlay.FindResource("IconLineGeometry"),
                Assert.IsType<Path>(FindIconPath(lineGroupButton.Content)).Data);
            Assert.Contains("直线", lineGroupButton.ToolTip as string, StringComparison.Ordinal);

            // 3. 马赛克 / 记号笔 / 橡皮擦双模式：各自独立切换涂抹/拉框，且马赛克在拉框态保留颗粒大小预设
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
            Assert.True(overlay.IsRegionDrawModeHostVisible);
            Assert.All(overlay.RegionDrawModeButtons, AssertHas16x16VectorIconAndTooltip);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.False(overlay.IsColorPaletteVisible);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
            Assert.True(overlay.IsRegionDrawModeHostVisible);
            Assert.True(overlay.IsSizePresetHostVisible);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
            Assert.True(overlay.IsRegionDrawModeHostVisible);
            Assert.True(overlay.IsSizePresetHostVisible);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.False(overlay.IsColorPaletteVisible);

            // 4. 画笔与文字不展示子模式区
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Pen);
            Assert.False(overlay.IsShapeSubModeHostVisible);
            Assert.False(overlay.IsLineSubModeHostVisible);
            Assert.False(overlay.IsRegionDrawModeHostVisible);
            Assert.True(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsColorPaletteVisible);

            coordinator.CancelSession();
        });
    }

    private static void AssertHas16x16VectorIconAndTooltip(Button button)
    {
        string? tooltip = button.ToolTip as string;
        Assert.False(string.IsNullOrWhiteSpace(tooltip), $"Sub-mode button '{button.Name}' must define a ToolTip.");
        Path? iconPath = FindIconPath(button.Content);
        Assert.NotNull(iconPath);
        Assert.NotNull(iconPath.Data);
        Assert.Equal(16.0, iconPath.Width);
        Assert.Equal(16.0, iconPath.Height);
    }

    private static Path? FindIconPath(object? content)
    {
        if (content is Path path)
        {
            return path;
        }

        if (content is Panel panel)
        {
            foreach (UIElement child in panel.Children)
            {
                Path? found = FindIconPath(child);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        if (content is Decorator decorator)
        {
            return FindIconPath(decorator.Child);
        }

        return null;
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
