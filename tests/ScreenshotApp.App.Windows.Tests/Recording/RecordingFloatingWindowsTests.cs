using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Pipeline;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecordingFloatingWindowsTests
{
    [Fact]
    public void HighlightFrameAndControlBar_ApplyNoActivateToolWindowStylesAndExcludeFromCapture()
    {
        RecordingUiTestHelpers.RunOnStaThread(_ =>
        {
            List<(nint Hwnd, bool Exclude)> frameExcludeCalls = [];
            List<(nint Hwnd, bool Exclude)> barExcludeCalls = [];

            PixelRect selection = new(200, 160, 640, 360);
            RecordingRegionFrameWindow frame = new(
                selection,
                RecordingUiTestHelpers.Primary150,
                tryExcludeFromCapture: (hwnd, exclude) =>
                {
                    frameExcludeCalls.Add((hwnd, exclude));
                    return true;
                });

            StubControlBarCallbacks callbacks = new();
            RecordingControlBarWindow bar = new(
                callbacks,
                tryExcludeFromCapture: (hwnd, exclude) =>
                {
                    barExcludeCalls.Add((hwnd, exclude));
                    return true;
                });

            try
            {
                frame.PresentNonActivating();
                Assert.NotEqual(nint.Zero, frame.WindowHandle);
                Assert.True(frame.HasClickThroughExtendedStyle);
                Assert.True(frame.HasNoActivateToolWindowStyle);
                Assert.True(frame.IsExcludedFromCapture);
                Assert.Contains(frameExcludeCalls, c => c.Hwnd == frame.WindowHandle && c.Exclude);
                Assert.Equal(new PixelRect(197, 157, 646, 366), frame.OuterPhysicalBounds);

                var readyBrush = frame.CurrentBorderBrush;
                frame.UpdateStateVisual(RecordingSessionState.Recording);
                Assert.NotSame(readyBrush, frame.CurrentBorderBrush);

                bar.UpdateSnapshot(new RecordingControlBarSnapshot(
                    RecordingSessionState.Ready,
                    RecordingFormat.Mp4,
                    30,
                    CaptureCursor: true,
                    Width: 640,
                    Height: 360,
                    ElapsedMs: 0,
                    EncodingPercent: 0,
                    WasCrossMonitorCropped: false,
                    MissingMediaFeaturePack: false,
                    NoticeText: null,
                    IsNoticeWarning: false,
                    CanStartRecording: true));
                bar.PresentNoActivate(new PixelRect(200, 540, 380, 44));

                Assert.NotEqual(nint.Zero, bar.WindowHandle);
                Assert.True(bar.HasNoActivateToolWindowStyle);
                Assert.True(bar.IsExcludedFromCapture);
                Assert.Contains(barExcludeCalls, c => c.Hwnd == bar.WindowHandle && c.Exclude);
                Assert.True(bar.IsReadyPanelVisible);
                Assert.False(bar.IsRecordingPanelVisible);
                Assert.False(bar.IsEncodingPanelVisible);

                bar.UpdateSnapshot(new RecordingControlBarSnapshot(
                    RecordingSessionState.Encoding,
                    RecordingFormat.Gif,
                    12,
                    CaptureCursor: true,
                    Width: 640,
                    Height: 360,
                    ElapsedMs: 5400,
                    EncodingPercent: 68,
                    WasCrossMonitorCropped: false,
                    MissingMediaFeaturePack: false,
                    NoticeText: null,
                    IsNoticeWarning: false,
                    CanStartRecording: true));
                Assert.True(bar.IsEncodingPanelVisible);
                Assert.Equal("正在编码 GIF 68%...", bar.DisplayedEncodingStatus);
            }
            finally
            {
                bar.CloseForDisposal();
                frame.CloseForDisposal();
            }

            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void CompletionToast_HidesPipelineWhenIncompatibleAndShowsWhenCompatibleAndCleansTimerOnClose()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_toast");
        string mediaPath = Path.Combine(tempRoot, "demo_clip.gif");
        File.WriteAllBytes(mediaPath, new byte[2048]);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(_ =>
            {
                RecordingCompletedInfo info = new(
                    OutputFilePath: mediaPath,
                    Format: RecordingFormat.Gif,
                    Width: 640,
                    Height: 360,
                    ElapsedMs: 6200,
                    FileSizeBytes: 1_509_949,
                    UsedHardwareEncoder: false,
                    CopiedToClipboard: true,
                    SourceWindowTitle: "SnapLoom Demo",
                    SourceProcessName: "demo.exe",
                    TargetMonitor: RecordingUiTestHelpers.Primary150);

                // 1. 仅含 ImageOnly / 已禁用 / 引用 OCR 占位符的动作 -> 零噪音完全隐藏「运行管道」按钮
                CustomActionConfig[] incompatible =
                [
                    new() { Id = "img", Name = "静图上传", Enabled = true, Executable = "tool.exe", Arguments = ["{file}"], MediaScope = CustomActionMediaScope.ImageOnly },
                    new() { Id = "dis", Name = "禁用录屏动作", Enabled = false, Executable = "tool.exe", Arguments = ["{file}"], MediaScope = CustomActionMediaScope.RecordingOnly },
                    new() { Id = "ocr", Name = "OCR动作", Enabled = true, Executable = "tool.exe", Arguments = ["{file}", "{ocr}"], MediaScope = CustomActionMediaScope.All }
                ];

                RecordingCompletionToastWindow toastWithoutPipeline = new(
                    info,
                    copyFileAction: _ => true,
                    openLocationAction: _ => { },
                    compatiblePipelineActions: incompatible,
                    runPipelineAction: (_, _) => { });
                try
                {
                    toastWithoutPipeline.PresentNoActivate(new PixelRect(1500, 860, 354, 140));
                    Assert.True(toastWithoutPipeline.HasNoActivateToolWindowStyle);
                    Assert.False(toastWithoutPipeline.IsRunPipelineButtonVisible);
                    Assert.Empty(toastWithoutPipeline.CompatiblePipelineActions);
                    Assert.Equal("GIF", toastWithoutPipeline.DisplayedFormatBadge);
                    Assert.Equal("6.2s · 1.44 MB", toastWithoutPipeline.DisplayedMetrics);
                    Assert.True(toastWithoutPipeline.IsAutoCloseTimerEnabled);
                }
                finally
                {
                    toastWithoutPipeline.CloseToast();
                }

                Assert.False(toastWithoutPipeline.IsAutoCloseTimerEnabled);
                Assert.True(toastWithoutPipeline.IsClosed);

                // 2. 存在兼容录屏动作（不含 OCR）-> 展示「运行管道」并支持点击回调与文件拖拽
                CustomActionConfig compatibleAction = new()
                {
                    Id = "rec-upload",
                    Name = "上传动图",
                    Enabled = true,
                    Executable = "upload.exe",
                    Arguments = ["{file}", "{dir}", "{window}"],
                    MediaScope = CustomActionMediaScope.RecordingOnly
                };

                CustomActionConfig? triggeredAction = null;
                string? draggedPath = null;
                int copyClicks = 0;

                RecordingCompletionToastWindow toastWithPipeline = new(
                    info,
                    copyFileAction: _ => { copyClicks++; return true; },
                    openLocationAction: _ => { },
                    compatiblePipelineActions: [.. incompatible, compatibleAction],
                    runPipelineAction: (act, _) => triggeredAction = act);
                toastWithPipeline.DoDragDropOverrideForTesting = path =>
                {
                    draggedPath = path;
                    return DragDropEffects.Copy;
                };

                try
                {
                    toastWithPipeline.PresentNoActivate(new PixelRect(1500, 860, 354, 140));
                    Assert.True(toastWithPipeline.IsRunPipelineButtonVisible);
                    Assert.Single(toastWithPipeline.CompatiblePipelineActions);

                    toastWithPipeline.RunPipelineButtonControl.RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent, toastWithPipeline.RunPipelineButtonControl));
                    Assert.Equal("rec-upload", triggeredAction?.Id);

                    toastWithPipeline.CopyFileButtonControl.RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent, toastWithPipeline.CopyFileButtonControl));
                    Assert.Equal(1, copyClicks);

                    Assert.Equal(DragDropEffects.Copy, toastWithPipeline.TriggerFileDragDropForTesting());
                    Assert.Equal(mediaPath, draggedPath);
                }
                finally
                {
                    toastWithPipeline.CloseToast();
                }

                Assert.False(toastWithPipeline.IsAutoCloseTimerEnabled);
                Assert.Equal(0, GdiResourceTracker.LiveDIBs);
                Assert.False(MediaResourceTracker.HasAnyLiveResources);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    [Fact]
    public async Task CustomActionCoordinator_ExecuteOnRecordingFile_RunsNonOcrActionAndBlocksOcrAction()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_pipeline");
        string mediaPath = Path.Combine(tempRoot, "clip.mp4");
        File.WriteAllBytes(mediaPath, [0x00, 0x00, 0x00, 0x18]);

        try
        {
            CustomActionConfig validAction = new()
            {
                Id = "share",
                Name = "分享录屏",
                Enabled = true,
                Executable = "share.exe",
                Arguments = ["--file", "{file}", "--dir", "{dir}", "--win", "{window}"],
                MediaScope = CustomActionMediaScope.RecordingOnly,
                CopyStdoutToClipboard = false
            };
            CustomActionConfig ocrAction = new()
            {
                Id = "bad-ocr",
                Name = "误配OCR",
                Enabled = true,
                Executable = "ocr.exe",
                Arguments = ["{file}", "{ocr}"],
                MediaScope = CustomActionMediaScope.All
            };

            FakeCustomActionRunner runner = new();
            ThrowingOcrService ocr = new();
            RecordingFakeClipboardService clipboard = new();
            DiskQueueImageStore store = new(Path.Combine(tempRoot, "queue"));
            StagingQueueController queue = new(store);

            using CustomActionCoordinator coordinator = new(
                preferencesProvider: () => new PipelinePreferences { CustomActions = [validAction, ocrAction] },
                imageStore: store,
                stagingQueue: queue,
                runner: runner,
                clipboardService: clipboard,
                ocrService: ocr);

            CustomActionConfig onlyRecording = Assert.Single(coordinator.GetEnabledRecordingActions());
            Assert.Equal("share", onlyRecording.Id);

            CustomActionDispatchResult okResult = await coordinator.ExecuteOnRecordingFileAsync(
                validAction,
                mediaPath,
                width: 640,
                height: 360,
                sourceWindowTitle: "DemoApp");
            Assert.True(okResult.Succeeded);
            Assert.NotNull(runner.LastRequest);
            Assert.Equal(["--file", mediaPath, "--dir", tempRoot, "--win", "DemoApp"], runner.LastRequest!.Arguments);
            Assert.Equal(0, ocr.CallCount);

            CustomActionDispatchResult blockedResult = await coordinator.ExecuteOnRecordingFileAsync(
                ocrAction,
                mediaPath,
                width: 640,
                height: 360,
                sourceWindowTitle: "DemoApp");
            Assert.False(blockedResult.Succeeded);
            Assert.Equal(1, runner.RunCalls);
            Assert.Equal(0, ocr.CallCount);

            // 验证打开位置路径安全校验
            Assert.True(App.TryPrepareRevealFileInExplorerStartInfo(mediaPath, out ProcessStartInfo? psi, out _));
            Assert.NotNull(psi);
            Assert.False(psi!.UseShellExecute);
            Assert.Equal($"/select,\"{mediaPath}\"", psi.Arguments);
            Assert.False(App.TryPrepareRevealFileInExplorerStartInfo(mediaPath + "\" & calc", out _, out _));
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }

    private sealed class StubControlBarCallbacks : IRecordingControlBarCallbacks
    {
        public void RequestStartRecording() { }
        public void RequestStopRecording() { }
        public void RequestCancelSession() { }
        public void RequestSwitchFormat(RecordingFormat format) { }
        public void RequestToggleCaptureCursor() { }
        public void RequestToggleCaptureSystemAudio() { }
        public void CommitDraggedControlBarBounds(PixelRect draggedBounds) { }
        public void AlignControlBarAfterLayout(PixelRect actualBounds) { }
        public void HandleControlBarClosedExternally(RecordingControlBarWindow closedWindow) { }
    }

    private sealed class FakeCustomActionRunner : ICustomActionRunner
    {
        public int RunCalls { get; private set; }
        public CustomActionExecutionRequest? LastRequest { get; private set; }

        public Task<CustomActionExecutionResult> RunAsync(
            CustomActionExecutionRequest request,
            CancellationToken cancellationToken = default)
        {
            RunCalls++;
            LastRequest = request;
            return Task.FromResult(new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Succeeded,
                ExitCode = 0,
                StandardOutput = "ok"
            });
        }

        public void Dispose() { }
    }

    private sealed class ThrowingOcrService : IOcrService
    {
        public int CallCount { get; private set; }

        public OcrAvailability GetAvailability() => new(true, "zh-Hans");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            CallCount++;
            throw new InvalidOperationException("OCR must never be called for recording files.");
        }
    }
}
