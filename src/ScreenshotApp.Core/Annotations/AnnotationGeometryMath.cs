using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 全局网格对齐的单个马赛克色块（物理像素矩形）。
/// </summary>
public readonly record struct MosaicCell(int GridX, int GridY, PixelRect PhysicalBounds);

/// <summary>
/// 标注共享纯几何与像素块采样算法：
/// WPF 实时预览与 SkiaSharp 最终烘焙调用完全一致的几何公式，保证所见即所得 1:1 匹配。
/// </summary>
public static class AnnotationGeometryMath
{
    /// <summary>
    /// 生成经典 Snipaste 风格实心渐细箭头的 7 个顺时针多边形顶点（物理像素坐标）。
    /// </summary>
    public static IReadOnlyList<FloatPoint> ComputeArrowPolygon(
        PixelPoint start,
        PixelPoint end,
        float strokeWidth)
    {
        float dx = end.X - start.X;
        float dy = end.Y - start.Y;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        if (length < 1f)
        {
            return [];
        }

        float safeStroke = MathF.Max(1.5f, strokeWidth);
        float ux = dx / length;
        float uy = dy / length;
        float px = -uy;
        float py = ux;

        // 避免 Math.Clamp 在短箭头（1~18px）下发生 min > max 抛出 ArgumentException；短箭头按长度比例平滑收敛。
        float maxHeadLength = length * 0.65f;
        float headLength = MathF.Min(MathF.Max(12f, safeStroke * 4.2f), maxHeadLength);
        float headHalfWidth = MathF.Max(0.5f, headLength * 0.44f);
        float maxNeckHalfWidth = MathF.Max(0.35f, headHalfWidth * 0.52f);
        float neckHalfWidth = MathF.Min(MathF.Max(1.4f, safeStroke * 0.62f), maxNeckHalfWidth);
        float tailHalfWidth = MathF.Min(MathF.Max(0.8f, safeStroke * 0.28f), neckHalfWidth);

        float baseX = end.X - (ux * headLength);
        float baseY = end.Y - (uy * headLength);

        return
        [
            new FloatPoint(start.X + (px * tailHalfWidth), start.Y + (py * tailHalfWidth)),
            new FloatPoint(baseX + (px * neckHalfWidth), baseY + (py * neckHalfWidth)),
            new FloatPoint(baseX + (px * headHalfWidth), baseY + (py * headHalfWidth)),
            new FloatPoint(end.X, end.Y),
            new FloatPoint(baseX - (px * headHalfWidth), baseY - (py * headHalfWidth)),
            new FloatPoint(baseX - (px * neckHalfWidth), baseY - (py * neckHalfWidth)),
            new FloatPoint(start.X - (px * tailHalfWidth), start.Y - (py * tailHalfWidth))
        ];
    }

    /// <summary>
    /// 计算涂抹路径覆盖的所有全局对齐马赛克格子（支持负坐标副屏与单点轻点打码）。
    /// </summary>
    public static IReadOnlyList<MosaicCell> ComputeMosaicCells(
        IReadOnlyList<PixelPoint> points,
        float brushRadius,
        int blockSize,
        PixelRect clipBounds)
    {
        ArgumentNullException.ThrowIfNull(points);

        if (points.Count == 0 || clipBounds.IsEmpty || blockSize < 1)
        {
            return [];
        }

        float effectiveRadius = MathF.Max(brushRadius, blockSize * 0.55f);
        float radiusSquared = effectiveRadius * effectiveRadius;
        int radiusPad = (int)MathF.Ceiling(effectiveRadius);

        HashSet<(int GridX, int GridY)> uniqueCells = [];

        if (points.Count == 1)
        {
            AddCellsNearSegment(points[0], points[0], radiusPad, radiusSquared, blockSize, clipBounds, uniqueCells);
        }
        else
        {
            for (int i = 0; i < points.Count - 1; i++)
            {
                AddCellsNearSegment(points[i], points[i + 1], radiusPad, radiusSquared, blockSize, clipBounds, uniqueCells);
            }
        }

        if (uniqueCells.Count == 0)
        {
            return [];
        }

        List<MosaicCell> result = new(uniqueCells.Count);
        foreach ((int gx, int gy) in uniqueCells)
        {
            PixelRect cellRect = new(gx * blockSize, gy * blockSize, blockSize, blockSize);
            PixelRect clipped = SelectionMath.Clamp(cellRect, clipBounds);
            if (!clipped.IsEmpty)
            {
                result.Add(new MosaicCell(gx, gy, clipped));
            }
        }

        result.Sort(static (left, right) =>
        {
            int yCmp = left.GridY.CompareTo(right.GridY);
            return yCmp != 0 ? yCmp : left.GridX.CompareTo(right.GridX);
        });

        return result;
    }

