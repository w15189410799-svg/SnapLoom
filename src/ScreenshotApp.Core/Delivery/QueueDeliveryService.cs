using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Delivery;

public enum QueueDeliveryKind
{
    FileDropList,
    SmartCollage,
    FormattedPaths
}

/// <summary>
/// 队列一键交付操作结果。
/// </summary>
public sealed record QueueDeliveryResult(
    bool Succeeded,
    QueueDeliveryKind Kind,
    int DeliveredItemCount,
    string? FailureReason = null,
    IReadOnlyList<string>? DeliveredFilePaths = null,
    string? FormattedText = null,
    CollageRenderResult? CollageResult = null,
    bool IsBeautified = false,
    IReadOnlyList<Guid>? DeliveredItemIds = null)
{
    public IReadOnlyList<string> EffectiveFilePaths => DeliveredFilePaths ?? [];

    public IReadOnlyList<Guid> EffectiveItemIds => DeliveredItemIds ?? [];

    public static QueueDeliveryResult Fail(QueueDeliveryKind kind, string reason)
    {
        return new QueueDeliveryResult(false, kind, 0, reason);
    }
}

/// <summary>
/// 原始高清智能拼图预览构建结果（不写剪贴板、不清空队列、不提前套美化外壳，供实时美化预览使用）。
/// </summary>
public sealed record SmartCollagePreviewBuildResult(
    bool Succeeded,
    CollageRenderResult? CollageResult = null,
    IReadOnlyList<Guid>? DeliveredItemIds = null,
    string? FailureReason = null)
{
    public IReadOnlyList<Guid> EffectiveItemIds => DeliveredItemIds ?? [];

    public static SmartCollagePreviewBuildResult Fail(string reason)
    {
        return new SmartCollagePreviewBuildResult(false, FailureReason: reason);
    }
}

/// <summary>
/// 连拍队列 3 种一键交付统一协调器（纯 Core，通过 IClipboardService 交付，无 Win32/WPF 依赖）：
/// 1. 多图独立粘贴（CF_HDROP 文件列表）；
/// 2. 一键智能拼图粘贴（纵向 / 横向 / 2 列网格 + 步骤角标）；
/// 3. 一键复制本地绝对路径（换行列表或 @path1 @path2 格式，面向 Coding Agent）。
/// </summary>
public sealed class QueueDeliveryService
{
    private readonly StagingQueueController _queue;
    private readonly IQueueImageStore _imageStore;
    private readonly IClipboardService _clipboardService;

    public QueueDeliveryService(
        StagingQueueController queue,
        IQueueImageStore imageStore,
        IClipboardService clipboardService)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(imageStore);
        ArgumentNullException.ThrowIfNull(clipboardService);

