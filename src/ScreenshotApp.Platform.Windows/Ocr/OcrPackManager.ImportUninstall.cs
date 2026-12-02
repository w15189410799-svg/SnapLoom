using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

public sealed partial class OcrPackManager
{
    public string? TryDetectOfficialPackInDirectory(string? sourceDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            return null;
        }

        string fullDir = Path.GetFullPath(sourceDirectory.Trim());
        if (_catalog is null)
        {
            return _legacyManifest!.PackId;
        }

        // 优先命中 3 个专属模型文件齐全的官方包；其次按特征识别模型文件匹配。
        for (int i = 0; i < _catalog.OfficialPacks.Count; i++)
        {
            OcrPackDescriptor pack = _catalog.OfficialPacks[i];
            if (File.Exists(Path.Combine(fullDir, pack.DetModelFileName)) &&
                File.Exists(Path.Combine(fullDir, pack.RecModelFileName)) &&
                File.Exists(Path.Combine(fullDir, pack.DictFileName)))
            {
                return pack.PackId;
            }
        }

        for (int i = 0; i < _catalog.OfficialPacks.Count; i++)
        {
            OcrPackDescriptor pack = _catalog.OfficialPacks[i];
            if (File.Exists(Path.Combine(fullDir, pack.RecModelFileName)) ||
                File.Exists(Path.Combine(fullDir, pack.DetModelFileName)))
            {
                return pack.PackId;
            }
        }

