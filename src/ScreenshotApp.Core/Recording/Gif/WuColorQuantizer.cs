using System.Runtime.CompilerServices;

namespace ScreenshotApp.Core.Recording.Gif;

/// <summary>
/// Wu 色彩量化输出调色板（固定 256×3 字节 RGB，索引 0..ActiveColorCount-1 为实体色，索引 255 保留为透明色）。
/// </summary>
public readonly record struct GifQuantizedPalette(byte[] PaletteRgb768, int ActiveColorCount);

/// <summary>
/// Xiaolin Wu (1992) 3D 方差最小化色彩量化器（5-bit 精度 33×33×33 直方图，约 1.43 MB 固定内存）：
/// 支持在录制阶段增量累加任意多帧像素直方图，录制结束后执行 Pass 1 求解最优 255 色全局调色板。
/// </summary>
public sealed class WuColorQuantizer
{
    public const int MaxOpaqueColors = 255;
    public const byte TransparentColorIndex = 255;
    private const int SideSize = 33;
    private const int PlaneSize = SideSize * SideSize;
    private const int HistogramLength = SideSize * SideSize * SideSize;

    private readonly long[] _wt = new long[HistogramLength];
    private readonly long[] _mr = new long[HistogramLength];
    private readonly long[] _mg = new long[HistogramLength];
    private readonly long[] _mb = new long[HistogramLength];
    private readonly double[] _m2 = new double[HistogramLength];
    private long _totalSamples;
    private bool _momentsComputed;

    public long TotalSamples => _totalSamples;

