using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Tests.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Beautify;

public sealed class OverlayBeautifyAndPrivacyTests
{
    [Fact]
    public void OverlaySelection_KeyBAndBeautifyButton_TriggerBeautifyWithMetadataAndIgnoreBInTextEditMode()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary100);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            List<SelectionCompletedInfo> results = [];
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher);
            coordinator.WindowTitleResolverForTesting = _ => "Secrets.md - VS Code";
            coordinator.WindowProcessNameResolverForTesting = _ => "Code.exe";
            coordinator.SelectionCompleted += results.Add;

            // 1. 拉出选区并添加马赛克脱敏 + 文字编辑态，验证文字编辑态按 B 不误触发美化退出
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(100, 100);
            coordinator.HandlePointerMove(320, 260);
            coordinator.HandleLeftButtonUp(320, 260);

            coordinator.HandleSelectAnnotationTool(AnnotationTool.Mosaic);
            coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
            coordinator.HandleLeftButtonDown(130, 130);
            coordinator.HandlePointerMove(210, 180);
            coordinator.HandleLeftButtonUp(210, 180);

            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleLeftButtonDown(220, 200);
            coordinator.HandleLeftButtonUp(220, 200);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);
            Assert.True(overlay.IsInlineTextEditorVisible);
            _ = overlay.InlineTextBoxControl.Focus();

            KeyEventArgs bWhileTyping = CreatePreviewKeyDown(overlay.InlineTextBoxControl, Key.B);
            overlay.InlineTextBoxControl.RaiseEvent(bWhileTyping);
            Assert.False(bWhileTyping.Handled);
            Assert.True(coordinator.IsSessionActive);
            Assert.Empty(results);

            // 提交文字后在非输入态按 B 触发直达美化
            coordinator.HandleUpdateTextDraft("hello");
            coordinator.HandleCommitTextEdit();
            _ = overlay.Focus();

            KeyEventArgs bTrigger = CreatePreviewKeyDown(overlay, Key.B);
            overlay.RaiseEvent(bTrigger);
            Assert.True(bTrigger.Handled);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);

            SelectionCompletedInfo keyResult = Assert.Single(results);
            Assert.Equal(SelectionOutcomeKind.Beautify, keyResult.Outcome);
            Assert.Equal("Secrets.md - VS Code", keyResult.SourceWindowTitle);
            Assert.Equal("Code.exe", keyResult.SourceProcessName);
            Assert.Equal(1, keyResult.RedactionCount);
            Assert.Null(keyResult.InitialPinAnnotations);
            Assert.Equal(221, keyResult.Image.Width);
            Assert.Equal(161, keyResult.Image.Height);

            // 2. 点击工具条「美化出片」按钮同样触发 Beautify 并释放帧
            Assert.True(coordinator.StartCaptureSession());
            coordinator.HandleLeftButtonDown(120, 120);
            coordinator.HandlePointerMove(260, 220);
            coordinator.HandleLeftButtonUp(260, 220);

            overlay.BeautifyButtonControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(2, results.Count);
            Assert.Equal(SelectionOutcomeKind.Beautify, results[1].Outcome);
            Assert.Equal("Secrets.md - VS Code", results[1].SourceWindowTitle);
            Assert.Equal("Code.exe", results[1].SourceProcessName);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void SelectionToBeautify_PreservesRedactionCount_EnforcesPrivacyFilter_AndRespectsReplayBypass()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_BeautifyPrivacy_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                HistoryPreferences prefs = new() { Enabled = true };
                DiskHistoryStore store = new(tempDir);
                using HistoryCoordinator history = new(store, () => prefs);

                using PinWindowManager pinManager = new(
                    new FakeMonitorService(Primary100),
                    copyImageAction: _ => true,
                    pushToQueueAction: _ => true,
                    beautifyDeliveredHandler: (title, proc, binding, img, kind, redactionCount) =>
                        _ = App.TryRecordBeautifyDeliveryCore(history, title, proc, binding, img, kind, redactionCount: redactionCount),
                    saveImageWithResultAction: (img, owner) =>
                    {
                        if (owner is BeautifyPreviewWindow bw)
                        {
                            _ = App.TryRecordBeautifyDeliveryCore(
                                history,
                                bw.SourceWindowTitle,
                                bw.SourceProcessName,
                                bw.SourceHistoryBinding,
                                img,
                                HistoryDeliveryKind.Beautify | HistoryDeliveryKind.FileSave,
                                redactionCount: bw.SourceRedactionCount);
                        }

                        return true;
                    });

                // 1. 已脱敏选区直达美化 -> 复制/保存均保留 RedactionCount=2 并命中「已脱敏」筛选
                CapturedImage normalImg = CreateSolidImage(new PixelRect(0, 0, 120, 80), r: 60, g: 120, b: 200);
                BeautifyPreviewWindow redactedWin = pinManager.OpenBeautifyWindowForImage(
                    normalImg,
                    sourceWindowTitle: "API Config - VS Code",
                    sourceProcessName: "Code.exe",
                    sourceHistoryBinding: null,
                    sourceRedactionCount: 2);
                Assert.True(redactedWin.CopyBeautifiedImage());
                Assert.True(redactedWin.SaveBeautifiedImage());

                // 2. 密码管理器与 Edge 无痕窗直达美化 -> 严格触发 HistoryPrivacyFilter 跳过，绝不绕过护栏
                CapturedImage secretImg = CreateSolidImage(new PixelRect(0, 0, 100, 70), r: 200, g: 40, b: 40);
                BeautifyPreviewWindow keepassWin = pinManager.OpenBeautifyWindowForImage(
                    secretImg,
                    sourceWindowTitle: "Vault.kdbx - KeePass",
                    sourceProcessName: "KeePass.exe",
                    sourceRedactionCount: 1);
                Assert.True(keepassWin.CopyBeautifiedImage());

                BeautifyPreviewWindow inPrivateWin = pinManager.OpenBeautifyWindowForImage(
                    secretImg,
                    sourceWindowTitle: "Online Bank - InPrivate - Microsoft Edge",
                    sourceProcessName: "msedge.exe");
                Assert.True(inPrivateWin.CopyBeautifiedImage());

                // 3. 历史画廊 bypassHistory=true 复现 -> 保持零回环
                HistoryPinBinding replayBinding = App.CreateHistoryReplayPinBinding(bypassHistory: true);
                CapturedImage replayImg = CreateSolidImage(new PixelRect(0, 0, 90, 60), r: 40, g: 180, b: 90);
                BeautifyPreviewWindow replayWin = pinManager.OpenBeautifyWindowForImage(
                    replayImg,
                    sourceWindowTitle: "Replayed Shot",
                    sourceProcessName: "Code.exe",
                    sourceHistoryBinding: replayBinding,
                    sourceRedactionCount: 1);
                Assert.True(replayWin.CopyBeautifiedImage());

                Assert.True(history.FlushAndStop());

                IReadOnlyList<HistoryEntry> allEntries = store.Query(new HistoryQuery());
                HistoryEntry stored = Assert.Single(allEntries);
                Assert.True(stored.IsRedacted);
                Assert.Equal(2, stored.RedactionCount);
                Assert.Equal("Code.exe", stored.SourceProcessName);
                Assert.True(stored.DeliveryKinds.HasFlag(HistoryDeliveryKind.Beautify));

                IReadOnlyList<HistoryEntry> redactedEntries = store.Query(new HistoryQuery(Filter: HistoryFilterKind.Redacted));
                Assert.Single(redactedEntries);

                pinManager.CloseAll();
                Assert.Equal(0, pinManager.ActiveBeautifyCount);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void BeautifyPreviewWindow_DisallowPushToQueue_HidesButtonBlocksSpace_AndFiresOnDeliveredOnceOnSuccess()
    {
        RunOnStaThread(_ =>
        {
            int pushCount = 0;
            int deliveredCount = 0;
            bool allowSave = false;

            using PinWindowManager pinManager = new(
                new FakeMonitorService(Primary100),
                copyImageAction: _ => true,
                pushToQueueAction: _ =>
                {
                    pushCount++;
                    return true;
                },
                saveImageWithResultAction: (_, _) => allowSave);

            CapturedImage collageImg = CreateSolidImage(new PixelRect(0, 0, 140, 100), r: 90, g: 150, b: 220);
            BeautifyPreviewWindow window = pinManager.OpenBeautifyWindowForImage(
                collageImg,
                sourceWindowTitle: "连拍拼图 (2 张)",
                allowPushToQueue: false,
                onDelivered: () => deliveredCount++);

            Assert.False(window.AllowPushToQueue);
            Assert.False(window.IsEnqueueButtonVisible);

            // Space 与直接调用均不得入队套娃
            window.ModifiersResolverForTesting = () => ModifierKeys.None;
            window.RaiseEvent(CreatePreviewKeyDown(window, Key.Space));
            Assert.False(window.PushBeautifiedImageToQueue());
            Assert.Equal(0, pushCount);
            Assert.Equal(0, deliveredCount);

            // 保存取消时不触发 onDelivered
            Assert.False(window.SaveBeautifiedImage());
            Assert.Equal(0, deliveredCount);

            // 首次成功保存触发一次；随后再复制保持幂等不重复触发
            allowSave = true;
            Assert.True(window.SaveBeautifiedImage());
            Assert.Equal(1, deliveredCount);

            Assert.True(window.CopyBeautifiedImage());
            Assert.Equal(1, deliveredCount);

            pinManager.CloseAll();
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static KeyEventArgs CreatePreviewKeyDown(UIElement target, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(target)!;
        return new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent
        };
    }

    private sealed class EmptyWindowDetector : IWindowDetector
    {
        public IReadOnlyList<PixelRect> GetVisibleWindowBounds() => [];
    }

    private sealed class TrackingCaptureService : IScreenCaptureService
    {
        public int LiveFrames { get; private set; }

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            LiveFrames++;
            return new TrackedFrame(physicalRegion, () => LiveFrames--);
        }

        private sealed class TrackedFrame : ICapturedFrame
        {
            private readonly byte[] _pixels;
            private readonly Action _onDispose;
            private int _disposed;

            public TrackedFrame(PixelRect bounds, Action onDispose)
            {
                Bounds = bounds;
                _onDispose = onDispose;
                _pixels = new byte[bounds.Width * bounds.Height * 4];
                for (int i = 0; i < _pixels.Length; i += 4)
                {
                    _pixels[i] = 200;
                    _pixels[i + 1] = 180;
                    _pixels[i + 2] = 160;
                    _pixels[i + 3] = 255;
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
