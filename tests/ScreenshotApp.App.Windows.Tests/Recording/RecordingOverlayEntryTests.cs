using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecordingOverlayEntryTests
{
    [Fact]
    public void Overlay_PressRKey_TriggersRecordingRequestedWithWindowMetadataAndReleasesFrames()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            TestMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            TrackingCaptureService capture = new();
            EmptyDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.WindowTitleResolverForTesting = _ => "Visual Studio Code - SnapLoom";
            coordinator.WindowProcessNameResolverForTesting = _ => "Code.exe";

            RecordingRequestedInfo? received = null;
            coordinator.RecordingRequested += info => received = info;

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(1, capture.LiveFrames);

            coordinator.HandleLeftButtonDown(120, 140);
            coordinator.HandlePointerMove(760, 540);
            coordinator.HandleLeftButtonUp(760, 540);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            overlay.ModifiersResolverForTesting = () => ModifierKeys.None;
            PresentationSource? source = PresentationSource.FromVisual(overlay);
            Assert.NotNull(source);

            overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.R)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            });

            Assert.NotNull(received);
            Assert.Equal(new PixelRect(120, 140, 641, 401), received!.SelectionBounds);
            Assert.Equal("Visual Studio Code - SnapLoom", received.SourceWindowTitle);
            Assert.Equal("Code.exe", received.SourceProcessName);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void Overlay_ClickRecordingToolbarButton_TriggersRecordingRequestedAndExitsOverlay()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            TestMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            TrackingCaptureService capture = new();
            EmptyDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.WindowTitleResolverForTesting = _ => "Chrome - Demo";
            coordinator.WindowProcessNameResolverForTesting = _ => "chrome.exe";

            RecordingRequestedInfo? received = null;
            coordinator.RecordingRequested += info => received = info;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(200, 180);
            coordinator.HandlePointerMove(600, 480);
            coordinator.HandleLeftButtonUp(600, 480);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.True(overlay.IsActionToolbarVisible);
            Assert.Equal("区域录屏 MP4/GIF (R)", overlay.RecordingButtonControl.ToolTip as string);

            overlay.RecordingButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, overlay.RecordingButtonControl));

            Assert.NotNull(received);
            Assert.Equal(new PixelRect(200, 180, 401, 301), received!.SelectionBounds);
            Assert.Equal("Chrome - Demo", received.SourceWindowTitle);
            Assert.Equal("chrome.exe", received.SourceProcessName);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void Overlay_PressRKeyWithModifiers_DoesNotTriggerRecording()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            TestMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            TrackingCaptureService capture = new();
            EmptyDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            int triggerCount = 0;
            coordinator.RecordingRequested += _ => triggerCount++;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(500, 400);
            coordinator.HandleLeftButtonUp(500, 400);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            PresentationSource? source = PresentationSource.FromVisual(overlay);
            Assert.NotNull(source);

            foreach (ModifierKeys mod in new[] { ModifierKeys.Control, ModifierKeys.Shift, ModifierKeys.Alt })
            {
                overlay.ModifiersResolverForTesting = () => mod;
                overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.R)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                });
            }

            Assert.Equal(0, triggerCount);
            Assert.True(coordinator.IsSessionActive);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void Overlay_TextEditingMode_PressRKeyDoesNotTriggerRecordingAndKeepsEditing()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            TestMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            TrackingCaptureService capture = new();
            EmptyDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            int triggerCount = 0;
            coordinator.RecordingRequested += _ => triggerCount++;

            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(720, 520);
            coordinator.HandleLeftButtonUp(720, 520);

            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleLeftButtonDown(220, 220);
            coordinator.HandleLeftButtonUp(220, 220);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.True(overlay.IsInlineTextEditorVisible);

            overlay.ModifiersResolverForTesting = () => ModifierKeys.None;
            PresentationSource? source = PresentationSource.FromVisual(overlay);
            Assert.NotNull(source);

            // 文字编辑态下按下 R 键：绝不误触发录屏，维持文字编辑态。
            overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.R)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            });

            Assert.Equal(0, triggerCount);
            Assert.True(coordinator.IsSessionActive);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.True(overlay.IsInlineTextEditorVisible);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private sealed class TestMonitorService(params MonitorInfo[] monitors) : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors = monitors;

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

        public PixelRect GetVirtualScreenBounds() => MonitorTopologyCalculator.ComputeVirtualBounds(_monitors);
    }

    private sealed class EmptyDetector : IWindowDetector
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
