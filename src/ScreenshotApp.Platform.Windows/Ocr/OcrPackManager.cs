using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 高精度离线 OCR 多语模型包原子管理器（下载 / 校验修复 / 本地目录导入 / 安全卸载）：
/// - 支持共享运行时（runtime\）零流量复用与多语包（packs\&lt;packId&gt;\）独立原子安装卸载；
/// - 全部文件先落入同盘符临时目录 .staging-&lt;guid&gt; 并强制执行精确字节大小 + SHA-256 校验；
/// - 替换或卸载前先调用停机回调关闭存活 OcrWorker 释放 onnxruntime.dll 文件锁；
/// - 使用备份目录 + Directory.Move 原子切换，任何失败/取消/校验异常立即回滚并清理暂存目录。
/// </summary>
public sealed partial class OcrPackManager
{
    private readonly OcrPackDescriptor? _legacyManifest;
    private readonly OcrPackCatalogDescriptor? _catalog;
    private readonly OcrPackLocator _packLocator;
    private readonly HttpClient _httpClient;
    private readonly Func<CancellationToken, Task>? _stopActiveWorkerAsync;
    private int _operationInProgress;

    public OcrPackManager(
        OcrPackDescriptor manifest,
        OcrPackLocator? packLocator = null,
        HttpClient? httpClient = null,
        Func<CancellationToken, Task>? stopActiveWorkerAsync = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        manifest.Validate();

        _legacyManifest = manifest;
        _catalog = null;
        _packLocator = packLocator ?? new OcrPackLocator();
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _stopActiveWorkerAsync = stopActiveWorkerAsync;
    }

    public OcrPackManager(
        OcrPackCatalogDescriptor catalog,
        OcrPackLocator packLocator,
        HttpClient httpClient,
        Func<CancellationToken, Task>? stopActiveWorkerAsync = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(packLocator);
        ArgumentNullException.ThrowIfNull(httpClient);
        catalog.Validate();

        _catalog = catalog;
        _legacyManifest = null;
        _packLocator = packLocator;
        _httpClient = httpClient;
        _stopActiveWorkerAsync = stopActiveWorkerAsync;
    }

    public OcrPackCatalogDescriptor? Catalog => _catalog;

    public bool IsMultiPackMode => _catalog is not null;

    public OcrPackDescriptor Manifest =>
        _legacyManifest
        ?? _catalog!.TryGetOfficialPack(OcrPackLocator.DefaultPackId)
        ?? _catalog.OfficialPacks[0];

    public OcrPackLocator PackLocator => _packLocator;

    public bool IsOperationInProgress => Volatile.Read(ref _operationInProgress) != 0;

    public Task<OcrPackOperationResult> InstallFromRemoteAsync(
        IProgress<OcrPackTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_catalog is not null)
        {
            return InstallFromRemoteAsync(OcrPackLocator.DefaultPackId, progress, cancellationToken);
        }

        return InstallLegacySinglePackFromRemoteAsync(_legacyManifest!, progress, cancellationToken);
    }

    private async Task<OcrPackOperationResult> InstallLegacySinglePackFromRemoteAsync(
        OcrPackDescriptor manifest,
        IProgress<OcrPackTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
        {
            return new OcrPackOperationResult(false, ErrorMessage: "已有离线包操作正在进行中，请稍候。");
        }

        string? stagingDir = null;
        try
        {
            string packDir = _packLocator.PackDirectory;
            string parentDir = ResolveParentDirectory(packDir);
            Directory.CreateDirectory(parentDir);

            bool[] validExisting = new bool[manifest.Files.Count];
            int existingValidCount = 0;
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OcrPackFileEntry entry = manifest.Files[i];
                string existingPath = Path.Combine(packDir, entry.FileName);
                (bool isValid, _) = await OcrPackHashHelper
                    .VerifyFileAsync(existingPath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                validExisting[i] = isValid;
                if (isValid)
                {
                    existingValidCount++;
                }
            }

            long totalBytes = manifest.TotalEstimatedDownloadBytes;
            if (existingValidCount == manifest.Files.Count)
            {
                progress?.Report(new OcrPackTransferProgress(
                    manifest.Files.Count, manifest.Files.Count, totalBytes, totalBytes, string.Empty, "Verified"));
                return new OcrPackOperationResult(
                    Succeeded: true,
                    PackDirectory: packDir,
                    ReusedFileCount: existingValidCount,
                    DownloadedFileCount: 0,
                    PackId: manifest.PackId);
            }

            stagingDir = Path.Combine(parentDir, $".staging-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            long completedBytes = 0;
            int completedFiles = 0;
            int reusedCount = 0;
            int downloadedCount = 0;

            for (int i = 0; i < manifest.Files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OcrPackFileEntry entry = manifest.Files[i];
                string stagedPath = Path.Combine(stagingDir, entry.FileName);
                long estimatedForEntry = entry.EffectiveEstimatedDownloadBytes;

                if (validExisting[i])
                {
                    progress?.Report(new OcrPackTransferProgress(
                        completedFiles, manifest.Files.Count, completedBytes, totalBytes, entry.FileName, "Reusing"));
                    await CopyFileAsync(Path.Combine(packDir, entry.FileName), stagedPath, cancellationToken)
                        .ConfigureAwait(false);
                    (bool copiedValid, _) = await OcrPackHashHelper
                        .VerifyFileAsync(stagedPath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                        .ConfigureAwait(false);
                    if (copiedValid)
                    {
                        reusedCount++;
                        completedFiles++;
                        completedBytes += estimatedForEntry;
                        progress?.Report(new OcrPackTransferProgress(
                            completedFiles, manifest.Files.Count, completedBytes, totalBytes, entry.FileName, "Downloading"));
                        continue;
                    }

                    TryDeleteFileQuietly(stagedPath);
                }

                long actualBytes = await DownloadAndVerifyEntryAsync(
                    entry,
                    stagedPath,
                    (received, actualEntryTotal) =>
                    {
                        long adjustedTotal = Math.Max(1L, totalBytes - estimatedForEntry + actualEntryTotal);
                        progress?.Report(new OcrPackTransferProgress(
                            completedFiles,
                            manifest.Files.Count,
                            completedBytes + received,
                            adjustedTotal,
                            entry.FileName,
                            "Downloading"));
                    },
                    cancellationToken).ConfigureAwait(false);

                totalBytes = Math.Max(1L, totalBytes - estimatedForEntry + actualBytes);
                completedBytes += actualBytes;
                completedFiles++;
                downloadedCount++;
                progress?.Report(new OcrPackTransferProgress(
                    completedFiles, manifest.Files.Count, completedBytes, totalBytes, entry.FileName, "Downloading"));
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
                ReusedFileCount: reusedCount,
                DownloadedFileCount: downloadedCount,
                PackId: manifest.PackId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new OcrPackOperationResult(false, Cancelled: true, ErrorMessage: "已取消高精度离线包下载。", PackId: manifest.PackId);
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
}
