using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Queue;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

internal sealed record ImageExportResult(
    bool Succeeded,
    string? FilePath,
    ExportImageFormat ActualFormat,
    byte[]? PreEncodedPngBytes,
    string? ErrorMessage = null);

/// <summary>
/// V1.9.0 Phase 3 统一多格式另存为（PNG / JPEG / 有损 WebP）、Ctrl+Shift+S 静默快速保存与复制自动归档编排。
/// 历史库原图无损隔离红线：仅实际编码为 PNG 时复用编码字节；JPEG / WebP 导出恒向历史库传 null 迫使其独立保存无损 PNG。
/// </summary>
public partial class App
{
    internal static byte[]? ResolveHistoryPreEncodedPngBytes(ExportImageFormat actualFormat, byte[] encodedBytes)
    {
        ArgumentNullException.ThrowIfNull(encodedBytes);
        return actualFormat == ExportImageFormat.Png ? encodedBytes : null;
    }

    internal static bool ShouldRouteSaveAsToQuickSave(ExportPreferences? preferences)
    {
        return preferences is { DefaultSaveToQuickSaveDirectory: true };
    }

    internal static ImageExportResult ExecuteSaveSelectionCore(
        SelectionOutcomeKind outcome,
        CapturedImage image,
        ExportPreferences? preferences,
        string? lastSaveDirectory,
        string? sourceWindowTitle,
        DateTimeOffset timestamp,
        Func<CapturedImage, string?, ImageExportResult> saveWithDialogFallback,
        string? myPicturesDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(saveWithDialogFallback);

        bool useQuickSave = outcome == SelectionOutcomeKind.QuickSave ||
            (outcome == SelectionOutcomeKind.SaveAsPng && ShouldRouteSaveAsToQuickSave(preferences));
        if (useQuickSave)
        {
            return QuickSaveImageCore(
                image,
                preferences,
                lastSaveDirectory,
                sourceWindowTitle,
                timestamp,
                myPicturesDirectoryOverride: myPicturesDirectoryOverride);
        }

        return saveWithDialogFallback(image, sourceWindowTitle);
    }

    internal static bool ShouldTriggerAutoSaveOnCopy(
        ExportPreferences? preferences,
        bool copySucceeded,
        bool bypassHistory)
    {
        if (!copySucceeded || bypassHistory || preferences is null)
        {
            return false;
        }

        return preferences.AutoSaveOnCopy;
    }

    internal static string ResolveQuickSaveDirectory(
        ExportPreferences? preferences,
        string? lastSaveDirectory,
        string? myPicturesDirectoryOverride = null)
    {
        ExportPreferences normalized = (preferences ?? new ExportPreferences()).Normalize();
        if (!string.IsNullOrWhiteSpace(normalized.QuickSaveDirectory))
        {
            return normalized.QuickSaveDirectory;
        }

        string? safeLastSaveDir = ExportPreferences.NormalizeQuickSaveDirectory(lastSaveDirectory);
        if (!string.IsNullOrWhiteSpace(safeLastSaveDir))
        {
            return safeLastSaveDir;
        }

        string? pictures = ExportPreferences.NormalizeQuickSaveDirectory(myPicturesDirectoryOverride)
            ?? ExportPreferences.NormalizeQuickSaveDirectory(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))
            ?? ExportPreferences.NormalizeQuickSaveDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
            ?? ExportPreferences.NormalizeQuickSaveDirectory(Path.GetTempPath())
            ?? Path.GetFullPath(".");

