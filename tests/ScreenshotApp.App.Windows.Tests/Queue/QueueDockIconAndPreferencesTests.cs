using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;
using ShapePath = System.Windows.Shapes.Path;

namespace ScreenshotApp.App.Windows.Tests.Queue;

public sealed class QueueDockIconAndPreferencesTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void QueueDockWindow_UnifiesVectorIconsTooltipsAndDynamicOptionStates()
    {
        RunOnStaThread(dispatcher =>
        {
            string tempDir = CreateTempDirectory();
            try
            {
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController queue = new(store);
                FakeClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(Primary150);

                QueuePreferences initialPrefs = new()
                {
                    CollageLayout = CollageLayout.Horizontal,
                    ShowCollageStepBadges = false,
                    PathFormatMode = AiPathFormatMode.AtMention,
                    ClearQueueAfterDelivery = true
                };

                List<QueuePreferences> emittedPrefs = [];
                using QueueDockManager manager = new(
                    queue,
                    delivery,
                    monitors,
                    dispatcher,
                    () => { },
                    initialPreferences: initialPrefs);
                manager.PreferencesChanged += emittedPrefs.Add;

                // 初始状态必须按持久化偏好加载且不触发多余回写事件
                Assert.Equal(CollageLayout.Horizontal, manager.SelectedCollageLayout);
                Assert.False(manager.ShowCollageStepBadges);
                Assert.Equal(AiPathFormatMode.AtMention, manager.SelectedPathFormatMode);
                Assert.True(manager.ClearQueueAfterDelivery);
                Assert.Empty(emittedPrefs);

                Assert.True(manager.TryEnqueue(CreateSolidImage(new PixelRect(100, 100, 120, 80), 40, 140, 240), out _));
                Assert.NotNull(manager.DockWindow);

                QueueDockWindow dock = manager.DockWindow;

                // 所有 14 个队列胶囊操作与参数按钮必须包含共享矢量 Path 图标与非空中文 ToolTip，且统一深色 ToolTip 样式已加载
                Assert.Equal(14, dock.ActionAndOptionButtons.Count);
                Assert.Contains(dock.DeliverSaveAllButtonControl, dock.ActionAndOptionButtons);
                foreach (Button button in dock.ActionAndOptionButtons)
                {
                    Assert.False(button.Content is string, $"Dock button '{button.Name}' must not use raw text content.");
                    Assert.False(string.IsNullOrWhiteSpace(button.ToolTip as string), $"Dock button '{button.Name}' must define ToolTip.");

                    ShapePath? iconPath = FindIconPath(button.Content);
                    Assert.NotNull(iconPath);
                    Assert.NotNull(iconPath.Data);
                    Assert.Equal(16.0, iconPath.Width);
                    Assert.Equal(16.0, iconPath.Height);
                }

                // 缩略图删除角标必须升级为矢量叉号图标而非纯文本 "×"
                Button removeButton = Assert.Single(dock.ThumbnailRemoveButtons);
                Assert.False(removeButton.Content is string);
                ShapePath? removeIcon = FindIconPath(removeButton.Content);
                Assert.NotNull(removeIcon);
                Assert.NotNull(removeIcon.Data);
                Assert.Equal("移除此图", removeButton.ToolTip);

                // 验证初始偏好同步到按钮文案、图标与动态提示
                Assert.Equal("@path", dock.PathFormatLabel);
                Assert.Equal("交付清空: 开", dock.ClearAfterDeliveryLabel);
                Assert.Equal("美化: 关", dock.CollageBeautifyLabel);

                Button pathToggleBtn = dock.ActionAndOptionButtons.Single(static b => b.Name == "TogglePathFormatButton");
                Geometry? atIconData = FindIconPath(pathToggleBtn.Content)?.Data;

                // 切换偏好 -> 立即同步 UI 图标与文本并触发 PreferencesChanged
                manager.TogglePathFormatMode();
                Assert.Equal("换行", dock.PathFormatLabel);
                Geometry? listIconData = FindIconPath(pathToggleBtn.Content)?.Data;
                Assert.NotSame(atIconData, listIconData);

                manager.SetCollageLayout(CollageLayout.GridTwoColumn);
                manager.ToggleCollageStepBadges();
                manager.ToggleClearQueueAfterDelivery();
                Assert.Equal("交付清空: 关", dock.ClearAfterDeliveryLabel);

                Assert.Equal(4, emittedPrefs.Count);
                QueuePreferences latest = emittedPrefs[^1];
                Assert.Equal(CollageLayout.GridTwoColumn, latest.CollageLayout);
                Assert.True(latest.ShowCollageStepBadges);
                Assert.Equal(AiPathFormatMode.NewLineList, latest.PathFormatMode);
                Assert.False(latest.ClearQueueAfterDelivery);

                // 胶囊整体尺寸保持紧凑不超宽
                (double logicalWidth, double logicalHeight) = dock.MeasureDesiredLogicalSize();
                Assert.True(logicalWidth <= 420.0, $"Expected compact dock logical width <= 420, got {logicalWidth:0.0}");
                Assert.True(logicalHeight > 100.0);
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        });
    }

    [Fact]
    public void OverlayCoordinator_AppliesAndEmitsAnnotationPreferences_AndRespectsCliIdleOverride()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            AnnotationPreferences savedAnnotationPrefs = new()
            {
                ColorHex = AnnotationPreferences.FormatColorHex(AnnotationColor.Blue),
                SizePreset = AnnotationSizePreset.Large,
                PickerColorFormat = ColorFormatMode.Rgb
            };

            List<AnnotationPreferences> emitted = [];
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions { IdleDestroyTimeout = TimeSpan.FromMinutes(10) },
                dispatcher,
                initialAnnotationPreferences: savedAnnotationPrefs);
            coordinator.PreferencesChanged += emitted.Add;

            Assert.Equal(AnnotationColor.Blue, coordinator.ActiveAnnotations.Color);
            Assert.Equal(AnnotationSizePreset.Large, coordinator.ActiveAnnotations.SizePreset);
            Assert.Equal(ColorFormatMode.Rgb, coordinator.CurrentAnnotationPreferences.PickerColorFormat);
            Assert.Empty(emitted);

            // 启动截屏会话后，标注偏好与取色 RGB 格式应自动生效；修改颜色/粗细/取色格式应发出偏好变更通知
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(400, 320);
            coordinator.HandleLeftButtonUp(400, 320);

            coordinator.HandleToggleColorFormat(); // Rgb -> Hex
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Green); // 重复相同颜色不重复触发

            Assert.Equal(3, emitted.Count);
            Assert.Equal(ColorFormatMode.Hex, emitted[^1].PickerColorFormat);
            Assert.Equal(AnnotationColor.Green, emitted[^1].GetColor());
            Assert.Equal(AnnotationSizePreset.Small, emitted[^1].SizePreset);

            coordinator.CancelSession();
        });

        // 校验 CLI --idle-seconds 仅覆盖本次运行态，不污染持久化配置
        AppConfig persisted = AppConfig.CreateDefault() with { IdleDestroyTimeoutSeconds = 600 };
        OverlayLifecycleOptions normalOpts = App.BuildLifecycleOptions([], persisted, out bool hasOverrideNormal);
        Assert.False(hasOverrideNormal);
        Assert.Equal(TimeSpan.FromMinutes(10), normalOpts.IdleDestroyTimeout);

        OverlayLifecycleOptions cliOpts = App.BuildLifecycleOptions(["--idle-seconds=15"], persisted, out bool hasOverrideCli);
        Assert.True(hasOverrideCli);
        Assert.Equal(TimeSpan.FromSeconds(15), cliOpts.IdleDestroyTimeout);
        Assert.Equal(600, persisted.IdleDestroyTimeoutSeconds);
    }

    private static ShapePath? FindIconPath(object? content)
    {
        if (content is ShapePath path)
        {
            return path;
        }

        if (content is Panel panel)
        {
            foreach (UIElement child in panel.Children)
            {
                ShapePath? found = FindIconPath(child);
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

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte r, byte g, byte b)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ScreenshotApp_DockIconTests_" + Guid.NewGuid().ToString("N"));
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

    private sealed class FakeClipboardService : IClipboardService
    {
        public bool SetImage(ReadOnlySpan<byte> bgraPixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes = default) => true;

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes) => true;

        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;

        public bool SetText(string text) => true;

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }
}
