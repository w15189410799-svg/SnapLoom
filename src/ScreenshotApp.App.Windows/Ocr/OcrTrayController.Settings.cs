using System.IO;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;

namespace ScreenshotApp.App.Windows.Ocr;

internal sealed partial class OcrTrayController
{
    private const long ProgressNotifyMinIntervalMs = 120;

    private int _lastNotifiedProgressPercent = -1;
    private long _lastNotifiedProgressTickMs;

    public event Action? StateChanged;

    internal bool HasStateChangedSubscribers => StateChanged is not null;

    public void StartDownloadOrRepairPack(string packId)
    {
        ObserveFireAndForget(StartDownloadOrRepairAsync(packId));
    }

    public void StartUninstallPack(string packId)
    {
        ObserveFireAndForget(StartUninstallPackAsync(packId));
    }

    public void StartImportFromLocalDirectory()
    {
        ObserveFireAndForget(StartImportFromDialogAsync());
    }

    public void CancelActiveTransfer()
    {
        CancelActiveOperation();
    }

    public void OpenPacksDirectory()
    {
        _openPacksDirectory?.Invoke();
    }

    public void RefreshPacks()
    {
        InvalidateDiscoveredPacksCache();
        NotifyStateChanged();
    }

    public OcrSettingsSnapshot BuildSettingsSnapshot(
        int workerIdleTimeoutSeconds,
        bool allowDiskScanIfUncached = true)
    {
        IReadOnlyList<CachedDiscoveredPack> cachedPacks;
        if (allowDiskScanIfUncached)
        {
            cachedPacks = GetCachedDiscoveredPacks(forceRefresh: false);
        }
        else
        {
            lock (_stateLock)
            {
                cachedPacks = _cachedDiscoveredPacks ?? [];
            }
        }

        OcrDiscoveredPack[] allPacks = new OcrDiscoveredPack[cachedPacks.Count];
        for (int i = 0; i < cachedPacks.Count; i++)
        {
            allPacks[i] = cachedPacks[i].Pack;
        }

        string activePackId = _router.ActivePackId;
        OcrDiscoveredPack? activePack = FindReadyActivePack(allPacks, activePackId);
        bool anyReady = HasAnyReadyPack(allPacks);
        OcrEngineMode mode = _router.Mode;
        bool isChineseOnly = _isSystemChineseOnlyProvider();

        OcrPackActivityKind activity;
        OcrPackTransferProgress? progress;
        string? activityPackName;
        lock (_stateLock)
        {
            activity = _activityKind;
            progress = _latestProgress;
            activityPackName = _activityPackDisplayName;
        }

        string? activeBadge = activePack is not null ? FormatPackStatusBadge(activePack.Descriptor) : null;
        string summaryText = FormatStatusText(
            activity,
            progress,
            mode,
            activePack is not null,
            anyReady,
            activeBadge,
            activityPackName);

        List<OcrPackSettingsItem> packItems = new(cachedPacks.Count);
        for (int i = 0; i < cachedPacks.Count; i++)
        {
            packItems.Add(BuildPackSettingsItem(cachedPacks[i], activePackId));
        }

        (string activityLabel, double? progressPercent, string progressDetail) =
            BuildActivityDisplay(activity, progress, activityPackName);

        return new OcrSettingsSnapshot
        {
            EngineMode = mode,
            ActivePackId = activePackId,
            SummaryStatusText = summaryText,
            IsSystemOcrChineseOnly = isChineseOnly,
            WorkerIdleTimeoutSeconds = OcrPreferences.NormalizeWorkerIdleTimeoutSeconds(workerIdleTimeoutSeconds),
            IsBusy = activity != OcrPackActivityKind.None,
            ActivityLabel = activityLabel,
            ProgressPercent = progressPercent,
            ProgressDetailText = progressDetail,
            CanCancelActivity = activity is OcrPackActivityKind.Downloading or OcrPackActivityKind.Importing,
            Packs = packItems,
            PacksDirectoryPath = _packLocator.PacksCollectionDirectory
        };
    }

    private void NotifyStateChanged(bool isProgressTick = false)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (isProgressTick)
        {
            lock (_stateLock)
            {
                if (_latestProgress is null)
                {
                    return;
                }

                int percent = _latestProgress.PercentComplete;
                long nowMs = Environment.TickCount64;
                bool percentChanged = _lastNotifiedProgressPercent < 0 ||
                    Math.Abs(percent - _lastNotifiedProgressPercent) >= 1 ||
                    percent == 100;
                bool elapsedEnough = nowMs - _lastNotifiedProgressTickMs >= ProgressNotifyMinIntervalMs;
                if (!percentChanged && !elapsedEnough)
                {
                    return;
                }

                _lastNotifiedProgressPercent = percent;
                _lastNotifiedProgressTickMs = nowMs;
            }
        }
        else
        {
            lock (_stateLock)
            {
                _lastNotifiedProgressPercent = -1;
                _lastNotifiedProgressTickMs = 0;
            }
        }

