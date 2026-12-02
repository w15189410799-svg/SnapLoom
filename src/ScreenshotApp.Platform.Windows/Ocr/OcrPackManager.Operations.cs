using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

public sealed partial class OcrPackManager
{
    private const int DirectorySwapMaxAttempts = 8;

    private async Task<long> DownloadAndVerifyEntryAsync(
        OcrPackFileEntry entry,
        string stagedPath,
        Action<long, long> onProgress,
        CancellationToken cancellationToken)
    {
        List<string> errors = [];

        for (int i = 0; i < entry.SourceUrls.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri sourceUrl = entry.SourceUrls[i];
            TryDeleteFileQuietly(stagedPath);

            try
            {
                long transferredBytes;
                if (entry.IsArchiveEntry)
                {
                    RemoteZipExtractionResult extracted = await RemoteZipEntryExtractor
                        .ExtractEntryToFileAsync(
                            _httpClient,
                            sourceUrl,
                            entry.ArchiveEntryPath!,
                            stagedPath,
                            entry.ExpectedSizeBytes,
                            onProgress,
                            cancellationToken)
                        .ConfigureAwait(false);
                    transferredBytes = extracted.CompressedBytesRead;
                }
                else
                {
                    transferredBytes = await DownloadDirectFileAsync(
                        sourceUrl, stagedPath, entry.ExpectedSizeBytes, onProgress, cancellationToken)
                        .ConfigureAwait(false);
                }

                (bool isValid, string? verifyError) = await OcrPackHashHelper
                    .VerifyFileAsync(stagedPath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                if (isValid)
                {
                    return transferredBytes;
                }

                TryDeleteFileQuietly(stagedPath);
                errors.Add($"{sourceUrl.Host}: {verifyError}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDeleteFileQuietly(stagedPath);
                throw;
            }
            catch (Exception ex)
            {
                TryDeleteFileQuietly(stagedPath);
                errors.Add($"{sourceUrl.Host}: {ex.Message}");
            }
        }

        throw new InvalidDataException($"下载或校验 {entry.FileName} 失败（{string.Join("；", errors)}）。");
    }

    private async Task<long> DownloadDirectFileAsync(
        Uri sourceUrl,
        string destinationPath,
        long expectedSizeBytes,
        Action<long, long> onProgress,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, sourceUrl);
        request.Headers.UserAgent.ParseAdd("SnapLoom/1.5.0");
        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is { } contentLength && contentLength != expectedSizeBytes)
        {
            throw new InvalidDataException(
                $"远端文件大小不匹配（期望 {expectedSizeBytes} 字节，响应声明 {contentLength} 字节）。");
        }

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using FileStream destination = new(
            destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536, useAsync: true);

        byte[] buffer = new byte[65536];
        long totalRead = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > expectedSizeBytes)
            {
                throw new InvalidDataException($"下载数据超出预期大小（上限 {expectedSizeBytes} 字节）。");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            onProgress(totalRead, expectedSizeBytes);
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        return totalRead;
    }

    private static async Task VerifyAllStagedFilesAsync(
        string stagingDir,
        IReadOnlyList<OcrPackFileEntry> entries,
        CancellationToken cancellationToken)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            OcrPackFileEntry entry = entries[i];
            string path = Path.Combine(stagingDir, entry.FileName);
            (bool isValid, string? error) = await OcrPackHashHelper
                .VerifyFileAsync(path, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                .ConfigureAwait(false);
            if (!isValid)
            {
                throw new InvalidDataException(error ?? $"离线包最终完整性校验失败：{entry.FileName}");
            }
        }
    }

    private async Task StopActiveWorkerSafeAsync(CancellationToken cancellationToken)
    {
        if (_stopActiveWorkerAsync is null)
        {
            return;
        }

        await _stopActiveWorkerAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task CommitStagingDirectoryAsync(
        string stagingDir,
        string packDir,
        string parentDir,
        CancellationToken cancellationToken)
    {
        string backupDir = Path.Combine(parentDir, $".backup-{Guid.NewGuid():N}");
        bool movedExistingToBackup = false;

        try
        {
            if (Directory.Exists(packDir))
            {
                await MoveDirectoryWithRetryAsync(packDir, backupDir, cancellationToken).ConfigureAwait(false);
                movedExistingToBackup = true;
            }

            await MoveDirectoryWithRetryAsync(stagingDir, packDir, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (movedExistingToBackup && !Directory.Exists(packDir) && Directory.Exists(backupDir))
            {
                try
                {
                    Directory.Move(backupDir, packDir);
                }
                catch
                {
                    // Best-effort rollback.
                }
            }

            throw;
        }

        if (movedExistingToBackup)
        {
            TryDeleteDirectoryQuietly(backupDir);
        }
    }

    private static async Task MoveDirectoryWithRetryAsync(
        string sourceDir,
        string destinationDir,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < DirectorySwapMaxAttempts; attempt++)
        {
            try
            {
                Directory.Move(sourceDir, destinationDir);
                return;
            }
            catch (Exception ex) when (
                attempt + 1 < DirectorySwapMaxAttempts &&
                (ex is IOException or UnauthorizedAccessException))
            {
                await Task.Delay(50 * (attempt + 1), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task DeleteDirectoryWithRetryAsync(string directoryPath, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < DirectorySwapMaxAttempts; attempt++)
        {
            if (!Directory.Exists(directoryPath))
            {
                return;
            }

            try
            {
                Directory.Delete(directoryPath, recursive: true);
                return;
            }
            catch (Exception ex) when (
                attempt + 1 < DirectorySwapMaxAttempts &&
                (ex is IOException or UnauthorizedAccessException))
            {
                await Task.Delay(50 * (attempt + 1), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using FileStream source = new(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: true);
        await using FileStream destination = new(
            destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536, useAsync: true);
        await source.CopyToAsync(destination, 65536, cancellationToken).ConfigureAwait(false);
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string ResolveParentDirectory(string packDir)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packDir));
        return Path.GetDirectoryName(trimmed)
            ?? throw new InvalidOperationException($"Cannot resolve parent directory for OCR pack path '{packDir}'.");
    }

    private static void TryDeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectoryQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
