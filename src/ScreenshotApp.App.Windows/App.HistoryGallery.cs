using System.Diagnostics;
using System.IO;
using System.Windows;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Pipeline;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V1.8.0 Phase 2 历史快搜浮窗单例懒创建、关窗零残留销毁与全链路复现桥接（零回环入库）。
/// </summary>
public partial class App
{
    private HistoryGalleryWindow? _historyWindow;
    private HistoryWindowBridge? _historyBridge;

    private void OpenHistoryGalleryWindow() => ShowOrActivateHistoryGallery();

    private void ShowOrActivateHistoryGallery()
    {
        if (_historyWindow is { IsLoaded: true })
        {
            if (_historyWindow.WindowState == WindowState.Minimized)
            {
                _historyWindow.WindowState = WindowState.Normal;
            }

            _ = _historyWindow.Activate();
            _historyWindow.FocusSearchBox();
            return;
        }

        _historyBridge = CreateHistoryWindowBridge();
        _historyWindow = new HistoryGalleryWindow(_historyBridge);
        _historyWindow.Closed += OnHistoryGalleryWindowClosed;
        _historyWindow.Show();
        _ = _historyWindow.Activate();
        _historyWindow.FocusSearchBox();
    }

    private void CloseHistoryGalleryWindowIfOpen()
    {
        if (_historyWindow is null)
        {
            return;
        }

        HistoryGalleryWindow window = _historyWindow;
        window.Closed -= OnHistoryGalleryWindowClosed;
        _historyWindow = null;
        _historyBridge = null;

        try
        {
            window.Close();
        }
        catch
        {
            // 退出阶段忽略已销毁窗口清理异常。
        }
    }

    private void OnHistoryGalleryWindowClosed(object? sender, EventArgs e)
    {
        if (sender is HistoryGalleryWindow window)
        {
            window.Closed -= OnHistoryGalleryWindowClosed;
        }

        _historyWindow = null;
        _historyBridge = null;
    }

    private void OnHistoryStateChanged()
    {
        _historyBridge?.NotifyStateChanged();
        _settingsBridge?.NotifyStateChanged();
    }

    /// <summary>
    /// 全局 Win32 F3 热键仲裁：当未处于热键录制、滚动长截图或截屏覆盖层会话，且历史快搜浮窗处于激活态时，
    /// 定向转发至历史浮窗执行选中项贴图（含防抖刷新与空选吞键防误贴剪贴板）。
    /// </summary>
    internal static bool TryDispatchGlobalPinHotkeyToHistoryGallery(
        bool isRecordingCaptureHotkey,
        bool isScrollingActive,
        bool isOverlayActive,
        HistoryGalleryWindow? historyWindow,
        bool? isWindowActiveOverrideForTesting = null)
    {
        if (isRecordingCaptureHotkey || isScrollingActive || isOverlayActive || historyWindow is null)
        {
            return false;
        }

        bool isActive = isWindowActiveOverrideForTesting ?? historyWindow.IsActive;
        return historyWindow.TryHandleGlobalPinHotkeyCore(isActive);
    }

    private HistoryWindowBridge CreateHistoryWindowBridge() => new()
    {
        QueryEntries = query => _historyStore?.Query(query) ?? [],
        GetStats = () => _historyStore?.GetStats() ?? new HistoryStats(0, 0, 0L),
        IsHistoryEnabled = () => _appConfig.History.Enabled,
        GetRemainingPauseDuration = () => _historyCoordinator?.GetRemainingPauseDuration() ?? TimeSpan.Zero,
        ReadThumbnailBytes = entry => _historyStore is null ? null : ReadHistoryThumbnailBytesCore(_historyStore, entry),
        ReadImageBytes = entry => _historyStore is null ? null : ReadHistoryImageBytesCore(_historyStore, entry),
        PauseHistoryFor15Minutes = () => _historyCoordinator?.PauseFor(HistoryCoordinator.DefaultPauseDuration),
        ResumeHistory = () => _historyCoordinator?.Resume(),
        SetPinned = (entryId, isPinned) =>
        {
            HistoryEntry? updated = _historyStore?.SetPinned(entryId, isPinned);
            if (updated is not null)
            {
                NotifySettingsWindowStateChanged();
            }

            return updated;
        },
        DeleteEntry = entryId =>
        {
            bool deleted = _historyStore?.DeleteEntry(entryId) == true;
            if (deleted)
            {
                NotifySettingsWindowStateChanged();
            }

            return deleted;
        },
        ClearAllHistory = () => _historyCoordinator?.ClearHistory(),
        CopyImage = CopyHistoryImageForGallery,
        SaveImage = SaveHistoryImageForGallery,
        QuickSaveImage = QuickSaveHistoryImageForGallery,
        PinImage = PinHistoryImageForGallery,
        EnqueueImage = EnqueueHistoryImageForGallery,
        BeautifyImage = BeautifyHistoryImageForGallery,
        GetEnabledSingleCustomActions = GetEnabledSingleCustomActions,
        RunCustomActionAsync = RunHistoryCustomActionForGalleryAsync,
        RecognizeAndSaveOcrAsync = (entry, ct) =>
            _historyStore is null
                ? Task.FromResult(new HistoryOcrOutcome(false, string.Empty, "历史存储尚未初始化"))
                : RecognizeAndSaveHistoryOcrAsyncCore(_historyStore, _ocrService, entry, ct),
        CopyText = CopyTextToClipboard,
        CopyFilePath = CopyHistoryFilePathForGallery,
        RevealInExplorer = RevealHistoryEntryInExplorer
    };

