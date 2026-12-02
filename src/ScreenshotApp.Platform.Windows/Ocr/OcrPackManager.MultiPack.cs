using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

public sealed partial class OcrPackManager
{
    private enum EntryPlanSource
    {
        ReuseTarget = 0,
        CopyFromLegacy = 1,
        DownloadRemote = 2
    }

    private sealed record PlannedFile(
        OcrPackFileEntry Entry,
        EntryPlanSource Source,
        string? LocalSourcePath);

    public Task<OcrPackOperationResult> InstallFromRemoteAsync(
        string packId,
        IProgress<OcrPackTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            return Task.FromResult(new OcrPackOperationResult(false, ErrorMessage: "语言包 ID 不能为空。"));
        }

        string trimmedId = packId.Trim();
        if (_catalog is null)
        {
            if (string.Equals(_legacyManifest!.PackId, trimmedId, StringComparison.OrdinalIgnoreCase))
            {
                return InstallLegacySinglePackFromRemoteAsync(_legacyManifest, progress, cancellationToken);
            }

            return Task.FromResult(new OcrPackOperationResult(false, ErrorMessage: $"未知的官方语言包：{trimmedId}", PackId: trimmedId));
        }

        OcrPackDescriptor? pack = _catalog.TryGetOfficialPack(trimmedId);
        if (pack is null)
        {
            return Task.FromResult(new OcrPackOperationResult(false, ErrorMessage: $"未知的官方语言包：{trimmedId}", PackId: trimmedId));
        }