        return Path.Combine(pictures, "SnapLoom");
    }

    internal static bool TryPrepareOpenDirectoryStartInfo(
        string? rawDirectory,
        out ProcessStartInfo? startInfo,
        out string? normalizedFullPath,
        out string? errorMessage,
        bool createIfMissing = true)
    {
        startInfo = null;
        normalizedFullPath = null;
        errorMessage = null;

        string? validated = ExportPreferences.NormalizeQuickSaveDirectory(rawDirectory);
        if (string.IsNullOrWhiteSpace(validated))
        {
            errorMessage = "快速保存目录必须为有效的完整绝对路径。";
            return false;
        }

        string fullPath = Path.GetFullPath(validated);
        if (File.Exists(fullPath))
        {
            errorMessage = $"目标路径指向已有文件而非目录：{fullPath}";
            return false;
        }

        if (createIfMissing)
        {
            Directory.CreateDirectory(fullPath);
        }

        if (!Directory.Exists(fullPath))
        {
            errorMessage = $"目录不存在：{fullPath}";
            return false;
        }

        string explorerPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "explorer.exe");
        ProcessStartInfo psi = new()
        {
            FileName = File.Exists(explorerPath) ? explorerPath : "explorer.exe",
            UseShellExecute = false
        };
        psi.ArgumentList.Add(fullPath);

        startInfo = psi;
        normalizedFullPath = fullPath;
        return true;
    }

    internal static ImageExportResult ExportImageToPathCore(
        CapturedImage image,
        string targetFilePath,
        ExportImageFormat actualFormat,
        int lossyQuality)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFilePath);

        ExportImageFormat safeFormat = Enum.IsDefined(actualFormat) ? actualFormat : ExportImageFormat.Png;
        byte[] encodedBytes = ImageExporter.Encode(image, safeFormat, lossyQuality);
        string? directory = Path.GetDirectoryName(targetFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(targetFilePath, encodedBytes);
        byte[]? historyPngBytes = ResolveHistoryPreEncodedPngBytes(safeFormat, encodedBytes);
        return new ImageExportResult(true, targetFilePath, safeFormat, historyPngBytes);
    }

    internal static ImageExportResult QuickSaveImageCore(
        CapturedImage image,
        ExportPreferences? preferences,
        string? lastSaveDirectory,
        string? sourceWindowTitle,
        DateTimeOffset timestamp,
        byte[]? reusablePngBytes = null,
        string? myPicturesDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(image);

        ExportPreferences normalized = (preferences ?? new ExportPreferences()).Normalize();
        ExportImageFormat format = normalized.DefaultFormat;
        string targetDir = ResolveQuickSaveDirectory(normalized, lastSaveDirectory, myPicturesDirectoryOverride);
        string fileName = ExportFileNameTemplate.FormatFileName(
            normalized.FileNameTemplate,
            format,
            timestamp,
            image.Width,
            image.Height,
            sourceWindowTitle);

        byte[] payload = format == ExportImageFormat.Png && reusablePngBytes is { Length: > 0 }
            ? reusablePngBytes
            : ImageExporter.Encode(image, format, normalized.GetEffectiveQuality(format));

        ExportWriteResult writeResult = ExportFileWriter.WriteUnique(targetDir, fileName, payload, format);
        byte[]? historyPngBytes = ResolveHistoryPreEncodedPngBytes(format, payload);
        return new ImageExportResult(true, writeResult.FilePath, format, historyPngBytes);
    }

    internal static QueueBatchSaveResult BatchQuickSaveQueueCore(
        IReadOnlyList<StagingQueueItem> items,
        IQueueImageStore imageStore,
        ExportPreferences? preferences,
        string? lastSaveDirectory,
        DateTimeOffset timestamp,
        string? sourceWindowTitle = null,
        string? myPicturesDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(imageStore);

        ExportPreferences normalized = (preferences ?? new ExportPreferences()).Normalize();
        ExportImageFormat format = normalized.DefaultFormat;
        int effectiveQuality = normalized.GetEffectiveQuality(format);
        string targetDir = ResolveQuickSaveDirectory(normalized, lastSaveDirectory, myPicturesDirectoryOverride);

        if (items.Count == 0)
        {
            return new QueueBatchSaveResult(false, 0, targetDir, "当前连拍队列为空，无法保存。", []);
        }

        List<string> savedPaths = new(items.Count);
        int failedCount = 0;
        string? firstError = null;

        for (int i = 0; i < items.Count; i++)
        {
            StagingQueueItem item = items[i];
            try
            {
                byte[]? pngBytes = imageStore.TryReadPngBytes(item.FilePath);
                if (pngBytes is null || pngBytes.Length == 0)
                {
                    failedCount++;
                    firstError ??= $"第 {i + 1} 张缓存图片不存在或无法读取";
                    continue;
                }

                CapturedImage? decoded = ImageCodec.DecodePng(pngBytes);
                if (decoded is null)
                {
                    failedCount++;
                    firstError ??= $"第 {i + 1} 张缓存图片解码失败";
                    continue;
                }

                string fileName = ExportFileNameTemplate.FormatFileName(
                    normalized.FileNameTemplate,
                    format,
                    timestamp,
                    decoded.Width,
                    decoded.Height,
                    sourceWindowTitle);

                byte[] payload = format == ExportImageFormat.Png
                    ? pngBytes
                    : ImageExporter.Encode(decoded, format, effectiveQuality);

                ExportWriteResult writeResult = ExportFileWriter.WriteUnique(targetDir, fileName, payload, format);
                savedPaths.Add(writeResult.FilePath);
            }
            catch (Exception ex)
            {
                failedCount++;
                firstError ??= ex.Message;
            }
        }

        if (failedCount == 0)
        {
            return new QueueBatchSaveResult(
                Succeeded: true,
                SavedCount: savedPaths.Count,
                TargetDirectory: targetDir,
                Message: $"已保存 {savedPaths.Count} 张图片至 {targetDir}",
                SavedFilePaths: savedPaths);
        }

        if (savedPaths.Count > 0)
        {
            return new QueueBatchSaveResult(
                Succeeded: false,
                SavedCount: savedPaths.Count,
                TargetDirectory: targetDir,
                Message: $"部分保存失败：已保存 {savedPaths.Count}/{items.Count} 张至 {targetDir}，{failedCount} 张读取或写入失败",
                SavedFilePaths: savedPaths);
        }

        return new QueueBatchSaveResult(
            Succeeded: false,
            SavedCount: 0,
            TargetDirectory: targetDir,
            Message: $"批量保存失败：{firstError ?? "无法读取队列缓存图片"}",
            SavedFilePaths: []);
    }

    internal static ImageExportResult TryAutoSaveOnCopyCore(
        CapturedImage image,
        ExportPreferences? preferences,
        string? lastSaveDirectory,
        string? sourceWindowTitle,
        bool copySucceeded,
        bool bypassHistory,
        DateTimeOffset timestamp,
        byte[]? reusablePngBytes = null,
        string? myPicturesDirectoryOverride = null)
    {
        if (!ShouldTriggerAutoSaveOnCopy(preferences, copySucceeded, bypassHistory))
        {
            return new ImageExportResult(false, null, ExportImageFormat.Png, null);
        }

        try
        {
            return QuickSaveImageCore(
                image,
                preferences,
                lastSaveDirectory,
                sourceWindowTitle,
                timestamp,
                reusablePngBytes,
                myPicturesDirectoryOverride);
        }
        catch (Exception ex)
        {
            return new ImageExportResult(
                false,
                null,
                preferences?.DefaultFormat ?? ExportImageFormat.Png,
                null,
                ex.Message);
        }
    }

    private void SaveImageFromWindow(CapturedImage image, Window? owner)
    {
        _ = SaveImageFromWindowWithResult(image, owner);
    }

    private bool SaveImageFromWindowWithResult(CapturedImage image, Window? owner)
    {
        if (ShouldRouteSaveAsToQuickSave(_appConfig.Export))
        {
            return QuickSaveImageFromWindow(image, owner);
        }

        string? sourceWindowTitle = ResolveSourceWindowTitleFromOwner(owner);
        if (!SaveImageWithDialog(image, owner, sourceWindowTitle, out byte[]? savedPngBytes))
        {
            return false;
        }

        RecordWindowFileSaveForHistory(owner, image, savedPngBytes);
        return true;
    }

    private bool QuickSaveImageFromWindow(CapturedImage image, Window? owner)
    {
        string? sourceWindowTitle = ResolveSourceWindowTitleFromOwner(owner);
        if (!QuickSaveImage(image, sourceWindowTitle, out byte[]? savedPngBytes, out _, out _, showTrayBalloon: true))
        {
            return false;
        }

        RecordWindowFileSaveForHistory(owner, image, savedPngBytes);
        return true;
    }

    private bool SaveImageWithDialog(
        CapturedImage image,
        Window? owner,
        string? sourceWindowTitle,
        out byte[]? savedPngBytes)
    {
        savedPngBytes = null;
        ExportPreferences prefs = _appConfig.Export.Normalize();
        string initialDir = ResolveSaveDialogInitialDirectory(prefs);
        string defaultFileName = ExportFileNameTemplate.FormatFileName(
            prefs.FileNameTemplate,
            prefs.DefaultFormat,
            DateTimeOffset.Now,
            image.Width,
            image.Height,
            sourceWindowTitle);

        SaveFileDialog dialog = new()
        {
            Title = "保存截图",
            Filter = ImageExporter.SaveDialogFilter,
            FilterIndex = ImageExporter.GetSaveDialogFilterIndex(prefs.DefaultFormat),
            DefaultExt = ImageExporter.GetDefaultExtension(prefs.DefaultFormat),
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaultFileName,
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : string.Empty
        };

        bool? result = owner is { IsVisible: true }
            ? dialog.ShowDialog(owner)
            : dialog.ShowDialog();

        if (result != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return false;
        }

        ExportImageFormat actualFormat = ImageExporter.ResolveFormatFromDialog(
            dialog.FileName,
            dialog.FilterIndex,
            prefs.DefaultFormat);
        ImageExportResult exportResult = ExportImageToPathCore(
            image,
            dialog.FileName,
            actualFormat,
            prefs.GetEffectiveQuality(actualFormat));
        savedPngBytes = exportResult.PreEncodedPngBytes;

        string? directory = Path.GetDirectoryName(dialog.FileName);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            _lastSaveDirectory = directory;
            PersistLastSaveDirectory(directory);
        }

        _trayIcon?.ShowBalloonTip(
            "截图已保存",
            $"{Path.GetFileName(dialog.FileName)} ({ImageExporter.GetFormatDisplayName(actualFormat)})",
            TrayBalloonIcon.Info);
        return true;
    }

    private bool QuickSaveImage(
        CapturedImage image,
        string? sourceWindowTitle,
        out byte[]? savedPngBytes,
        out string? savedFilePath,
        out string? errorMessage,
        bool showTrayBalloon = true)
    {
        savedPngBytes = null;
        savedFilePath = null;
        errorMessage = null;

        try
        {
            ImageExportResult result = QuickSaveImageCore(
                image,
                _appConfig.Export,
                _lastSaveDirectory,
                sourceWindowTitle,
                DateTimeOffset.Now);
            savedPngBytes = result.PreEncodedPngBytes;
            savedFilePath = result.FilePath;

            if (showTrayBalloon && !string.IsNullOrWhiteSpace(result.FilePath))
            {
                _trayIcon?.ShowBalloonTip(
                    "已快速保存",
                    $"{Path.GetFileName(result.FilePath)} ({ImageExporter.GetFormatDisplayName(result.ActualFormat)})",
                    TrayBalloonIcon.Info);
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            HandleBackgroundCallbackError(ex);
            if (showTrayBalloon)
            {
                _trayIcon?.ShowBalloonTip("快速保存失败", ex.Message, TrayBalloonIcon.Warning);
            }

            return false;
        }
    }

    private void TryAutoSaveOnCopyIfEnabled(
        CapturedImage image,
        string? sourceWindowTitle,
        byte[]? reusablePngBytes = null,
        bool bypassHistory = false)
    {
        ImageExportResult result = TryAutoSaveOnCopyCore(
            image,
            _appConfig.Export,
            _lastSaveDirectory,
            sourceWindowTitle,
            copySucceeded: true,
            bypassHistory: bypassHistory,
            timestamp: DateTimeOffset.Now,
            reusablePngBytes: reusablePngBytes);

        if (!result.Succeeded && !string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            Debug.WriteLine($"[Export] AutoSaveOnCopy failed (clipboard copy unaffected): {result.ErrorMessage}");
            ShowTrayBalloonSafe(
                "自动保存失败（已成功复制）",
                result.ErrorMessage,
                TrayBalloonIcon.Warning);
        }
    }

    private void RecordWindowFileSaveForHistory(Window? owner, CapturedImage image, byte[]? savedPngBytes)
    {
        if (owner is PinWindow pinWindow)
        {
            RecordPinSecondaryDeliveryForHistory(
                pinWindow,
                image,
                HistoryDeliveryKind.FileSave,
                pinWindow.CountCurrentRedactions(),
                preEncodedPngBytes: savedPngBytes);
        }
        else if (owner is BeautifyPreviewWindow beautifyWindow)
        {
            RecordBeautifyDeliveryForHistory(
                beautifyWindow.SourceWindowTitle,
                beautifyWindow.SourceProcessName,
                beautifyWindow.SourceHistoryBinding,
                image,
                HistoryDeliveryKind.Beautify | HistoryDeliveryKind.FileSave,
                preEncodedPngBytes: savedPngBytes,
                redactionCount: beautifyWindow.SourceRedactionCount);
        }
    }

    private string ResolveSaveDialogInitialDirectory(ExportPreferences prefs)
    {
        string? safeLastSaveDir = ExportPreferences.NormalizeQuickSaveDirectory(_lastSaveDirectory);
        if (!string.IsNullOrWhiteSpace(safeLastSaveDir) && Directory.Exists(safeLastSaveDir))
        {
            return safeLastSaveDir;
        }

        if (!string.IsNullOrWhiteSpace(prefs.QuickSaveDirectory) && Directory.Exists(prefs.QuickSaveDirectory))
        {
            return prefs.QuickSaveDirectory;
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    }

    private static string? ResolveSourceWindowTitleFromOwner(Window? owner)
    {
        return owner switch
        {
            PinWindow pin => pin.SourceWindowTitle,
            BeautifyPreviewWindow beautify => beautify.SourceWindowTitle,
            PinCompareWindow compare => compare.SourceWindowTitle,
            _ => null
        };
    }
}
