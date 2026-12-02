using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

public sealed partial class OcrPackManager
{
    private async Task<OcrPackOperationResult> ImportLegacySinglePackFromDirectoryAsync(
        OcrPackDescriptor manifest,
        string sourceDirectory,
        IProgress<OcrPackTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            return new OcrPackOperationResult(false, ErrorMessage: "所选离线包目录不存在。", PackId: manifest.PackId);
        }

        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
        {
            return new OcrPackOperationResult(false, ErrorMessage: "已有离线包操作正在进行中，请稍候。", PackId: manifest.PackId);
        }

        string? stagingDir = null;
        try
        {
            string fullSourceDir = Path.GetFullPath(sourceDirectory.Trim());
            List<string> missing = [];
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                string fileName = manifest.Files[i].FileName;
                if (!File.Exists(Path.Combine(fullSourceDir, fileName)))
                {
                    missing.Add(fileName);
                }
            }

            if (missing.Count > 0)
            {
                return new OcrPackOperationResult(
                    false,
                    ErrorMessage: $"所选目录缺少必需离线包文件：{string.Join("、", missing)}。",
                    PackId: manifest.PackId);
            }

            string packDir = _packLocator.PackDirectory;
            string parentDir = ResolveParentDirectory(packDir);
            Directory.CreateDirectory(parentDir);

            stagingDir = Path.Combine(parentDir, $".staging-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            long totalBytes = manifest.TotalExpectedSizeBytes;
            long completedBytes = 0;

            for (int i = 0; i < manifest.Files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OcrPackFileEntry entry = manifest.Files[i];
                string sourcePath = Path.Combine(fullSourceDir, entry.FileName);
                string stagedPath = Path.Combine(stagingDir, entry.FileName);

                progress?.Report(new OcrPackTransferProgress(
                    i, manifest.Files.Count, completedBytes, totalBytes, entry.FileName, "Importing"));

                (bool sourceValid, string? sourceError) = await OcrPackHashHelper
                    .VerifyFileAsync(sourcePath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                if (!sourceValid)
                {
                    return new OcrPackOperationResult(false, ErrorMessage: sourceError ?? $"文件校验失败：{entry.FileName}", PackId: manifest.PackId);
                }

                await CopyFileAsync(sourcePath, stagedPath, cancellationToken).ConfigureAwait(false);
                completedBytes += entry.ExpectedSizeBytes;
                progress?.Report(new OcrPackTransferProgress(
                    i + 1, manifest.Files.Count, completedBytes, totalBytes, entry.FileName, "Importing"));
            }

            await VerifyAllStagedFilesAsync(stagingDir, manifest.Files, cancellationToken).ConfigureAwait(false);
            progress?.Report(new OcrPackTransferProgress(
                manifest.Files.Count, manifest.Files.Count, totalBytes, totalBytes, string.Empty, "Installing"));

            await StopActiveWorkerSafeAsync(cancellationToken).ConfigureAwait(false);
            await CommitStagingDirectoryAsync(stagingDir, packDir, parentDir, cancellationToken).ConfigureAwait(false);
            stagingDir = null;

            return new OcrPackOperationResult(
                Succeeded: true,
                PackDirectory: packDir,
                ReusedFileCount: manifest.Files.Count,
                DownloadedFileCount: 0,
                PackId: manifest.PackId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new OcrPackOperationResult(false, Cancelled: true, ErrorMessage: "已取消导入高精度离线包。", PackId: manifest.PackId);
        }
        catch (Exception ex)
        {
            return new OcrPackOperationResult(false, ErrorMessage: ex.Message, PackId: manifest.PackId);
        }
        finally
        {
            if (!string.IsNullOrEmpty(stagingDir))
            {
                TryDeleteDirectoryQuietly(stagingDir);
            }

            Volatile.Write(ref _operationInProgress, 0);
        }
    }

    private async Task<OcrPackOperationResult> UninstallLegacySinglePackAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
        {
            return new OcrPackOperationResult(false, ErrorMessage: "已有离线包操作正在进行中，请稍候。");
        }

        try
        {
            string packDir = _packLocator.PackDirectory;
            await StopActiveWorkerSafeAsync(cancellationToken).ConfigureAwait(false);

            if (!Directory.Exists(packDir))
            {
                return new OcrPackOperationResult(Succeeded: true, PackDirectory: packDir, PackId: _legacyManifest?.PackId);
            }

            await DeleteDirectoryWithRetryAsync(packDir, cancellationToken).ConfigureAwait(false);
            return new OcrPackOperationResult(Succeeded: true, PackDirectory: packDir, PackId: _legacyManifest?.PackId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new OcrPackOperationResult(false, Cancelled: true, ErrorMessage: "已取消卸载高精度离线包。", PackId: _legacyManifest?.PackId);
        }
        catch (Exception ex)
        {
            return new OcrPackOperationResult(false, ErrorMessage: $"卸载高精度离线包失败：{ex.Message}", PackId: _legacyManifest?.PackId);
        }
        finally
        {
            Volatile.Write(ref _operationInProgress, 0);
        }
    }
}
