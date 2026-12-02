using System.Diagnostics;
using System.IO;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Pipeline;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows.Pipeline;

/// <summary>
/// 自定义动作单次编排执行摘要（供队列胶囊、活贴图与单元测试直接观察结果）。
/// </summary>
public sealed record CustomActionDispatchResult(
    bool Succeeded,
    bool SkippedByDebounce,
    bool CopiedToClipboard,
    CustomActionFeedbackNotice? Notice,
    CustomActionExecutionResult? ExecutionResult = null);

/// <summary>
/// 自定义本地 CLI 后处理统一编排器：
/// - 负责单图原子落盘与队列保护窗口登记（防执行中途被 LRU 误删）；
/// - 按需懒执行离线 OCR（仅当配置引用 {ocr}/{ocr_file}/{meta_file} 时触发）；
/// - 同一动作防连点防抖；
/// - 执行成功后按需经原生 Win32 IClipboardService.SetText 写回（空 stdout 绝不覆盖原剪贴板）；
/// - 失败经非模态反馈回调呈现摘要，严禁弹模态 MessageBox。
/// </summary>
public sealed class CustomActionCoordinator : IDisposable
{
    public static readonly TimeSpan DefaultDebounceWindow = TimeSpan.FromMilliseconds(350);

    private readonly Func<PipelinePreferences> _preferencesProvider;
    private readonly IQueueImageStore _imageStore;
    private readonly StagingQueueController _stagingQueue;
    private readonly ICustomActionRunner _runner;
    private readonly IClipboardService _clipboardService;
    private readonly Func<string, bool>? _clipboardTextWriterOverride;
    private readonly IOcrService? _ocrService;
    private readonly Action<CustomActionFeedbackNotice>? _feedbackCallback;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _debounceWindow;
    private readonly string _tempContextDirectory;

    private readonly object _throttleLock = new();
    private readonly HashSet<string> _runningActionIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastFinishedTimestamps = new(StringComparer.OrdinalIgnoreCase);

    private long _singleShotSequence;
    private int _disposed;

    public CustomActionCoordinator(
        Func<PipelinePreferences> preferencesProvider,
        IQueueImageStore imageStore,
        StagingQueueController stagingQueue,
        ICustomActionRunner runner,
        IClipboardService clipboardService,
        IOcrService? ocrService = null,
        Action<CustomActionFeedbackNotice>? feedbackCallback = null,
        TimeProvider? timeProvider = null,
        TimeSpan? debounceWindow = null,
        string? tempContextDirectory = null,
        Func<string, bool>? clipboardTextWriterOverride = null)
    {
        ArgumentNullException.ThrowIfNull(preferencesProvider);
        ArgumentNullException.ThrowIfNull(imageStore);
        ArgumentNullException.ThrowIfNull(stagingQueue);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(clipboardService);

        _preferencesProvider = preferencesProvider;
        _imageStore = imageStore;
        _stagingQueue = stagingQueue;
        _runner = runner;
        _clipboardService = clipboardService;
        _clipboardTextWriterOverride = clipboardTextWriterOverride;
        _ocrService = ocrService;
        _feedbackCallback = feedbackCallback;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _debounceWindow = debounceWindow ?? DefaultDebounceWindow;
        _tempContextDirectory = string.IsNullOrWhiteSpace(tempContextDirectory)
            ? Path.Combine(Path.GetTempPath(), "SnapLoom", "actions")
            : Path.GetFullPath(tempContextDirectory);
    }