        _queue = queue;
        _imageStore = imageStore;
        _clipboardService = clipboardService;
    }

    public QueueDeliveryResult DeliverFileDropList(bool clearQueueOnSuccess = false)
    {
        IReadOnlyList<StagingQueueItem> items = _queue.GetItemsSnapshot();
        if (items.Count == 0)
        {
            return QueueDeliveryResult.Fail(QueueDeliveryKind.FileDropList, "Staging queue is empty.");
        }

        string[] paths = new string[items.Count];
        Guid[] deliveredIds = new Guid[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            string filePath = items[i].FilePath;
            if (!_imageStore.Exists(filePath))
            {
                return QueueDeliveryResult.Fail(
                    QueueDeliveryKind.FileDropList,
                    $"Cached image file is missing for queue item {i + 1}: {filePath}");
            }

            paths[i] = filePath;
            deliveredIds[i] = items[i].Id;
        }

        if (!_clipboardService.SetFileDropList(paths))
        {
            return QueueDeliveryResult.Fail(QueueDeliveryKind.FileDropList, "Failed to write file drop list to clipboard.");
        }

        _queue.MarkFilesDelivered(paths);
        if (clearQueueOnSuccess)
        {
            _queue.RemoveByIds(deliveredIds);
        }

        return new QueueDeliveryResult(
            Succeeded: true,
            Kind: QueueDeliveryKind.FileDropList,
            DeliveredItemCount: paths.Length,
            DeliveredFilePaths: paths,
            DeliveredItemIds: deliveredIds);
    }

    public SmartCollagePreviewBuildResult BuildSmartCollageForPreview(CollageOptions? options = null)
    {
        IReadOnlyList<StagingQueueItem> items = _queue.GetItemsSnapshot();
        if (items.Count == 0)
        {
            return SmartCollagePreviewBuildResult.Fail("Staging queue is empty.");
        }

        CapturedImage[] images = new CapturedImage[items.Count];
        Guid[] deliveredIds = new Guid[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            string filePath = items[i].FilePath;
            byte[]? pngBytes = _imageStore.TryReadPngBytes(filePath);
            if (pngBytes is null || pngBytes.Length == 0)
            {
                return SmartCollagePreviewBuildResult.Fail(
                    $"Failed to read cached PNG file for queue item {i + 1}: {filePath}");
            }

            CapturedImage? decoded = ImageCodec.DecodePng(pngBytes);
            if (decoded is null)
            {
                return SmartCollagePreviewBuildResult.Fail(
                    $"Failed to decode cached PNG file for queue item {i + 1}: {filePath}");
            }

            images[i] = decoded;
            deliveredIds[i] = items[i].Id;
        }

        CollageRenderResult collageResult = SmartCollageRenderer.Render(images, options);
        return new SmartCollagePreviewBuildResult(
            Succeeded: true,
            CollageResult: collageResult,
            DeliveredItemIds: deliveredIds);
    }

    public int RemoveDeliveredItems(IReadOnlyList<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        return _queue.RemoveByIds(itemIds);
    }

    public QueueDeliveryResult DeliverSmartCollage(
        CollageOptions? options = null,
        bool clearQueueOnSuccess = false,
        BeautifyOptions? beautifyOptions = null)
    {
        SmartCollagePreviewBuildResult preview = BuildSmartCollageForPreview(options);
        if (!preview.Succeeded || preview.CollageResult is null)
        {
            return QueueDeliveryResult.Fail(
                QueueDeliveryKind.SmartCollage,
                preview.FailureReason ?? "Failed to build smart collage.");
        }

        CollageRenderResult finalCollage = preview.CollageResult;
        bool isBeautified = beautifyOptions is not null;
        if (beautifyOptions is not null)
        {
            CapturedImage beautifiedImage = ImageBeautifier.Render(finalCollage.Image, beautifyOptions);
            byte[] beautifiedPng = ImageCodec.EncodePng(beautifiedImage);
            finalCollage = new CollageRenderResult(beautifiedImage, beautifiedPng, finalCollage.LayoutPlan);
        }

        CapturedImage deliveryImage = finalCollage.Image;
        bool copied = _clipboardService.SetImage(
            deliveryImage.GetPixelBytes(),
            deliveryImage.Width,
            deliveryImage.Height,
            deliveryImage.Stride,
            finalCollage.PngBytes);

        if (!copied)
        {
            return QueueDeliveryResult.Fail(QueueDeliveryKind.SmartCollage, "Failed to write collage image to clipboard.");
        }

        if (clearQueueOnSuccess)
        {
            _queue.RemoveByIds(preview.EffectiveItemIds);
        }

        return new QueueDeliveryResult(
            Succeeded: true,
            Kind: QueueDeliveryKind.SmartCollage,
            DeliveredItemCount: preview.EffectiveItemIds.Count,
            CollageResult: finalCollage,
            IsBeautified: isBeautified,
            DeliveredItemIds: preview.EffectiveItemIds);
    }

    public QueueDeliveryResult DeliverFormattedPaths(AiPathFormatOptions? options = null, bool clearQueueOnSuccess = false)
    {
        IReadOnlyList<StagingQueueItem> items = _queue.GetItemsSnapshot();
        if (items.Count == 0)
        {
            return QueueDeliveryResult.Fail(QueueDeliveryKind.FormattedPaths, "Staging queue is empty.");
        }

        string[] paths = new string[items.Count];
        Guid[] deliveredIds = new Guid[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            string filePath = items[i].FilePath;
            if (!_imageStore.Exists(filePath))
            {
                return QueueDeliveryResult.Fail(
                    QueueDeliveryKind.FormattedPaths,
                    $"Cached image file is missing for queue item {i + 1}: {filePath}");
            }

            paths[i] = filePath;
            deliveredIds[i] = items[i].Id;
        }

        string formattedText = AiPathFormatter.Format(paths, options);
        if (!_clipboardService.SetText(formattedText))
        {
            return QueueDeliveryResult.Fail(QueueDeliveryKind.FormattedPaths, "Failed to write formatted paths to clipboard.");
        }

        _queue.MarkFilesDelivered(paths);
        if (clearQueueOnSuccess)
        {
            _queue.RemoveByIds(deliveredIds);
        }

        return new QueueDeliveryResult(
            Succeeded: true,
            Kind: QueueDeliveryKind.FormattedPaths,
            DeliveredItemCount: paths.Length,
            DeliveredFilePaths: paths,
            FormattedText: formattedText,
            DeliveredItemIds: deliveredIds);
    }
}
