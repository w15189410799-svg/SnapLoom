using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class OverlayToolbarCustomizationTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void CustomToolbarLayout_ReordersReusedControlsNarrowsWidthAndPreservesQueueHost()
    {
        RunOnStaThread(dispatcher =>
        {
            using OverlayCoordinator coordinator = CreateCoordinator(dispatcher);
            StartAndSelectRegion(coordinator);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            double defaultWidth = overlay.ActionToolbarPlacement.Width;
            Dictionary<string, Button> originalButtonsByName = overlay.PrimaryToolbarButtons.ToDictionary(static b => b.Name);
            int queueCount = 2;
            coordinator.StagingQueueCountProvider = () => queueCount;

            OverlayToolbarPreferences custom = OverlayToolbarPreferences.CreateDefault()
                .SetItemVisible(OverlayToolbarItemId.Select, false)
                .SetItemVisible(OverlayToolbarItemId.Highlighter, false)
                .SetItemVisible(OverlayToolbarItemId.Spotlight, false)
                .SetItemVisible(OverlayToolbarItemId.Loupe, false)
                .SetItemVisible(OverlayToolbarItemId.Undo, false)
                .SetItemVisible(OverlayToolbarItemId.Redo, false)
                .SetItemVisible(OverlayToolbarItemId.SmartRedact, false)
                .SetItemVisible(OverlayToolbarItemId.ExtractText, false)
                .SetItemVisible(OverlayToolbarItemId.Recording, false)
                .SetItemVisible(OverlayToolbarItemId.Beautify, false)
                .MoveItemToIndex(OverlayToolbarGroup.Annotation, OverlayToolbarItemId.Text, 0)
                .MoveItemToIndex(OverlayToolbarGroup.Action, OverlayToolbarItemId.Enqueue, 0)
                .MoveItemToIndex(OverlayToolbarGroup.Action, OverlayToolbarItemId.Copy, 1);

            coordinator.ApplyOverlayToolbarPreferences(custom);

            // 全部 24 个按钮零重建复用原有实例
            Assert.Equal(24, overlay.PrimaryToolbarButtons.Count);
            foreach (Button button in overlay.PrimaryToolbarButtons)
            {
                Assert.Same(originalButtonsByName[button.Name], button);
            }

            // 视觉可见按钮数量与顺序严格匹配配置
            string[] visibleNames = overlay.VisiblePrimaryToolbarButtons.Select(static b => b.Name).ToArray();
            Assert.Equal(14, visibleNames.Length);
            Assert.Equal("TextToolButton", visibleNames[0]);
            Assert.Equal("EnqueueButton", visibleNames[7]);
            Assert.Equal("CopyButton", visibleNames[8]);

            // QueueExtensionHost 作为整体参与排序，EnqueueButton 与角标保持完整一体
            StackPanel queueHost = Assert.IsType<StackPanel>(overlay.ActionGroupPanelControl.Children[0]);
            Assert.Equal("QueueExtensionHost", queueHost.Name);
            Assert.True(overlay.IsEnqueueCountBadgeVisible);
            Assert.Equal("2", overlay.EnqueueCountBadgeText);

            // 隐藏 10 项后，工具条测量宽度应显著变窄
            Assert.True(overlay.IsToolbarGroupDividerVisible);
            Assert.True(
                overlay.ActionToolbarPlacement.Width < defaultWidth - 200.0,
                $"Expected narrowed toolbar width < {defaultWidth - 200.0:0.0}, got {overlay.ActionToolbarPlacement.Width:0.0} (default {defaultWidth:0.0}).");

            coordinator.CancelSession();
            AssertZeroLiveResources();
        });
    }

    [Fact]
    public void HidingEntireAnnotationGroup_CollapsesDividerWithoutOrphanEvenWithCustomActions()
    {
        RunOnStaThread(dispatcher =>
        {
            OverlayToolbarPreferences allAnnotationsHidden = OverlayToolbarPreferences.CreateDefault();
            foreach (OverlayToolbarItemDescriptor item in OverlayToolbarCatalog.AnnotationItems)
            {
                allAnnotationsHidden = allAnnotationsHidden.SetItemVisible(item.Id, false);
            }

            using OverlayCoordinator coordinator = CreateCoordinator(
                dispatcher,
                initialToolbarPreferences: allAnnotationsHidden);
            coordinator.SingleCustomActionsProvider = () =>
            [
                new CustomActionConfig
                {
                    Id = "act-1",
                    Name = "Upload",
                    Enabled = true,
                    Executable = "cmd.exe",
                    TargetScope = CustomActionTargetScope.Single
                }
            ];

            StartAndSelectRegion(coordinator);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.Equal(Visibility.Collapsed, overlay.AnnotationGroupPanelControl.Visibility);
            Assert.Equal(Visibility.Visible, overlay.ActionGroupPanelControl.Visibility);
            Assert.True(overlay.IsCustomActionEntryVisible);
            Assert.False(overlay.IsToolbarGroupDividerVisible);

            // 恢复任意 1 个标注工具后，分组分隔线立即恢复显示
            coordinator.ApplyOverlayToolbarPreferences(
                allAnnotationsHidden.SetItemVisible(OverlayToolbarItemId.Pen, true));
            Assert.Equal(Visibility.Visible, overlay.AnnotationGroupPanelControl.Visibility);
            Assert.True(overlay.IsToolbarGroupDividerVisible);

            coordinator.CancelSession();
            AssertZeroLiveResources();
        });
    }

    [Fact]
    public void HiddenToolbarIcons_DoNotDisableShortcutsOrAnnotationStyleBar()
    {
        RunOnStaThread(dispatcher =>
        {
            OverlayToolbarPreferences hiddenMosaicAndCancel = OverlayToolbarPreferences.CreateDefault()
                .SetItemVisible(OverlayToolbarItemId.Mosaic, false)
                .SetItemVisible(OverlayToolbarItemId.Cancel, false);

            using OverlayCoordinator coordinator = CreateCoordinator(
                dispatcher,
                initialToolbarPreferences: hiddenMosaicAndCancel);
            StartAndSelectRegion(coordinator);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.DoesNotContain(overlay.VisiblePrimaryToolbarButtons, static b => b.Name == "MosaicToolButton");
            Assert.DoesNotContain(overlay.VisiblePrimaryToolbarButtons, static b => b.Name == "CancelButton");

            // 隐藏马赛克图标后，按快捷键 5 仍正常激活马赛克并展开二级样式栏
            RaisePreviewKeyDown(overlay, Key.D5);
            Assert.Equal(AnnotationTool.Mosaic, coordinator.ActiveAnnotations.ActiveTool);
            Assert.True(overlay.IsAnnotationStyleBarVisible);

            // 隐藏取消图标后，按 Esc 依然直接取消并退出当前截屏会话
            RaisePreviewKeyDown(overlay, Key.Escape);
            Assert.False(coordinator.IsSessionActive);
            AssertZeroLiveResources();
        });
    }

    [Fact]
    public void HotUpdateOnWarmCachedOverlayWindow_TakesEffectImmediatelyOnNextCapture()
    {
        RunOnStaThread(dispatcher =>
        {
            using OverlayCoordinator coordinator = CreateCoordinator(dispatcher);
            StartAndSelectRegion(coordinator);

            OverlayWindow cachedWindow = Assert.Single(coordinator.OverlayWindows);
            Assert.Equal(24, cachedWindow.VisiblePrimaryToolbarButtons.Count);

            // 退出进入隐藏热预热态（窗口保持缓存复用）
            coordinator.CancelSession();
            Assert.Equal(OverlayPoolState.WarmHidden, coordinator.PoolState);
            Assert.Equal(1, coordinator.CachedOverlayWindowCount);

            // 在热预热态更新工具栏布局
            OverlayToolbarPreferences minimal = OverlayToolbarPreferences.CreateDefault()
                .SetItemVisible(OverlayToolbarItemId.StepCounter, false)
                .SetItemVisible(OverlayToolbarItemId.Loupe, false)
                .SetItemVisible(OverlayToolbarItemId.Pin, false)
                .MoveItemToIndex(OverlayToolbarGroup.Action, OverlayToolbarItemId.Copy, 0);
            coordinator.ApplyOverlayToolbarPreferences(minimal);

            // 下次热唤起复用同一 OverlayWindow 且立即呈现最新布局
            StartAndSelectRegion(coordinator);
            OverlayWindow reusedWindow = Assert.Single(coordinator.OverlayWindows);
            Assert.Same(cachedWindow, reusedWindow);
            Assert.Equal(21, reusedWindow.VisiblePrimaryToolbarButtons.Count);
            Assert.Same(reusedWindow.ActionGroupPanelControl.Children[0], reusedWindow.PrimaryToolbarButtons.Single(static b => b.Name == "CopyButton"));
            Assert.DoesNotContain(reusedWindow.VisiblePrimaryToolbarButtons, static b => b.Name == "PinButton");

            coordinator.CancelSession();
            AssertZeroLiveResources();
        });
    }

    private static OverlayCoordinator CreateCoordinator(
        Dispatcher dispatcher,
        OverlayToolbarPreferences? initialToolbarPreferences = null)
    {
        return new OverlayCoordinator(
            new FakeMonitorService(Primary150),
            new SimpleCaptureService(),
            new EmptyWindowDetector(),
            new OverlayLifecycleOptions(),
            dispatcher,
            initialOverlayToolbarPreferences: initialToolbarPreferences);
    }

    private static void StartAndSelectRegion(OverlayCoordinator coordinator)
    {
        Assert.True(coordinator.StartCaptureSession());
        coordinator.HandleLeftButtonDown(180, 160);
        coordinator.HandlePointerMove(640, 460);
        coordinator.HandleLeftButtonUp(640, 460);
    }

    private static void RaisePreviewKeyDown(OverlayWindow overlay, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(overlay)
            ?? throw new InvalidOperationException("Overlay window has no presentation source.");
        KeyEventArgs args = new(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        overlay.RaiseEvent(args);
    }

    private static void AssertZeroLiveResources()
    {
        Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        Assert.Equal(0, Win32UiaInterop.LiveComObjects);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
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
