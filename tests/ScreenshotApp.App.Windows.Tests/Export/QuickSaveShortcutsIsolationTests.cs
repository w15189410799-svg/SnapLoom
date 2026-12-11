using System.IO;
using System.Windows;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Export;

public sealed class QuickSaveShortcutsIsolationTests
{
    [Fact]
    public void OverlayWindow_CtrlSAndCtrlShiftS_DispatchSaveAsPngAndQuickSaveWithoutCrosstalk()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary100);
            StubCaptureService capture = new();
            StubWindowDetector detector = new();

            List<SelectionCompletedInfo> results = [];
            using OverlayCoordinator coordinator = new(monitors, capture, detector, new OverlayLifecycleOptions(), dispatcher);
            coordinator.SelectionCompleted += results.Add;

            // 1. Ctrl+Shift+S -> QuickSave（不触发 SaveAsPng）
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(80, 80);
            coordinator.HandlePointerMove(260, 220);
            coordinator.HandleLeftButtonUp(260, 220);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            overlay.ModifiersResolverForTesting = static () => ModifierKeys.Control | ModifierKeys.Shift;
            KeyEventArgs quickSaveKey = CreatePreviewKeyDown(overlay, Key.S);
            overlay.RaiseEvent(quickSaveKey);

            Assert.True(quickSaveKey.Handled);
            Assert.False(coordinator.IsSessionActive);
            Assert.Single(results);
            Assert.Equal(SelectionOutcomeKind.QuickSave, results[^1].Outcome);
            Assert.Equal(0, capture.LiveFrames);

            // 2. Ctrl+S -> SaveAsPng（不触发 QuickSave）
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(300, 240);
            coordinator.HandleLeftButtonUp(300, 240);

            overlay = Assert.Single(coordinator.OverlayWindows);
            overlay.ModifiersResolverForTesting = static () => ModifierKeys.Control;
            KeyEventArgs saveDialogKey = CreatePreviewKeyDown(overlay, Key.S);
            overlay.RaiseEvent(saveDialogKey);

            Assert.True(saveDialogKey.Handled);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(2, results.Count);
            Assert.Equal(SelectionOutcomeKind.SaveAsPng, results[^1].Outcome);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinBeautifyAndCompareWindows_CtrlSAndCtrlShiftS_DoNotCrosstalkAndNotifyDelivered()
    {
        RunOnStaThread(_ =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            int saveCount = 0;
            int saveWithResultCount = 0;
            int quickSaveCount = 0;
            int beautifyDeliveredCount = 0;

            FakeMonitorService monitors = new(Primary100);
            using PinWindowManager manager = new(
                monitors,
                saveImageAction: (_, _) => saveCount++,
                saveImageWithResultAction: (_, _) =>
                {
                    saveWithResultCount++;
                    return true;
                },
                quickSaveImageAction: (_, _) =>
                {
                    quickSaveCount++;
                    return true;
                });

            CapturedImage imgA = CreateSolidImage(new PixelRect(120, 120, 100, 80), r: 50, g: 120, b: 220);
            CapturedImage imgB = CreateSolidImage(new PixelRect(140, 140, 100, 80), r: 220, g: 80, b: 50);

            // 1. PinWindow: Ctrl+S vs Ctrl+Shift+S
            PinWindow pinA = manager.PinAtSelection(imgA, sourceWindowTitle: "PinA");
            pinA.ModifiersResolverForTesting = static () => ModifierKeys.Control;
            RaisePreviewKeyDown(pinA, Key.S);
            Assert.Equal(1, saveCount);
            Assert.Equal(0, quickSaveCount);

            pinA.ModifiersResolverForTesting = static () => ModifierKeys.Control | ModifierKeys.Shift;
            RaisePreviewKeyDown(pinA, Key.S);
            Assert.Equal(1, saveCount);
            Assert.Equal(1, quickSaveCount);

            // 2. BeautifyPreviewWindow: Ctrl+S vs Ctrl+Shift+S（含 onDelivered 回调）
            BeautifyPreviewWindow beautify = manager.OpenBeautifyWindowForImage(
                imgA,
                sourceWindowTitle: "BeautifySource",
                onDelivered: () => beautifyDeliveredCount++);
            beautify.ModifiersResolverForTesting = static () => ModifierKeys.Control | ModifierKeys.Shift;
            RaisePreviewKeyDown(beautify, Key.S);
            Assert.Equal(2, quickSaveCount);
            Assert.Equal(0, saveWithResultCount);
            Assert.Equal(1, beautifyDeliveredCount);
            Assert.Equal("已快速保存", beautify.StatusBadgeLabelText);

            beautify.ModifiersResolverForTesting = static () => ModifierKeys.Control;
            RaisePreviewKeyDown(beautify, Key.S);
            Assert.Equal(2, quickSaveCount);
            Assert.Equal(1, saveWithResultCount);
            Assert.Equal(1, beautifyDeliveredCount);

            // 3. PinCompareWindow: Ctrl+S vs Ctrl+Shift+S
            PinWindow pinB = manager.PinAtSelection(imgB, sourceWindowTitle: "PinB");
            PinCompareWindow compare = manager.OpenCompareWindow(pinA, pinB);
            compare.ModifiersResolverForTesting = static () => ModifierKeys.Control | ModifierKeys.Shift;
            RaisePreviewKeyDown(compare, Key.S);
            Assert.Equal(3, quickSaveCount);
            Assert.Equal(1, saveCount);

            compare.ModifiersResolverForTesting = static () => ModifierKeys.Control;
            RaisePreviewKeyDown(compare, Key.S);
            Assert.Equal(3, quickSaveCount);
            Assert.Equal(2, saveCount);

            manager.CloseAll();
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void HistoryGalleryWindow_CtrlSAndCtrlShiftS_StrictlyPassBypassHistoryTrueWithoutCrosstalk()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_HistSave_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunOnStaThread(_ =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                CapturedImage img = CreateSolidImage(new PixelRect(0, 0, 80, 60), r: 40, g: 140, b: 200);
                HistoryStoreWriteResult seeded = store.RecordCapture(new HistoryStoreWriteRequest(
                    PngBytes: ImageCodec.EncodePng(img),
                    Width: img.Width,
                    Height: img.Height,
                    DeliveryKinds: HistoryDeliveryKind.Clipboard,
                    SourceWindowTitle: "Code Window",
                    SourceProcessName: "Code.exe",
                    CapturedAtUtc: clock.GetUtcNow()));
                HistoryEntry entry = Assert.IsType<HistoryEntry>(seeded.Entry);

                List<(string Action, string Id, bool Bypass)> calls = [];
                HistoryWindowBridge bridge = new()
                {
                    QueryEntries = q => store.Query(q),
                    GetStats = () => store.GetStats(),
                    IsHistoryEnabled = () => true,
                    GetRemainingPauseDuration = () => TimeSpan.Zero,
                    ReadThumbnailBytes = e => App.ReadHistoryThumbnailBytesCore(store, e),
                    ReadImageBytes = e => App.ReadHistoryImageBytesCore(store, e),
                    PauseHistoryFor15Minutes = static () => { },
                    ResumeHistory = static () => { },
                    SetPinned = (id, pinned) => store.SetPinned(id, pinned),
                    DeleteEntry = id => store.DeleteEntry(id),
                    ClearAllHistory = () => store.ClearAll(),
                    CopyImage = static (_, _) => new HistoryActionOutcome(true, "已复制"),
                    SaveImage = (e, bypass) =>
                    {
                        calls.Add(("save", e.Id, bypass));
                        return new HistoryActionOutcome(true, "已保存图像");
                    },
                    QuickSaveImage = (e, bypass) =>
                    {
                        calls.Add(("quicksave", e.Id, bypass));
                        return new HistoryActionOutcome(true, "已快速保存");
                    },
                    PinImage = static (_, _) => new HistoryActionOutcome(true, "已贴图"),
                    EnqueueImage = static (_, _) => new HistoryActionOutcome(true, "已入队"),
                    BeautifyImage = static (_, _) => new HistoryActionOutcome(true, "已美化"),
                    CopyText = static _ => true,
                    RevealInExplorer = static _ => new HistoryActionOutcome(true, "已定位")
                };

                HistoryGalleryWindow gallery = new(bridge);
                try
                {
                    gallery.Show();
                    Assert.NotNull(gallery.SelectedItem);

                    gallery.ModifiersResolverForTesting = static () => ModifierKeys.Control | ModifierKeys.Shift;
                    RaisePreviewKeyDown(gallery, Key.S);
                    Assert.Single(calls);
                    Assert.Equal(("quicksave", entry.Id, true), calls[^1]);

                    gallery.ModifiersResolverForTesting = static () => ModifierKeys.Control;
                    RaisePreviewKeyDown(gallery, Key.S);
                    Assert.Equal(2, calls.Count);
                    Assert.Equal(("save", entry.Id, true), calls[^1]);
                }
                finally
                {
                    gallery.Close();
                }

                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void RaisePreviewKeyDown(UIElement target, Key key)
    {
        KeyEventArgs args = CreatePreviewKeyDown(target, key);
        target.RaiseEvent(args);
        Assert.True(args.Handled);
    }

    private static KeyEventArgs CreatePreviewKeyDown(UIElement target, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(target)!;
        return new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent
        };
    }

    private sealed class StubWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }

    private sealed class StubCaptureService : IScreenCaptureService
    {
        public int LiveFrames { get; private set; }

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            LiveFrames++;
            return new StubFrame(physicalRegion, () => LiveFrames--);
        }

        private sealed class StubFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;
            private readonly Action _onDispose;
            private int _disposed;

            public StubFrame(PixelRect bounds, Action onDispose)
            {
                Bounds = bounds;
                _onDispose = onDispose;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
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
