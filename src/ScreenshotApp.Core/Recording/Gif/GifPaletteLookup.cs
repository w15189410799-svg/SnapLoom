using System.Runtime.CompilerServices;

namespace ScreenshotApp.Core.Recording.Gif;

/// <summary>
/// 6-bit 懒缓存感知加权（Redmean）调色板查找表（固定 256 KB）与色差阈值自适应 Bayer 4×4 有序抖动：
/// - 实体色索引范围为 0..254，索引 255 固定作为透明色同时充当 LUT 未命中哨兵；
/// - 仅当像素与最近调色板色的曼哈顿色差 |ΔR| + |ΔG| + |ΔB| > 9 时才施加半幅 Bayer 4×4 抖动，
///   确保纯色 UI / 代码编辑器背景零颗粒，同时令彩色渐变平滑无硬色带。
/// </summary>
public sealed class GifPaletteLookup
{
    public const int DitherErrorThreshold = 9;
    private const int LutSize = 64 * 64 * 64;
    private const byte UncachedSentinel = WuColorQuantizer.TransparentColorIndex;

    // 标准 4×4 Bayer 矩阵减去中心 8，得到半幅有序抖动偏移 [-8, +7]
    private static readonly sbyte[] HalfBayer4x4 =
    [
        -8,  0, -6,  2,
         4, -4,  6, -2,
        -5,  3, -7,  1,
         7, -1,  5, -3
    ];

    private readonly byte[] _paletteRgb768;
    private readonly int _activeColorCount;
    private readonly byte[] _lut;

    public GifPaletteLookup(GifQuantizedPalette quantizedPalette)
    {
        ArgumentNullException.ThrowIfNull(quantizedPalette.PaletteRgb768);
        if (quantizedPalette.PaletteRgb768.Length < 256 * 3)
        {
            throw new ArgumentException("调色板数组长度必须不少于 768 字节。", nameof(quantizedPalette));
        }

        if (quantizedPalette.ActiveColorCount < 1 || quantizedPalette.ActiveColorCount > WuColorQuantizer.MaxOpaqueColors)
        {
            throw new ArgumentOutOfRangeException(
                nameof(quantizedPalette),
                quantizedPalette.ActiveColorCount,
                $"调色板有效实体色数量必须在 [1, {WuColorQuantizer.MaxOpaqueColors}] 内。");
        }

        _paletteRgb768 = quantizedPalette.PaletteRgb768;
        _activeColorCount = quantizedPalette.ActiveColorCount;
        _lut = new byte[LutSize];
        Array.Fill(_lut, UncachedSentinel);
    }

    public int ActiveColorCount => _activeColorCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte LookupNearest(byte r, byte g, byte b)
    {
        int r6 = r >> 2;
        int g6 = g >> 2;
        int b6 = b >> 2;
        int key = (r6 << 12) | (g6 << 6) | b6;

        byte cached = _lut[key];
        if (cached != UncachedSentinel)
        {
            return cached;
        }

        byte resolved = FindNearestRedmean(
            (r6 << 2) | (r6 >> 4),
            (g6 << 2) | (g6 >> 4),
            (b6 << 2) | (b6 >> 4));
        _lut[key] = resolved;
        return resolved;
    }

    /// <summary>
    /// 按全帧绝对像素坐标 (x, y) 映射 RGB 像素至实体调色板索引（0..254）：
    /// 曼哈顿色差 ≤ 9 直接输出最近纯色零抖动；超过阈值时叠加半幅 Bayer 4×4 有序抖动。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte MapPixelWithAdaptiveBayer(byte r, byte g, byte b, int x, int y)
    {
        byte nearest = LookupNearest(r, g, b);
        int p = nearest * 3;
        int err = Math.Abs(r - _paletteRgb768[p])
            + Math.Abs(g - _paletteRgb768[p + 1])
            + Math.Abs(b - _paletteRgb768[p + 2]);

        if (err <= DitherErrorThreshold)
        {
            return nearest;
        }

        int offset = HalfBayer4x4[((y & 3) << 2) | (x & 3)];
        byte dr = (byte)Math.Clamp(r + offset, 0, 255);
        byte dg = (byte)Math.Clamp(g + offset, 0, 255);
        byte db = (byte)Math.Clamp(b + offset, 0, 255);
        return LookupNearest(dr, dg, db);
    }

    private byte FindNearestRedmean(int r, int g, int b)
    {
        long bestDistance = long.MaxValue;
        int bestIndex = 0;

        for (int i = 0; i < _activeColorCount; i++)
        {
            int p = i * 3;
            int pr = _paletteRgb768[p];
            int pg = _paletteRgb768[p + 1];
            int pb = _paletteRgb768[p + 2];

            int dr = r - pr;
            int dg = g - pg;
            int db = b - pb;
            int rMean = (r + pr) >> 1;

            long distance = (((512 + rMean) * dr * dr) >> 8)
                + (4L * dg * dg)
                + (((767 - rMean) * db * db) >> 8);

            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestIndex = i;
                if (distance == 0)
                {
                    break;
                }
            }
        }

        return (byte)bestIndex;
    }
}
