using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Mcp;

namespace ScreenshotApp.Core.Settings;

/// <summary>
/// 设置中心左侧导航分区枚举（完整覆盖 V2.3.0 七大核心页签）。
/// </summary>
public enum SettingsNavigationSection
{
    General,
    Capture,
    Pinboard,
    Privacy,
    Ocr,
    Pipeline,
    About
}

/// <summary>
/// 本地 MCP 桥接服务端运行态分类。
/// </summary>
public enum McpBridgeRuntimeStatus
{
    Disabled,
    Running,
    Faulted
}

/// <summary>
/// 本机动态截屏（MediaFoundation H.264）编码环境只读探测快照（纯 Core 模型，严禁引用 Platform.Windows）。
/// </summary>
public sealed record RecordingEnvironmentSnapshot(
    bool IsProbed = false,
    bool IsMp4Available = false,
    bool HasHardwareH264Encoder = false,
    bool HasSoftwareH264Encoder = false,
    bool MissingMediaFeaturePack = false,
    string DiagnosticSummary = "",
    bool IsAacAvailable = false);

/// <summary>
/// 设置中心只读状态快照模型（纯 Core 不可变 record，汇总全部页签配置态与运行态数据）。
/// </summary>
public sealed record AppSettingsSnapshot
{
    // 应用与开源品牌元信息
    public string AppVersion { get; init; } = "2.3.0";

    public string BrandName { get; init; } = "SnapLoom";

    public string RepositoryUrl { get; init; } = "https://github.com/w15189410799-svg/SnapLoom";

    public string LicenseName { get; init; } = "GNU GPL-3.0";

    // 常规与热键
    public HotkeyBinding CaptureHotkey { get; init; } = HotkeyBinding.DefaultF1;

    public bool IsCaptureHotkeyRegistered { get; init; }

    public bool IsPinHotkeyRegistered { get; init; }

    public bool IsPinVisibilityHotkeyRegistered { get; init; }

    public bool IsDisableClickThroughHotkeyRegistered { get; init; }

    public double IdleDestroyTimeoutMinutes { get; init; } =
        OverlayLifecycleOptions.DefaultIdleDestroyTimeout.TotalMinutes;

    public bool HasIdleTimeoutCliOverride { get; init; }

    public int CachedWarmOverlayCount { get; init; }

    public bool IsStartupEnabled { get; init; }

    public bool IsStartupSupported { get; init; } = true;

    public bool IsProcessElevated { get; init; }

    public bool CanTogglePrivilege { get; init; }

    public string ConfigDirectoryPath { get; init; } = string.Empty;

    // 采拍与导出（子区域智能吸附 + 浮窗工具栏自定义 + 连拍队列 + 滚动长截图 + 多格式导出与快速保存 + 区域录屏 MP4/GIF）
    public bool EnableSmartSubRegionSnap { get; init; } = true;

    public OverlayToolbarPreferences OverlayToolbarPreferences { get; init; } = OverlayToolbarPreferences.CreateDefault();

    public QueuePreferences QueuePreferences { get; init; } = new();

    public int CurrentQueueCount { get; init; }

    public ScrollingPreferences ScrollingPreferences { get; init; } = new();

    public ExportPreferences ExportPreferences { get; init; } = new();

    public string DefaultQuickSaveDirectoryPath { get; init; } = string.Empty;

    public RecordingPreferences RecordingPreferences { get; init; } = new();

    public string DefaultRecordingOutputDirectoryPath { get; init; } = string.Empty;

    public RecordingEnvironmentSnapshot RecordingEnvironment { get; init; } = new();

    public bool IsRecordingSessionActive { get; init; }

    public bool IsAudioRecordingSessionActive { get; init; }

    public bool IsAudioRecordingHotkeyRegistered { get; init; }

    public bool IsAudioRecordingHotkeyConflict { get; init; }

    // 活贴图与工作台
    public PinPreferences PinPreferences { get; init; } = new();

    public int ActivePinCount { get; init; }

    public int DockedPinCount { get; init; }

    public int ClickThroughPinCount { get; init; }

    public int SavedSnapshotPinCount { get; init; }

    // 智能脱敏与隐私 + 本地截屏历史
    public PrivacyPreferences PrivacyPreferences { get; init; } = new();

    public HistoryPreferences HistoryPreferences { get; init; } = new();

    public HistoryStats HistoryStats { get; init; } = new(0, 0, 0L);

    public string HistoryDirectoryPath { get; init; } = string.Empty;

    public TimeSpan HistoryRemainingPauseDuration { get; init; } = TimeSpan.Zero;

    public bool IsHistoryHotkeyRegistered { get; init; }

    public bool IsHistoryHotkeyConflict { get; init; }

    // 离线 OCR 引擎与多语包管理
    public OcrSettingsSnapshot Ocr { get; init; } = new();

    // 自定义本地 CLI 管道与轻量本地 MCP 桥接
    public PipelinePreferences PipelinePreferences { get; init; } = new();

    public McpPreferences McpPreferences { get; init; } = new();

    public McpBridgeRuntimeStatus McpRuntimeStatus { get; init; } = McpBridgeRuntimeStatus.Disabled;

    public string? McpLastError { get; init; }

    public bool IsMcpSilenced { get; init; }

    public int McpSilenceRemainingSeconds { get; init; }

    public string McpBridgeExecutablePath { get; init; } = string.Empty;

    public bool IsMcpBridgeExecutablePresent { get; init; }

    public IReadOnlyList<McpAuditEntry> McpAuditEntries { get; init; } = [];
}
