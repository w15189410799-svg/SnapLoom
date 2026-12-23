using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 轻量贴图工作台快照清单模型（JSON 持久化根结构，纯 Core 零平台依赖）。
/// </summary>
public sealed record PinWorkspaceSnapshot
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public DateTimeOffset SavedAtUtc { get; init; }

    public IReadOnlyList<PinWorkspaceSnapshotItem> Items { get; init; } = [];
}

/// <summary>
/// 单张贴图在工作台快照中的完整状态条目；预留可空 AnnotationsPayload 供 Task 34 非破坏性矢量标注接入。
/// </summary>
public sealed record PinWorkspaceSnapshotItem
{
    public string Id { get; init; } = string.Empty;

    public string ImageFileName { get; init; } = string.Empty;

    public PixelRect PhysicalBounds { get; init; }

    public double Scale { get; init; } = 1.0;

    public double Opacity { get; init; } = PinWindowMath.MaxOpacity;

    public bool IsClickThrough { get; init; }

    public bool IsThumbnailCollapsed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PixelRect? PreCollapseBounds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PreCollapseScale { get; init; }

    public PinDockEdge DockEdge { get; init; } = PinDockEdge.None;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PixelRect? PreDockBounds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PreDockScale { get; init; }

    public bool PreDockThumbnailCollapsed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? AnnotationsPayload { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PinMarker? Marker { get; init; }

    /// <summary>
    /// 运行态关联的贴图内存图像（序列化到 workspace.json 时忽略，由同目录独立 PNG 文件持久化）。
    /// </summary>
    [JsonIgnore]
    public CapturedImage? Image { get; init; }
}

/// <summary>
/// 贴图工作台快照保存结果。
/// </summary>
public sealed record PinWorkspaceSnapshotSaveResult(
    bool Succeeded,
    int SavedCount,
    int SkippedCount,
    long TotalBytesWritten,
    string? WarningMessage = null);

/// <summary>
/// 贴图工作台快照容错加载结果。
/// </summary>
public sealed record PinWorkspaceSnapshotLoadResult(
    PinWorkspaceSnapshot? Snapshot,
    int SkippedItemCount,
    string? WarningMessage = null)
{
    public bool HasItems => Snapshot is { Items.Count: > 0 };

    public static PinWorkspaceSnapshotLoadResult Empty(string? warningMessage = null, int skippedItemCount = 0)
    {
        return new PinWorkspaceSnapshotLoadResult(null, skippedItemCount, warningMessage);
    }
}
