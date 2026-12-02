using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Settings;

/// <summary>
/// 设置中心「离线 OCR 引擎」单个语言包只读快照项（纯 Core 不可变 record）。
/// </summary>
public sealed record OcrPackSettingsItem
{
    public string PackId { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string Languages { get; init; } = string.Empty;

    public bool IsOfficial { get; init; }

    public bool IsReady { get; init; }

    public bool IsMissingFiles { get; init; }

    public bool IsActive { get; init; }

    public string EstimatedSizeText { get; init; } = string.Empty;

    public string StatusBadgeText { get; init; } = string.Empty;
}

/// <summary>
/// 设置中心「离线 OCR 引擎」聚合只读状态快照（纯 Core 不可变 record）。
/// </summary>
public sealed record OcrSettingsSnapshot
{
    public OcrEngineMode EngineMode { get; init; } = OcrEngineMode.Auto;

    public string ActivePackId { get; init; } = OcrPackManifest.DefaultPackId;

    public string SummaryStatusText { get; init; } = "状态：系统内置 OCR（未安装高精度包）";

    public bool IsSystemOcrChineseOnly { get; init; }

    public int WorkerIdleTimeoutSeconds { get; init; } = OcrPreferences.DefaultWorkerIdleTimeoutSeconds;

    public bool IsBusy { get; init; }

    public string ActivityLabel { get; init; } = string.Empty;

    /// <summary>
    /// 确定进度为 0~100；不确定阶段（如校验安装/卸载/选择目录）为 null。
    /// </summary>
    public double? ProgressPercent { get; init; }

    public string ProgressDetailText { get; init; } = string.Empty;

    public bool CanCancelActivity { get; init; }

    public IReadOnlyList<OcrPackSettingsItem> Packs { get; init; } = [];

    public string PacksDirectoryPath { get; init; } = string.Empty;
}