    public IReadOnlyList<CustomActionConfig> GetEnabledActions(CustomActionTargetScope scope)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return [];
        }

        PipelinePreferences preferences = _preferencesProvider() ?? new PipelinePreferences();
        return preferences.GetEnabledActionsFor(scope);
    }

    public bool HasEnabledActions(CustomActionTargetScope scope)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        PipelinePreferences preferences = _preferencesProvider() ?? new PipelinePreferences();
        return preferences.HasEnabledActionsFor(scope);
    }

    public async Task<CustomActionDispatchResult> ExecuteOnSingleImageAsync(
        CustomActionConfig action,
        CapturedImage image,
        string? sourceWindowTitle = null,
        Action<CustomActionFeedbackNotice>? localFeedback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(image);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return new CustomActionDispatchResult(false, false, false, null);
        }

        if (!TryAcquireActionSlot(action, out CustomActionFeedbackNotice? throttleNotice))
        {
            if (throttleNotice is not null)
            {
                PublishFeedback(throttleNotice, localFeedback);
            }

            return new CustomActionDispatchResult(false, SkippedByDebounce: true, false, throttleNotice);
        }

        string actionKey = ResolveActionKey(action);
        try
        {
            CustomActionValidationResult validation = CustomActionValidator.Validate(action);
            if (!validation.IsValid)
            {
                CustomActionFeedbackNotice invalidNotice = new(
                    Title: $"动作「{SafeName(action)}」配置无效",
                    Message: validation.FirstErrorMessage ?? "动作配置未通过校验。",
                    Icon: TrayBalloonIcon.Warning,
                    IsError: true);
                PublishFeedback(invalidNotice, localFeedback);
                return new CustomActionDispatchResult(false, false, false, invalidNotice);
            }

            DateTimeOffset capturedAt = _timeProvider.GetUtcNow();
            long seq = Interlocked.Increment(ref _singleShotSequence);
            string savedPath;
            try
            {
                byte[] pngBytes = ImageCodec.EncodePng(image);
                savedPath = _imageStore.SavePng(pngBytes, capturedAt, seq, Guid.NewGuid());
                _stagingQueue.MarkFilesDelivered([savedPath]);
            }
            catch (Exception ex)
            {
                CustomActionFeedbackNotice ioNotice = new(
                    Title: $"动作「{SafeName(action)}」准备失败",
                    Message: $"临时图片落盘失败：{ex.Message}",
                    Icon: TrayBalloonIcon.Error,
                    IsError: true);
                PublishFeedback(ioNotice, localFeedback);
                return new CustomActionDispatchResult(false, false, false, ioNotice);
            }

            string ocrText = string.Empty;
            if (CustomActionPlaceholders.RequiresOcr(action))
            {
                ocrText = await TryRecognizeOcrTextAsync(image, cancellationToken).ConfigureAwait(false);
            }

            return await ExecuteBuiltActionAsync(
                action,
                files: [savedPath],
                width: image.Width,
                height: image.Height,
                sourceWindowTitle: sourceWindowTitle,
                ocrText: ocrText,
                capturedAt: capturedAt,
                mode: CustomActionExecutionMode.Single,
                localFeedback: localFeedback,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseActionSlot(actionKey);
        }
    }

    public async Task<CustomActionDispatchResult> ExecuteOnQueueAsync(
        CustomActionConfig action,
        string? sourceWindowTitle = null,
        Action<CustomActionFeedbackNotice>? localFeedback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return new CustomActionDispatchResult(false, false, false, null);
        }

        if (!TryAcquireActionSlot(action, out CustomActionFeedbackNotice? throttleNotice))
        {
            if (throttleNotice is not null)
            {
                PublishFeedback(throttleNotice, localFeedback);
            }

            return new CustomActionDispatchResult(false, SkippedByDebounce: true, false, throttleNotice);
        }

        string actionKey = ResolveActionKey(action);
        try
        {
            CustomActionValidationResult validation = CustomActionValidator.Validate(action);
            if (!validation.IsValid)
            {
                CustomActionFeedbackNotice invalidNotice = new(
                    Title: $"动作「{SafeName(action)}」配置无效",
                    Message: validation.FirstErrorMessage ?? "动作配置未通过校验。",
                    Icon: TrayBalloonIcon.Warning,
                    IsError: true);
                PublishFeedback(invalidNotice, localFeedback);
                return new CustomActionDispatchResult(false, false, false, invalidNotice);
            }

            IReadOnlyList<StagingQueueItem> snapshot = _stagingQueue.GetItemsSnapshot();
            List<StagingQueueItem> validItems = new(snapshot.Count);
            List<string> filePaths = new(snapshot.Count);
            for (int i = 0; i < snapshot.Count; i++)
            {
                StagingQueueItem item = snapshot[i];
                if (_imageStore.Exists(item.FilePath))
                {
                    validItems.Add(item);
                    filePaths.Add(item.FilePath);
                }
            }

            if (validItems.Count == 0)
            {
                CustomActionFeedbackNotice emptyNotice = new(
                    Title: $"动作「{SafeName(action)}」跳过",
                    Message: "连拍队列中没有可用的本地截图文件。",
                    Icon: TrayBalloonIcon.Info,
                    IsError: true);
                PublishFeedback(emptyNotice, localFeedback);
                return new CustomActionDispatchResult(false, false, false, emptyNotice);
            }

            _stagingQueue.MarkFilesDelivered(filePaths);

            StagingQueueItem first = validItems[0];
            string ocrText = string.Empty;
            if (CustomActionPlaceholders.RequiresOcr(action))
            {
                byte[]? firstBytes = _imageStore.TryReadPngBytes(first.FilePath);
                CapturedImage? decoded = firstBytes is { Length: > 0 } ? ImageCodec.DecodePng(firstBytes) : null;
                if (decoded is not null)
                {
                    ocrText = await TryRecognizeOcrTextAsync(decoded, cancellationToken).ConfigureAwait(false);
                }
            }

            return await ExecuteBuiltActionAsync(
                action,
                files: filePaths,
                width: first.Width,
                height: first.Height,
                sourceWindowTitle: sourceWindowTitle,
                ocrText: ocrText,
                capturedAt: first.CapturedAt,
                mode: CustomActionExecutionMode.Queue,
                localFeedback: localFeedback,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseActionSlot(actionKey);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _runner.Dispose();
    }

    private async Task<CustomActionDispatchResult> ExecuteBuiltActionAsync(
        CustomActionConfig action,
        IReadOnlyList<string> files,
        int width,
        int height,
        string? sourceWindowTitle,
        string ocrText,
        DateTimeOffset capturedAt,
        CustomActionExecutionMode mode,
        Action<CustomActionFeedbackNotice>? localFeedback,
        CancellationToken cancellationToken)
    {
        string tokenId = Guid.NewGuid().ToString("N");
        string? ocrFilePath = CustomActionPlaceholders.RequiresOcrFile(action)
            ? Path.Combine(_tempContextDirectory, $"ocr_{tokenId}.txt")
            : null;
        string? metaFilePath = CustomActionPlaceholders.RequiresMetaFile(action)
            ? Path.Combine(_tempContextDirectory, $"meta_{tokenId}.json")
            : null;

        CustomActionBuildResult buildResult = CustomActionCommandBuilder.Build(action, new CustomActionContext
        {
            Files = files,
            Width = width,
            Height = height,
            SourceWindowTitle = sourceWindowTitle,
            OcrText = ocrText,
            CapturedAt = capturedAt,
            Mode = mode,
            OcrFilePath = ocrFilePath,
            MetaFilePath = metaFilePath
        });

        if (!buildResult.Succeeded || buildResult.Request is null)
        {
            CustomActionFeedbackNotice buildErrorNotice = new(
                Title: $"动作「{SafeName(action)}」被拦截",
                Message: buildResult.ErrorMessage ?? "动作命令构建失败。",
                Icon: TrayBalloonIcon.Warning,
                IsError: true);
            PublishFeedback(buildErrorNotice, localFeedback);
            return new CustomActionDispatchResult(false, false, false, buildErrorNotice);
        }

        CustomActionExecutionResult executionResult = await _runner
            .RunAsync(buildResult.Request, cancellationToken)
            .ConfigureAwait(false);

        if (!executionResult.Succeeded)
        {
            CustomActionFeedbackNotice failureNotice = CustomActionFeedbackFormatter.FormatFailureNotice(action, executionResult);
            PublishFeedback(failureNotice, localFeedback);
            return new CustomActionDispatchResult(false, false, false, failureNotice, executionResult);
        }

        bool copiedToClipboard = false;
        bool clipboardWriteFailed = false;

        if (action.CopyStdoutToClipboard)
        {
            string payload = action.TrimTrailingNewlines
                ? executionResult.StandardOutput.TrimEnd('\r', '\n')
                : executionResult.StandardOutput;

            // 空 stdout 绝不覆盖用户原剪贴板内容。
            if (payload.Length > 0)
            {
                try
                {
                    copiedToClipboard = _clipboardTextWriterOverride is not null
                        ? _clipboardTextWriterOverride(payload)
                        : _clipboardService.SetText(payload);
                    clipboardWriteFailed = !copiedToClipboard;
                }
                catch (ObjectDisposedException)
                {
                    return new CustomActionDispatchResult(false, false, false, null, executionResult);
                }
            }
        }

        CustomActionFeedbackNotice successNotice = CustomActionFeedbackFormatter.FormatSuccessNotice(
            action.Name,
            copiedToClipboard,
            clipboardWriteFailed,
            executionResult.StandardOutputTruncated);
        PublishFeedback(successNotice, localFeedback);
        return new CustomActionDispatchResult(!clipboardWriteFailed, false, copiedToClipboard, successNotice, executionResult);
    }

    private async Task<string> TryRecognizeOcrTextAsync(CapturedImage image, CancellationToken cancellationToken)
    {
        if (_ocrService is null)
        {
            return string.Empty;
        }

        try
        {
            OcrImageInput input = new(image.Width, image.Height, image.Stride, image.GetPixelBytes().ToArray());
            OcrRecognitionResult result = await _ocrService.RecognizeAsync(input, cancellationToken).ConfigureAwait(false);
            if (result.Status != OcrStatus.Success)
            {
                return string.Empty;
            }

            return OcrTextFormatter.Format(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomActions] Lazy OCR degraded gracefully: {ex.Message}");
            return string.Empty;
        }
    }

    private bool TryAcquireActionSlot(CustomActionConfig action, out CustomActionFeedbackNotice? throttleNotice)
    {
        throttleNotice = null;
        string key = ResolveActionKey(action);
        long now = _timeProvider.GetTimestamp();

        lock (_throttleLock)
        {
            if (_runningActionIds.Contains(key))
            {
                throttleNotice = new CustomActionFeedbackNotice(
                    Title: $"动作「{SafeName(action)}」正在执行",
                    Message: "同一动作正在后台运行中，请稍候完成。",
                    Icon: TrayBalloonIcon.Info,
                    IsError: false);
                return false;
            }

            if (_debounceWindow > TimeSpan.Zero &&
                _lastFinishedTimestamps.TryGetValue(key, out long lastFinished) &&
                _timeProvider.GetElapsedTime(lastFinished, now) < _debounceWindow)
            {
                return false;
            }

            _ = _runningActionIds.Add(key);
            return true;
        }
    }

    private void ReleaseActionSlot(string actionKey)
    {
        long now = _timeProvider.GetTimestamp();
        lock (_throttleLock)
        {
            _ = _runningActionIds.Remove(actionKey);
            _lastFinishedTimestamps[actionKey] = now;
        }
    }

    private void PublishFeedback(
        CustomActionFeedbackNotice notice,
        Action<CustomActionFeedbackNotice>? localFeedback)
    {
        try
        {
            localFeedback?.Invoke(notice);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomActions] Local feedback handler failed: {ex.Message}");
        }

        try
        {
            _feedbackCallback?.Invoke(notice);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomActions] Global feedback handler failed: {ex.Message}");
        }
    }

    private static string ResolveActionKey(CustomActionConfig action)
    {
        return !string.IsNullOrWhiteSpace(action.Id)
            ? action.Id.Trim()
            : $"{action.Name}|{action.Executable}";
    }

    private static string SafeName(CustomActionConfig action)
    {
        return string.IsNullOrWhiteSpace(action.Name) ? "自定义动作" : action.Name.Trim();
    }
}
