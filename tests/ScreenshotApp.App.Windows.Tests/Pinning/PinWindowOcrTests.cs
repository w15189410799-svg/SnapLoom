using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowOcrTests
{
    private static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 2560, 1600),
        new PixelRect(0, 0, 2560, 1528),
        144,
        144,
        IsPrimary: true);

    [Fact]
    public void PinWindow_ExtractTextViaMenuAndShortcutO_CopiesCleanedTextShowsBadgesAndKeepsWindowOpen()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitorService = new(Primary150);
            TaskCompletionSource<OcrRecognitionResult> firstTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<OcrRecognitionResult> currentTcs = firstTcs;

            ControlledFakeOcrService fakeOcr = new((_, _) => currentTcs.Task);
            List<string> copiedTexts = [];

            using PinWindowManager manager = new(
                monitorService,
                ocrService: fakeOcr,
                copyTextAction: text =>
                {
                    copiedTexts.Add(text);
                    return true;
                });

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 240, 160)));
            pin.SyncContextMenuState();
            Assert.True(pin.ExtractTextMenuItemControl.IsEnabled);

            // 1. 通过右键菜单触发提取文字：立即显示“识别中...”并禁用菜单防重入
            pin.ExtractTextMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(pin.IsExtractingText);
            Assert.True(pin.IsStatusBadgeVisible);
            Assert.Equal(SensitiveRedactionSummaryFormatter.PinRecognizingBadge, pin.StatusBadgeText);
            Assert.False(pin.ExtractTextMenuItemControl.IsEnabled);

            // 识别进行中再次按 O 键应被防重入拦截
            PresentationSource? source = PresentationSource.FromVisual(pin);
            Assert.NotNull(source);
            pin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.O) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Assert.Equal(1, fakeOcr.CallCount);

            // 完成识别：中文去空格写入剪贴板、更新浮标且绝不关闭贴图窗口
            firstTcs.SetResult(OcrRecognitionResult.Success(
                "zh-Hans-CN",
                [new OcrLine("离 线 取 字", [new OcrWord("离", new PixelRect(4, 4, 16, 16))], new PixelRect(4, 4, 80, 16))]));
            FlushUntil(dispatcher, () => !pin.IsExtractingText);

            Assert.Equal(1, manager.ActiveCount);
            Assert.True(pin.IsVisible);
            Assert.Equal("离线取字", Assert.Single(copiedTexts));
            Assert.Equal("已提取 4 字", pin.StatusBadgeText);
            Assert.True(pin.ExtractTextMenuItemControl.IsEnabled);

            // 2. 再次按 O 键触发：验证快捷键 O 正常生效且状态回退提示（无语言包）
            TaskCompletionSource<OcrRecognitionResult> secondTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            currentTcs = secondTcs;
            pin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.O) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Assert.Equal(2, fakeOcr.CallCount);
            Assert.True(pin.IsExtractingText);

            secondTcs.SetResult(OcrRecognitionResult.NoLanguageInstalled());
            FlushUntil(dispatcher, () => !pin.IsExtractingText);

            Assert.Equal(1, manager.ActiveCount);
            Assert.Equal(SensitiveRedactionSummaryFormatter.PinNoLanguageBadge, pin.StatusBadgeText);

            pin.Close();
            Assert.Equal(0, manager.ActiveCount);
        });
    }

    [Fact]
    public void PinWindow_ExtractText_ShowsClearBadgesOnNoTextClipboardFailureAndException()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitorService = new(Primary150);
            Func<OcrImageInput, CancellationToken, Task<OcrRecognitionResult>> handler =
                (_, _) => Task.FromResult(OcrRecognitionResult.NoTextFound());

            ControlledFakeOcrService fakeOcr = new((input, ct) => handler(input, ct));
            List<Exception> errors = [];
            bool allowCopy = false;

            using PinWindowManager manager = new(
                monitorService,
                operationFailedHandler: errors.Add,
                ocrService: fakeOcr,
                copyTextAction: _ => allowCopy);

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 220, 140)));

            WaitTaskWithDispatcher(pin.ExtractTextAsync(), dispatcher);
            Assert.Equal(SensitiveRedactionSummaryFormatter.PinNoTextBadge, pin.StatusBadgeText);

            handler = (_, _) => Task.FromResult(OcrRecognitionResult.Success(
                "en-US",
                [new OcrLine("Hello", [new OcrWord("Hello", new PixelRect(4, 4, 40, 16))], new PixelRect(4, 4, 40, 16))]));
            WaitTaskWithDispatcher(pin.ExtractTextAsync(), dispatcher);
            Assert.Equal(SensitiveRedactionSummaryFormatter.PinClipboardBusyBadge, pin.StatusBadgeText);

            handler = (_, _) => Task.FromException<OcrRecognitionResult>(new InvalidOperationException("Simulated OCR error"));
            WaitTaskWithDispatcher(pin.ExtractTextAsync(), dispatcher);
            Assert.Equal(SensitiveRedactionSummaryFormatter.PinFailedBadge, pin.StatusBadgeText);
            Assert.IsType<InvalidOperationException>(Assert.Single(errors));
            Assert.Equal(1, manager.ActiveCount);

            pin.Close();
        });
    }

    [Fact]
    public void PinWindow_CloseDuringInFlightOcr_CancelsCtsAndDiscardsLateResultWithoutWritingClipboard()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitorService = new(Primary150);
            TaskCompletionSource<OcrRecognitionResult> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedToken = default;

            ControlledFakeOcrService fakeOcr = new((_, ct) =>
            {
                observedToken = ct;
                return tcs.Task;
            });

            List<string> copiedTexts = [];
            List<Exception> reportedErrors = [];

            using PinWindowManager manager = new(
                monitorService,
                operationFailedHandler: reportedErrors.Add,
                ocrService: fakeOcr,
                copyTextAction: text =>
                {
                    copiedTexts.Add(text);
                    return true;
                });

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 220, 140)));

            Task extractTask = pin.ExtractTextAsync();
            Assert.True(pin.IsExtractingText);
            Assert.False(observedToken.IsCancellationRequested);

            // 识别进行中关闭贴图窗口 -> 立即取消 CTS
            pin.Close();
            Assert.Equal(0, manager.ActiveCount);
            Assert.True(observedToken.IsCancellationRequested);

            // 即便下游忽略 token 强行返回文本，也必须静默丢弃：绝不写剪贴板、绝不抛异常
            tcs.SetResult(OcrRecognitionResult.Success(
                "en-US",
                [new OcrLine("ShouldNotBeCopied", [new OcrWord("ShouldNotBeCopied", new PixelRect(4, 4, 120, 16))], new PixelRect(4, 4, 120, 16))]));
            WaitTaskWithDispatcher(extractTask, dispatcher);

            Assert.Empty(copiedTexts);
            Assert.Empty(reportedErrors);
        });
    }

    [Fact]
    public void PinWindow_CloseDuringInFlightOcr_DoesNotDisposeTokenSourceBeforeWorkerExits()
    {
        RunOnStaThread(dispatcher =>
        {
            FakeMonitorService monitorService = new(Primary150);
            TaskCompletionSource<bool> workerEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> releaseWorker = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception? workerTokenAccessError = null;

            ControlledFakeOcrService fakeOcr = new((_, ct) => Task.Run(async () =>
            {
                workerEntered.TrySetResult(true);
                await releaseWorker.Task.ConfigureAwait(false);
                try
                {
                    WaitHandle waitHandle = ct.WaitHandle;
                    Assert.NotNull(waitHandle);
                    using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    Assert.True(linked.IsCancellationRequested);
                }
                catch (Exception ex)
                {
                    workerTokenAccessError = ex;
                }

                return OcrRecognitionResult.Success(
                    "en-US",
                    [new OcrLine("LatePin", [new OcrWord("LatePin", new PixelRect(4, 4, 60, 16))], new PixelRect(4, 4, 60, 16))]);
            }));

            List<string> copiedTexts = [];
            using PinWindowManager manager = new(
                monitorService,
                ocrService: fakeOcr,
                copyTextAction: text =>
                {
                    copiedTexts.Add(text);
                    return true;
                });

            PinWindow pin = manager.PinAtSelection(CreateSolidImage(new PixelRect(120, 120, 220, 140)));
            Task extractTask = pin.ExtractTextAsync();
            Assert.True(workerEntered.Task.Wait(TimeSpan.FromSeconds(2)));

            pin.Close();
            releaseWorker.TrySetResult(true);
            WaitTaskWithDispatcher(extractTask, dispatcher);

            Assert.Null(workerTokenAccessError);
            Assert.Empty(copiedTexts);
        });
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds)
    {
        byte[] pixels = new byte[bounds.Width * bounds.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 240;
            pixels[i + 1] = 240;
            pixels[i + 2] = 240;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, bounds.Width * 4, pixels);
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

    private static void FlushUntil(Dispatcher dispatcher, Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            DispatcherFrame frame = new();
            _ = dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new DispatcherOperationCallback(static state =>
                {
                    ((DispatcherFrame)state).Continue = false;
                    return null;
                }),
                frame);
            Dispatcher.PushFrame(frame);
            if (!condition())
            {
                Thread.Sleep(5);
            }
        }

        Assert.True(condition(), "Timed out waiting for async UI continuation on STA dispatcher.");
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
}
