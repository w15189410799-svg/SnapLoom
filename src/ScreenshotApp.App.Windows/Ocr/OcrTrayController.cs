using System.IO;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows.Ocr;

internal enum OcrPackActivityKind
{
    None = 0,
    Downloading = 1,
    Importing = 2,
    Uninstalling = 3,
    SelectingDirectory = 4
}

/// <summary>
/// 托盘「离线 OCR 引擎」子菜单控制器：
/// 负责引擎模式与多语言包热切换及持久化、离线包下载/修复/本地导入/单包卸载防重入编排，
/// 以及仅中文系统 OCR 单次温和引导。
/// </summary>
internal sealed partial class OcrTrayController : IDisposable
{
    public const string ChineseOnlyUpgradeHint =
        "可在托盘「离线 OCR 引擎」下载约 13 MB 高精度离线包提升英文/代码/标点精度。";

    private readonly OcrEngineRouter _router;
    private readonly OcrPackLocator _packLocator;
    private readonly OcrPackManager _packManager;
    private readonly Action<OcrEngineMode> _persistEngineMode;
    private readonly Action<string>? _persistActivePackId;
    private readonly Func<bool> _isSystemChineseOnlyProvider;
    private readonly Action<string, string, TrayBalloonIcon>? _showBalloonTip;
    private readonly Func<string?>? _pickLocalDirectory;
    private readonly Action? _openPacksDirectory;
    private readonly Action<Exception>? _onBackgroundError;
    private readonly Func<Action, bool>? _dispatchToUi;

    private readonly object _stateLock = new();
    private OcrPackActivityKind _activityKind;
    private string? _activityPackDisplayName;
    private OcrPackTransferProgress? _latestProgress;
    private CancellationTokenSource? _activeCts;
    private CachedDiscoveredPack[]? _cachedDiscoveredPacks;
    private int _discoverAllPacksCallCount;
    private int _chineseOnlyGuidanceShown;
    private int _disposed;

    public OcrTrayController(
        OcrEngineRouter router,
        OcrPackLocator packLocator,
        OcrPackManager packManager,
        Action<OcrEngineMode> persistEngineMode,
        Func<bool>? isSystemChineseOnlyProvider = null,
        Action<string, string, TrayBalloonIcon>? showBalloonTip = null,
        Func<string?>? pickLocalDirectory = null,
        Action<Exception>? onBackgroundError = null,
        Func<Action, bool>? dispatchToUi = null,
        Action<string>? persistActivePackId = null,
        Action? openPacksDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(packLocator);
        ArgumentNullException.ThrowIfNull(packManager);
        ArgumentNullException.ThrowIfNull(persistEngineMode);

        _router = router;
        _packLocator = packLocator;
        _packManager = packManager;
        _persistEngineMode = persistEngineMode;
        _persistActivePackId = persistActivePackId;
        _isSystemChineseOnlyProvider = isSystemChineseOnlyProvider ?? (() => _router.IsSystemOcrChineseOnly);
        _showBalloonTip = showBalloonTip;
        _pickLocalDirectory = pickLocalDirectory;
        _openPacksDirectory = openPacksDirectory;
        _onBackgroundError = onBackgroundError;
        _dispatchToUi = dispatchToUi;
    }

    public OcrPackActivityKind CurrentActivity
    {
        get
        {
            lock (_stateLock)
            {
                return _activityKind;
            }
        }
    }

    internal int DiscoverAllPacksCallCountForTesting => Volatile.Read(ref _discoverAllPacksCallCount);

    public void InvalidateDiscoveredPacksCache()
    {
        lock (_stateLock)
        {
            _cachedDiscoveredPacks = null;
        }
    }

    private CachedDiscoveredPack[] GetCachedDiscoveredPacks(bool forceRefresh)
    {
        if (!forceRefresh)
        {
            lock (_stateLock)
            {
                if (_cachedDiscoveredPacks is { } cached)
                {
                    return cached;
                }
            }
        }

        IReadOnlyList<OcrDiscoveredPack> rawPacks = _packLocator.DiscoverAllPacks();
        _ = Interlocked.Increment(ref _discoverAllPacksCallCount);

        CachedDiscoveredPack[] snapshot = new CachedDiscoveredPack[rawPacks.Count];
        for (int i = 0; i < rawPacks.Count; i++)
        {
            OcrDiscoveredPack discovered = rawPacks[i];
            bool hasExistingDir = Directory.Exists(discovered.ConfiguredPackDirectory) ||
                (!string.IsNullOrWhiteSpace(discovered.Status.PackDirectory) && Directory.Exists(discovered.Status.PackDirectory));
            snapshot[i] = new CachedDiscoveredPack(discovered, hasExistingDir);
        }

        lock (_stateLock)
        {
            _cachedDiscoveredPacks = snapshot;
        }

        return snapshot;
    }

    private OcrDiscoveredPack[] GetDiscoveredPacksList(bool forceRefresh)
    {
        CachedDiscoveredPack[] cached = GetCachedDiscoveredPacks(forceRefresh);
        OcrDiscoveredPack[] list = new OcrDiscoveredPack[cached.Length];
        for (int i = 0; i < cached.Length; i++)
        {
            list[i] = cached[i].Pack;
        }

        return list;
    }

