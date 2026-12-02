using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Overlay;

public sealed class OverlayOcrAndRedactionTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void SmartRedactSelection_AppliesMosaicBatchRespectsMosaicPresetDeduplicatesAndUndoesInOneStep()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            OcrRecognitionResult sensitiveOcr = CreateSensitiveOcrResult();
            ControlledFakeOcrService fakeOcr = new((_, _) => Task.FromResult(sensitiveOcr));

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr);

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 760, 460);

            // 设置马赛克独立粗细为 Large，再切回蓝色细箭头作为当前工具，验证智能脱敏尊重马赛克粗细且不篡改当前工具与样式记忆
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Mosaic);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Large);
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Arrow);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Blue);
            coordinator.HandleSetAnnotationSizePreset(AnnotationSizePreset.Small);

            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);

            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(AnnotationTool.Arrow, coordinator.ActiveAnnotations.ActiveTool);
            Assert.Equal(AnnotationColor.Blue, coordinator.ActiveAnnotations.GetToolColor(AnnotationToolGroup.Line));
            Assert.Equal(AnnotationSizePreset.Small, coordinator.ActiveAnnotations.GetToolSizePreset(AnnotationToolGroup.Line));
            Assert.Equal(AnnotationSizePreset.Large, coordinator.ActiveAnnotations.GetToolSizePreset(AnnotationToolGroup.Mosaic));

            int expectedBlockSize = AnnotationStyleMetrics.GetMosaicBlockSize(AnnotationSizePreset.Large, Primary150.ScaleX);
            MosaicRectAnnotation[] mosaics = coordinator.ActiveAnnotations.CommittedItems
                .OfType<MosaicRectAnnotation>()
                .ToArray();
            Assert.Equal(2, mosaics.Length);
            Assert.All(mosaics, m => Assert.Equal(expectedBlockSize, m.BlockSize));

            Assert.True(overlay.IsTransientFeedbackVisible);
            Assert.Equal("已自动打码 2 处（1 密钥 · 1 邮箱）· 单击块取消 · Alt 透视", overlay.TransientFeedbackMessage);
            Assert.False(overlay.TransientFeedbackPlacement.IsEmpty);

            // 再次点击智能脱敏 -> 既有马赛克 ≥90% 覆盖去重，不叠加重复块、不污染撤销栈
            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.Count);
            Assert.Equal(SensitiveRedactionSummaryFormatter.AllSensitiveAlreadyCoveredMessage, overlay.TransientFeedbackMessage);

            // 单次 Ctrl+Z 整体撤回整批智能脱敏马赛克
            coordinator.HandleUndoAnnotation();
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void SmartRedactSelection_ShowsFeedbackForNoMatchNoLanguageAndIgnoresShortcutsDuringTextEdit()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            OcrRecognitionResult nextResult = OcrRecognitionResult.Success(
                "zh-Hans-CN",
                [new OcrLine("普通文本无敏感信息", [new OcrWord("普通文本无敏感信息", new PixelRect(10, 10, 140, 20))], new PixelRect(10, 10, 140, 20))]);
            ControlledFakeOcrService fakeOcr = new((_, _) => Task.FromResult(nextResult));

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr);

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 700, 420);
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);
            Assert.Equal(SensitiveRedactionSummaryFormatter.NoSensitiveDataMessage, overlay.TransientFeedbackMessage);

            nextResult = OcrRecognitionResult.NoLanguageInstalled();
            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Equal(SensitiveRedactionSummaryFormatter.NoLanguagePackMessage, overlay.TransientFeedbackMessage);

            // 文字编辑态按 M / O 严禁误触 OCR
            int callsBeforeTextEdit = fakeOcr.CallCount;
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleLeftButtonDown(260, 240);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);

            PresentationSource? source = PresentationSource.FromVisual(overlay);
            Assert.NotNull(source);
            overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.M) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.O) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            FlushDispatcher(dispatcher);
            Assert.Equal(callsBeforeTextEdit, fakeOcr.CallCount);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void ExtractTextFromSelection_CopiesCleanedTextExitsWithZeroLiveDibsAndKeepsSelectionOnFailure()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            OcrRecognitionResult nextResult = OcrRecognitionResult.NoTextFound("zh-Hans-CN");
            ControlledFakeOcrService fakeOcr = new((_, _) => Task.FromResult(nextResult));

            List<string> copiedTexts = [];
            bool allowCopy = false;
            OcrTextExtractedInfo? extractedEvent = null;

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr);
            coordinator.CopyTextToClipboard = text =>
            {
                if (!allowCopy)
                {
                    return false;
                }

                copiedTexts.Add(text);
                return true;
            };
            coordinator.OcrTextExtracted += info => extractedEvent = info;

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 180, 160, 620, 380);
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 无文字 -> 留在选区并提示
            WaitTaskWithDispatcher(coordinator.HandleExtractTextFromSelectionAsync(), dispatcher);
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(SensitiveRedactionSummaryFormatter.NoTextFoundMessage, overlay.TransientFeedbackMessage);

            // 剪贴板占用 -> 留在选区并提示
            nextResult = OcrRecognitionResult.Success(
                "zh-Hans-CN",
                [new OcrLine("你 好 世 界", [new OcrWord("你", new PixelRect(10, 10, 20, 20))], new PixelRect(10, 10, 100, 20))]);
            WaitTaskWithDispatcher(coordinator.HandleExtractTextFromSelectionAsync(), dispatcher);
            Assert.True(coordinator.IsSessionActive);
            Assert.Equal(SensitiveRedactionSummaryFormatter.ClipboardBusyMessage, overlay.TransientFeedbackMessage);

            // 写入成功 -> 清洗中文空格写入剪贴板、立即退出覆盖层并释放冻结帧 (LiveDIBs = 0)
            allowCopy = true;
            WaitTaskWithDispatcher(coordinator.HandleExtractTextFromSelectionAsync(), dispatcher);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal("你好世界", Assert.Single(copiedTexts));
            Assert.NotNull(extractedEvent);
            Assert.Equal(4, extractedEvent.CharacterCount);
        });
    }

    [Fact]
    public void AsyncOcr_PreventsReentryAndDiscardsStaleResultsOnSelectionChangeOrCancel()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            TaskCompletionSource<OcrRecognitionResult> tcs1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedToken1 = default;
            TaskCompletionSource<OcrRecognitionResult> currentTcs = tcs1;
            Action<CancellationToken> onToken = ct => observedToken1 = ct;

            ControlledFakeOcrService fakeOcr = new((_, ct) =>
            {
                onToken(ct);
                return currentTcs.Task;
            });

            List<string> copiedTexts = [];
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr);
            coordinator.CopyTextToClipboard = text =>
            {
                copiedTexts.Add(text);
                return true;
            };

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 760, 460);
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 1. 启动智能脱敏挂起 -> 按钮置禁用，并发重入（M / O）均被严格拦截
            Task redactTask = coordinator.HandleSmartRedactSelectionAsync();
            Assert.True(coordinator.IsOcrBusy);
            Assert.False(overlay.SmartRedactButtonControl.IsEnabled);
            Assert.False(overlay.ExtractTextButtonControl.IsEnabled);
            Assert.Equal(SensitiveRedactionSummaryFormatter.ScanningSensitiveMessage, overlay.TransientFeedbackMessage);

            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            WaitTaskWithDispatcher(coordinator.HandleExtractTextFromSelectionAsync(), dispatcher);
            Assert.Equal(1, fakeOcr.CallCount);

            // 2. 选区变动（方向键微调）-> 立即取消进行中的 OCR；即便下游忽略 token 强行返回结果，也必须静默丢弃
            coordinator.HandleNudge(10, 0);
            Assert.True(observedToken1.IsCancellationRequested);
            Assert.False(coordinator.IsOcrBusy);
            Assert.True(overlay.SmartRedactButtonControl.IsEnabled);

            tcs1.SetResult(CreateSensitiveOcrResult());
            WaitTaskWithDispatcher(redactTask, dispatcher);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);

            // 3. 挂起提取文字期间按 Esc 取消会话 -> 立即释放帧且过期返回绝不写剪贴板
            TaskCompletionSource<OcrRecognitionResult> tcs2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedToken2 = default;
            currentTcs = tcs2;
            onToken = ct => observedToken2 = ct;

            Task extractTask = coordinator.HandleExtractTextFromSelectionAsync();
            Assert.Equal(2, fakeOcr.CallCount);

            coordinator.CancelSession();
            Assert.True(observedToken2.IsCancellationRequested);
            Assert.False(coordinator.IsSessionActive);
            Assert.Equal(0, capture.LiveFrames);

            tcs2.SetResult(OcrRecognitionResult.Success(
                "en-US",
                [new OcrLine("Stale Secret", [new OcrWord("Stale", new PixelRect(10, 10, 40, 20))], new PixelRect(10, 10, 100, 20))]));
            WaitTaskWithDispatcher(extractTask, dispatcher);
            Assert.Empty(copiedTexts);
        });
    }

    [Fact]
    public void AsyncOcr_GuardsDrawingAndHandleDrag_AndCancelsInFlightOcrWhenUserStartsAnnotating()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            TaskCompletionSource<OcrRecognitionResult> currentTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedToken = default;
            ControlledFakeOcrService fakeOcr = new((_, ct) =>
            {
                observedToken = ct;
                return currentTcs.Task;
            });

            List<string> copiedTexts = [];
            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr);
            coordinator.CopyTextToClipboard = text =>
            {
                copiedTexts.Add(text);
                return true;
            };

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 760, 460);
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 1. 绘制中（IsDrawing）禁止启动 OCR，且不打断当前在绘矩形
            coordinator.HandleSelectAnnotationTool(AnnotationTool.Rectangle);
            coordinator.HandleLeftButtonDown(240, 220);
            coordinator.HandlePointerMove(380, 320);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);

            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            WaitTaskWithDispatcher(coordinator.HandleExtractTextFromSelectionAsync(), dispatcher);
            Assert.Equal(0, fakeOcr.CallCount);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);

            coordinator.HandleLeftButtonUp(380, 320);
            Assert.True(coordinator.ActiveAnnotations.HasActiveAnnotation);

            // 2. 拖拽活跃标注手柄中（IsDraggingActiveHandle）禁止启动 OCR
            coordinator.HandleLeftButtonDown(380, 320);
            Assert.True(coordinator.ActiveAnnotations.IsDraggingActiveHandle);

            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            WaitTaskWithDispatcher(coordinator.HandleExtractTextFromSelectionAsync(), dispatcher);
            Assert.Equal(0, fakeOcr.CallCount);
            Assert.True(coordinator.ActiveAnnotations.IsDraggingActiveHandle);

            coordinator.HandleLeftButtonUp(400, 330);

            // 3. 在途提取文字期间用户切到文字工具点击选区输入 -> 立刻取消 OCR、清 Busy 胶囊，过期返回绝不关闭覆盖层或写剪贴板
            Task extractTask = coordinator.HandleExtractTextFromSelectionAsync();
            Assert.True(coordinator.IsOcrBusy);
            Assert.True(overlay.IsTransientFeedbackVisible);

            coordinator.HandleSelectAnnotationTool(AnnotationTool.Text);
            coordinator.HandleLeftButtonDown(460, 260);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.True(observedToken.IsCancellationRequested);
            Assert.False(coordinator.IsOcrBusy);
            Assert.False(overlay.IsTransientFeedbackVisible);

            currentTcs.SetResult(OcrRecognitionResult.Success(
                "en-US",
                [new OcrLine("Late Text", [new OcrWord("Late", new PixelRect(10, 10, 40, 20))], new PixelRect(10, 10, 80, 20))]));
            WaitTaskWithDispatcher(extractTask, dispatcher);
            Assert.True(coordinator.IsSessionActive);
            Assert.True(coordinator.ActiveAnnotations.IsEditingText);
            Assert.Empty(copiedTexts);
            coordinator.HandleCancelTextEdit();

            // 4. 在途智能脱敏期间用户切到画笔起笔绘制 -> 立刻取消 OCR、清 Busy 胶囊，过期返回绝不吞掉在绘笔迹
            currentTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task redactTask = coordinator.HandleSmartRedactSelectionAsync();
            Assert.True(coordinator.IsOcrBusy);

            coordinator.HandleSelectAnnotationTool(AnnotationTool.Pen);
            coordinator.HandleLeftButtonDown(500, 260);
            coordinator.HandlePointerMove(560, 290);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);
            Assert.True(observedToken.IsCancellationRequested);
            Assert.False(coordinator.IsOcrBusy);
            Assert.False(overlay.IsTransientFeedbackVisible);

            currentTcs.SetResult(CreateSensitiveOcrResult());
            WaitTaskWithDispatcher(redactTask, dispatcher);
            Assert.True(coordinator.ActiveAnnotations.IsDrawing);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>());

            coordinator.HandleLeftButtonUp(560, 290);

            // 5. 在途智能脱敏期间用户切到选择工具拖起已有矩形 -> 立刻取消 OCR 并隐藏 Busy 胶囊
            currentTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task selectRaceTask = coordinator.HandleSmartRedactSelectionAsync();
            Assert.True(coordinator.IsOcrBusy);

            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
            coordinator.HandleLeftButtonDown(240, 220);
            Assert.True(coordinator.ActiveAnnotations.IsDraggingActiveHandle);
            Assert.True(observedToken.IsCancellationRequested);
            Assert.False(coordinator.IsOcrBusy);
            Assert.False(overlay.IsTransientFeedbackVisible);

            currentTcs.SetResult(CreateSensitiveOcrResult());
            WaitTaskWithDispatcher(selectRaceTask, dispatcher);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>());

            coordinator.HandleLeftButtonUp(250, 230);
            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void AsyncOcr_CancelDoesNotDisposeTokenSourceBeforeWorkerExits()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            TaskCompletionSource<bool> workerEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> releaseWorker = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception? workerTokenAccessError = null;

            ControlledFakeOcrService fakeOcr = new((_, ct) => Task.Run(async () =>
            {
                workerEntered.TrySetResult(true);
                await releaseWorker.Task.ConfigureAwait(false);
                try
                {
                    // 取消后且后台任务尚未返回前，访问 WaitHandle 与 CreateLinkedTokenSource 严禁抛出 ObjectDisposedException
                    WaitHandle waitHandle = ct.WaitHandle;
                    Assert.NotNull(waitHandle);
                    using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    Assert.True(linked.IsCancellationRequested);
                }
                catch (Exception ex)
                {
                    workerTokenAccessError = ex;
                }

                return OcrRecognitionResult.NoTextFound();
            }));

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr);

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 620, 400);

            Task ocrTask = coordinator.HandleSmartRedactSelectionAsync();
            Assert.True(workerEntered.Task.Wait(TimeSpan.FromSeconds(2)));

            coordinator.CancelSession();
            releaseWorker.TrySetResult(true);
            WaitTaskWithDispatcher(ocrTask, dispatcher);

            Assert.Null(workerTokenAccessError);
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void SmartRedactSelection_RespectsPrivacyPreferencesAndSkipsOcrWhenAllRulesDisabled()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            OcrRecognitionResult sensitiveOcr = CreateSensitiveOcrResult();
            ControlledFakeOcrService fakeOcr = new((_, _) => Task.FromResult(sensitiveOcr));

            List<string> copiedTexts = [];
            PrivacyPreferences emailOnly = new()
            {
                DetectApiKeyOrToken = false,
                DetectEmail = true,
                DetectPhoneNumber = false,
                DetectIpAddress = false,
                DetectIdCard = false
            };

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr,
                initialPrivacyPreferences: emailOnly);
            coordinator.CopyTextToClipboard = text =>
            {
                copiedTexts.Add(text);
                return true;
            };

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 760, 460);
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 1. 仅开启邮箱开关 -> 屏蔽 API Key、仅打码邮箱 1 处
            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Equal(1, fakeOcr.CallCount);
            Assert.Single(coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>());
            Assert.Equal("已自动打码 1 处（1 邮箱）· 单击块取消 · Alt 透视", overlay.TransientFeedbackMessage);

            // 2. 热更新改为仅开启密钥开关 -> 放行 API Key，新增打码 1 处
            coordinator.ApplyPrivacyPreferences(new PrivacyPreferences
            {
                DetectApiKeyOrToken = true,
                DetectEmail = false,
                DetectPhoneNumber = false,
                DetectIpAddress = false,
                DetectIdCard = false
            });
            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Equal(2, fakeOcr.CallCount);
            Assert.Equal(2, coordinator.ActiveAnnotations.CommittedItems.OfType<MosaicRectAnnotation>().Count());
            Assert.Equal("已自动打码 1 处（1 密钥）· 单击块取消 · Alt 透视", overlay.TransientFeedbackMessage);

            // 3. 全部规则关闭 -> 触发智能脱敏直接给出温和提示，绝不白跑 IOcrService
            coordinator.ApplyPrivacyPreferences(new PrivacyPreferences
            {
                DetectApiKeyOrToken = false,
                DetectEmail = false,
                DetectPhoneNumber = false,
                DetectIpAddress = false,
                DetectIdCard = false
            });
            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Equal(2, fakeOcr.CallCount);
            Assert.False(coordinator.IsOcrBusy);
            Assert.True(overlay.IsTransientFeedbackVisible);
            Assert.Equal(SensitiveRedactionSummaryFormatter.AllRulesDisabledMessage, overlay.TransientFeedbackMessage);

            // 4. 全部脱敏规则关闭时，离线取字（O）仍正常工作不受影响
            WaitTaskWithDispatcher(coordinator.HandleExtractTextFromSelectionAsync(), dispatcher);
            Assert.Equal(3, fakeOcr.CallCount);
            Assert.False(coordinator.IsSessionActive);
            Assert.Single(copiedTexts);
            Assert.Equal(0, capture.LiveFrames);
        });
    }

    [Fact]
    public void SmartRedactSelection_DetectAccountAndServerFieldsToggle_AppliesThroughOverlayCoordinator()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary150);
            TrackingCaptureService capture = new();
            EmptyWindowDetector detector = new();

            OcrRecognitionResult serverFieldsOcr = OcrRecognitionResult.Success(
                "zh-Hans",
                [
                    new OcrLine("账号:123456789", [new OcrWord("账号:123456789", new PixelRect(20, 20, 140, 22))], new PixelRect(20, 20, 140, 22)),
                    new OcrLine("SSH 端口: 2222", [new OcrWord("SSH", new PixelRect(20, 56, 36, 22)), new OcrWord("端口:", new PixelRect(60, 56, 42, 22)), new OcrWord("2222", new PixelRect(108, 56, 44, 22))], new PixelRect(20, 56, 132, 22)),
                    new OcrLine("私钥: ~/.ssh/prod.pem", [new OcrWord("私钥:", new PixelRect(20, 92, 42, 22)), new OcrWord("~/.ssh/prod.pem", new PixelRect(70, 92, 150, 22))], new PixelRect(20, 92, 200, 22))
                ]);
            ControlledFakeOcrService fakeOcr = new((_, _) => Task.FromResult(serverFieldsOcr));

            using OverlayCoordinator coordinator = new(
                monitors,
                capture,
                detector,
                new OverlayLifecycleOptions(),
                dispatcher,
                ocrService: fakeOcr,
                initialPrivacyPreferences: new PrivacyPreferences());

            Assert.True(coordinator.StartCaptureSession());
            SelectRegion(coordinator, 200, 180, 760, 460);
            OverlayWindow overlay = Assert.Single(coordinator.OverlayWindows);

            // 1. 默认关闭严格账号/运维开关 -> 不误打码账号、SSH 端口与私钥路径
            Assert.False(coordinator.CurrentPrivacyPreferences.DetectAccountAndServerFields);
            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Equal(1, fakeOcr.CallCount);
            Assert.Empty(coordinator.ActiveAnnotations.CommittedItems);
            Assert.Equal(SensitiveRedactionSummaryFormatter.NoSensitiveDataMessage, overlay.TransientFeedbackMessage);

            // 2. 热更新为仅开启严格账号/运维开关 -> HasAnyEnabled 放行扫描，精准打码 3 处“账号/运维”
            coordinator.ApplyPrivacyPreferences(new PrivacyPreferences
            {
                DetectApiKeyOrToken = false,
                DetectEmail = false,
                DetectPhoneNumber = false,
                DetectIpAddress = false,
                DetectIdCard = false,
                DetectAccountAndServerFields = true
            });
            WaitTaskWithDispatcher(coordinator.HandleSmartRedactSelectionAsync(), dispatcher);
            Assert.Equal(2, fakeOcr.CallCount);
            MosaicRectAnnotation[] mosaics = coordinator.ActiveAnnotations.CommittedItems
                .OfType<MosaicRectAnnotation>()
                .ToArray();
            Assert.Equal(3, mosaics.Length);
            Assert.All(mosaics, m => Assert.Equal("账号/运维", m.AutoRedactionLabel));
            Assert.Equal("已自动打码 3 处（3 账号/运维）· 单击块取消 · Alt 透视", overlay.TransientFeedbackMessage);

            coordinator.CancelSession();
            Assert.Equal(0, capture.LiveFrames);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public async Task OptionalRealV6TinyPack_DarkObsidianEmDash_RestoresEmDashWithoutLineBreak()
    {
        string? configuredDir = Environment.GetEnvironmentVariable("SCREENSHOTAPP_OCR_PACK_DIR");
        OcrPackLocator locator = new(configuredDir);
        string? workerExe = ResolveOcrWorkerExecutableForTest();
        if (!locator.Inspect().IsReady || workerExe is null)
        {
            return;
        }

        OcrImageInput? rendered18 = null;
        OcrImageInput? rendered14 = null;
        RunOnStaThread(_ =>
        {
            rendered18 = RenderTextOnSolidBackground(
                "类词——只要不写下半身裸露，只画腿和鞋。",
                width: 620,
                height: 64,
                background: Color.FromRgb(30, 30, 30),
                foreground: Color.FromRgb(220, 220, 220),
                fontSize: 18);
            rendered14 = RenderTextOnSolidBackground(
                "都适合高自由度——给每张图自己选就行，同一组图里不同图按不同",
                width: 720,
                height: 56,
                background: Color.FromRgb(30, 30, 30),
                foreground: Color.FromRgb(220, 220, 220),
                fontSize: 14);
        });

        Assert.NotNull(rendered18);
        Assert.NotNull(rendered14);

        using OutOfProcessOcrService service = new(new OutOfProcessOcrOptions
        {
            PackLocator = locator,
            WorkerExecutablePath = workerExe,
            WorkerIdleTimeout = TimeSpan.FromSeconds(10)
        });

        OcrRecognitionResult result18 = await service.RecognizeAsync(rendered18!);
        Assert.Equal(OcrStatus.Success, result18.Status);
        string formatted18 = OcrTextFormatter.Format(result18, lineSeparator: "\n");
        Assert.DoesNotContain('\n', formatted18);
        Assert.Contains("类词——只要不写", formatted18, StringComparison.Ordinal);

        OcrRecognitionResult result14 = await service.RecognizeAsync(rendered14!);
        Assert.Equal(OcrStatus.Success, result14.Status);
        string formatted14 = OcrTextFormatter.Format(result14, lineSeparator: "\n");
        Assert.DoesNotContain('\n', formatted14);
        Assert.Contains("高自由度——给每张图", formatted14, StringComparison.Ordinal);
    }

    private static string? ResolveOcrWorkerExecutableForTest()
    {
        string defaultPath = OutOfProcessOcrOptions.GetDefaultWorkerExecutablePath();
        if (File.Exists(defaultPath))
        {
            return defaultPath;
        }

        string? current = AppContext.BaseDirectory;
        for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(current); depth++)
        {
            foreach (string config in new[] { "Debug", "Release" })
            {
                string candidate = Path.Combine(
                    current,
                    "src",
                    "ScreenshotApp.OcrWorker",
                    "bin",
                    config,
                    "net8.0",
                    "ScreenshotApp.OcrWorker.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        return null;
    }

    private static OcrImageInput RenderTextOnSolidBackground(
        string text,
        int width,
        int height,
        Color background,
        Color foreground,
        double fontSize)
    {
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, width, height));
            FormattedText formatted = new(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"),
                fontSize,
                new SolidColorBrush(foreground),
                pixelsPerDip: 1.5);
            dc.DrawText(formatted, new Point(16, (height - formatted.Height) / 2.0));
        }

        RenderTargetBitmap rtb = new(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        rtb.CopyPixels(pixels, stride, 0);
        return new OcrImageInput(width, height, stride, pixels);
    }

    private static OcrRecognitionResult CreateSensitiveOcrResult()
    {
        string syntheticApiKeyLine = "API_KEY=" + "sk-proj-" + "1234567890abcdefghijklmnop";
        OcrLine line1 = new(
            syntheticApiKeyLine,
            [new OcrWord(syntheticApiKeyLine, new PixelRect(20, 20, 320, 24))],
            new PixelRect(20, 20, 320, 24));
        OcrLine line2 = new(
            "user@example.com",
            [new OcrWord("user@example.com", new PixelRect(20, 60, 180, 24))],
            new PixelRect(20, 60, 180, 24));
        return OcrRecognitionResult.Success("en-US", [line1, line2]);
    }

    private static void SelectRegion(OverlayCoordinator coordinator, int x1, int y1, int x2, int y2)
    {
        coordinator.HandleLeftButtonDown(x1, y1);
        coordinator.HandlePointerMove(x2, y2);
        coordinator.HandleLeftButtonUp(x2, y2);
    }

    private static void WaitTaskWithDispatcher(Task task, Dispatcher dispatcher)
    {
        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
            return;
        }

        DispatcherFrame frame = new();
        _ = task.ContinueWith(
            _ => dispatcher.BeginInvoke(() => frame.Continue = false),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void FlushDispatcher(Dispatcher dispatcher)
    {
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new DispatcherOperationCallback(static state =>
            {
                ((DispatcherFrame)state).Continue = false;
                return null;
            }),
            frame);
        Dispatcher.PushFrame(frame);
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

    private sealed class ControlledFakeOcrService(
        Func<OcrImageInput, CancellationToken, Task<OcrRecognitionResult>> handler) : IOcrService
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public OcrAvailability GetAvailability() => new(true, "zh-Hans-CN");

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return handler(image, cancellationToken);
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

    private sealed class TrackingCaptureService : IScreenCaptureService
    {
        private int _liveFrames;

        public int LiveFrames => Volatile.Read(ref _liveFrames);

        public ICapturedFrame CaptureRegion(PixelRect physicalRegion)
        {
            Interlocked.Increment(ref _liveFrames);
            return new TrackingFrame(physicalRegion, () => Interlocked.Decrement(ref _liveFrames));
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
}