        return null;
    }

    public Task<OcrPackOperationResult> ImportFromDirectoryAsync(
        string sourceDirectory,
        IProgress<OcrPackTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_catalog is not null)
        {
            string detectedPackId = TryDetectOfficialPackInDirectory(sourceDirectory) ?? OcrPackLocator.DefaultPackId;
            return ImportFromDirectoryAsync(detectedPackId, sourceDirectory, progress, cancellationToken);
        }

        return ImportLegacySinglePackFromDirectoryAsync(_legacyManifest!, sourceDirectory, progress, cancellationToken);
    }

    public Task<OcrPackOperationResult> ImportFromDirectoryAsync(
        string packId,
        string sourceDirectory,
        IProgress<OcrPackTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            return Task.FromResult(new OcrPackOperationResult(false, ErrorMessage: "所选离线包目录不存在。", PackId: packId));
        }

        if (string.IsNullOrWhiteSpace(packId))
        {
            return Task.FromResult(new OcrPackOperationResult(false, ErrorMessage: "语言包 ID 不能为空。"));
        }

        string trimmedId = packId.Trim();
        if (_catalog is null)
        {
            if (string.Equals(_legacyManifest!.PackId, trimmedId, StringComparison.OrdinalIgnoreCase))
            {
                return ImportLegacySinglePackFromDirectoryAsync(_legacyManifest, sourceDirectory, progress, cancellationToken);
            }

            return Task.FromResult(new OcrPackOperationResult(false, ErrorMessage: $"未知的官方语言包：{trimmedId}", PackId: trimmedId));
        }

        OcrPackDescriptor? pack = _catalog.TryGetOfficialPack(trimmedId);
        if (pack is null)
        {
            return Task.FromResult(new OcrPackOperationResult(false, ErrorMessage: $"未知的官方语言包：{trimmedId}", PackId: trimmedId));
        }

        return ImportMultiPackFromDirectoryCoreAsync(_catalog, pack, sourceDirectory, progress, cancellationToken);
    }

    public Task<OcrPackOperationResult> UninstallAsync(CancellationToken cancellationToken = default)
    {
        if (_catalog is not null)
        {
            return UninstallPackAsync(OcrPackLocator.DefaultPackId, cancellationToken);
        }

        return UninstallLegacySinglePackAsync(cancellationToken);
    }

    public async Task<OcrPackOperationResult> UninstallPackAsync(
        string packId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packId) || !OcrPackIdRules.IsValidPackId(packId.Trim()))
        {
            return new OcrPackOperationResult(false, ErrorMessage: $"非法语言包 ID：{packId}");
        }

        string trimmedId = packId.Trim();
        if (_catalog is null)
        {
            return await UninstallLegacySinglePackAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
        {
            return new OcrPackOperationResult(false, ErrorMessage: "已有离线包操作正在进行中，请稍候。", PackId: trimmedId);
        }

        try
        {
            bool isOfficialPack = _catalog.TryGetOfficialPack(trimmedId) is not null;
            string? customPackDir = isOfficialPack ? null : _packLocator.TryFindCustomPackDirectory(trimmedId);

            if (!isOfficialPack)
            {
                if (string.IsNullOrWhiteSpace(customPackDir) ||
                    !IsDirectoryInside(_packLocator.PacksCollectionDirectory, customPackDir))
                {
                    return new OcrPackOperationResult(
                        false,
                        ErrorMessage: $"未找到可卸载的语言包：{trimmedId}",
                        PackId: trimmedId);
                }
            }

            await StopActiveWorkerSafeAsync(cancellationToken).ConfigureAwait(false);

            string? deletedDir = null;
            if (isOfficialPack)
            {
                bool isDefaultV6Tiny = string.Equals(trimmedId, OcrPackLocator.DefaultPackId, StringComparison.OrdinalIgnoreCase);
                string legacyDir = _packLocator.LegacyV6TinyDirectory;
                bool legacyDirExists = isDefaultV6Tiny && Directory.Exists(legacyDir);

                // 若当前仅有旧版 ocr-packs\v6-tiny\ 提供运行时且仍存在其他语言包，先原子迁移共享运行时至 runtime\，
                // 迁移失败时中止删除，避免破坏其余语言包唯一依赖的 onnxruntime.dll / cls 模型。
                if (legacyDirExists &&
                    !_packLocator.InspectRuntime().IsReady &&
                    _packLocator.HasAnyInstalledLanguagePack(excludePackId: OcrPackLocator.DefaultPackId))
                {
                    await MigrateLegacyRuntimeToSharedDirectoryAsync(_catalog, legacyDir, cancellationToken)
                        .ConfigureAwait(false);
                }

                string officialPackDir = _packLocator.GetPackDirectory(trimmedId);
                if (Directory.Exists(officialPackDir))
                {
                    await DeleteDirectoryWithRetryAsync(officialPackDir, cancellationToken).ConfigureAwait(false);
                    deletedDir = officialPackDir;
                }

                if (legacyDirExists)
                {
                    await DeleteDirectoryWithRetryAsync(legacyDir, cancellationToken).ConfigureAwait(false);
                    deletedDir ??= legacyDir;
                }
            }
            else if (Directory.Exists(customPackDir!))
            {
                await DeleteDirectoryWithRetryAsync(customPackDir!, cancellationToken).ConfigureAwait(false);
                deletedDir = customPackDir;
            }

            bool runtimeRemoved = false;
            if (!_packLocator.HasAnyInstalledLanguagePack() && Directory.Exists(_packLocator.RuntimeDirectory))
            {
                await DeleteDirectoryWithRetryAsync(_packLocator.RuntimeDirectory, cancellationToken).ConfigureAwait(false);
                runtimeRemoved = true;
            }

            return new OcrPackOperationResult(
                Succeeded: true,
                PackDirectory: deletedDir ?? (isOfficialPack ? _packLocator.GetPackDirectory(trimmedId) : customPackDir),
                PackId: trimmedId,
                RuntimeRemoved: runtimeRemoved);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new OcrPackOperationResult(false, Cancelled: true, ErrorMessage: "已取消卸载语言包。", PackId: trimmedId);
        }
        catch (Exception ex)
        {
            return new OcrPackOperationResult(false, ErrorMessage: $"卸载语言包失败：{ex.Message}", PackId: trimmedId);
        }
        finally
        {
            Volatile.Write(ref _operationInProgress, 0);
        }
    }

    private async Task<OcrPackOperationResult> ImportMultiPackFromDirectoryCoreAsync(
        OcrPackCatalogDescriptor catalog,
        OcrPackDescriptor pack,
        string sourceDirectory,
        IProgress<OcrPackTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
        {
            return new OcrPackOperationResult(false, ErrorMessage: "已有离线包操作正在进行中，请稍候。", PackId: pack.PackId);
        }

        string? runtimeStagingDir = null;
        string? packStagingDir = null;
        try
        {
            string fullSourceDir = Path.GetFullPath(sourceDirectory.Trim());
            string packsRootDir = _packLocator.PacksRootDirectory;
            string runtimeDir = _packLocator.RuntimeDirectory;
            string packsCollectionDir = _packLocator.PacksCollectionDirectory;
            string packDir = _packLocator.GetPackDirectory(pack.PackId);
            string legacyV6Dir = _packLocator.LegacyV6TinyDirectory;

            List<string> missing = [];
            (OcrPackFileEntry Entry, string SourcePath, bool AlreadyInRuntime)[] runtimeSources =
                new (OcrPackFileEntry, string, bool)[catalog.SharedRuntime.Files.Count];

            for (int i = 0; i < catalog.SharedRuntime.Files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OcrPackFileEntry entry = catalog.SharedRuntime.Files[i];
                string inImport = Path.Combine(fullSourceDir, entry.FileName);
                if (File.Exists(inImport))
                {
                    runtimeSources[i] = (entry, inImport, false);
                    continue;
                }

                string inRuntime = Path.Combine(runtimeDir, entry.FileName);
                (bool validInRuntime, _) = await OcrPackHashHelper
                    .VerifyFileAsync(inRuntime, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                if (validInRuntime)
                {
                    runtimeSources[i] = (entry, inRuntime, true);
                    continue;
                }

                string inLegacy = Path.Combine(legacyV6Dir, entry.FileName);
                (bool validInLegacy, _) = await OcrPackHashHelper
                    .VerifyFileAsync(inLegacy, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                if (validInLegacy)
                {
                    runtimeSources[i] = (entry, inLegacy, false);
                    continue;
                }

                missing.Add(entry.FileName);
            }

            for (int i = 0; i < pack.Files.Count; i++)
            {
                if (!File.Exists(Path.Combine(fullSourceDir, pack.Files[i].FileName)))
                {
                    missing.Add(pack.Files[i].FileName);
                }
            }

            if (missing.Count > 0)
            {
                return new OcrPackOperationResult(
                    false,
                    ErrorMessage: $"所选目录缺少必需离线包文件：{string.Join("、", missing)}。",
                    PackId: pack.PackId);
            }

            bool runtimeNeedsCommit = runtimeSources.Any(s => !s.AlreadyInRuntime);
            int totalFiles = (runtimeNeedsCommit ? runtimeSources.Length : 0) + pack.Files.Count;
            long totalBytes = (runtimeNeedsCommit ? catalog.SharedRuntime.TotalExpectedSizeBytes : 0L) + pack.TotalExpectedSizeBytes;
            int completedFiles = 0;
            long completedBytes = 0;

            Directory.CreateDirectory(packsRootDir);
            Directory.CreateDirectory(packsCollectionDir);

            if (runtimeNeedsCommit)
            {
                runtimeStagingDir = Path.Combine(packsRootDir, $".staging-runtime-{Guid.NewGuid():N}");
                Directory.CreateDirectory(runtimeStagingDir);

                for (int i = 0; i < runtimeSources.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    (OcrPackFileEntry entry, string sourcePath, _) = runtimeSources[i];
                    progress?.Report(new OcrPackTransferProgress(completedFiles, totalFiles, completedBytes, totalBytes, entry.FileName, "Importing"));
                    (bool valid, string? err) = await OcrPackHashHelper
                        .VerifyFileAsync(sourcePath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                        .ConfigureAwait(false);
                    if (!valid)
                    {
                        return new OcrPackOperationResult(false, ErrorMessage: err ?? $"文件校验失败：{entry.FileName}", PackId: pack.PackId);
                    }

                    await CopyFileAsync(sourcePath, Path.Combine(runtimeStagingDir, entry.FileName), cancellationToken).ConfigureAwait(false);
                    completedFiles++;
                    completedBytes += entry.ExpectedSizeBytes;
                    progress?.Report(new OcrPackTransferProgress(completedFiles, totalFiles, completedBytes, totalBytes, entry.FileName, "Importing"));
                }

                await VerifyAllStagedFilesAsync(runtimeStagingDir, catalog.SharedRuntime.Files, cancellationToken).ConfigureAwait(false);
            }

            packStagingDir = Path.Combine(packsCollectionDir, $".staging-{pack.PackId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(packStagingDir);

            for (int i = 0; i < pack.Files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OcrPackFileEntry entry = pack.Files[i];
                string sourcePath = Path.Combine(fullSourceDir, entry.FileName);
                progress?.Report(new OcrPackTransferProgress(completedFiles, totalFiles, completedBytes, totalBytes, entry.FileName, "Importing"));

                (bool valid, string? err) = await OcrPackHashHelper
                    .VerifyFileAsync(sourcePath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                if (!valid)
                {
                    return new OcrPackOperationResult(false, ErrorMessage: err ?? $"文件校验失败：{entry.FileName}", PackId: pack.PackId);
                }

                await CopyFileAsync(sourcePath, Path.Combine(packStagingDir, entry.FileName), cancellationToken).ConfigureAwait(false);
                completedFiles++;
                completedBytes += entry.ExpectedSizeBytes;
                progress?.Report(new OcrPackTransferProgress(completedFiles, totalFiles, completedBytes, totalBytes, entry.FileName, "Importing"));
            }

            await VerifyAllStagedFilesAsync(packStagingDir, pack.Files, cancellationToken).ConfigureAwait(false);
            progress?.Report(new OcrPackTransferProgress(totalFiles, totalFiles, totalBytes, totalBytes, string.Empty, "Installing"));

            await StopActiveWorkerSafeAsync(cancellationToken).ConfigureAwait(false);

            if (runtimeStagingDir is not null)
            {
                await CommitStagingDirectoryAsync(runtimeStagingDir, runtimeDir, packsRootDir, cancellationToken).ConfigureAwait(false);
                runtimeStagingDir = null;
            }

            await CommitStagingDirectoryAsync(packStagingDir, packDir, packsCollectionDir, cancellationToken).ConfigureAwait(false);
            packStagingDir = null;

            return new OcrPackOperationResult(
                Succeeded: true,
                PackDirectory: packDir,
                ReusedFileCount: catalog.SharedRuntime.Files.Count + pack.Files.Count,
                DownloadedFileCount: 0,
                PackId: pack.PackId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new OcrPackOperationResult(false, Cancelled: true, ErrorMessage: "已取消导入离线包。", PackId: pack.PackId);
        }
        catch (Exception ex)
        {
            return new OcrPackOperationResult(false, ErrorMessage: ex.Message, PackId: pack.PackId);
        }
        finally
        {
            if (!string.IsNullOrEmpty(runtimeStagingDir))
            {
                TryDeleteDirectoryQuietly(runtimeStagingDir);
            }

            if (!string.IsNullOrEmpty(packStagingDir))
            {
                TryDeleteDirectoryQuietly(packStagingDir);
            }

            Volatile.Write(ref _operationInProgress, 0);
        }
    }

    private async Task MigrateLegacyRuntimeToSharedDirectoryAsync(
        OcrPackCatalogDescriptor catalog,
        string legacyDirectory,
        CancellationToken cancellationToken)
    {
        string packsRootDir = _packLocator.PacksRootDirectory;
        string runtimeDir = _packLocator.RuntimeDirectory;
        Directory.CreateDirectory(packsRootDir);

        string? runtimeStagingDir = Path.Combine(packsRootDir, $".staging-runtime-{Guid.NewGuid():N}");
        Directory.CreateDirectory(runtimeStagingDir);
        try
        {
            for (int i = 0; i < catalog.SharedRuntime.Files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OcrPackFileEntry entry = catalog.SharedRuntime.Files[i];

                string inRuntime = Path.Combine(runtimeDir, entry.FileName);
                (bool validInRuntime, _) = await OcrPackHashHelper
                    .VerifyFileAsync(inRuntime, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);

                string sourcePath;
                if (validInRuntime)
                {
                    sourcePath = inRuntime;
                }
                else
                {
                    string inLegacy = Path.Combine(legacyDirectory, entry.FileName);
                    (bool validInLegacy, string? legacyErr) = await OcrPackHashHelper
                        .VerifyFileAsync(inLegacy, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                        .ConfigureAwait(false);
                    if (!validInLegacy)
                    {
                        throw new InvalidDataException(
                            $"无法从旧版目录迁移共享运行时文件 {entry.FileName}（{legacyErr ?? "文件缺失或校验失败"}），已中止卸载以保护其余语言包。");
                    }

                    sourcePath = inLegacy;
                }

                await CopyFileAsync(sourcePath, Path.Combine(runtimeStagingDir, entry.FileName), cancellationToken)
                    .ConfigureAwait(false);
            }

            await VerifyAllStagedFilesAsync(runtimeStagingDir, catalog.SharedRuntime.Files, cancellationToken)
                .ConfigureAwait(false);
            await CommitStagingDirectoryAsync(runtimeStagingDir, runtimeDir, packsRootDir, cancellationToken)
                .ConfigureAwait(false);
            runtimeStagingDir = null;
        }
        finally
        {
            if (!string.IsNullOrEmpty(runtimeStagingDir))
            {
                TryDeleteDirectoryQuietly(runtimeStagingDir);
            }
        }
    }

    private static bool IsDirectoryInside(string baseDir, string candidateDir)
    {
        string normalizedBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir)) + Path.DirectorySeparatorChar;
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidateDir));
        return normalizedCandidate.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase);
    }
}