    private HistoryActionOutcome CopyHistoryImageForGallery(HistoryEntry entry, bool bypassHistory)
    {
        if (_clipboardService is null || !TryLoadHistoryImage(entry, out byte[] pngBytes, out CapturedImage? image))
        {
            return new HistoryActionOutcome(false, "原图不存在或无法读取");
        }

        bool copied = _clipboardService.SetImage(
            image!.GetPixelBytes(),
            image.Width,
            image.Height,
            image.Stride,
            pngBytes);

        if (!copied)
        {
            return new HistoryActionOutcome(false, "剪贴板被占用，请稍后重试");
        }

        if (!bypassHistory)
        {
            TryAutoSaveOnCopyIfEnabled(image, entry.SourceWindowTitle, reusablePngBytes: pngBytes, bypassHistory: false);
            RecordHistoryCapture(image, HistoryDeliveryKind.Clipboard, entry.SourceWindowTitle, entry.SourceProcessName, pngBytes);
        }

        return new HistoryActionOutcome(true, "已复制到剪贴板");
    }

    private HistoryActionOutcome SaveHistoryImageForGallery(HistoryEntry entry, bool bypassHistory)
    {
        if (ShouldRouteSaveAsToQuickSave(_appConfig.Export))
        {
            return QuickSaveHistoryImageForGallery(entry, bypassHistory);
        }

        if (!TryLoadHistoryImage(entry, out _, out CapturedImage? image))
        {
            return new HistoryActionOutcome(false, "原图不存在或无法读取");
        }

        try
        {
            if (!SaveImageWithDialog(image!, owner: _historyWindow, entry.SourceWindowTitle, out byte[]? savedPngBytes))
            {
                return new HistoryActionOutcome(false, string.Empty);
            }

            if (!bypassHistory)
            {
                RecordHistoryCapture(image!, HistoryDeliveryKind.FileSave, entry.SourceWindowTitle, entry.SourceProcessName, savedPngBytes);
            }

            return new HistoryActionOutcome(true, "已保存图像");
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            return new HistoryActionOutcome(false, $"保存失败：{ex.Message}");
        }
    }

    private HistoryActionOutcome QuickSaveHistoryImageForGallery(HistoryEntry entry, bool bypassHistory)
    {
        if (!TryLoadHistoryImage(entry, out _, out CapturedImage? image))
        {
            return new HistoryActionOutcome(false, "原图不存在或无法读取");
        }

        if (!QuickSaveImage(
            image!,
            entry.SourceWindowTitle,
            out byte[]? savedPngBytes,
            out string? savedPath,
            out string? errorMessage,
            showTrayBalloon: false))
        {
            return new HistoryActionOutcome(false, $"快速保存失败：{errorMessage ?? "未知错误"}");
        }

        if (!bypassHistory)
        {
            RecordHistoryCapture(image!, HistoryDeliveryKind.FileSave, entry.SourceWindowTitle, entry.SourceProcessName, savedPngBytes);
        }

        string fileName = string.IsNullOrWhiteSpace(savedPath) ? string.Empty : Path.GetFileName(savedPath);
        return new HistoryActionOutcome(
            true,
            string.IsNullOrEmpty(fileName) ? "已快速保存" : $"已快速保存：{fileName}");
    }

