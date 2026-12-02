using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pipeline;

public sealed class CustomActionZeroNoiseEntriesTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void OverlayToolbar_HidesCustomActionEntryByDefaultAndRunsWithSanitizedWindowTitleWhenEnabled()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            List<CustomActionConfig> configured = [];
            List<SelectionCompletedInfo> completed = [];

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.SingleCustomActionsProvider = () => configured;
            coordinator.WindowTitleResolverForTesting = _ => "  目标浏览器\r\n标签页\0 ";
            coordinator.SelectionCompleted += completed.Add;

            // 1. 默认无动作 / 仅有 Queue 动作 -> 入口完全隐藏（零视觉噪音）
            configured.Add(new CustomActionConfig
            {
                Id = "q-only",
                Name = "仅队列动作",
                Enabled = true,
                Executable = "python",
                Arguments = ["{files}"],
                TargetScope = CustomActionTargetScope.Queue
            });

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(400, 320);
            coordinator.HandleLeftButtonUp(400, 320);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.False(overlay.IsCustomActionEntryVisible);
            coordinator.CancelSession();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);

            // 2. 配置 1 个匹配 Single 的已启用动作 -> 入口显现并单击直达，退出遮罩且透传净化后的来源窗口标题
            CustomActionConfig singleAction = new()
            {
                Id = "single-1",
                Name = "上传图床",
                Enabled = true,
                Executable = "picgo",
                Arguments = ["upload", "{file}"],
                TargetScope = CustomActionTargetScope.Single
            };
            configured.Add(singleAction);

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(420, 360);
            coordinator.HandleLeftButtonUp(420, 360);

            overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.True(overlay.IsCustomActionEntryVisible);
            Assert.Equal("自定义动作：上传图床", overlay.CustomActionsButtonControl.ToolTip as string);

            coordinator.HandleRunCustomAction(singleAction);

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
            SelectionCompletedInfo info = Assert.Single(completed);
            Assert.Equal(SelectionOutcomeKind.RunCustomAction, info.Outcome);
            Assert.Same(singleAction, info.CustomAction);
            Assert.Equal("目标浏览器标签页", info.SourceWindowTitle);
        });
    }

    [Fact]
    public void OverlayToolbar_MultiActionPopupMenu_ClosedBeforeRenderClickStillExecutesSelectedActionAndCleansUpOnBackground()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            CustomActionConfig action1 = new()
            {
                Id = "multi-1",
                Name = "动作一",
                Enabled = true,
                Executable = "tool1.exe",
                Arguments = ["{file}"],
                TargetScope = CustomActionTargetScope.Single
            };
            CustomActionConfig action2 = new()
            {
                Id = "multi-2",
                Name = "动作二",
                Enabled = true,
                Executable = "tool2.exe",
                Arguments = ["{file}"],
                TargetScope = CustomActionTargetScope.Both
            };

            List<SelectionCompletedInfo> completed = [];
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.SingleCustomActionsProvider = () => [action1, action2];
            coordinator.SelectionCompleted += completed.Add;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(420, 340);
            coordinator.HandleLeftButtonUp(420, 340);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.True(overlay.IsCustomActionEntryVisible);
            Assert.Equal("自定义动作 (2)", overlay.CustomActionsButtonControl.ToolTip as string);

            // 1. 打开多动作弹出菜单后直接关闭且不点击 -> Background 清理释放引用与菜单项
            overlay.CustomActionsButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, overlay.CustomActionsButtonControl));
            ContextMenu dismissMenu = Assert.IsType<ContextMenu>(overlay.CustomActionsPopupMenuForTesting);
            Assert.Equal(2, dismissMenu.Items.Count);
            dismissMenu.IsOpen = false;
            dismissMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent, dismissMenu));
            DrainDispatcher(dispatcher, DispatcherPriority.Background);
            Assert.Null(overlay.CustomActionsPopupMenuForTesting);
            Assert.Empty(dismissMenu.Items);

            // 2. 再次打开菜单，模拟 WPF 真实点击顺序：Closed 同步先触发，随后 DispatcherPriority.Render 派发 MenuItem.Click
            overlay.CustomActionsButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, overlay.CustomActionsButtonControl));
            ContextMenu activeMenu = Assert.IsType<ContextMenu>(overlay.CustomActionsPopupMenuForTesting);
            MenuItem secondItem = Assert.IsType<MenuItem>(activeMenu.Items[1]);
            Assert.Same(action2, secondItem.Tag);

            activeMenu.IsOpen = false;
            activeMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent, activeMenu));

            // 此时 Background 清理尚未运行，Render 优先级的 Click 必须仍可读取到 Tag 并执行动作二
            _ = dispatcher.BeginInvoke(
                DispatcherPriority.Render,
                new Action(() => secondItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, secondItem))));

            DrainDispatcher(dispatcher, DispatcherPriority.Background);

            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
            Assert.Null(overlay.CustomActionsPopupMenuForTesting);
            SelectionCompletedInfo info = Assert.Single(completed);
            Assert.Equal(SelectionOutcomeKind.RunCustomAction, info.Outcome);
            Assert.Same(action2, info.CustomAction);
        });
    }

    [Fact]
    public void QueueDockWindow_HidesCustomActionsRowWhenNoQueueActionMatchesAndShowsNonFocusableButtonsWhenEnabled()
    {
        RunOnStaThread(dispatcher =>
        {
            string tempDir = CreateTempDirectory();
            try
            {
                DiskQueueImageStore store = new(tempDir);
                StagingQueueController queue = new(store);
                NoOpClipboardService clipboard = new();
                QueueDeliveryService delivery = new(queue, store, clipboard);
                FakeMonitorService monitors = new(Primary150);

                List<CustomActionConfig> configured =
                [
                    new CustomActionConfig
                    {
                        Id = "single-only",
                        Name = "仅单图",
                        Enabled = true,
                        Executable = "tool.exe",
                        Arguments = ["{file}"],
                        TargetScope = CustomActionTargetScope.Single
                    },
                    new CustomActionConfig
                    {
                        Id = "disabled-queue",
                        Name = "已禁用队列",
                        Enabled = false,
                        Executable = "tool.exe",
                        Arguments = ["{files}"],
                        TargetScope = CustomActionTargetScope.Queue
                    }
                ];

                List<CustomActionConfig> triggered = [];
                using QueueDockManager manager = new(
                    queue,
                    delivery,
                    monitors,
                    dispatcher,
                    () => { });
                manager.QueueCustomActionsProvider = () => configured;
                manager.CustomActionRequested += triggered.Add;

                Assert.True(manager.TryEnqueue(CreateSolidImage(32, 32, 0, 128, 255), out _));
                QueueDockWindow dock = Assert.IsType<QueueDockWindow>(manager.DockWindow);

                // 无匹配 Queue/Both 的已启用动作 -> 完全隐藏
                Assert.False(dock.IsCustomActionsRowVisible);
                Assert.Empty(dock.CustomActionButtons);

                // 启用 1 个 Both 作用域动作 -> 显现且按钮 Focusable=false 不抢焦点
                CustomActionConfig queueAction = new()
                {
                    Id = "queue-zip",
                    Name = "打包上传",
                    Enabled = true,
                    Executable = "python",
                    Arguments = ["pack.py", "{files}"],
                    TargetScope = CustomActionTargetScope.Both
                };
                configured.Add(queueAction);
                manager.RefreshCustomActionsUi();

                Assert.True(dock.IsCustomActionsRowVisible);
                Button actionBtn = Assert.Single(dock.CustomActionButtons);
                Assert.False(actionBtn.Focusable);

                manager.RequestRunCustomAction(queueAction);
                Assert.Same(queueAction, Assert.Single(triggered));
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        });
    }

    [Fact]
    public void PinWindowContextMenu_ZeroNoiseWhenUnconfiguredAndBakesLiveAnnotationsOnTrigger()
    {
        RunOnStaThread(_ =>
        {
            FakeMonitorService monitors = new(Primary150);
            List<CustomActionConfig> actions = [];
            List<(CustomActionConfig Action, CapturedImage Image, string SourceWindow)> triggered = [];

            using PinWindowManager manager = new(
                monitors,
                getSingleCustomActions: () => actions,
                requestRunCustomAction: (pin, action, img) => triggered.Add((action, img, pin.SourceWindowTitle)));

            CapturedImage baseWhite = CreateSolidImage(40, 40, 255, 255, 255);
            AnnotationItem redFill = new RectangleAnnotation(
                new PixelRect(0, 0, 40, 40),
                AnnotationColor.Red,
                2f,
                AnnotationShapeFillMode.Fill);

            PinWindow pin = manager.PinAtSelection(baseWhite, [redFill], sourceWindowTitle: "设计稿预览");

            // 1. 无匹配动作 -> 贴图右键菜单完全隐藏自定义动作入口
            pin.SyncContextMenuState();
            Assert.False(pin.IsCustomActionMenuEntryVisible);
            Assert.Equal(Visibility.Collapsed, pin.CustomActionSingleMenuItemControl.Visibility);
            Assert.Equal(Visibility.Collapsed, pin.CustomActionsSubMenuItemControl.Visibility);

            // 2. 配置 1 个匹配单图动作 -> 展示一级菜单项
            CustomActionConfig act1 = new()
            {
                Id = "pin-1",
                Name = "OCR 翻译",
                Enabled = true,
                Executable = "python",
                Arguments = ["translate.py", "{file}"],
                TargetScope = CustomActionTargetScope.Single
            };
            actions.Add(act1);
            pin.SyncContextMenuState();
            Assert.True(pin.IsCustomActionMenuEntryVisible);
            Assert.Equal(Visibility.Visible, pin.CustomActionSingleMenuItemControl.Visibility);
            Assert.Equal(Visibility.Collapsed, pin.CustomActionsSubMenuItemControl.Visibility);

            // 3. 配置 ≥ 2 个动作 -> 切换为子菜单并列出所有项
            CustomActionConfig act2 = act1 with { Id = "pin-2", Name = "压缩图片", TargetScope = CustomActionTargetScope.Both };
            actions.Add(act2);
            pin.SyncContextMenuState();
            Assert.Equal(Visibility.Collapsed, pin.CustomActionSingleMenuItemControl.Visibility);
            Assert.Equal(Visibility.Visible, pin.CustomActionsSubMenuItemControl.Visibility);
            Assert.Equal(2, pin.CustomActionsSubMenuItemControl.Items.Count);

            // 4. 执行动作 -> 必须输出已烘焙最新非破坏性红色标注的像素，而非原始白底
            pin.ExecuteCustomAction(act1);
            (CustomActionConfig ranAction, CapturedImage baked, string windowTitle) = Assert.Single(triggered);
            Assert.Same(act1, ranAction);
            Assert.Equal("设计稿预览", windowTitle);

            ReadOnlySpan<byte> centerPixel = baked.GetPixelBytes().Slice((20 * baked.Stride) + (20 * 4), 4);
            Assert.True(centerPixel[2] > 200 && centerPixel[0] < 100, $"Expected baked red annotation pixel, got BGRA=({centerPixel[0]},{centerPixel[1]},{centerPixel[2]},{centerPixel[3]}).");
        });
    }

    private static void RunOnStaThread(Action<Dispatcher> action)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                action(dispatcher);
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

    private static void DrainDispatcher(Dispatcher dispatcher, DispatcherPriority priority)
    {
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte r, byte g, byte b)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"SnapLoom_ZeroNoiseTest_{Guid.NewGuid():N}");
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
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;

        public PixelRect GetVirtualScreenBounds() =>
            ScreenshotApp.Platform.Windows.Monitors.MonitorTopologyCalculator.ComputeVirtualBounds(monitors);
    }

    private sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }

    private sealed class SimpleCaptureService : IScreenCaptureService
    {
        public ICapturedFrame CaptureRegion(PixelRect region) => new FakeCapturedFrame(region);
    }

    private sealed class FakeCapturedFrame(PixelRect bounds) : ICapturedFrame
    {
        private readonly byte[] _pixels = new byte[bounds.Width * 4 * bounds.Height];

        public PixelRect Bounds => bounds;

        public int Width => bounds.Width;

        public int Height => bounds.Height;

        public int Stride => bounds.Width * 4;

        public ReadOnlySpan<byte> GetPixelBytes() => _pixels;

        public void Dispose()
        {
        }
    }

    private sealed class NoOpClipboardService : IClipboardService
    {
        public bool SetImagePng(ReadOnlySpan<byte> pngBytes) => true;

        public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes) => true;

        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;

        public bool SetText(string text) => true;

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }
}
