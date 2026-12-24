using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows.Ocr;

internal sealed partial class OcrTrayController
{
    public const string ManagePacksSubMenuTitle = "管理 / 下载语言包";

    public TrayMenuItem BuildTrayMenuItem()
    {
        IReadOnlyList<OcrDiscoveredPack> allPacks = GetDiscoveredPacksList(forceRefresh: true);
        string activePackId = _router.ActivePackId;
        OcrDiscoveredPack? activePack = FindReadyActivePack(allPacks, activePackId);
        bool anyReady = HasAnyReadyPack(allPacks);
        OcrEngineMode mode = _router.Mode;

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
        List<TrayMenuItem> items =
        [
            TrayMenuItem.Command(
                FormatStatusText(activity, progress, mode, activePack is not null, anyReady, activeBadge, activityPackName),
                static () => { },
                isEnabled: false),
            TrayMenuItem.Separator(),
            TrayMenuItem.Command(
                "自动（优先高精度，故障回退系统）",
                () => SelectEngineMode(OcrEngineMode.Auto),
                isChecked: mode == OcrEngineMode.Auto),
            TrayMenuItem.Command(
                "仅系统内置 OCR（零体积）",
                () => SelectEngineMode(OcrEngineMode.SystemWinRt),
                isChecked: mode == OcrEngineMode.SystemWinRt),
            TrayMenuItem.Command(
                "仅高精度离线 OCR",
                () => SelectEngineMode(OcrEngineMode.HighAccuracyOnnx),
                isChecked: mode == OcrEngineMode.HighAccuracyOnnx),
            TrayMenuItem.Separator()
        ];

        List<OcrDiscoveredPack> readyPacks = GetReadyPacks(allPacks);
        if (readyPacks.Count > 0)
        {
            for (int i = 0; i < readyPacks.Count; i++)
            {
                OcrDiscoveredPack pack = readyPacks[i];
                string packId = pack.Descriptor.PackId;
                bool isCurrent = string.Equals(packId, activePackId, StringComparison.OrdinalIgnoreCase);
                items.Add(TrayMenuItem.Command(
                    FormatReadyPackMenuLabel(pack.Descriptor),
                    () => SelectActivePack(packId),
                    isChecked: isCurrent));
            }

            items.Add(TrayMenuItem.Separator());
        }

        if (activity == OcrPackActivityKind.Downloading)
        {
            string targetLabel = string.IsNullOrWhiteSpace(activityPackName) ? "离线包" : activityPackName;
            items.Add(TrayMenuItem.Command($"取消下载 {targetLabel}...", CancelActiveOperation));
        }
        else if (activity == OcrPackActivityKind.SelectingDirectory)
        {
            items.Add(TrayMenuItem.Command("正在选择本地离线包目录...", static () => { }, isEnabled: false));
        }
        else if (activity != OcrPackActivityKind.None)
        {
            items.Add(TrayMenuItem.Command("正在处理语言包，请稍候...", static () => { }, isEnabled: false));
        }
        else
        {
            items.Add(BuildManagePacksSubMenu(allPacks, readyPacks));
        }

        return TrayMenuItem.SubMenu("离线 OCR 引擎", items, iconKey: "IconExtractTextGeometry");
    }

