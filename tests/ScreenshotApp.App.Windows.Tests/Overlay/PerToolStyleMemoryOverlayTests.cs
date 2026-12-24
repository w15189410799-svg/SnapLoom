using System.IO;
using System.Windows;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class PerToolStyleMemoryOverlayTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 960, 600),
        new PixelRect(0, 0, 960, 560),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void OverlayCoordinator_SyncsUiSwatchesAndSizeHighlights_AcrossToolsSubModesAndTextFocus()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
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
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Style activeStyle = (Style)overlay.FindResource("ToolbarToolActiveButtonStyle");

            // 建立选区 (90, 90, 420x300)
            coordinator.HandleLeftButtonDown(90, 90);
            coordinator.HandlePointerMove(509, 389);
            coordinator.HandleLeftButtonUp(509, 389);

            // 1. 开箱切记号笔 -> UI 自动高亮琥珀黄(索引1) + 粗号(索引2)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
            AssertSelectedSwatch(overlay, expectedIndex: 1);
            AssertSelectedSize(overlay, activeStyle, expectedIndex: 2);

            // 2. 切图形设为蓝色(索引3) + 小号(索引0)，切 Fill 隐藏粗细后再切回 Stroke 自动恢复小号高亮
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            AssertSelectedSwatch(overlay, expectedIndex: 0); // 默认红
            AssertSelectedSize(overlay, activeStyle, expectedIndex: 1); // 默认中
            coordinator.HandleSetAnnotationColor(AnnotationColor.Blue);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);
            AssertSelectedSwatch(overlay, expectedIndex: 3);
            AssertSelectedSize(overlay, activeStyle, expectedIndex: 0);

            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            Assert.False(overlay.IsSizePresetHostVisible);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
            Assert.True(overlay.IsSizePresetHostVisible);
            AssertSelectedSize(overlay, activeStyle, expectedIndex: 0);

            // 3. 切记号笔设为小号并切 Rectangle 隐藏粗细，切回 Brush 后恢复小号且保持琥珀黄
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
            AssertSelectedSwatch(overlay, expectedIndex: 1);
            AssertSelectedSize(overlay, activeStyle, expectedIndex: 2);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            Assert.False(overlay.IsSizePresetHostVisible);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Brush);
            Assert.True(overlay.IsSizePresetHostVisible);
            AssertSelectedSize(overlay, activeStyle, expectedIndex: 0);
            AssertSelectedSwatch(overlay, expectedIndex: 1);

            // 4. 切橡皮擦设为大号并切 Rectangle -> Brush 恢复大号，颜色栏保持隐藏
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
            Assert.False(overlay.IsColorPaletteVisible);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            Assert.False(overlay.IsSizePresetHostVisible);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Brush);
            Assert.True(overlay.IsSizePresetHostVisible);
            AssertSelectedSize(overlay, activeStyle, expectedIndex: 2);

            // 5. 切文字起草并改色/改字号 -> 隐藏 3 圆点、显示自由字号/字体栏，且内联文字框保持焦点不丢
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
            AssertSelectedSwatch(overlay, expectedIndex: 0);
            Assert.False(overlay.IsSizePresetHostVisible);
            Assert.True(overlay.IsTextStyleHostVisible);
            Assert.Equal("20", overlay.TextFontSizeDisplayText);
            coordinator.HandleLeftButtonDown(180, 180);
            Assert.True(overlay.IsInlineTextEditorVisible);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            AssertSelectedSwatch(overlay, expectedIndex: 2);
            Assert.Equal("32", overlay.TextFontSizeDisplayText);
            Assert.True(overlay.IsInlineTextEditorFocused);
            Assert.Equal(AnnotationColor.Green, coordinator.ActiveAnnotations.ActiveTextDraft!.Color);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void OverlayCoordinator_EmitsPreferencesOnlyOnRealChanges_AndRestoresAcrossRestart()
    {
        RunOnStaThread(dispatcher =>
        {
            string tempDir = CreateTempDirectory();
            try
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                string configPath = Path.Combine(tempDir, "config.json");
                JsonAppConfigStore store = new(configPath);
                FakeMonitorService monitors = new(Primary150);
                SimpleCaptureService capture = new();
                EmptyWindowDetector detector = new();

                List<AnnotationPreferences> emitted = [];
                using (OverlayCoordinator first = new(monitors, capture, detector, new OverlayLifecycleOptions(), dispatcher))
                {
                    first.PreferencesChanged += emitted.Add;

                    Assert.True(first.StartCaptureSession());
                    first.HandleLeftButtonDown(90, 90);
                    first.HandlePointerMove(509, 389);
                    first.HandleLeftButtonUp(509, 389);

                    // 定制 7 大工具各自不同的颜色/粗细，并穿插重复点击与无色工具误调颜色验证严格去重
                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
                    first.HandleSetAnnotationColor(AnnotationColor.Red); // 重复默认值 -> 0
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Medium); // 重复默认值 -> 0
                    first.HandleSetAnnotationColor(AnnotationColor.Blue); // +1
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large); // +2
                    first.HandleSetAnnotationColor(AnnotationColor.Blue); // 重复 -> 0
                    first.HandleLeftButtonDown(120, 120);
                    first.HandlePointerMove(220, 190);
                    first.HandleLeftButtonUp(220, 190);

                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
                    first.HandleSetAnnotationColor(AnnotationColor.Green); // +3
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small); // +4

                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Pen);
                    first.HandleSetAnnotationColor(AnnotationColor.White); // +5

                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
                    first.HandleSetAnnotationColor(AnnotationColor.Amber); // 重复默认 Amber -> 0
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large); // 重复默认 Large -> 0
                    first.HandleSetAnnotationColor(AnnotationColor.Green); // +6
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small); // +7

                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
                    first.HandleSetAnnotationColor(AnnotationColor.White); // 无色工具忽略 -> 0
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large); // +8

                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
                    first.HandleSetAnnotationColor(AnnotationColor.Black); // +9
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small); // +10
                    first.HandleLeftButtonDown(260, 140);
                    first.HandleUpdateTextDraft("Note");
                    first.HandleCommitTextEdit();

                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
                    first.HandleSetAnnotationColor(AnnotationColor.Blue); // 无色工具忽略 -> 0
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small); // +11

                    Assert.Equal(11, emitted.Count);

                    // 选择工具修改历史图形与双击重编历史文字 -> 绝不触发 PreferencesChanged 且不污染工具记忆
                    first.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
                    first.HandleLeftButtonDown(170, 120);
                    first.HandleLeftButtonUp(170, 120);
                    Assert.True(first.ActiveAnnotations.IsHistoricalSelectionActive);
                    first.HandleSetAnnotationColor(AnnotationColor.White);
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);

                    Assert.True(first.ActiveAnnotations.TrySelectAnnotationByIndex(1));
                    Assert.True(first.ActiveAnnotations.BeginReeditActiveText());
                    first.HandleSetAnnotationColor(AnnotationColor.Amber);
                    first.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
                    first.HandleCommitTextEdit();

                    Assert.Equal(11, emitted.Count);

                    // 持久化落盘模拟退出应用
                    AppConfig toSave = AppConfig.CreateDefault() with { Annotation = first.CurrentAnnotationPreferences };
                    store.Save(toSave);
                    first.CancelSession();
                }

                // 模拟跨重启：从磁盘重新加载并注入全新的 OverlayCoordinator
                AppConfigLoadResult reloaded = store.Load();
                Assert.True(reloaded.LoadedFromDisk);
                Assert.False(reloaded.RecoveredFromCorruption);

                using OverlayCoordinator second = new(
                    monitors,
                    capture,
                    detector,
                    new OverlayLifecycleOptions(),
                    dispatcher,
                    initialAnnotationPreferences: reloaded.Config.Annotation);

                Assert.True(second.StartCaptureSession());
                OverlayWindow secondOverlay = Assert.Single(second.OverlayWindows);
                Style activeStyle = (Style)secondOverlay.FindResource("ToolbarToolActiveButtonStyle");

                second.HandleLeftButtonDown(90, 90);
                second.HandlePointerMove(509, 389);
                second.HandleLeftButtonUp(509, 389);

                second.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
                AssertSelectedSwatch(secondOverlay, expectedIndex: 3); // Blue
                AssertSelectedSize(secondOverlay, activeStyle, expectedIndex: 2); // Large

                second.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
                AssertSelectedSwatch(secondOverlay, expectedIndex: 2); // Green
                AssertSelectedSize(secondOverlay, activeStyle, expectedIndex: 0); // Small

                second.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Pen);
                AssertSelectedSwatch(secondOverlay, expectedIndex: 4); // White
                AssertSelectedSize(secondOverlay, activeStyle, expectedIndex: 1); // Medium

                second.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
                AssertSelectedSwatch(secondOverlay, expectedIndex: 2); // Green
                AssertSelectedSize(secondOverlay, activeStyle, expectedIndex: 0); // Small

                second.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
                AssertSelectedSize(secondOverlay, activeStyle, expectedIndex: 2); // Large

                second.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
                AssertSelectedSwatch(secondOverlay, expectedIndex: 5); // Black
                Assert.False(secondOverlay.IsSizePresetHostVisible);
                Assert.True(secondOverlay.IsTextStyleHostVisible);
                Assert.Equal("16", secondOverlay.TextFontSizeDisplayText);

                second.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
                AssertSelectedSize(secondOverlay, activeStyle, expectedIndex: 0); // Small

                second.CancelSession();
                Assert.Equal(0, capture.LiveFrames);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        });
    }

    private static void AssertSelectedSwatch(OverlayWindow overlay, int expectedIndex)
    {
        for (int i = 0; i < overlay.ColorSwatchButtons.Count; i++)
        {
            double expectedThickness = i == expectedIndex ? 2.0 : 1.0;
            Assert.Equal(expectedThickness, overlay.ColorSwatchButtons[i].BorderThickness.Left);
        }
    }

    private static void AssertSelectedSize(OverlayWindow overlay, Style activeStyle, int expectedIndex)
    {
        for (int i = 0; i < overlay.SizePresetButtons.Count; i++)
        {
            if (i == expectedIndex)
            {
                Assert.Same(activeStyle, overlay.SizePresetButtons[i].Style);
            }
            else
            {
                Assert.NotSame(activeStyle, overlay.SizePresetButtons[i].Style);
            }
        }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ScreenshotApp_PerToolOverlayTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup race.
        }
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
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            Interlocked.Increment(ref _liveFrames);
            return new SolidFrame(physicalRegion, () => Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class SolidFrame(PixelRect bounds, Action onDisposed) : ICapturedFrame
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
                    onDisposed();
                }
            }
        }
    }
}