    /// <summary>
    /// 计算拉框马赛克矩形与选区交集内的全部全局对齐网格单元（每个格子严格裁剪在交集内，绝不混入选区外像素）。
    /// </summary>
    public static IReadOnlyList<MosaicCell> ComputeMosaicCellsForRect(
        PixelRect rectBounds,
        int blockSize,
        PixelRect clipBounds)
    {
        if (rectBounds.IsEmpty || clipBounds.IsEmpty || blockSize < 1)
        {
            return [];
        }

        PixelRect effectiveRect = SelectionMath.Clamp(rectBounds, clipBounds);
        if (effectiveRect.IsEmpty)
        {
            return [];
        }

        int minGridX = FloorDiv(effectiveRect.Left, blockSize);
        int maxGridX = FloorDiv(effectiveRect.Right - 1, blockSize);
        int minGridY = FloorDiv(effectiveRect.Top, blockSize);
        int maxGridY = FloorDiv(effectiveRect.Bottom - 1, blockSize);

        int estimatedCount = Math.Max(1, (maxGridX - minGridX + 1) * (maxGridY - minGridY + 1));
        List<MosaicCell> result = new(estimatedCount);

        for (int gy = minGridY; gy <= maxGridY; gy++)
        {
            int cellTop = gy * blockSize;
            for (int gx = minGridX; gx <= maxGridX; gx++)
            {
                PixelRect cellRect = new(gx * blockSize, cellTop, blockSize, blockSize);
                PixelRect clipped = SelectionMath.Clamp(cellRect, effectiveRect);
                if (!clipped.IsEmpty)
                {
                    result.Add(new MosaicCell(gx, gy, clipped));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 对 BGRA32 图像缓冲内的指定局部像素块求不透明平均颜色。
    /// </summary>
    public static AnnotationColor SampleAverageBgra(
        ReadOnlySpan<byte> bgraPixels,
        int imageWidth,
        int imageHeight,
        int stride,
        PixelRect localCellRect)
    {
        if (localCellRect.IsEmpty || imageWidth <= 0 || imageHeight <= 0 || stride < imageWidth * 4)
        {
            return AnnotationColor.Black;
        }

        int left = Math.Clamp(localCellRect.Left, 0, imageWidth);
        int top = Math.Clamp(localCellRect.Top, 0, imageHeight);
        int right = Math.Clamp(localCellRect.Right, 0, imageWidth);
        int bottom = Math.Clamp(localCellRect.Bottom, 0, imageHeight);

        if (right <= left || bottom <= top)
        {
            return AnnotationColor.Black;
        }

        long sumB = 0;
        long sumG = 0;
        long sumR = 0;
        long count = 0;

        for (int y = top; y < bottom; y++)
        {
            int rowStart = y * stride;
            for (int x = left; x < right; x++)
            {
                int offset = rowStart + (x * 4);
                sumB += bgraPixels[offset];
                sumG += bgraPixels[offset + 1];
                sumR += bgraPixels[offset + 2];
                count++;
            }
        }

        if (count == 0)
        {
            return AnnotationColor.Black;
        }

        return new AnnotationColor(
            (byte)(sumR / count),
            (byte)(sumG / count),
            (byte)(sumB / count),
            255);
    }

    public static int FloorDiv(int value, int divisor)
    {
        int q = value / divisor;
        int r = value % divisor;
        if (r != 0 && ((value ^ divisor) < 0))
        {
            q--;
        }

        return q;
    }

    private static void AddCellsNearSegment(
        PixelPoint a,
        PixelPoint b,
        int radiusPad,
        float radiusSquared,
        int blockSize,
        PixelRect clipBounds,
        HashSet<(int GridX, int GridY)> destination)
    {
        int minX = Math.Max(clipBounds.Left, Math.Min(a.X, b.X) - radiusPad);
        int maxX = Math.Min(clipBounds.Right - 1, Math.Max(a.X, b.X) + radiusPad);
        int minY = Math.Max(clipBounds.Top, Math.Min(a.Y, b.Y) - radiusPad);
        int maxY = Math.Min(clipBounds.Bottom - 1, Math.Max(a.Y, b.Y) + radiusPad);

        if (maxX < minX || maxY < minY)
        {
            return;
        }

        int minGridX = FloorDiv(minX, blockSize);
        int maxGridX = FloorDiv(maxX, blockSize);
        int minGridY = FloorDiv(minY, blockSize);
        int maxGridY = FloorDiv(maxY, blockSize);

        for (int gy = minGridY; gy <= maxGridY; gy++)
        {
            float cellCenterY = (gy * blockSize) + (blockSize * 0.5f);
            for (int gx = minGridX; gx <= maxGridX; gx++)
            {
                float cellCenterX = (gx * blockSize) + (blockSize * 0.5f);
                if (DistanceSquaredToSegment(cellCenterX, cellCenterY, a.X, a.Y, b.X, b.Y) <= radiusSquared)
                {
                    _ = destination.Add((gx, gy));
                }
            }
        }
    }

    private static float DistanceSquaredToSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float abx = bx - ax;
        float aby = by - ay;
        float abLenSq = (abx * abx) + (aby * aby);
        if (abLenSq <= 1e-6f)
        {
            float dx = px - ax;
            float dy = py - ay;
            return (dx * dx) + (dy * dy);
        }

        float t = (((px - ax) * abx) + ((py - ay) * aby)) / abLenSq;
        t = Math.Clamp(t, 0f, 1f);
        float projX = ax + (t * abx);
        float projY = ay + (t * aby);
        float distX = px - projX;
        float distY = py - projY;
        return (distX * distX) + (distY * distY);
    }
}