        StateChanged?.Invoke();
    }

    private static OcrPackSettingsItem BuildPackSettingsItem(CachedDiscoveredPack cached, string activePackId)
    {
        OcrDiscoveredPack discovered = cached.Pack;
        OcrPackDescriptor descriptor = discovered.Descriptor;
        OcrPackStatus status = discovered.Status;
        bool isOfficial = !descriptor.IsCustomPack;
        bool isReady = status.IsReady;
        bool hasExistingPackDir = cached.HasExistingPackDirectory;
        bool isMissingFiles = !isReady && (!isOfficial || hasExistingPackDir);
        bool isActive = isReady && string.Equals(descriptor.PackId, activePackId, StringComparison.OrdinalIgnoreCase);

        string statusBadge = isActive
            ? "当前使用"
            : isReady
                ? "已就绪"
                : isMissingFiles
                    ? "文件不完整"
                    : "未安装";

        return new OcrPackSettingsItem
        {
            PackId = descriptor.PackId,
            DisplayName = descriptor.DisplayName,
            Languages = FormatSettingsLanguagesLabel(descriptor),
            IsOfficial = isOfficial,
            IsReady = isReady,
            IsMissingFiles = isMissingFiles,
            IsActive = isActive,
            EstimatedSizeText = FormatEstimatedSizeText(descriptor),
            StatusBadgeText = statusBadge
        };
    }

    private static string FormatSettingsLanguagesLabel(OcrPackDescriptor descriptor)
    {
        if (!descriptor.IsCustomPack && !string.IsNullOrWhiteSpace(descriptor.ShortLabel))
        {
            return string.IsNullOrWhiteSpace(descriptor.Languages)
                ? descriptor.ShortLabel
                : $"{descriptor.ShortLabel} · {descriptor.Languages}";
        }

        return string.IsNullOrWhiteSpace(descriptor.Languages) ? "custom" : descriptor.Languages;
    }

    private static string FormatEstimatedSizeText(OcrPackDescriptor descriptor)
    {
        if (string.Equals(descriptor.PackId, OcrPackCatalog.DefaultPackId, StringComparison.OrdinalIgnoreCase))
        {
            return "约 6~13 MB";
        }

        if (string.Equals(descriptor.PackId, OcrPackCatalog.V5MobilePackId, StringComparison.OrdinalIgnoreCase))
        {
            return "约 21~27 MB";
        }

        if (descriptor.TotalEstimatedDownloadBytes > 0)
        {
            long mb = Math.Max(1L, (long)Math.Round(descriptor.TotalEstimatedDownloadBytes / (1024.0 * 1024.0)));
            return $"约 {mb} MB";
        }

        return "本地插件包";
    }

    private static (string Label, double? Percent, string Detail) BuildActivityDisplay(
        OcrPackActivityKind activity,
        OcrPackTransferProgress? progress,
        string? activityPackName)
    {
        string targetName = string.IsNullOrWhiteSpace(activityPackName)
            ? OcrPackManifest.DefaultPackDisplayName
            : activityPackName;

        return activity switch
        {
            OcrPackActivityKind.Downloading when progress is { Stage: "Installing" } =>
                ($"正在校验并安装 {targetName}", null, "正在执行 SHA-256 完整性校验并原子切换目录..."),

            OcrPackActivityKind.Downloading when progress is { TotalFiles: > 0 } p =>
                ($"正在下载 / 校验 {targetName}",
                    p.PercentComplete,
                    FormatTransferDetail(p)),

            OcrPackActivityKind.Downloading =>
                ($"正在下载 / 校验 {targetName}", 0.0, "正在连接数据源并校验本地缓存..."),

            OcrPackActivityKind.SelectingDirectory =>
                ("正在选择本地离线包目录", null, "请在系统文件夹选择框中指定包含离线包文件的目录..."),

            OcrPackActivityKind.Importing when progress is { TotalFiles: > 0 } p =>
                ("正在校验并导入本地离线包", p.PercentComplete, FormatTransferDetail(p)),

            OcrPackActivityKind.Importing =>
                ("正在校验并导入本地离线包", null, "正在执行 SHA-256 完整性校验并安装..."),

            OcrPackActivityKind.Uninstalling =>
                ($"正在卸载 {targetName}", null, "正在停止推理子进程并清理语言包文件..."),

            _ => (string.Empty, null, string.Empty)
        };
    }

    private static string FormatTransferDetail(OcrPackTransferProgress progress)
    {
        int currentFile = Math.Clamp(
            progress.CompletedFiles + (progress.CompletedFiles < progress.TotalFiles ? 1 : 0),
            1,
            Math.Max(1, progress.TotalFiles));
        string filePart = string.IsNullOrWhiteSpace(progress.CurrentFileName)
            ? string.Empty
            : $" · {progress.CurrentFileName}";
        return $"{progress.PercentComplete}%（文件 {currentFile}/{progress.TotalFiles}{filePart}）";
    }
}