    private TrayMenuItem BuildManagePacksSubMenu(
        IReadOnlyList<OcrDiscoveredPack> allPacks,
        List<OcrDiscoveredPack> readyPacks)
    {
        List<TrayMenuItem> subItems = [];

        // 1. 未安装的官方语言包一键下载
        for (int i = 0; i < allPacks.Count; i++)
        {
            OcrDiscoveredPack pack = allPacks[i];
            if (pack.Descriptor.IsCustomPack || pack.Status.IsReady)
            {
                continue;
            }

            string packId = pack.Descriptor.PackId;
            subItems.Add(TrayMenuItem.Command(
                FormatDownloadPackLabel(pack.Descriptor),
                () => ObserveFireAndForget(StartDownloadOrRepairAsync(packId))));
        }

        // 2. 已安装语言包的校验修复（官方包）与单独卸载（官方 + 社区包）
        if (readyPacks.Count > 0)
        {
            if (subItems.Count > 0)
            {
                subItems.Add(TrayMenuItem.Separator());
            }

            for (int i = 0; i < readyPacks.Count; i++)
            {
                OcrDiscoveredPack pack = readyPacks[i];
                if (pack.Descriptor.IsCustomPack)
                {
                    continue;
                }

                string packId = pack.Descriptor.PackId;
                subItems.Add(TrayMenuItem.Command(
                    $"校验 / 修复 {pack.Descriptor.DisplayName}",
                    () => ObserveFireAndForget(StartDownloadOrRepairAsync(packId))));
            }

            for (int i = 0; i < readyPacks.Count; i++)
            {
                OcrDiscoveredPack pack = readyPacks[i];
                string packId = pack.Descriptor.PackId;
                subItems.Add(TrayMenuItem.Command(
                    $"卸载 {pack.Descriptor.DisplayName}",
                    () => ObserveFireAndForget(StartUninstallPackAsync(packId)),
                    iconKey: "IconTrashGeometry",
                    isDanger: true));
            }
        }

        if (subItems.Count > 0)
        {
            subItems.Add(TrayMenuItem.Separator());
        }

        subItems.Add(TrayMenuItem.Command(
            "从本地目录导入...",
            () => ObserveFireAndForget(StartImportFromDialogAsync()),
            iconKey: "IconFolderOpenGeometry"));

        if (_openPacksDirectory is not null)
        {
            subItems.Add(TrayMenuItem.Command("打开语言包目录", _openPacksDirectory, iconKey: "IconFolderOpenGeometry"));
        }

        return TrayMenuItem.SubMenu(ManagePacksSubMenuTitle, subItems, iconKey: "IconSettingsSlidersGeometry");
    }

    internal static string FormatStatusText(
        OcrPackActivityKind activity,
        OcrPackTransferProgress? progress,
        OcrEngineMode mode,
        bool activePackReady,
        bool anyPackReady = false,
        string? activePackBadge = null,
        string? activityPackDisplayName = null)
    {
        string activeName = string.IsNullOrWhiteSpace(activityPackDisplayName)
            ? OcrPackManifest.DefaultPackDisplayName
            : activityPackDisplayName;

        if (activity == OcrPackActivityKind.Downloading)
        {
            if (progress is { Stage: "Installing" })
            {
                return $"正在校验并安装 {activeName}...";
            }

            if (progress is { TotalFiles: > 0 } p)
            {
                int currentFile = Math.Clamp(p.CompletedFiles + (p.CompletedFiles < p.TotalFiles ? 1 : 0), 1, p.TotalFiles);
                return $"正在下载 {activeName} ({p.PercentComplete}% · {currentFile}/{p.TotalFiles})...";
            }

            return $"正在下载 {activeName} (0%)...";
        }

        if (activity == OcrPackActivityKind.SelectingDirectory)
        {
            return "正在选择本地离线包目录...";
        }

        if (activity == OcrPackActivityKind.Importing)
        {
            return "正在校验并导入本地离线包...";
        }

        if (activity == OcrPackActivityKind.Uninstalling)
        {
            return $"正在卸载 {activeName}...";
        }

        string resolvedBadge = string.IsNullOrWhiteSpace(activePackBadge)
            ? $"{OcrPackManifest.DefaultPackDisplayName} · 中英极速"
            : activePackBadge;

        return mode switch
        {
            OcrEngineMode.SystemWinRt => (activePackReady || anyPackReady)
                ? "状态：系统内置 OCR（已安装高精度包）"
                : "状态：系统内置 OCR（未安装高精度包）",
            OcrEngineMode.HighAccuracyOnnx => activePackReady
                ? $"状态：高精度已就绪（{resolvedBadge}）"
                : "状态：高精度离线包未安装（需下载）",
            _ => activePackReady
                ? $"状态：高精度已就绪（{resolvedBadge}）"
                : "状态：系统内置 OCR（未安装高精度包）"
        };
    }

