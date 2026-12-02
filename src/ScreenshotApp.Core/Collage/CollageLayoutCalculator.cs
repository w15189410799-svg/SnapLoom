using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Collage;

/// <summary>
/// 纯数学智能拼图布局计算器：
/// - 统一使用二维轨道网格模型覆盖纵向拼接（1 列）、横向对比（1 行）与 2 列网格；
/// - 正常尺寸下保持 1:1 物理像素不放大不模糊；超过安全画布上限时自动等比缩放到安全尺寸并严格收敛在上限以内；
/// - 计算每个子图的单元区域、实际图像绘制区域及防越界步骤角标位置。
/// </summary>
public static class CollageLayoutCalculator
{
    public static CollageLayoutPlan ComputeLayout(
        IReadOnlyList<CollageTileSize> tileSizes,
        CollageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tileSizes);

        if (tileSizes.Count == 0)
        {
            throw new ArgumentException("At least one tile is required to compute a collage layout.", nameof(tileSizes));
        }

        CollageOptions effective = options ?? new CollageOptions();
        int count = tileSizes.Count;

        int columns = effective.Layout switch
        {
            CollageLayout.Vertical => 1,
            CollageLayout.Horizontal => count,
            CollageLayout.GridTwoColumn => Math.Min(2, count),
            _ => throw new ArgumentOutOfRangeException(nameof(options), effective.Layout, "Unsupported collage layout.")
        };

        int rows = (count + columns - 1) / columns;

        int[] rawColWidths = new int[columns];
        int[] rawRowHeights = new int[rows];

        for (int i = 0; i < count; i++)
        {
            CollageTileSize tile = tileSizes[i];
            if (tile.Width <= 0 || tile.Height <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(tileSizes),
                    tile,
                    $"Tile at index {i} must have positive width and height.");
            }

            int row = i / columns;
            int col = i % columns;

            if (tile.Width > rawColWidths[col])
            {
                rawColWidths[col] = tile.Width;
            }