    private HistoryActionOutcome PinHistoryImageForGallery(HistoryEntry entry, bool bypassHistory)
    {
        if (_pinWindowManager is null || !TryLoadHistoryImage(entry, out byte[] pngBytes, out CapturedImage? image))
        {
            return new HistoryActionOutcome(false, "原图不存在或无法读取");
        }

        HistoryPinBinding binding = CreateHistoryReplayPinBinding(bypassHistory);
        _ = _pinWindowManager.PinFromClipboard(
            image!,
            sourceWindowTitle: entry.SourceWindowTitle,
            sourceProcessName: entry.SourceProcessName,
            historyBinding: binding);

        if (!bypassHistory)
        {
            RecordHistoryCapture(image!, HistoryDeliveryKind.Pin, entry.SourceWindowTitle, entry.SourceProcessName, pngBytes, pinBinding: binding);
        }

        return new HistoryActionOutcome(true, "已贴图到桌面");
    }

    private HistoryActionOutcome EnqueueHistoryImageForGallery(HistoryEntry entry, bool bypassHistory)
    {
        if (_queueDockManager is null || !TryLoadHistoryImage(entry, out byte[] pngBytes, out CapturedImage? image))
        {
            return new HistoryActionOutcome(false, "原图不存在或无法读取");
        }

        // 零二次 PNG 编码：直接透传磁盘原图 pngBytes 入队
        if (!_queueDockManager.TryEnqueue(image!, out StagingQueueItem? item, pngBytes) || item is null)
        {
            return new HistoryActionOutcome(false, $"连拍队列已满（上限 {_queueDockManager.MaxItems} 张）");
        }

        _mcpBridgeCoordinator?.RecordStagedCaptureMetadata(item.Id, entry.SourceWindowTitle, entry.RedactionCount);
        RecordQueueItemHistoryMetadata(
            item.Id,
            entry.SourceWindowTitle,
            entry.SourceProcessName,
            entry.RedactionCount,
            bypassHistory: bypassHistory);
        if (!bypassHistory)
        {
            RecordHistoryCapture(image!, HistoryDeliveryKind.Queue, entry.SourceWindowTitle, entry.SourceProcessName, pngBytes);
        }

        return new HistoryActionOutcome(true, $"已加入连拍队列（当前 {_queueDockManager.QueueCount} 张）");
    }

    private HistoryActionOutcome BeautifyHistoryImageForGallery(HistoryEntry entry, bool bypassHistory)
    {
        if (_pinWindowManager is null || !TryLoadHistoryImage(entry, out _, out CapturedImage? image))
        {
            return new HistoryActionOutcome(false, "原图不存在或无法读取");
        }

        HistoryPinBinding binding = CreateHistoryReplayPinBinding(bypassHistory);
        _ = _pinWindowManager.OpenBeautifyWindowForImage(
            image!,
            sourceWindowTitle: entry.SourceWindowTitle,
            sourceProcessName: entry.SourceProcessName,
            sourceHistoryBinding: binding,
            sourceRedactionCount: entry.RedactionCount);

        return new HistoryActionOutcome(true, "已打开美化出片预览");
    }

    private async Task<HistoryActionOutcome> RunHistoryCustomActionForGalleryAsync(
        HistoryEntry entry,
        CustomActionConfig action,
        bool bypassHistory,
        CancellationToken cancellationToken)
    {
        if (_customActionCoordinator is null || !TryLoadHistoryImage(entry, out byte[] pngBytes, out CapturedImage? image))
        {
            return new HistoryActionOutcome(false, "原图不存在或自定义动作不可用");
        }

        if (!bypassHistory)
        {
            RecordHistoryCapture(image!, HistoryDeliveryKind.CustomAction, entry.SourceWindowTitle, entry.SourceProcessName, pngBytes);
        }

        CustomActionDispatchResult result = await _customActionCoordinator.ExecuteOnSingleImageAsync(
            action,
            image!,
            sourceWindowTitle: entry.SourceWindowTitle,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        string message = result.Notice is not null
            ? $"{result.Notice.Title}：{result.Notice.Message}"
            : result.Succeeded ? "自定义动作执行完成" : "自定义动作执行失败";
        return new HistoryActionOutcome(result.Succeeded, message);
    }

    private HistoryActionOutcome CopyHistoryFilePathForGallery(HistoryEntry entry)
    {
        return CopyHistoryFilePathCore(_historyStore, entry, CopyTextToClipboard);
    }

    internal static HistoryActionOutcome CopyHistoryFilePathCore(
        DiskHistoryStore? store,
        HistoryEntry entry,
        Func<string, bool> copyText)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(copyText);

        if (store is null ||
            !store.TryGetImagePath(entry, out string fullPath) ||
            string.IsNullOrWhiteSpace(fullPath) ||
            !File.Exists(fullPath))
        {
            return new HistoryActionOutcome(false, "历史原图文件不存在");
        }

        return copyText(fullPath)
            ? new HistoryActionOutcome(true, "已复制文件路径")
            : new HistoryActionOutcome(false, "剪贴板被占用，请稍后重试");
    }