    internal static string FormatPackStatusBadge(OcrPackDescriptor descriptor)
    {
        if (descriptor.IsCustomPack)
        {
            return string.IsNullOrWhiteSpace(descriptor.Languages) ||
                   string.Equals(descriptor.Languages, "custom", StringComparison.OrdinalIgnoreCase)
                ? $"{descriptor.DisplayName} · 自定义"
                : $"{descriptor.DisplayName} · {descriptor.Languages}";
        }

        return string.IsNullOrWhiteSpace(descriptor.ShortLabel)
            ? descriptor.DisplayName
            : $"{descriptor.DisplayName} · {descriptor.ShortLabel}";
    }

    private static string FormatReadyPackMenuLabel(OcrPackDescriptor descriptor)
    {
        if (descriptor.IsCustomPack)
        {
            return string.IsNullOrWhiteSpace(descriptor.Languages) ||
                   string.Equals(descriptor.Languages, "custom", StringComparison.OrdinalIgnoreCase)
                ? $"{descriptor.DisplayName}（自定义）"
                : $"{descriptor.DisplayName}（自定义 · {descriptor.Languages}）";
        }

        return string.IsNullOrWhiteSpace(descriptor.ShortLabel)
            ? descriptor.DisplayName
            : $"{descriptor.DisplayName}（{descriptor.ShortLabel}）";
    }

    private static string FormatDownloadPackLabel(OcrPackDescriptor descriptor)
    {
        if (string.Equals(descriptor.PackId, OcrPackCatalog.DefaultPackId, StringComparison.OrdinalIgnoreCase))
        {
            return $"下载 中英极速包 ({descriptor.DisplayName} · ~6~13 MB)";
        }

        if (string.Equals(descriptor.PackId, OcrPackCatalog.V5MobilePackId, StringComparison.OrdinalIgnoreCase))
        {
            return $"下载 中日英繁多语包 ({descriptor.DisplayName} · ~21~27 MB)";
        }

        long packMb = Math.Max(1L, (long)Math.Round(descriptor.TotalEstimatedDownloadBytes / (1024.0 * 1024.0)));
        return $"下载 {descriptor.DisplayName} (~{packMb} MB)";
    }

    private static List<OcrDiscoveredPack> GetReadyPacks(IReadOnlyList<OcrDiscoveredPack> packs)
    {
        List<OcrDiscoveredPack> ready = [];
        for (int i = 0; i < packs.Count; i++)
        {
            if (packs[i].Status.IsReady)
            {
                ready.Add(packs[i]);
            }
        }

        return ready;
    }

    private static bool HasAnyReadyPack(IReadOnlyList<OcrDiscoveredPack> packs)
    {
        for (int i = 0; i < packs.Count; i++)
        {
            if (packs[i].Status.IsReady)
            {
                return true;
            }
        }

        return false;
    }

    private static OcrDiscoveredPack? FindPackById(IReadOnlyList<OcrDiscoveredPack> packs, string? packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            return null;
        }

        for (int i = 0; i < packs.Count; i++)
        {
            if (string.Equals(packs[i].Descriptor.PackId, packId, StringComparison.OrdinalIgnoreCase))
            {
                return packs[i];
            }
        }

        return null;
    }

    private static OcrDiscoveredPack? FindReadyActivePack(IReadOnlyList<OcrDiscoveredPack> packs, string? activePackId)
    {
        OcrDiscoveredPack? matched = FindPackById(packs, activePackId);
        return matched is { Status.IsReady: true } ? matched : null;
    }
}
