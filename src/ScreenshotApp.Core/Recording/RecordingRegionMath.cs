using System.Globalization;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Stitching;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Core.Recording;

/// <summary>
/// 录制选区跨屏保护与偶数像素对齐结果。
/// </summary>
public sealed record RecordingRegionPreparationResult(
    bool IsValid,
    MonitorInfo? OwnerMonitor,
    PixelRect AlignedSelectionRect,
    RecordingRegion AlignedRegion,
    bool WasCrossMonitorCropped,
    string? FailureReason = null);

/// <summary>
/// 动态截屏选区校验、跨屏单显裁剪、偶数像素对齐与防重名路径解析（纯 net8.0，零 WPF/Win32 依赖）。
/// </summary>
public static class RecordingRegionMath
{
    public const int MinRecordingDimensionPixels = 16;
    public const int DefaultMaxUniquePathAttempts = 10_000;

    /// <summary>
    /// 定位与选区重叠面积最大的单一目标显示器，安全裁剪到该显示器物理边界内，
    /// 并向下对齐为偶数宽高；若对齐后宽高小于 16px，返回失败原因不启动空窗。
    /// </summary>
    public static RecordingRegionPreparationResult PrepareRegion(
        PixelRect rawSelection,
        IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        if (rawSelection.IsEmpty)
        {
            return new RecordingRegionPreparationResult(
                IsValid: false,
                OwnerMonitor: null,
                AlignedSelectionRect: PixelRect.Empty,
                AlignedRegion: default,
                WasCrossMonitorCropped: false,
                FailureReason: "录制选区为空，请重新框选有效区域。");
        }

        if (monitors.Count == 0)
        {
            return new RecordingRegionPreparationResult(
                IsValid: false,
                OwnerMonitor: null,
                AlignedSelectionRect: PixelRect.Empty,
                AlignedRegion: default,
                WasCrossMonitorCropped: false,
                FailureReason: "未检测到可用显示器，无法启动区域录屏。");
        }

        MonitorInfo ownerMonitor = ScrollOverlayPlacementMath.ResolveOwnerMonitor(rawSelection, monitors);
        PixelRect clamped = SelectionMath.Clamp(rawSelection, ownerMonitor.PhysicalBounds);
        bool wasCrossMonitorCropped = clamped != rawSelection;

        if (clamped.IsEmpty)
        {
            return new RecordingRegionPreparationResult(
                IsValid: false,
                OwnerMonitor: ownerMonitor,
                AlignedSelectionRect: PixelRect.Empty,
                AlignedRegion: default,
                WasCrossMonitorCropped: wasCrossMonitorCropped,
                FailureReason: "选区不在任何有效显示器边界内，请重新框选。");
        }

        int alignedWidth = clamped.Width & ~1;
        int alignedHeight = clamped.Height & ~1;
        if (alignedWidth < MinRecordingDimensionPixels || alignedHeight < MinRecordingDimensionPixels)
        {
            return new RecordingRegionPreparationResult(
                IsValid: false,
                OwnerMonitor: ownerMonitor,
                AlignedSelectionRect: PixelRect.Empty,
                AlignedRegion: default,
                WasCrossMonitorCropped: wasCrossMonitorCropped,
                FailureReason: string.Create(
                    CultureInfo.InvariantCulture,
                    $"录制选区过小（对齐后为 {alignedWidth}×{alignedHeight} px，需至少 {MinRecordingDimensionPixels}×{MinRecordingDimensionPixels} px）。"));
        }

        RecordingRegion alignedRegion = new RecordingRegion(
            clamped.Left,
            clamped.Top,
            clamped.Width,
            clamped.Height).AlignEvenForVideo();

        PixelRect alignedRect = new(
            alignedRegion.Left,
            alignedRegion.Top,
            alignedRegion.Width,
            alignedRegion.Height);

        return new RecordingRegionPreparationResult(
            IsValid: true,
            OwnerMonitor: ownerMonitor,
            AlignedSelectionRect: alignedRect,
            AlignedRegion: alignedRegion,
            WasCrossMonitorCropped: wasCrossMonitorCropped);
    }

    /// <summary>
    /// 在目标目录内生成唯一不覆盖已有文件的录屏输出路径（base.ext → base_1.ext → base_2.ext ...），
    /// 并自动创建目标目录。
    /// </summary>
    public static string ResolveUniqueOutputPath(
        string directory,
        string fileName,
        RecordingFormat format,
        int maxAttempts = DefaultMaxUniquePathAttempts)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Recording output directory must not be empty.", nameof(directory));
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Recording output file name must not be empty.", nameof(fileName));
        }

        if (maxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), maxAttempts, "maxAttempts must be at least 1.");
        }

        string normalizedDirectory = Path.GetFullPath(directory.Trim());
        string safeFileName = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrWhiteSpace(safeFileName) ||
            !string.Equals(safeFileName, fileName.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("Recording file name must not contain directory separators.", nameof(fileName));
        }

        string baseName = Path.GetFileNameWithoutExtension(safeFileName);
        string extension = Path.GetExtension(safeFileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = RecordingFileNaming.GetDefaultExtension(format);
        }

        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = RecordingFileNaming.DefaultFallbackPrefix;
        }

        Directory.CreateDirectory(normalizedDirectory);

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            string candidateName = attempt == 0
                ? baseName + extension
                : string.Create(CultureInfo.InvariantCulture, $"{baseName}_{attempt}{extension}");
            string candidatePath = Path.Combine(normalizedDirectory, candidateName);
            if (!File.Exists(candidatePath))
            {
                return candidatePath;
            }
        }

        throw new IOException(
            $"Failed to allocate a unique recording output file name after {maxAttempts} attempts in '{normalizedDirectory}'.");
    }
}
