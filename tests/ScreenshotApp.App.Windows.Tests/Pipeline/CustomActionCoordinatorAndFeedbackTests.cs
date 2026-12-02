using System.IO;
using ScreenshotApp.App.Windows.Pipeline;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Pipeline;

public sealed class CustomActionCoordinatorAndFeedbackTests
{
    [Fact]
    public async Task Coordinator_EmptyStdoutOrWhitespaceNewlinesOnly_DoesNotOverwriteClipboard()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            DiskQueueImageStore store = new(tempDir);
            StagingQueueController queue = new(store);
            RecordingClipboardService clipboard = new("ORIGINAL_CLIPBOARD_TEXT");
            FakeRunner runner = new(_ => new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Succeeded,
                ExitCode = 0,
                StandardOutput = "\r\n\n"
            });

            List<CustomActionFeedbackNotice> notices = [];
            using CustomActionCoordinator coordinator = new(
                () => new PipelinePreferences(),
                store,
                queue,
                runner,
                clipboard,
                feedbackCallback: notices.Add,
                debounceWindow: TimeSpan.Zero);

            CustomActionConfig action = new()
            {
                Id = "empty-out",
                Name = "静默压缩",
                Executable = "oxipng",
                Arguments = ["{file}"],
                CopyStdoutToClipboard = true,
                TrimTrailingNewlines = true
            };

            CustomActionDispatchResult result = await coordinator.ExecuteOnSingleImageAsync(
                action,
                CreateSolidImage(16, 16, 10, 20, 30));

            Assert.True(result.Succeeded);
            Assert.False(result.CopiedToClipboard);
            Assert.Equal(0, clipboard.SetTextCallCount);
            Assert.Equal("ORIGINAL_CLIPBOARD_TEXT", clipboard.LastText);
            Assert.Single(notices);
            Assert.False(notices[0].IsError);

            // 验证落盘图片受 MarkFilesDelivered 保护，立刻执行 PruneCache 不会被误删
            string savedPath = Assert.Single(runner.LastRequest!.Arguments);
            Assert.True(File.Exists(savedPath));
            _ = queue.PruneCache();
            Assert.True(File.Exists(savedPath));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task Coordinator_NonEmptyStdout_WritesToNativeClipboardRespectingTrimOption()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            DiskQueueImageStore store = new(tempDir);
            StagingQueueController queue = new(store);
            RecordingClipboardService clipboard = new();
            FakeRunner runner = new(_ => new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Succeeded,
                ExitCode = 0,
                StandardOutput = "https://cdn.example.com/a.png\r\n\r\n"
            });

            using CustomActionCoordinator coordinator = new(
                () => new PipelinePreferences(),
                store,
                queue,
                runner,
                clipboard,
                debounceWindow: TimeSpan.Zero);

            CustomActionConfig trimmedAction = new()
            {
                Id = "upload-trim",
                Name = "图床上传",
                Executable = "picgo",
                Arguments = ["upload", "{file}"],
                CopyStdoutToClipboard = true,
                TrimTrailingNewlines = true
            };

            CustomActionDispatchResult res1 = await coordinator.ExecuteOnSingleImageAsync(trimmedAction, CreateSolidImage(12, 12, 100, 120, 140));
            Assert.True(res1.Succeeded);
            Assert.True(res1.CopiedToClipboard);
            Assert.Equal("https://cdn.example.com/a.png", clipboard.LastText);

            CustomActionConfig keepNewlines = trimmedAction with { Id = "upload-raw", TrimTrailingNewlines = false };
            CustomActionDispatchResult res2 = await coordinator.ExecuteOnSingleImageAsync(keepNewlines, CreateSolidImage(12, 12, 100, 120, 140));
            Assert.True(res2.Succeeded);
            Assert.Equal("https://cdn.example.com/a.png\r\n\r\n", clipboard.LastText);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task Coordinator_RunsOcrLazilyOnlyWhenReferencedAndDegradesGracefullyOnOcrFailure()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            DiskQueueImageStore store = new(tempDir);
            StagingQueueController queue = new(store);
            RecordingClipboardService clipboard = new();
            CountingOcrService ocr = new("识别文本 OK");
            FakeRunner runner = new(_ => new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Succeeded,
                ExitCode = 0,
                StandardOutput = "done"
            });

            using CustomActionCoordinator coordinator = new(
                () => new PipelinePreferences(),
                store,
                queue,
                runner,
                clipboard,
                ocrService: ocr,
                debounceWindow: TimeSpan.Zero);

            // 未引用 {ocr}/{ocr_file}/{meta_file} -> 绝不调用 OCR
            CustomActionConfig noOcrAction = new()
            {
                Id = "plain",
                Name = "普通动作",
                Executable = "tool.exe",
                Arguments = ["{file}", "{window}"]
            };
            _ = await coordinator.ExecuteOnSingleImageAsync(noOcrAction, CreateSolidImage(10, 10, 50, 60, 70), "编辑器");
            Assert.Equal(0, ocr.CallCount);
            Assert.Empty(runner.LastRequest!.TempFiles);

            // 引用 {ocr} -> 按需调用 OCR 并展开
            CustomActionConfig ocrAction = new()
            {
                Id = "with-ocr",
                Name = "OCR 动作",
                Executable = "tool.exe",
                Arguments = ["--ocr", "{ocr}"]
            };
            _ = await coordinator.ExecuteOnSingleImageAsync(ocrAction, CreateSolidImage(10, 10, 50, 60, 70));
            Assert.Equal(1, ocr.CallCount);
            Assert.Equal(["--ocr", "识别文本 OK"], runner.LastRequest!.Arguments);

            // OCR 抛异常 -> 优雅降级为空串，绝不崩溃
            ocr.ShouldThrow = true;
            CustomActionDispatchResult degraded = await coordinator.ExecuteOnSingleImageAsync(
                ocrAction with { Id = "ocr-throw" },
                CreateSolidImage(10, 10, 50, 60, 70));
            Assert.True(degraded.Succeeded);
            Assert.Equal(["--ocr", string.Empty], runner.LastRequest!.Arguments);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task Coordinator_QueueMode_PassesFilesInCurrentReorderedSequenceAndDebouncesRapidDuplicates()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            DiskQueueImageStore store = new(tempDir);
            StagingQueueController queue = new(store);
            StagingQueueItem item1 = queue.Enqueue(CreateSolidImage(16, 16, 255, 0, 0));
            StagingQueueItem item2 = queue.Enqueue(CreateSolidImage(16, 16, 0, 255, 0));
            Assert.True(queue.Move(1, 0)); // 当前顺序应为 [item2, item1]

            RecordingClipboardService clipboard = new();
            TaskCompletionSource<CustomActionExecutionResult> firstGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            FakeRunner runner = new(_ => firstGate.Task);

            using CustomActionCoordinator coordinator = new(
                () => new PipelinePreferences(),
                store,
                queue,
                runner,
                clipboard,
                debounceWindow: TimeSpan.FromSeconds(5));

            CustomActionConfig queueAction = new()
            {
                Id = "batch-act",
                Name = "批量处理",
                Executable = "python",
                Arguments = ["batch.py", "{files}"],
                TargetScope = CustomActionTargetScope.Queue
            };

            Task<CustomActionDispatchResult> firstTask = coordinator.ExecuteOnQueueAsync(queueAction);

            // 同一动作在运行中连点 -> 被防连点防抖跳过
            CustomActionDispatchResult duplicateWhileRunning = await coordinator.ExecuteOnQueueAsync(queueAction);
            Assert.True(duplicateWhileRunning.SkippedByDebounce);
            Assert.Equal(1, runner.InvocationCount);

            firstGate.SetResult(new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Succeeded,
                ExitCode = 0,
                StandardOutput = "ok"
            });

            CustomActionDispatchResult firstResult = await firstTask;
            Assert.True(firstResult.Succeeded);
            Assert.Equal(["batch.py", item2.FilePath, item1.FilePath], runner.LastRequest!.Arguments);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void FeedbackFormatter_NonZeroExit_FormatsActionNameExitCodeAndTruncatesStderrFirstLineTo180Chars()
    {
        CustomActionConfig action = new()
        {
            Name = "图片压缩",
            Executable = "oxipng",
            TimeoutSeconds = 15
        };

        string longFirstLine = new('错', 240);
        CustomActionExecutionResult failure = new()
        {
            Status = CustomActionExecutionStatus.NonZeroExit,
            ExitCode = 2,
            StandardError = $"\r\n  {longFirstLine}\nsecond line ignored"
        };

        CustomActionFeedbackNotice notice = CustomActionFeedbackFormatter.FormatFailureNotice(action, failure);

        Assert.True(notice.IsError);
        Assert.Contains("图片压缩", notice.Title, StringComparison.Ordinal);
        Assert.Contains("退出码 2", notice.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("second line ignored", notice.Message, StringComparison.Ordinal);

        string extracted = CustomActionFeedbackFormatter.ExtractStderrFirstLineSummary(failure.StandardError);
        Assert.Equal(CustomActionFeedbackFormatter.MaxStderrSummaryLength, extracted.Length);
        Assert.EndsWith("…", extracted, StringComparison.Ordinal);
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
        string path = Path.Combine(Path.GetTempPath(), $"SnapLoom_CoordTest_{Guid.NewGuid():N}");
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

    private sealed class FakeRunner(Func<CustomActionExecutionRequest, Task<CustomActionExecutionResult>> handler) : ICustomActionRunner
    {
        public FakeRunner(Func<CustomActionExecutionRequest, CustomActionExecutionResult> syncHandler)
            : this(req => Task.FromResult(syncHandler(req)))
        {
        }

        public int InvocationCount { get; private set; }

        public CustomActionExecutionRequest? LastRequest { get; private set; }

        public Task<CustomActionExecutionResult> RunAsync(CustomActionExecutionRequest request, CancellationToken cancellationToken = default)
        {
            InvocationCount++;
            LastRequest = request;
            return handler(request);
        }

        public void Dispose()
        {
        }
    }

    private sealed class RecordingClipboardService(string? initialText = null) : IClipboardService
    {
        public int SetTextCallCount { get; private set; }

        public string? LastText { get; private set; } = initialText;

        public bool SetImagePng(ReadOnlySpan<byte> pngBytes) => true;

        public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes) => true;

        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;

        public bool SetText(string text)
        {
            SetTextCallCount++;
            LastText = text;
            return true;
        }

        public bool TryGetImage(out ClipboardImageData? imageData)
        {
            imageData = null;
            return false;
        }
    }

    private sealed class CountingOcrService(string text) : IOcrService
    {
        public int CallCount { get; private set; }

        public bool ShouldThrow { get; set; }

        public OcrAvailability GetAvailability() => new(true, "zh-Hans", null);

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (ShouldThrow)
            {
                throw new InvalidOperationException("Simulated OCR error");
            }

            OcrLine line = new(text, [new OcrWord(text, new PixelRect(0, 0, 10, 10))], new PixelRect(0, 0, 10, 10));
            return Task.FromResult(OcrRecognitionResult.Success("zh-Hans", [line]));
        }
    }
}
