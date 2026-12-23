using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.App.Windows.Tests.Recording;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Export;

public sealed class QuickSaveSelectionAndSettingsTests
{
    [Fact]
    public void Overlay_ClickQuickSaveButton_TriggersQuickSaveOutcomeAndReleasesFrames()
    {
        RecordingUiTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(RecordingUiTestHelpers.Primary150);
            SimpleCaptureService capture = new();
            EmptyWindowDetector detector = new();

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);

            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            Assert.Equal(1, capture.LiveFrames);

            coordinator.HandleLeftButtonDown(140, 120);
            coordinator.HandlePointerMove(460, 340);
            coordinator.HandleLeftButtonUp(460, 340);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.Equal("快速保存到固定目录 (Ctrl+Shift+S)", overlay.QuickSaveButtonControl.ToolTip as string);

            overlay.QuickSaveButtonControl.RaiseEvent(
                new RoutedEventArgs(Button.ClickEvent, overlay.QuickSaveButtonControl));

            Assert.NotNull(completed);
            Assert.Equal(SelectionOutcomeKind.QuickSave, completed!.Outcome);
            Assert.Equal(new PixelRect(140, 120, 321, 221), completed.PhysicalSelection);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void ExportSettingsSection_DefaultSaveToQuickSaveToggle_SyncsBidirectionally()
    {
        RecordingUiTestHelpers.RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            AppSettingsSnapshot snapshot = new()
            {
                ExportPreferences = new ExportPreferences
                {
                    DefaultFormat = ExportImageFormat.Png,
                    DefaultSaveToQuickSaveDirectory = false
                },
                DefaultQuickSaveDirectoryPath = @"C:\Users\Demo\Pictures\SnapLoom"
            };

            List<ExportPreferences> published = [];
            SettingsWindowBridge? bridge = null;
            bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => snapshot,
                TryApplyCaptureHotkey = static _ => (true, "ok"),
                SetIdleDestroyTimeout = static _ => { },
                DestroyWarmWindowsNow = static () => { },
                SetStartupEnabled = static _ => (true, null),
                TogglePrivilegeMode = static () => { },
                OpenConfigDirectory = static () => { },
                UpdateQueuePreferences = static _ => { },
                ShowQueueDock = static () => { },
                ClearQueue = static () => { },
                UpdateScrollingPreferences = static _ => { },
                UpdatePinPreferences = static _ => { },
                SavePinWorkspace = static () => { },
                RestorePinWorkspace = static () => { },
                ClearPinWorkspace = static () => { },
                DockAllPins = static () => { },
                UndockAllPins = static () => { },
                DisableAllPinClickThrough = static () => { },
                UpdatePrivacyPreferences = static _ => { },
                UpdateExportPreferences = prefs =>
                {
                    published.Add(prefs);
                    snapshot = snapshot with { ExportPreferences = prefs };
                    bridge!.NotifyStateChanged();
                }
            };

            ExportSettingsSection section = new(bridge);
            section.ApplySnapshot(snapshot);
            Assert.False(section.DefaultSaveToQuickSaveToggle.IsChecked);

            // UI 切换 -> 发布 DefaultSaveToQuickSaveDirectory = true
            section.DefaultSaveToQuickSaveToggle.IsChecked = true;
            Assert.Single(published);
            Assert.True(published[0].DefaultSaveToQuickSaveDirectory);

            // 外部快照反向同步 -> UI 同步回到 false 且不触发重复发布
            snapshot = snapshot with
            {
                ExportPreferences = snapshot.ExportPreferences with { DefaultSaveToQuickSaveDirectory = false }
            };
            section.ApplySnapshot(snapshot);
            Assert.False(section.DefaultSaveToQuickSaveToggle.IsChecked);
            Assert.Single(published);

            section.Cleanup();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void ExecuteSaveSelectionCore_RoutesSaveAsToQuickSaveOnlyWhenEnabled_AndAlwaysDirectForQuickSave()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_SaveRoute_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            CapturedImage sample = CreateSolidImage(new PixelRect(0, 0, 48, 36), r: 40, g: 130, b: 220);
            DateTimeOffset ts = new(2026, 12, 23, 14, 20, 30, TimeSpan.FromHours(8));
            int dialogCalls = 0;

            ImageExportResult FakeDialog(CapturedImage _, string? __)
            {
                dialogCalls++;
                return new ImageExportResult(true, Path.Combine(tempDir, "dialog.png"), ExportImageFormat.Png, null);
            }

            ExportPreferences disabledPrefs = new()
            {
                DefaultFormat = ExportImageFormat.Png,
                QuickSaveDirectory = tempDir,
                FileNameTemplate = "Shot_{yyyyMMdd}_{HHmmss}",
                DefaultSaveToQuickSaveDirectory = false
            };

            // 1. 默认关闭：SaveAsPng 走另存为弹窗
            ImageExportResult dialogResult = App.ExecuteSaveSelectionCore(
                SelectionOutcomeKind.SaveAsPng,
                sample,
                disabledPrefs,
                lastSaveDirectory: null,
                sourceWindowTitle: "Editor",
                ts,
                FakeDialog);
            Assert.True(dialogResult.Succeeded);
            Assert.Equal(1, dialogCalls);

            // 2. 默认关闭但显式 QuickSave：恒免弹窗直存固定目录
            ImageExportResult explicitQuick = App.ExecuteSaveSelectionCore(
                SelectionOutcomeKind.QuickSave,
                sample,
                disabledPrefs,
                lastSaveDirectory: null,
                sourceWindowTitle: "Editor",
                ts,
                FakeDialog);
            Assert.True(explicitQuick.Succeeded);
            Assert.Equal(1, dialogCalls);
            Assert.NotNull(explicitQuick.FilePath);
            Assert.True(File.Exists(explicitQuick.FilePath));

            // 3. 开启 DefaultSaveToQuickSaveDirectory：SaveAsPng 也免弹窗直存固定目录并防覆盖递增
            ExportPreferences enabledPrefs = disabledPrefs with { DefaultSaveToQuickSaveDirectory = true };
            ImageExportResult directSave = App.ExecuteSaveSelectionCore(
                SelectionOutcomeKind.SaveAsPng,
                sample,
                enabledPrefs,
                lastSaveDirectory: null,
                sourceWindowTitle: "Editor",
                ts,
                FakeDialog);
            Assert.True(directSave.Succeeded);
            Assert.Equal(1, dialogCalls);
            Assert.NotNull(directSave.FilePath);
            Assert.True(File.Exists(directSave.FilePath));
            Assert.NotEqual(explicitQuick.FilePath, directSave.FilePath);
            Assert.Equal("Shot_20261223_142030_1.png", Path.GetFileName(directSave.FilePath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class SimpleCaptureService : IScreenCaptureService
    {
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            _ = Interlocked.Increment(ref _liveFrames);
            return new FakeFrame(physicalRegion, () => _ = Interlocked.Decrement(ref _liveFrames));
        }

        private sealed class FakeFrame(PixelRect bounds, Action onDispose) : ICapturedFrame
        {
            private readonly byte[] _pixels = new byte[Math.Max(1, bounds.Width) * Math.Max(1, bounds.Height) * 4];
            private int _disposed;

            public PixelRect Bounds => bounds;
            public int Width => bounds.Width;
            public int Height => bounds.Height;
            public int Stride => bounds.Width * 4;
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

    private sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }
}
