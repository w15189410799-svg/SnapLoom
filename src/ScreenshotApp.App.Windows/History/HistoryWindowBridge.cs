using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 历史画廊单次复现或管理动作的轻量结果（供就地胶囊反馈与单测断言）。
/// </summary>
public sealed record HistoryActionOutcome(bool Succeeded, string Message);

/// <summary>
/// 历史画廊单张按需补做 OCR 并回写索引的结构化结果。
/// </summary>
public sealed record HistoryOcrOutcome(
    bool Succeeded,
    string Text,
    string Message,
    HistoryEntry? UpdatedEntry = null);

/// <summary>
/// 历史快搜浮窗与宿主 App 之间的解耦桥接门面（仿 SettingsWindowBridge，支持 STA 单测 100% Mock 驱动）。
/// 所有复现动作显式携带 bypassHistory 参数，确保历史画廊复现 100% 零回环重复入库。
/// </summary>
public sealed class HistoryWindowBridge
{
    public event Action? StateChanged;

    internal bool HasStateChangedSubscribers => StateChanged is not null;

    public required Func<HistoryQuery, IReadOnlyList<HistoryEntry>> QueryEntries { get; init; }

    public required Func<HistoryStats> GetStats { get; init; }

    public required Func<bool> IsHistoryEnabled { get; init; }

    public required Func<TimeSpan> GetRemainingPauseDuration { get; init; }

    /// <summary>
    /// 后台按需读取缩略图原始字节（绝不向 WPF 暴露文件路径 UriSource，保证零文件占锁）。
    /// </summary>
    public required Func<HistoryEntry, byte[]?> ReadThumbnailBytes { get; init; }

    /// <summary>
    /// 后台按需读取原图 PNG 字节（供右侧预览解码或零二次编码复现）。
    /// </summary>
    public required Func<HistoryEntry, byte[]?> ReadImageBytes { get; init; }

    public required Action PauseHistoryFor15Minutes { get; init; }

    public required Action ResumeHistory { get; init; }

    public required Func<string, bool, HistoryEntry?> SetPinned { get; init; }

    public required Func<string, bool> DeleteEntry { get; init; }

    public required Action ClearAllHistory { get; init; }

    /// <summary>
    /// 复现复制到系统剪贴板（第 2 参数为 bypassHistory，历史画廊恒传 true）。
    /// </summary>
    public required Func<HistoryEntry, bool, HistoryActionOutcome> CopyImage { get; init; }

    /// <summary>
    /// 另存为选中历史图像（第 2 参数为 bypassHistory，历史画廊恒传 true 防回环）。
    /// </summary>
    public Func<HistoryEntry, bool, HistoryActionOutcome>? SaveImage { get; init; }

    /// <summary>
    /// 静默快速保存选中历史图像（第 2 参数为 bypassHistory，历史画廊恒传 true 防回环）。
    /// </summary>
    public Func<HistoryEntry, bool, HistoryActionOutcome>? QuickSaveImage { get; init; }

    /// <summary>
    /// 复现贴图到桌面（第 2 参数为 bypassHistory，历史画廊恒传 true）。
    /// </summary>
    public required Func<HistoryEntry, bool, HistoryActionOutcome> PinImage { get; init; }

    /// <summary>
    /// 复现加入连拍队列（第 2 参数为 bypassHistory，历史画廊恒传 true）。
    /// </summary>
    public required Func<HistoryEntry, bool, HistoryActionOutcome> EnqueueImage { get; init; }

    /// <summary>
    /// 复现打开美化出片预览窗（第 2 参数为 bypassHistory，历史画廊恒传 true）。
    /// </summary>
    public required Func<HistoryEntry, bool, HistoryActionOutcome> BeautifyImage { get; init; }

    public Func<IReadOnlyList<CustomActionConfig>>? GetEnabledSingleCustomActions { get; init; }

    /// <summary>
    /// 对历史条目运行单图自定义 CLI 动作（第 3 参数为 bypassHistory，历史画廊恒传 true）。
    /// </summary>
    public Func<HistoryEntry, CustomActionConfig, bool, CancellationToken, Task<HistoryActionOutcome>>? RunCustomActionAsync { get; init; }

    /// <summary>
    /// 对历史条目的已烘焙磁盘成图按需补做离线 OCR 并回写索引（绝不触发自动脱敏）。
    /// </summary>
    public Func<HistoryEntry, CancellationToken, Task<HistoryOcrOutcome>>? RecognizeAndSaveOcrAsync { get; init; }

    public required Func<string, bool> CopyText { get; init; }

    /// <summary>
    /// 复制历史原图完整本地绝对路径到剪贴板（走原生 Win32 OpenClipboard）。
    /// </summary>
    public Func<HistoryEntry, HistoryActionOutcome>? CopyFilePath { get; init; }

    public required Func<HistoryEntry, HistoryActionOutcome> RevealInExplorer { get; init; }

    public void NotifyStateChanged()
    {
        StateChanged?.Invoke();
    }
}
