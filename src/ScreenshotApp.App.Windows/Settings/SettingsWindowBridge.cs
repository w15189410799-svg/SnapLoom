using ScreenshotApp.App.Windows.Pipeline;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Settings;

/// <summary>
/// 设置中心与 App 宿主之间的解耦桥接门面（支持 App.Windows STA 单测 100% Mock 驱动）。
/// </summary>
public sealed class SettingsWindowBridge
{
    public required Func<AppSettingsSnapshot> GetSnapshot { get; init; }

    public event Action? StateChanged;

    public event Action<HotkeyBinding>? RecordedGlobalHotkeyIntercepted;

    public required Func<HotkeyBinding, (bool Succeeded, string Message)> TryApplyCaptureHotkey { get; init; }

    public Action<bool>? SetCaptureHotkeyRecordingMode { get; init; }

    public required Action<TimeSpan> SetIdleDestroyTimeout { get; init; }

    public required Action DestroyWarmWindowsNow { get; init; }

    public required Func<bool, (bool Succeeded, string? Message)> SetStartupEnabled { get; init; }

    public required Action TogglePrivilegeMode { get; init; }

    public required Action OpenConfigDirectory { get; init; }

    // 采拍与导出页签选区智能子区域吸附与浮窗工具栏自定义回调（保持可空以确保既有单测构造零破坏兼容）
    public Action<bool>? UpdateSmartSubRegionSnap { get; init; }

    public Action<OverlayToolbarPreferences>? UpdateOverlayToolbarPreferences { get; init; }

    public required Action<QueuePreferences> UpdateQueuePreferences { get; init; }

    public required Action ShowQueueDock { get; init; }

    public required Action ClearQueue { get; init; }

    public required Action<ScrollingPreferences> UpdateScrollingPreferences { get; init; }

    public required Action<PinPreferences> UpdatePinPreferences { get; init; }

    public required Action SavePinWorkspace { get; init; }

    public required Action RestorePinWorkspace { get; init; }

    public required Action ClearPinWorkspace { get; init; }

    public required Action DockAllPins { get; init; }

    public required Action UndockAllPins { get; init; }

    public required Action DisableAllPinClickThrough { get; init; }

    public required Action<PrivacyPreferences> UpdatePrivacyPreferences { get; init; }

    public Func<(bool Succeeded, string Message)>? TryRebindCaptureHotkey { get; init; }

    public Func<(bool Succeeded, string Message)>? TryRebindPinHotkey { get; init; }

    public Func<(bool Succeeded, string Message)>? TryRebindPinVisibilityHotkey { get; init; }

    public Func<(bool Succeeded, string Message)>? TryRebindDisablePinClickThroughHotkey { get; init; }

    // 离线 OCR 引擎与多语包管理回调（保持可空以确保既有单测构造向后兼容）
    public Action<OcrEngineMode>? SelectOcrEngineMode { get; init; }

    public Action<string>? SelectOcrActivePack { get; init; }

    public Action<string>? DownloadOrRepairOcrPack { get; init; }

    public Action<string>? UninstallOcrPack { get; init; }

    public Action? ImportOcrPackFromDirectory { get; init; }

    public Action? CancelOcrPackActivity { get; init; }

    public Action? OpenOcrPacksDirectory { get; init; }

    public Action? RefreshOcrPacks { get; init; }

    public Action? PrepareOcrSection { get; init; }

    public Action? PrepareHistorySection { get; init; }

    // 关于页安全外部链接回调（仅放行 https://）
    public Action<string>? OpenExternalUrl { get; init; }

    // 管道与 MCP 页签回调（保持可空以确保既有单测构造零破坏兼容）
    public Action<PipelinePreferences>? UpdatePipelinePreferences { get; init; }

    public Func<CustomActionConfig, CancellationToken, Task<CustomActionTestRunResult>>? TestRunCustomAction { get; init; }

    public Func<string?>? BrowseExecutableFile { get; init; }

    public Func<string?>? BrowseWorkingDirectory { get; init; }

    public Action<McpPreferences>? UpdateMcpPreferences { get; init; }

    public Func<string, bool>? CopyTextToClipboard { get; init; }

    public Action? ClearMcpSilence { get; init; }

    public Action? ClearMcpAudit { get; init; }

    // 隐私与历史页签本地历史库回调（保持可空以确保既有单测构造零破坏兼容）
    public Action<HistoryPreferences>? UpdateHistoryPreferences { get; init; }

    public Func<HotkeyBinding?, (bool Succeeded, string Message)>? TryApplyHistoryHotkey { get; init; }

    public Func<(bool Succeeded, string Message)>? TryRebindHistoryHotkey { get; init; }

    public Action? OpenHistoryGallery { get; init; }

    public Action? OpenHistoryDirectory { get; init; }

    public Action? ResumeHistoryRecording { get; init; }

    public Action? ClearAllHistory { get; init; }

    // 采拍与导出页签多格式导出与快速保存回调（保持可空以确保既有单测构造零破坏兼容）
    public Action<ExportPreferences>? UpdateExportPreferences { get; init; }

    public Func<string?>? BrowseQuickSaveDirectory { get; init; }

    public Action? OpenQuickSaveDirectory { get; init; }

    // 采拍与导出页签动态截屏（MP4 / GIF）回调（保持可空以确保既有单测构造零破坏兼容）
    public Action<RecordingPreferences>? UpdateRecordingPreferences { get; init; }

    public Func<string?>? BrowseRecordingOutputDirectory { get; init; }

    public Action? OpenRecordingOutputDirectory { get; init; }

    public Func<RecordingEnvironmentSnapshot>? ProbeRecordingEnvironment { get; init; }

    public Func<bool, CancellationToken, Task<RecordingEnvironmentSnapshot>>? ProbeRecordingEnvironmentAsync { get; init; }

    public Func<HotkeyBinding?, (bool Succeeded, string Message)>? TryApplyAudioRecordingHotkey { get; init; }

    public Func<(bool Succeeded, string Message)>? TryRebindAudioRecordingHotkey { get; init; }

    internal bool HasStateChangedSubscribers => StateChanged is not null;

    internal bool HasRecordedGlobalHotkeySubscribers => RecordedGlobalHotkeyIntercepted is not null;

    public void NotifyStateChanged()
    {
        StateChanged?.Invoke();
    }

    public void ForwardInterceptedGlobalHotkey(HotkeyBinding binding)
    {
        RecordedGlobalHotkeyIntercepted?.Invoke(binding);
    }
}
