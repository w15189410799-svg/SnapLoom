using System.Runtime.CompilerServices;

namespace ScreenshotApp.Core.Recording;

/// <summary>
/// 纯托管零分配 16 位定点 BT.709 Limited Range BGRA32 → NV12 转换器：
/// - 严格使用 BT.709 矩阵（Y: [16, 235], U/V: [16, 240]）与 2×2 均值色度下采样；
/// - 彻底避免 MediaFoundation 隐式 BT.601 转换导致的 Δ=22 偏色；
/// - 支持调用方复用预分配 NV12 目标缓冲，逐帧零 GC 分配。
/// </summary>
public static class Bt709Nv12Converter
{
    public const int MinY = 16;
    public const int MaxY = 235;
    public const int MinUv = 16;
    public const int MaxUv = 240;

    /// <summary>
    /// 计算指定偶数宽高视频帧所需的 NV12 连续缓冲字节数（Y 平面 W*H + 交错 UV 平面 W*H/2）。
    /// </summary>
    public static int GetRequiredNv12ByteLength(int width, int height)
    {
        ValidateEvenDimensions(width, height);

        long totalBytes = ((long)width * height * 3) / 2;
        if (totalBytes > int.MaxValue)
        {
            throw new ArgumentException($"NV12 缓冲尺寸溢出（{width}×{height}）。", nameof(width));
        }

        return (int)totalBytes;
    }

    /// <summary>
    /// 将 BGRA32 帧转换为标准 NV12 平面格式写入 <paramref name="nv12Destination"/>。
    /// </summary>
    public static void ConvertBgraToNv12(
        ReadOnlySpan<byte> bgraFrame,
        int width,
        int height,
        int stride,
        Span<byte> nv12Destination)
    {
        int requiredNv12Bytes = GetRequiredNv12ByteLength(width, height);

        long minStrideLong = (long)width * 4;
        if (minStrideLong > int.MaxValue || stride < minStrideLong)
        {
            throw new ArgumentException(
                $"BGRA stride（{stride}）不能小于行有效字节数（{minStrideLong}）。",
                nameof(stride));
        }

        long requiredBgraBytes = ((long)(height - 1) * stride) + minStrideLong;
        if (bgraFrame.Length < requiredBgraBytes)
        {
            throw new ArgumentException(
                $"BGRA 源缓冲长度（{bgraFrame.Length}）不足，至少需要 {requiredBgraBytes} 字节。",
                nameof(bgraFrame));
        }

        if (nv12Destination.Length < requiredNv12Bytes)
        {
            throw new ArgumentException(
                $"NV12 目标缓冲长度（{nv12Destination.Length}）不足，至少需要 {requiredNv12Bytes} 字节。",
                nameof(nv12Destination));
        }

        int yPlaneSize = width * height;
        Span<byte> yPlane = nv12Destination[..yPlaneSize];
        Span<byte> uvPlane = nv12Destination.Slice(yPlaneSize, yPlaneSize / 2);

        for (int y = 0; y < height; y += 2)
        {
            ReadOnlySpan<byte> srcRow0 = bgraFrame.Slice(y * stride, width * 4);
            ReadOnlySpan<byte> srcRow1 = bgraFrame.Slice((y + 1) * stride, width * 4);

            Span<byte> yRow0 = yPlane.Slice(y * width, width);
            Span<byte> yRow1 = yPlane.Slice((y + 1) * width, width);
            Span<byte> uvRow = uvPlane.Slice((y >> 1) * width, width);

            for (int x = 0; x < width; x += 2)
            {
                int px0 = x << 2;
                int px1 = px0 + 4;

                int b00 = srcRow0[px0];
                int g00 = srcRow0[px0 + 1];
                int r00 = srcRow0[px0 + 2];

                int b01 = srcRow0[px1];
                int g01 = srcRow0[px1 + 1];
                int r01 = srcRow0[px1 + 2];

                int b10 = srcRow1[px0];
                int g10 = srcRow1[px0 + 1];
                int r10 = srcRow1[px0 + 2];

                int b11 = srcRow1[px1];
                int g11 = srcRow1[px1 + 1];
                int r11 = srcRow1[px1 + 2];

                yRow0[x] = ComputeY(r00, g00, b00);
                yRow0[x + 1] = ComputeY(r01, g01, b01);
                yRow1[x] = ComputeY(r10, g10, b10);
                yRow1[x + 1] = ComputeY(r11, g11, b11);

                int rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                int gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                int bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                uvRow[x] = ComputeU(rAvg, gAvg, bAvg);
                uvRow[x + 1] = ComputeV(rAvg, gAvg, bAvg);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ComputeY(int r, int g, int b)
    {
        int y = (((11966 * r) + (40254 * g) + (4064 * b) + 32768) >> 16) + 16;
        return (byte)Math.Clamp(y, MinY, MaxY);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ComputeU(int r, int g, int b)
    {
        int u = (((-6596 * r) - (22189 * g) + (28785 * b) + 32768) >> 16) + 128;
        return (byte)Math.Clamp(u, MinUv, MaxUv);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ComputeV(int r, int g, int b)
    {
        int v = (((28785 * r) - (26145 * g) - (2639 * b) + 32768) >> 16) + 128;
        return (byte)Math.Clamp(v, MinUv, MaxUv);
    }

    private static void ValidateEvenDimensions(int width, int height)
    {
        if (width < 2 || (width & 1) != 0)
        {
            throw new ArgumentException($"NV12 编码要求宽度必须为不小于 2 的偶数，实际为 {width}。", nameof(width));
        }

        if (height < 2 || (height & 1) != 0)
        {
            throw new ArgumentException($"NV12 编码要求高度必须为不小于 2 的偶数，实际为 {height}。", nameof(height));
        }
    }
}