    private readonly record struct CachedDiscoveredPack(OcrDiscoveredPack Pack, bool HasExistingPackDirectory);

    public void SelectEngineMode(OcrEngineMode targetMode)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _router.Mode = targetMode;
        _persistEngineMode(targetMode);

        if (targetMode == OcrEngineMode.SystemWinRt)
        {
            ObserveFireAndForget(_router.StopActiveWorkerAsync());
        }

        OcrDiscoveredPack? activePack = FindReadyActivePack(GetDiscoveredPacksList(forceRefresh: false), _router.ActivePackId);
        bool packReady = activePack is not null;
        string activeLabel = activePack is not null
            ? FormatPackStatusBadge(activePack.Descriptor)
            : OcrPackManifest.DefaultPackDisplayName;

        string message = targetMode switch
        {
            OcrEngineMode.SystemWinRt => "已切换为仅系统内置 OCR（零体积），并已释放高精度子进程。",
            OcrEngineMode.HighAccuracyOnnx => packReady
                ? $"已切换为仅高精度离线 OCR（{activeLabel}）。"
                : "已切换为仅高精度离线 OCR，尚未安装离线包，请在托盘菜单下载或导入。",
            _ => packReady
                ? $"已切换为自动模式，将优先使用高精度离线 OCR（{activeLabel}）。"
                : "已切换为自动模式，当前将使用系统内置 OCR。"
        };

        NotifyBalloon("离线 OCR 引擎已更新", message, TrayBalloonIcon.Info);
        NotifyStateChanged();
    }

    public void SelectActivePack(string packId)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            string.IsNullOrWhiteSpace(packId) ||
            !OcrPackIdRules.IsValidPackId(packId.Trim()))
        {
            return;
        }

        string normalized = packId.Trim();
        OcrPackStatus status = _packLocator.InspectPack(normalized);
        if (!status.IsReady)
        {
            NotifyBalloon(
                "语言包尚未就绪",
                $"语言包 {status.DisplayName} 文件不完整，请先下载或校验修复。",
                TrayBalloonIcon.Warning);
            return;
        }

        _ = _router.SetActivePack(normalized);
        _persistActivePackId?.Invoke(normalized);

        IReadOnlyList<OcrDiscoveredPack> allPacks = GetDiscoveredPacksList(forceRefresh: false);
        OcrDiscoveredPack? selected = FindPackById(allPacks, normalized);
        string badge = selected is not null
            ? FormatPackStatusBadge(selected.Descriptor)
            : status.DisplayName;

        NotifyBalloon(
            "离线 OCR 语言包已切换",
            $"当前激活：{badge}，旧推理子进程已释放，下次识别将立即生效。",
            TrayBalloonIcon.Info);
        NotifyStateChanged();
    }

    public bool TryConsumeChineseOnlyGuidance(OcrStatus completedStatus, out string? hintMessage)
    {
        hintMessage = null;
        if (Volatile.Read(ref _disposed) != 0 ||
            completedStatus is not (OcrStatus.Success or OcrStatus.NoTextFound))
        {
            return false;
        }

        if (_router.Mode == OcrEngineMode.HighAccuracyOnnx || HasAnyReadyPack(GetDiscoveredPacksList(forceRefresh: false)))
        {
            return false;
        }

        if (!_isSystemChineseOnlyProvider())
        {
            return false;
        }

        if (Interlocked.CompareExchange(ref _chineseOnlyGuidanceShown, 1, 0) != 0)
        {
            return false;
        }

        hintMessage = ChineseOnlyUpgradeHint;
        return true;
    }

    public string FormatSelectionOcrExtractedMessage(int characterCount)
    {
        string baseMessage = SensitiveRedactionSummaryFormatter.FormatSelectionTextCopiedTrayMessage(characterCount);
        return TryConsumeChineseOnlyGuidance(OcrStatus.Success, out string? hint) && !string.IsNullOrEmpty(hint)
            ? $"{baseMessage}\n{hint}"
            : baseMessage;
    }

    public void NotifyChineseOnlyGuidanceAfterOcr(OcrStatus completedStatus)
    {
        if (TryConsumeChineseOnlyGuidance(completedStatus, out string? hint) && !string.IsNullOrEmpty(hint))
        {
            NotifyBalloon("可提升离线 OCR 精度", $"当前系统仅安装中文 OCR，{hint}", TrayBalloonIcon.Info);
        }
    }

    private void NotifyBalloon(string title, string message, TrayBalloonIcon icon)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _showBalloonTip?.Invoke(title, message, icon);
        }
    }

    private void ObserveFireAndForget(Task task)
    {
        if (task.IsCompletedSuccessfully)
        {
            return;
        }

        _ = task.ContinueWith(
            completed =>
            {
                if (completed.Exception is { } aggregate)
                {
                    _onBackgroundError?.Invoke(aggregate.Flatten().InnerException ?? aggregate);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