    private HistoryActionOutcome RevealHistoryEntryInExplorer(HistoryEntry entry)
    {
        if (_historyStore is null ||
            !_historyStore.TryGetImagePath(entry, out string fullPath) ||
            !File.Exists(fullPath))
        {
            return new HistoryActionOutcome(false, "历史原图文件不存在");
        }

        try
        {
            _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"")
            {
                UseShellExecute = true
            });
            return new HistoryActionOutcome(true, "已在资源管理器中定位文件");
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            return new HistoryActionOutcome(false, $"定位文件失败：{ex.Message}");
        }
    }

    private bool TryLoadHistoryImage(HistoryEntry entry, out byte[] pngBytes, out CapturedImage? image)
    {
        pngBytes = [];
        image = null;
        if (_historyStore is null)
        {
            return false;
        }

        byte[]? loaded = ReadHistoryImageBytesCore(_historyStore, entry);
        if (loaded is null || loaded.Length == 0)
        {
            return false;
        }

        CapturedImage? decoded = ImageCodec.DecodePng(loaded);
        if (decoded is null)
        {
            return false;
        }

        pngBytes = loaded;
        image = decoded;
        return true;
    }

    internal static HistoryPinBinding CreateHistoryReplayPinBinding(bool bypassHistory)
    {
        HistoryPinBinding binding = new();
        if (bypassHistory)
        {
            binding.MarkExcludedFromHistory();
        }

        return binding;
    }

    internal static byte[]? ReadHistoryThumbnailBytesCore(DiskHistoryStore store, HistoryEntry entry)
    {
        if (store.TryGetThumbnailPath(entry, out string thumbPath))
        {
            byte[]? thumbBytes = TryReadFileBytesNoLock(thumbPath);
            if (thumbBytes is { Length: > 0 })
            {
                return thumbBytes;
            }
        }

        return ReadHistoryImageBytesCore(store, entry);
    }

    internal static byte[]? ReadHistoryImageBytesCore(DiskHistoryStore store, HistoryEntry entry)
    {
        return store.TryGetImagePath(entry, out string imagePath)
            ? TryReadFileBytesNoLock(imagePath)
            : null;
    }

    internal static async Task<HistoryOcrOutcome> RecognizeAndSaveHistoryOcrAsyncCore(
        DiskHistoryStore store,
        IOcrService? ocrService,
        HistoryEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(entry);

        if (ocrService is null)
        {
            return new HistoryOcrOutcome(false, string.Empty, "离线 OCR 服务未就绪");
        }

        byte[]? pngBytes = await Task.Run(() => ReadHistoryImageBytesCore(store, entry), cancellationToken)
            .ConfigureAwait(false);
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return new HistoryOcrOutcome(false, string.Empty, "历史原图缺失，无法执行 OCR");
        }

        CapturedImage? image = ImageCodec.DecodePng(pngBytes);
        if (image is null)
        {
            return new HistoryOcrOutcome(false, string.Empty, "历史原图解码失败");
        }

        // 仅对磁盘上已烘焙的成图执行按需单张离线 OCR，绝不触发自动脱敏
        OcrImageInput input = new(image.Width, image.Height, image.Stride, image.GetPixelBytes().ToArray());
        OcrRecognitionResult result = await ocrService.RecognizeAsync(input, cancellationToken).ConfigureAwait(false);
        if (result.Status == OcrStatus.NoTextFound)
        {
            return new HistoryOcrOutcome(true, string.Empty, "未识别到可提取文字");
        }

        if (result.Status != OcrStatus.Success)
        {
            return new HistoryOcrOutcome(false, string.Empty, $"OCR 识别失败（{result.Status}）");
        }

        string formatted = OcrTextFormatter.Format(result);
        if (string.IsNullOrWhiteSpace(formatted))
        {
            return new HistoryOcrOutcome(true, string.Empty, "未识别到可提取文字");
        }

        HistoryEntry? updated = store.UpdateOcrText(entry.Id, formatted);
        return updated is null
            ? new HistoryOcrOutcome(false, formatted, "OCR 文字已识别，但历史条目已不存在")
            : new HistoryOcrOutcome(true, formatted, "已提取文字并写入搜索索引", updated);
    }

    private static byte[]? TryReadFileBytesNoLock(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? File.ReadAllBytes(filePath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