    /// <summary>
    /// 单趟将 BGRA32 源帧打包为紧凑 RGB24 行序列，同时增量累加 Wu 3D 直方图。
    /// </summary>
    public void AddBgraFrameAndPackRgb24(
        ReadOnlySpan<byte> bgraFrame,
        int width,
        int height,
        int stride,
        Span<byte> rgb24Destination)
    {
        if (_momentsComputed)
        {
            throw new InvalidOperationException("WuColorQuantizer 已完成调色板构建，不能再追加像素样本。");
        }

        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "帧宽高必须大于 0。");
        }

        long minStride = (long)width * 4;
        if (stride < minStride)
        {
            throw new ArgumentException($"BGRA stride ({stride}) 小于行字节数 ({minStride})。", nameof(stride));
        }

        long requiredBgra = ((long)(height - 1) * stride) + minStride;
        if (bgraFrame.Length < requiredBgra)
        {
            throw new ArgumentException("BGRA 源帧缓冲长度不足。", nameof(bgraFrame));
        }

        int requiredRgb = checked(width * height * 3);
        if (rgb24Destination.Length < requiredRgb)
        {
            throw new ArgumentException("RGB24 目标缓冲长度不足。", nameof(rgb24Destination));
        }

        int dst = 0;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = bgraFrame.Slice(y * stride, width * 4);
            for (int x = 0; x < width; x++)
            {
                int src = x << 2;
                byte b = row[src];
                byte g = row[src + 1];
                byte r = row[src + 2];

                rgb24Destination[dst] = r;
                rgb24Destination[dst + 1] = g;
                rgb24Destination[dst + 2] = b;
                dst += 3;

                AccumulatePixel(r, g, b);
            }
        }
    }

    public void AddRgb24Frame(ReadOnlySpan<byte> rgb24Frame)
    {
        if (_momentsComputed)
        {
            throw new InvalidOperationException("WuColorQuantizer 已完成调色板构建，不能再追加像素样本。");
        }

        int pixelCount = rgb24Frame.Length / 3;
        int offset = 0;
        for (int i = 0; i < pixelCount; i++)
        {
            AccumulatePixel(rgb24Frame[offset], rgb24Frame[offset + 1], rgb24Frame[offset + 2]);
            offset += 3;
        }
    }

    /// <summary>
    /// Pass 1：计算 3D 前缀和并按方差最小化动态规划切分出最多 <paramref name="maxColors"/> 个最优实体调色板色。
    /// </summary>
    public GifQuantizedPalette BuildPalette(int maxColors = MaxOpaqueColors)
    {
        if (maxColors < 1 || maxColors > MaxOpaqueColors)
        {
            throw new ArgumentOutOfRangeException(nameof(maxColors), maxColors, $"调色板实体色数必须在 [1, {MaxOpaqueColors}] 内。");
        }

        if (_momentsComputed)
        {
            throw new InvalidOperationException("WuColorQuantizer.BuildPalette 仅允许调用一次。");
        }

        _momentsComputed = true;
        byte[] paletteRgb = new byte[256 * 3];
        if (_totalSamples == 0)
        {
            return new GifQuantizedPalette(paletteRgb, 1);
        }

        ComputeMoments();

        ColorBox[] cubes = new ColorBox[maxColors];
        double[] variances = new double[maxColors];
        cubes[0] = new ColorBox(0, 32, 0, 32, 0, 32);

        int next = 0;
        int actualCount = maxColors;

        for (int i = 1; i < maxColors; i++)
        {
            if (TryCut(ref cubes[next], ref cubes[i]))
            {
                variances[next] = cubes[next].Volume > 1 ? ComputeVariance(in cubes[next]) : 0.0;
                variances[i] = cubes[i].Volume > 1 ? ComputeVariance(in cubes[i]) : 0.0;
            }
            else
            {
                variances[next] = 0.0;
                i--;
            }

            double bestVariance = variances[0];
            next = 0;
            for (int k = 1; k <= i; k++)
            {
                if (variances[k] > bestVariance)
                {
                    bestVariance = variances[k];
                    next = k;
                }
            }

            if (bestVariance <= 0.0)
            {
                actualCount = i + 1;
                break;
            }
        }

        int activeCount = 0;
        for (int k = 0; k < actualCount; k++)
        {
            long weight = Volume(in cubes[k], _wt);
            if (weight <= 0)
            {
                continue;
            }

            int p = activeCount * 3;
            paletteRgb[p] = (byte)Math.Clamp((Volume(in cubes[k], _mr) + (weight >> 1)) / weight, 0, 255);
            paletteRgb[p + 1] = (byte)Math.Clamp((Volume(in cubes[k], _mg) + (weight >> 1)) / weight, 0, 255);
            paletteRgb[p + 2] = (byte)Math.Clamp((Volume(in cubes[k], _mb) + (weight >> 1)) / weight, 0, 255);
            activeCount++;
        }

        return new GifQuantizedPalette(paletteRgb, Math.Max(1, activeCount));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AccumulatePixel(byte r, byte g, byte b)
    {
        int idx = Index((r >> 3) + 1, (g >> 3) + 1, (b >> 3) + 1);
        _wt[idx]++;
        _mr[idx] += r;
        _mg[idx] += g;
        _mb[idx] += b;
        _m2[idx] += (r * r) + (g * g) + (b * b);
        _totalSamples++;
    }

    private void ComputeMoments()
    {
        long[] areaW = new long[SideSize];
        long[] areaR = new long[SideSize];
        long[] areaG = new long[SideSize];
        long[] areaB = new long[SideSize];
        double[] area2 = new double[SideSize];

        for (int r = 1; r < SideSize; r++)
        {
            Array.Clear(areaW);
            Array.Clear(areaR);
            Array.Clear(areaG);
            Array.Clear(areaB);
            Array.Clear(area2);

            for (int g = 1; g < SideSize; g++)
            {
                long lineW = 0;
                long lineR = 0;
                long lineG = 0;
                long lineB = 0;
                double line2 = 0.0;

                for (int b = 1; b < SideSize; b++)
                {
                    int idx = Index(r, g, b);
                    lineW += _wt[idx];
                    lineR += _mr[idx];
                    lineG += _mg[idx];
                    lineB += _mb[idx];
                    line2 += _m2[idx];

                    areaW[b] += lineW;
                    areaR[b] += lineR;
                    areaG[b] += lineG;
                    areaB[b] += lineB;
                    area2[b] += line2;

                    int prev = Index(r - 1, g, b);
                    _wt[idx] = _wt[prev] + areaW[b];
                    _mr[idx] = _mr[prev] + areaR[b];
                    _mg[idx] = _mg[prev] + areaG[b];
                    _mb[idx] = _mb[prev] + areaB[b];
                    _m2[idx] = _m2[prev] + area2[b];
                }
            }
        }
    }

    private double ComputeVariance(in ColorBox box)
    {
        long weight = Volume(in box, _wt);
        if (weight <= 0)
        {
            return 0.0;
        }

        double dr = Volume(in box, _mr);
        double dg = Volume(in box, _mg);
        double db = Volume(in box, _mb);
        double xx = Volume(in box, _m2);
        return Math.Max(0.0, xx - (((dr * dr) + (dg * dg) + (db * db)) / weight));
    }

    private bool TryCut(ref ColorBox set1, ref ColorBox set2)
    {
        long wholeR = Volume(in set1, _mr);
        long wholeG = Volume(in set1, _mg);
        long wholeB = Volume(in set1, _mb);
        long wholeW = Volume(in set1, _wt);

        double maxR = Maximize(in set1, Axis.Red, set1.R0 + 1, set1.R1, out int cutR, wholeR, wholeG, wholeB, wholeW);
        double maxG = Maximize(in set1, Axis.Green, set1.G0 + 1, set1.G1, out int cutG, wholeR, wholeG, wholeB, wholeW);
        double maxB = Maximize(in set1, Axis.Blue, set1.B0 + 1, set1.B1, out int cutB, wholeR, wholeG, wholeB, wholeW);

        Axis bestAxis;
        if (maxR >= maxG && maxR >= maxB)
        {
            if (cutR < 0)
            {
                return false;
            }

            bestAxis = Axis.Red;
        }
        else if (maxG >= maxR && maxG >= maxB)
        {
            if (cutG < 0)
            {
                return false;
            }

            bestAxis = Axis.Green;
        }
        else
        {
            if (cutB < 0)
            {
                return false;
            }

            bestAxis = Axis.Blue;
        }

        set2 = set1;
        switch (bestAxis)
        {
            case Axis.Red:
                set2.R0 = set1.R1 = cutR;
                break;
            case Axis.Green:
                set2.G0 = set1.G1 = cutG;
                break;
            default:
                set2.B0 = set1.B1 = cutB;
                break;
        }

        return true;
    }

    private double Maximize(
        in ColorBox box,
        Axis axis,
        int first,
        int last,
        out int cutPosition,
        long wholeR,
        long wholeG,
        long wholeB,
        long wholeW)
    {
        long baseR = Bottom(in box, axis, _mr);
        long baseG = Bottom(in box, axis, _mg);
        long baseB = Bottom(in box, axis, _mb);
        long baseW = Bottom(in box, axis, _wt);

        double maxScore = 0.0;
        cutPosition = -1;

        for (int pos = first; pos < last; pos++)
        {
            long halfW = baseW + Top(in box, axis, pos, _wt);
            long remW = wholeW - halfW;
            if (halfW <= 0 || remW <= 0)
            {
                continue;
            }

            double halfR = baseR + Top(in box, axis, pos, _mr);
            double halfG = baseG + Top(in box, axis, pos, _mg);
            double halfB = baseB + Top(in box, axis, pos, _mb);
            double remR = wholeR - halfR;
            double remG = wholeG - halfG;
            double remB = wholeB - halfB;

            double score = (((halfR * halfR) + (halfG * halfG) + (halfB * halfB)) / halfW)
                + (((remR * remR) + (remG * remG) + (remB * remB)) / remW);
            if (score > maxScore)
            {
                maxScore = score;
                cutPosition = pos;
            }
        }

        return maxScore;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Volume(in ColorBox c, long[] m)
    {
        return m[Index(c.R1, c.G1, c.B1)]
            - m[Index(c.R1, c.G1, c.B0)]
            - m[Index(c.R1, c.G0, c.B1)]
            + m[Index(c.R1, c.G0, c.B0)]
            - m[Index(c.R0, c.G1, c.B1)]
            + m[Index(c.R0, c.G1, c.B0)]
            + m[Index(c.R0, c.G0, c.B1)]
            - m[Index(c.R0, c.G0, c.B0)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Volume(in ColorBox c, double[] m)
    {
        return m[Index(c.R1, c.G1, c.B1)]
            - m[Index(c.R1, c.G1, c.B0)]
            - m[Index(c.R1, c.G0, c.B1)]
            + m[Index(c.R1, c.G0, c.B0)]
            - m[Index(c.R0, c.G1, c.B1)]
            + m[Index(c.R0, c.G1, c.B0)]
            + m[Index(c.R0, c.G0, c.B1)]
            - m[Index(c.R0, c.G0, c.B0)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Bottom(in ColorBox c, Axis axis, long[] m)
    {
        return axis switch
        {
            Axis.Red => -m[Index(c.R0, c.G1, c.B1)] + m[Index(c.R0, c.G1, c.B0)] + m[Index(c.R0, c.G0, c.B1)] - m[Index(c.R0, c.G0, c.B0)],
            Axis.Green => -m[Index(c.R1, c.G0, c.B1)] + m[Index(c.R1, c.G0, c.B0)] + m[Index(c.R0, c.G0, c.B1)] - m[Index(c.R0, c.G0, c.B0)],
            _ => -m[Index(c.R1, c.G1, c.B0)] + m[Index(c.R1, c.G0, c.B0)] + m[Index(c.R0, c.G1, c.B0)] - m[Index(c.R0, c.G0, c.B0)]
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Top(in ColorBox c, Axis axis, int pos, long[] m)
    {
        return axis switch
        {
            Axis.Red => m[Index(pos, c.G1, c.B1)] - m[Index(pos, c.G1, c.B0)] - m[Index(pos, c.G0, c.B1)] + m[Index(pos, c.G0, c.B0)],
            Axis.Green => m[Index(c.R1, pos, c.B1)] - m[Index(c.R1, pos, c.B0)] - m[Index(c.R0, pos, c.B1)] + m[Index(c.R0, pos, c.B0)],
            _ => m[Index(c.R1, c.G1, pos)] - m[Index(c.R1, c.G0, pos)] - m[Index(c.R0, c.G1, pos)] + m[Index(c.R0, c.G0, pos)]
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Index(int r, int g, int b) => (r * PlaneSize) + (g * SideSize) + b;

    private enum Axis
    {
        Red,
        Green,
        Blue
    }

    private struct ColorBox(int r0, int r1, int g0, int g1, int b0, int b1)
    {
        public int R0 = r0;
        public int R1 = r1;
        public int G0 = g0;
        public int G1 = g1;
        public int B0 = b0;
        public int B1 = b1;

        public readonly int Volume => (R1 - R0) * (G1 - G0) * (B1 - B0);
    }
}