            if (tile.Height > rawRowHeights[row])
            {
                rawRowHeights[row] = tile.Height;
            }
        }

        if (columns > effective.MaxCanvasDimension ||
            rows > effective.MaxCanvasDimension ||
            ((long)columns * rows) > effective.MaxCanvasPixels)
        {
            throw new InvalidOperationException(
                $"Collage grid ({columns}x{rows}) cannot fit within configured limits (MaxCanvasDimension={effective.MaxCanvasDimension}, MaxCanvasPixels={effective.MaxCanvasPixels}).");
        }

        long rawWidth = ((long)effective.Padding * 2L) + Sum(rawColWidths) + ((long)effective.Spacing * (columns - 1));
        long rawHeight = ((long)effective.Padding * 2L) + Sum(rawRowHeights) + ((long)effective.Spacing * (rows - 1));

        double scale = ComputeScaleFactor(rawWidth, rawHeight, effective.MaxCanvasDimension, effective.MaxCanvasPixels);

        int padding;
        int spacing;
        int[] tileWidths = new int[count];
        int[] tileHeights = new int[count];
        int[] colWidths = new int[columns];
        int[] rowHeights = new int[rows];
        long canvasWidth64;
        long canvasHeight64;

        if (scale >= 1.0)
        {
            scale = 1.0;
            padding = effective.Padding;
            spacing = effective.Spacing;

            for (int i = 0; i < count; i++)
            {
                tileWidths[i] = tileSizes[i].Width;
                tileHeights[i] = tileSizes[i].Height;
            }

            Array.Copy(rawColWidths, colWidths, columns);
            Array.Copy(rawRowHeights, rowHeights, rows);
            canvasWidth64 = rawWidth;
            canvasHeight64 = rawHeight;
        }
        else
        {
            ComputeScaledTracks(
                tileSizes,
                columns,
                rows,
                effective.Padding,
                effective.Spacing,
                scale,
                tileWidths,
                tileHeights,
                colWidths,
                rowHeights,
                out padding,
                out spacing,
                out canvasWidth64,
                out canvasHeight64);

            // 若因小图 Math.Max(1, ...) 抬升导致汇总尺寸或总像素略超上限，先迭代收紧等比缩放因子。
            for (int iter = 0; iter < 16 && ExceedsLimits(canvasWidth64, canvasHeight64, effective); iter++)
            {
                double shrink = 1.0;
                if (canvasWidth64 > effective.MaxCanvasDimension)
                {
                    shrink = Math.Min(shrink, (double)effective.MaxCanvasDimension / canvasWidth64);
                }

                if (canvasHeight64 > effective.MaxCanvasDimension)
                {
                    shrink = Math.Min(shrink, (double)effective.MaxCanvasDimension / canvasHeight64);
                }

                long currentPixels = canvasWidth64 * canvasHeight64;
                if (currentPixels > effective.MaxCanvasPixels)
                {
                    shrink = Math.Min(shrink, Math.Sqrt((double)effective.MaxCanvasPixels / currentPixels));
                }

                scale *= Math.Min(shrink, 0.999);
                ComputeScaledTracks(
                    tileSizes,
                    columns,
                    rows,
                    effective.Padding,
                    effective.Spacing,
                    scale,
                    tileWidths,
                    tileHeights,
                    colWidths,
                    rowHeights,
                    out padding,
                    out spacing,
                    out canvasWidth64,
                    out canvasHeight64);
            }

            // 极端长宽比兜底：若单一方向已触底 1px 而另一方向仍超限，精确扣减可压缩的最大轨道直至严格满足所有上限。
            if (ExceedsLimits(canvasWidth64, canvasHeight64, effective))
            {
                EnforceStrictCanvasLimits(
                    columns,
                    rows,
                    effective,
                    tileWidths,
                    tileHeights,
                    colWidths,
                    rowHeights,
                    ref padding,
                    ref spacing,
                    ref canvasWidth64,
                    ref canvasHeight64);
            }
        }

        if (canvasWidth64 <= 0 ||
            canvasHeight64 <= 0 ||
            canvasWidth64 > int.MaxValue ||
            canvasHeight64 > int.MaxValue ||
            ExceedsLimits(canvasWidth64, canvasHeight64, effective))
        {
            throw new InvalidOperationException("Computed collage canvas dimensions exceed supported limits.");
        }

        int canvasWidth = (int)canvasWidth64;
        int canvasHeight = (int)canvasHeight64;

        int[] colOffsets = new int[columns];
        int currentX = padding;
        for (int c = 0; c < columns; c++)
        {
            colOffsets[c] = currentX;
            currentX += colWidths[c] + spacing;
        }

        int[] rowOffsets = new int[rows];
        int currentY = padding;
        for (int r = 0; r < rows; r++)
        {
            rowOffsets[r] = currentY;
            currentY += rowHeights[r] + spacing;
        }

        CollageTilePlacement[] placements = new CollageTilePlacement[count];
        for (int i = 0; i < count; i++)
        {
            int row = i / columns;
            int col = i % columns;
            int stepNumber = i + 1;

            PixelRect cellBounds = new(colOffsets[col], rowOffsets[row], colWidths[col], rowHeights[row]);
            int imageX = AlignOffset(cellBounds.Left, cellBounds.Width, tileWidths[i], effective.CrossAxisAlignment);
            int imageY = AlignOffset(cellBounds.Top, cellBounds.Height, tileHeights[i], effective.CrossAxisAlignment);
            PixelRect imageBounds = new(imageX, imageY, tileWidths[i], tileHeights[i]);

            PixelRect badgeBounds = effective.ShowStepBadges
                ? ComputeBadgeBounds(imageBounds, stepNumber)
                : PixelRect.Empty;

            placements[i] = new CollageTilePlacement(stepNumber, row, col, cellBounds, imageBounds, badgeBounds);
        }

        return new CollageLayoutPlan(effective.Layout, canvasWidth, canvasHeight, scale, placements);
    }

    private static void ComputeScaledTracks(
        IReadOnlyList<CollageTileSize> tileSizes,
        int columns,
        int rows,
        int basePadding,
        int baseSpacing,
        double scale,
        int[] tileWidths,
        int[] tileHeights,
        int[] colWidths,
        int[] rowHeights,
        out int padding,
        out int spacing,
        out long canvasWidth,
        out long canvasHeight)
    {
        padding = (int)Math.Floor(basePadding * scale);
        spacing = (int)Math.Floor(baseSpacing * scale);
        Array.Clear(colWidths);
        Array.Clear(rowHeights);

        for (int i = 0; i < tileSizes.Count; i++)
        {
            int row = i / columns;
            int col = i % columns;

            int scaledW = Math.Max(1, (int)Math.Floor(tileSizes[i].Width * scale));
            int scaledH = Math.Max(1, (int)Math.Floor(tileSizes[i].Height * scale));

            tileWidths[i] = scaledW;
            tileHeights[i] = scaledH;

            if (scaledW > colWidths[col])
            {
                colWidths[col] = scaledW;
            }

            if (scaledH > rowHeights[row])
            {
                rowHeights[row] = scaledH;
            }
        }

        canvasWidth = ((long)padding * 2L) + Sum(colWidths) + ((long)spacing * (columns - 1));
        canvasHeight = ((long)padding * 2L) + Sum(rowHeights) + ((long)spacing * (rows - 1));
    }

    private static void EnforceStrictCanvasLimits(
        int columns,
        int rows,
        CollageOptions effective,
        int[] tileWidths,
        int[] tileHeights,
        int[] colWidths,
        int[] rowHeights,
        ref int padding,
        ref int spacing,
        ref long canvasWidth,
        ref long canvasHeight)
    {
        if (padding > 0 || spacing > 0)
        {
            padding = 0;
            spacing = 0;
            canvasWidth = Sum(colWidths);
            canvasHeight = Sum(rowHeights);
        }

        if (canvasWidth > effective.MaxCanvasDimension)
        {
            TrimTracksToLimit(colWidths, effective.MaxCanvasDimension);
            canvasWidth = Sum(colWidths);
        }

        if (canvasHeight > effective.MaxCanvasDimension)
        {
            TrimTracksToLimit(rowHeights, effective.MaxCanvasDimension);
            canvasHeight = Sum(rowHeights);
        }

        while (canvasWidth * canvasHeight > effective.MaxCanvasPixels)
        {
            long excessPixels = (canvasWidth * canvasHeight) - effective.MaxCanvasPixels;
            bool canTrimWidth = canvasWidth > columns;
            bool canTrimHeight = canvasHeight > rows;
            if (!canTrimWidth && !canTrimHeight)
            {
                break;
            }

            if (canTrimHeight && (!canTrimWidth || canvasHeight >= canvasWidth))
            {
                long maxAllowedHeight = Math.Max(rows, effective.MaxCanvasPixels / canvasWidth);
                long targetHeight = Math.Min(canvasHeight - 1, maxAllowedHeight);
                TrimTracksToLimit(rowHeights, targetHeight);
                canvasHeight = Sum(rowHeights);
            }
            else
            {
                long maxAllowedWidth = Math.Max(columns, effective.MaxCanvasPixels / canvasHeight);
                long targetWidth = Math.Min(canvasWidth - 1, maxAllowedWidth);
                TrimTracksToLimit(colWidths, targetWidth);
                canvasWidth = Sum(colWidths);
            }

            if (excessPixels <= 0)
            {
                break;
            }
        }

        for (int i = 0; i < tileWidths.Length; i++)
        {
            int row = i / columns;
            int col = i % columns;
            tileWidths[i] = Math.Min(tileWidths[i], colWidths[col]);
            tileHeights[i] = Math.Min(tileHeights[i], rowHeights[row]);
        }
    }

    private static void TrimTracksToLimit(int[] tracks, long targetSum)
    {
        long currentSum = Sum(tracks);
        long excess = currentSum - targetSum;
        while (excess > 0)
        {
            int maxIdx = -1;
            int maxVal = 1;
            for (int i = 0; i < tracks.Length; i++)
            {
                if (tracks[i] > maxVal)
                {
                    maxVal = tracks[i];
                    maxIdx = i;
                }
            }

            if (maxIdx < 0)
            {
                break;
            }

            int reducible = tracks[maxIdx] - 1;
            int trim = (int)Math.Min(excess, reducible);
            tracks[maxIdx] -= trim;
            excess -= trim;
        }
    }

    private static bool ExceedsLimits(long width, long height, CollageOptions options)
    {
        if (width > options.MaxCanvasDimension || height > options.MaxCanvasDimension)
        {
            return true;
        }

        return width * height > options.MaxCanvasPixels;
    }

    private static double ComputeScaleFactor(long rawWidth, long rawHeight, int maxDimension, long maxPixels)
    {
        double scale = 1.0;

        if (rawWidth > maxDimension)
        {
            scale = Math.Min(scale, (double)maxDimension / rawWidth);
        }

        if (rawHeight > maxDimension)
        {
            scale = Math.Min(scale, (double)maxDimension / rawHeight);
        }

        double scaledPixels = (rawWidth * scale) * (rawHeight * scale);
        if (scaledPixels > maxPixels)
        {
            scale *= Math.Sqrt(maxPixels / scaledPixels);
        }

        return scale;
    }

    private static int AlignOffset(int cellStart, int cellLength, int contentLength, CollageAlignment alignment)
    {
        int extra = cellLength - contentLength;
        if (extra <= 0)
        {
            return cellStart;
        }

        return alignment switch
        {
            CollageAlignment.Start => cellStart,
            CollageAlignment.Center => cellStart + (extra / 2),
            CollageAlignment.End => cellStart + extra,
            _ => cellStart + (extra / 2)
        };
    }

    private static PixelRect ComputeBadgeBounds(PixelRect imageBounds, int stepNumber)
    {
        const int minTileForBadge = 12;
        if (imageBounds.Width < minTileForBadge || imageBounds.Height < minTileForBadge)
        {
            return PixelRect.Empty;
        }

        int minDim = Math.Min(imageBounds.Width, imageBounds.Height);
        int preferredInset = Math.Clamp(minDim / 10, 2, 10);
        int maxFitHeight = Math.Max(8, imageBounds.Height - (preferredInset * 2));
        int maxFitWidth = Math.Max(8, imageBounds.Width - (preferredInset * 2));

        int desiredDiameter = Math.Clamp((int)Math.Round(minDim * 0.12, MidpointRounding.AwayFromZero), 24, 40);
        int badgeHeight = Math.Min(desiredDiameter, Math.Min(maxFitHeight, maxFitWidth));

        int digitCount = stepNumber < 10 ? 1 : (stepNumber < 100 ? 2 : 3);
        int desiredWidth = digitCount == 1
            ? badgeHeight
            : badgeHeight + ((digitCount - 1) * (int)Math.Round(badgeHeight * 0.42, MidpointRounding.AwayFromZero));

        int badgeWidth = Math.Clamp(desiredWidth, badgeHeight, maxFitWidth);

        int insetX = Math.Min(preferredInset, Math.Max(1, (imageBounds.Width - badgeWidth) / 2));
        int insetY = Math.Min(preferredInset, Math.Max(1, (imageBounds.Height - badgeHeight) / 2));

        return new PixelRect(imageBounds.Left + insetX, imageBounds.Top + insetY, badgeWidth, badgeHeight);
    }

    private static long Sum(int[] values)
    {
        long total = 0;
        foreach (int value in values)
        {
            total += value;
        }

        return total;
    }
}
