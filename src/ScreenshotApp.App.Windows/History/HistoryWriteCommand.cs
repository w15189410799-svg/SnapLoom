using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.History;

internal enum HistoryWriteCommandKind
{
    RecordCapture,
    PinSecondaryDelivery,
    UpdateOcrText
}

/// <summary>
/// 截屏/滚动/美化入库请求载荷。
/// </summary>
public sealed record HistoryCaptureInput(
    CapturedImage Image,
    HistoryDeliveryKind DeliveryKinds,
    string? SourceWindowTitle = null,
    string? SourceProcessName = null,
    byte[]? PreEncodedPngBytes = null,
    IReadOnlyList<AnnotationItem>? LocalAnnotations = null,
    int RedactionCount = 0,
    HistoryPinBinding? PinBinding = null,
    bool BypassHistory = false);

/// <summary>
/// 活贴图二次交付（复制/保存/入队/CLI）入库或覆写请求载荷。
/// </summary>
public sealed record HistoryPinDeliveryInput(
    CapturedImage BakedCompositeImage,
    HistoryDeliveryKind DeliveryKinds,
    HistoryPinBinding? PinBinding = null,
    string? SourceWindowTitle = null,
    string? SourceProcessName = null,
    byte[]? PreEncodedPngBytes = null,
    int RedactionCount = 0,
    bool BypassHistory = false);

internal sealed record HistoryWriteCommand(
    HistoryWriteCommandKind Kind,
    long ClearGeneration,
    DateTimeOffset EnqueuedAtUtc,
    CapturedImage? Image = null,
    byte[]? PreEncodedPngBytes = null,
    IReadOnlyList<AnnotationItem>? LocalAnnotations = null,
    HistoryDeliveryKind DeliveryKinds = HistoryDeliveryKind.None,
    string SourceWindowTitle = "",
    string SourceProcessName = "",
    int RedactionCount = 0,
    HistoryPinBinding? PinBinding = null,
    string? TargetEntryId = null,
    string? OcrText = null,
    bool WasPausedAtEnqueue = false);