        return InstallMultiPackFromRemoteCoreAsync(_catalog, pack, progress, cancellationToken);
    }

    private async Task<OcrPackOperationResult> InstallMultiPackFromRemoteCoreAsync(
        OcrPackCatalogDescriptor catalog,
        OcrPackDescriptor pack,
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
            string packsRootDir = _packLocator.PacksRootDirectory;
            string runtimeDir = _packLocator.RuntimeDirectory;
            string packsCollectionDir = _packLocator.PacksCollectionDirectory;
            string packDir = _packLocator.GetPackDirectory(pack.PackId);
            string legacyV6Dir = _packLocator.LegacyV6TinyDirectory;

            Directory.CreateDirectory(packsRootDir);
            Directory.CreateDirectory(packsCollectionDir);

            PlannedFile[] runtimePlans = await PlanEntriesAsync(
                catalog.SharedRuntime.Files,
                runtimeDir,
                legacyFallbackDir: legacyV6Dir,
                cancellationToken).ConfigureAwait(false);

            string? packLegacyDir = string.Equals(pack.PackId, OcrPackLocator.DefaultPackId, StringComparison.OrdinalIgnoreCase)
                ? legacyV6Dir
                : null;
            PlannedFile[] packPlans = await PlanEntriesAsync(
                pack.Files,
                packDir,
                legacyFallbackDir: packLegacyDir,
                cancellationToken).ConfigureAwait(false);

            bool runtimeNeedsUpdate = NeedsUpdate(runtimePlans);
            bool packNeedsUpdate = NeedsUpdate(packPlans);

            int totalLogicalFiles = runtimePlans.Length + packPlans.Length;
            if (!runtimeNeedsUpdate && !packNeedsUpdate)
            {
                long verifiedBytes = catalog.SharedRuntime.TotalEstimatedDownloadBytes + pack.TotalEstimatedDownloadBytes;
                progress?.Report(new OcrPackTransferProgress(
                    totalLogicalFiles, totalLogicalFiles, verifiedBytes, verifiedBytes, string.Empty, "Verified"));
                return new OcrPackOperationResult(
                    Succeeded: true,
                    PackDirectory: packDir,
                    ReusedFileCount: totalLogicalFiles,
                    DownloadedFileCount: 0,
                    PackId: pack.PackId);
            }

            int totalTransferFiles = (runtimeNeedsUpdate ? runtimePlans.Length : 0) + (packNeedsUpdate ? packPlans.Length : 0);
            long totalBytes = (runtimeNeedsUpdate ? SumEstimatedBytes(runtimePlans) : 0L) +
                              (packNeedsUpdate ? SumEstimatedBytes(packPlans) : 0L);

            TransferAccumulator acc = new(totalTransferFiles, Math.Max(1L, totalBytes), progress);
            if (!runtimeNeedsUpdate)
            {
                acc.ReusedFiles += runtimePlans.Length;
            }

            if (!packNeedsUpdate)
            {
                acc.ReusedFiles += packPlans.Length;
            }

            if (runtimeNeedsUpdate)
            {
                runtimeStagingDir = Path.Combine(packsRootDir, $".staging-runtime-{Guid.NewGuid():N}");
                Directory.CreateDirectory(runtimeStagingDir);
                await PopulateStagedEntriesAsync(runtimePlans, runtimeStagingDir, acc, cancellationToken).ConfigureAwait(false);
                await VerifyAllStagedFilesAsync(runtimeStagingDir, catalog.SharedRuntime.Files, cancellationToken).ConfigureAwait(false);
            }

            if (packNeedsUpdate)
            {
                packStagingDir = Path.Combine(packsCollectionDir, $".staging-{pack.PackId}-{Guid.NewGuid():N}");
                Directory.CreateDirectory(packStagingDir);
                await PopulateStagedEntriesAsync(packPlans, packStagingDir, acc, cancellationToken).ConfigureAwait(false);
                await VerifyAllStagedFilesAsync(packStagingDir, pack.Files, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new OcrPackTransferProgress(
                acc.TotalFiles, acc.TotalFiles, acc.TotalBytes, acc.TotalBytes, string.Empty, "Installing"));

            await StopActiveWorkerSafeAsync(cancellationToken).ConfigureAwait(false);

            if (runtimeStagingDir is not null)
            {
                await CommitStagingDirectoryAsync(runtimeStagingDir, runtimeDir, packsRootDir, cancellationToken).ConfigureAwait(false);
                runtimeStagingDir = null;
            }

            if (packStagingDir is not null)
            {
                await CommitStagingDirectoryAsync(packStagingDir, packDir, packsCollectionDir, cancellationToken).ConfigureAwait(false);
                packStagingDir = null;
            }

            return new OcrPackOperationResult(
                Succeeded: true,
                PackDirectory: packDir,
                ReusedFileCount: acc.ReusedFiles,
                DownloadedFileCount: acc.DownloadedFiles,
                PackId: pack.PackId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new OcrPackOperationResult(false, Cancelled: true, ErrorMessage: $"已取消下载 {pack.DisplayName}。", PackId: pack.PackId);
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

    private static async Task<PlannedFile[]> PlanEntriesAsync(
        IReadOnlyList<OcrPackFileEntry> entries,
        string targetDirectory,
        string? legacyFallbackDir,
        CancellationToken cancellationToken)
    {
        PlannedFile[] plans = new PlannedFile[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OcrPackFileEntry entry = entries[i];

            string targetPath = Path.Combine(targetDirectory, entry.FileName);
            (bool inTarget, _) = await OcrPackHashHelper
                .VerifyFileAsync(targetPath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                .ConfigureAwait(false);
            if (inTarget)
            {
                plans[i] = new PlannedFile(entry, EntryPlanSource.ReuseTarget, targetPath);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(legacyFallbackDir) &&
                !string.Equals(Path.GetFullPath(legacyFallbackDir), Path.GetFullPath(targetDirectory), StringComparison.OrdinalIgnoreCase))
            {
                string legacyPath = Path.Combine(legacyFallbackDir, entry.FileName);
                (bool inLegacy, _) = await OcrPackHashHelper
                    .VerifyFileAsync(legacyPath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                if (inLegacy)
                {
                    plans[i] = new PlannedFile(entry, EntryPlanSource.CopyFromLegacy, legacyPath);
                    continue;
                }
            }

            plans[i] = new PlannedFile(entry, EntryPlanSource.DownloadRemote, null);
        }

        return plans;
    }

    private async Task PopulateStagedEntriesAsync(
        PlannedFile[] plans,
        string stagingDir,
        TransferAccumulator acc,
        CancellationToken cancellationToken)
    {
        for (int i = 0; i < plans.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlannedFile plan = plans[i];
            OcrPackFileEntry entry = plan.Entry;
            string stagedPath = Path.Combine(stagingDir, entry.FileName);
            long estimatedForEntry = entry.EffectiveEstimatedDownloadBytes;

            if (plan.Source is EntryPlanSource.ReuseTarget or EntryPlanSource.CopyFromLegacy &&
                !string.IsNullOrWhiteSpace(plan.LocalSourcePath))
            {
                acc.Report(entry.FileName, "Reusing", 0, acc.TotalBytes);
                await CopyFileAsync(plan.LocalSourcePath, stagedPath, cancellationToken).ConfigureAwait(false);
                (bool copiedValid, _) = await OcrPackHashHelper
                    .VerifyFileAsync(stagedPath, entry.ExpectedSizeBytes, entry.ExpectedSha256, cancellationToken)
                    .ConfigureAwait(false);
                if (copiedValid)
                {
                    acc.ReusedFiles++;
                    acc.CompletedFiles++;
                    acc.CompletedBytes += estimatedForEntry;
                    acc.Report(entry.FileName, "Downloading", 0, acc.TotalBytes);
                    continue;
                }

                TryDeleteFileQuietly(stagedPath);
            }

            long actualBytes = await DownloadAndVerifyEntryAsync(
                entry,
                stagedPath,
                (received, actualEntryTotal) =>
                {
                    long adjustedTotal = Math.Max(1L, acc.TotalBytes - estimatedForEntry + actualEntryTotal);
                    acc.Report(entry.FileName, "Downloading", received, adjustedTotal);
                },
                cancellationToken).ConfigureAwait(false);

            acc.TotalBytes = Math.Max(1L, acc.TotalBytes - estimatedForEntry + actualBytes);
            acc.CompletedBytes += actualBytes;
            acc.CompletedFiles++;
            acc.DownloadedFiles++;
            acc.Report(entry.FileName, "Downloading", 0, acc.TotalBytes);
        }
    }

    private static bool NeedsUpdate(PlannedFile[] plans)
    {
        for (int i = 0; i < plans.Length; i++)
        {
            if (plans[i].Source != EntryPlanSource.ReuseTarget)
            {
                return true;
            }
        }

        return false;
    }

    private static long SumEstimatedBytes(PlannedFile[] plans)
    {
        long sum = 0;
        for (int i = 0; i < plans.Length; i++)
        {
            sum += plans[i].Entry.EffectiveEstimatedDownloadBytes;
        }

        return sum;
    }

    private sealed class TransferAccumulator(
        int totalFiles,
        long totalBytes,
        IProgress<OcrPackTransferProgress>? progress)
    {
        public int TotalFiles { get; } = totalFiles;
        public int CompletedFiles { get; set; }
        public long TotalBytes { get; set; } = totalBytes;
        public long CompletedBytes { get; set; }
        public int ReusedFiles { get; set; }
        public int DownloadedFiles { get; set; }

        public void Report(string currentFileName, string stage, long inFlightBytes, long effectiveTotalBytes)
        {
            progress?.Report(new OcrPackTransferProgress(
                CompletedFiles,
                TotalFiles,
                CompletedBytes + inFlightBytes,
                effectiveTotalBytes,
                currentFileName,
                stage));
        }
    }
}
