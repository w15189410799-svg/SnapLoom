using System.Numerics;

namespace ScreenshotApp.Core.Recording.Gif;

/// <summary>
/// 相邻 GIF 帧的最小变化包围盒。
/// </summary>
public readonly record struct GifDirtyRect(int Left, int Top, int Width, int Height)
{
    public static readonly GifDirtyRect Empty = new(0, 0, 0, 0);

    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
/// 基于 System.Numerics.Vector&lt;byte&gt;（SIMD 向量化 + 标量尾部处理）的 GIF 帧间差分与脏矩形计算器。
/// </summary>
public static class GifFrameDiffMath
{
    public static bool AreFramesIdentical(ReadOnlySpan<byte> previousRgb24, ReadOnlySpan<byte> currentRgb24)
    {
        if (previousRgb24.Length != currentRgb24.Length)
        {
            return false;
        }

        return AreSpansEqualSimd(previousRgb24, currentRgb24);
    }

    /// <summary>
    /// 扫描两帧紧凑 RGB24 像素，返回包含所有 RGB 差异像素的最小脏矩形；完全静止时返回 <see cref="GifDirtyRect.Empty"/>。
    /// </summary>
    public static GifDirtyRect ComputeDirtyRect(
        ReadOnlySpan<byte> previousRgb24,
        ReadOnlySpan<byte> currentRgb24,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "帧宽高必须大于 0。");
        }

        int rowBytes = checked(width * 3);
        int expectedLength = checked(rowBytes * height);
        if (previousRgb24.Length < expectedLength || currentRgb24.Length < expectedLength)
        {
            throw new ArgumentException("RGB24 帧缓冲长度不足。");
        }

        int minY = -1;
        for (int y = 0; y < height; y++)
        {
            int offset = y * rowBytes;
            if (!AreSpansEqualSimd(previousRgb24.Slice(offset, rowBytes), currentRgb24.Slice(offset, rowBytes)))
            {
                minY = y;
                break;
            }
        }

        if (minY < 0)
        {
            return GifDirtyRect.Empty;
        }

        int maxY = minY;
        for (int y = height - 1; y > minY; y--)
        {
            int offset = y * rowBytes;
            if (!AreSpansEqualSimd(previousRgb24.Slice(offset, rowBytes), currentRgb24.Slice(offset, rowBytes)))
            {
                maxY = y;
                break;
            }
        }

        int minX = width;
        int maxX = -1;

        for (int y = minY; y <= maxY; y++)
        {
            int offset = y * rowBytes;
            ReadOnlySpan<byte> prevRow = previousRgb24.Slice(offset, rowBytes);
            ReadOnlySpan<byte> currRow = currentRgb24.Slice(offset, rowBytes);

            if (minX > 0)
            {
                int firstDiff = FindFirstDiffByteSimd(prevRow, currRow, minX * 3);
                if (firstDiff >= 0)
                {
                    int px = firstDiff / 3;
                    if (px < minX)
                    {
                        minX = px;
                    }

                    if (px > maxX)
                    {
                        maxX = px;
                    }
                }
            }

            if (maxX < width - 1)
            {
                int rightStart = (maxX + 1) * 3;
                int lastDiff = FindLastDiffByteSimd(prevRow, currRow, rightStart);
                if (lastDiff >= 0)
                {
                    int px = lastDiff / 3;
                    if (px > maxX)
                    {
                        maxX = px;
                    }

                    if (px < minX)
                    {
                        minX = px;
                    }
                }
            }

            if (minX == 0 && maxX == width - 1)
            {
                break;
            }
        }

        if (minX > maxX)
        {
            return GifDirtyRect.Empty;
        }

        return new GifDirtyRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static bool AreSpansEqualSimd(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int length = a.Length;
        int i = 0;
        int vecSize = Vector<byte>.Count;

        if (Vector.IsHardwareAccelerated && length >= vecSize)
        {
            int vectorLimit = length - vecSize;
            while (i <= vectorLimit)
            {
                if (!Vector.EqualsAll(new Vector<byte>(a.Slice(i, vecSize)), new Vector<byte>(b.Slice(i, vecSize))))
                {
                    return false;
                }

                i += vecSize;
            }
        }

        for (; i < length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    private static int FindFirstDiffByteSimd(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int limitExclusive)
    {
        int i = 0;
        int vecSize = Vector<byte>.Count;

        if (Vector.IsHardwareAccelerated && limitExclusive >= vecSize)
        {
            int vectorLimit = limitExclusive - vecSize;
            while (i <= vectorLimit)
            {
                if (!Vector.EqualsAll(new Vector<byte>(a.Slice(i, vecSize)), new Vector<byte>(b.Slice(i, vecSize))))
                {
                    for (int j = i; j < i + vecSize; j++)
                    {
                        if (a[j] != b[j])
                        {
                            return j;
                        }
                    }
                }

                i += vecSize;
            }
        }

        for (; i < limitExclusive; i++)
        {
            if (a[i] != b[i])
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindLastDiffByteSimd(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int startInclusive)
    {
        int i = a.Length;
        int vecSize = Vector<byte>.Count;

        if (Vector.IsHardwareAccelerated && (i - startInclusive) >= vecSize)
        {
            while (i - vecSize >= startInclusive)
            {
                int chunkStart = i - vecSize;
                if (!Vector.EqualsAll(new Vector<byte>(a.Slice(chunkStart, vecSize)), new Vector<byte>(b.Slice(chunkStart, vecSize))))
                {
                    for (int j = i - 1; j >= chunkStart; j--)
                    {
                        if (a[j] != b[j])
                        {
                            return j;
                        }
                    }
                }

                i = chunkStart;
            }
        }

        for (int j = i - 1; j >= startInclusive; j--)
        {
            if (a[j] != b[j])
            {
                return j;
            }
        }

        return -1;
    }
}
