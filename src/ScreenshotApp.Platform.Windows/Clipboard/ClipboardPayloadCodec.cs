using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Clipboard;

/// <summary>
/// 原生 Win32 剪贴板二进制载荷编解码辅助（CF_DIB / CF_DIBV5 / CF_HDROP / CF_UNICODETEXT / Preferred DropEffect）。
/// </summary>
internal static unsafe partial class ClipboardPayloadCodec
{
    public const int BitmapInfoHeaderSize = 40;
    public const int DropFilesHeaderSize = 20;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// 校验剪贴板 "PNG" 载荷是否具备合法的 8 字节 PNG 文件头及基本块结构（IHDR + 完整块链至 IEND）。
    /// 兼容 Win32 GlobalSize 向上取整导致的尾部 0 填充，并将精确有效 PNG 长度输出给调用方。
    /// </summary>
    public static bool TryValidatePngPayload(ReadOnlySpan<byte> payload, out int validByteLength)
    {
        validByteLength = 0;

        // 最小合法 PNG: 8(签名) + 25(IHDR块:4+4+13+4) + 12(IEND块:4+4+0+4) = 45 字节
        if (payload.Length < 45 || !payload[..8].SequenceEqual(PngSignature))
        {
            return false;
        }

        // 首个块必须为 13 字节的 IHDR，且宽高均 > 0
        uint ihdrLength = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(8, 4));
        if (ihdrLength != 13u ||
            payload[12] != (byte)'I' ||
            payload[13] != (byte)'H' ||
            payload[14] != (byte)'D' ||
            payload[15] != (byte)'R')
        {
            return false;
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(20, 4));
        if (width == 0u || width > int.MaxValue || height == 0u || height > int.MaxValue)
        {
            return false;
        }

        long offset = 8;
        bool sawIdat = false;

        while (offset + 12 <= payload.Length)
        {
            uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice((int)offset, 4));
            if (chunkLength > int.MaxValue)
            {
                return false;
            }

            long nextOffset = offset + 12L + chunkLength;
            if (nextOffset > payload.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> chunkType = payload.Slice((int)offset + 4, 4);
            if (chunkType[0] == (byte)'I' && chunkType[1] == (byte)'D' && chunkType[2] == (byte)'A' && chunkType[3] == (byte)'T')
            {
                sawIdat = true;
            }
            else if (chunkType[0] == (byte)'I' && chunkType[1] == (byte)'E' && chunkType[2] == (byte)'N' && chunkType[3] == (byte)'D')
            {
                if (chunkLength != 0u || !sawIdat)
                {
                    return false;
                }

                validByteLength = (int)nextOffset;
                return true;
            }

            offset = nextOffset;
        }

        return false;
    }

    /// <summary>
    /// 将顶部向下 BGRA32 像素打包为标准 24bpp 底部向上 BI_RGB CF_DIB 字节流。
    /// 24bpp BI_RGB 无 Alpha 语义歧义，兼容所有旧版/现代 Windows 目标软件（配合 "PNG" 格式兼顾透明与无损）。
    /// </summary>
    public static byte[] BuildDib24FromBgra32(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Image width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Image height must be positive.");
        }

        long minSrcStride = (long)width * 4L;
        if (stride < minSrcStride)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), stride, $"Source stride must be at least {minSrcStride} bytes.");
        }

        long requiredSrcBytes = (long)stride * height;
        if (bgra32Pixels.Length < requiredSrcBytes)
        {
            throw new ArgumentException($"BGRA32 pixel buffer ({bgra32Pixels.Length}) is smaller than required ({requiredSrcBytes}).", nameof(bgra32Pixels));
        }

        long dibStride64 = (((long)width * 3L) + 3L) & ~3L;
        long imageBytes64 = dibStride64 * height;
        long totalBytes64 = BitmapInfoHeaderSize + imageBytes64;
        if (dibStride64 > int.MaxValue || imageBytes64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image exceeds maximum supported CF_DIB payload size.");
        }

        int dibStride = (int)dibStride64;
        byte[] result = new byte[(int)totalBytes64];

        BitmapInfoHeader header = new()
        {
            Size = BitmapInfoHeaderSize,
            Width = width,
            Height = height,
            Planes = 1,
            BitCount = 24,
            Compression = NativeMethods.BiRgb,
            SizeImage = (uint)imageBytes64
        };

        MemoryMarshal.Write(result.AsSpan(0, BitmapInfoHeaderSize), in header);

        for (int dstRow = 0; dstRow < height; dstRow++)
        {
            int srcRow = height - 1 - dstRow;
            int srcRowOffset = srcRow * stride;
            int dstRowOffset = BitmapInfoHeaderSize + (dstRow * dibStride);

            for (int x = 0; x < width; x++)
            {
                int srcIdx = srcRowOffset + (x * 4);
                int dstIdx = dstRowOffset + (x * 3);
                result[dstIdx] = bgra32Pixels[srcIdx];
                result[dstIdx + 1] = bgra32Pixels[srcIdx + 1];
                result[dstIdx + 2] = bgra32Pixels[srcIdx + 2];
            }
        }

        return result;
    }

    /// <summary>
    /// 解析系统剪贴板中的 CF_DIB / CF_DIBV5 字节流为顶部向下 32bpp BGRA 数据。
    /// 支持 24bpp BI_RGB、32bpp BI_RGB（全 0 Alpha 自动归一化为 255）及 32bpp BI_BITFIELDS。
    /// </summary>
    public static bool TryParseDibToBgra32(ReadOnlySpan<byte> dibBytes, out ClipboardBitmapData? bitmap)
    {
        bitmap = null;
        if (dibBytes.Length < BitmapInfoHeaderSize)
        {
            return false;
        }

        BitmapInfoHeader header = MemoryMarshal.Read<BitmapInfoHeader>(dibBytes);
        if (header.Size < BitmapInfoHeaderSize || header.Size > dibBytes.Length)
        {
            return false;
        }

        if (header.Width <= 0 || header.Height == 0 || header.Height == int.MinValue || header.Planes != 1)
        {
            return false;
        }

        int width = header.Width;
        bool isTopDown = header.Height < 0;
        int height = Math.Abs(header.Height);
        ushort bitCount = header.BitCount;
        uint compression = header.Compression;

        if (bitCount is 1 or 4 or 8 or 16)
        {
            return TryParseExtendedDibToBgra32(dibBytes, in header, out bitmap);
        }

        if (bitCount is not (24 or 32))
        {
            return false;
        }

        if (compression != NativeMethods.BiRgb &&
            !(bitCount == 32 && compression is NativeMethods.BiBitfields or NativeMethods.BiAlphaBitfields))
        {
            return false;
        }

        long pixelOffset64 = header.Size;
        uint redMask = 0x00FF0000u;
        uint greenMask = 0x0000FF00u;
        uint blueMask = 0x000000FFu;
        uint alphaMask = 0xFF000000u;

        if (compression is NativeMethods.BiBitfields or NativeMethods.BiAlphaBitfields)
        {
            int maskCount = compression == NativeMethods.BiAlphaBitfields ? 4 : 3;
            if (!TryReadChannelMasks(
                dibBytes,
                header.Size,
                maskCount,
                ref pixelOffset64,
                ref redMask,
                ref greenMask,
                ref blueMask,
                ref alphaMask,
                defaultRedMask: 0x00FF0000u,
                defaultGreenMask: 0x0000FF00u,
                defaultBlueMask: 0x000000FFu))
            {
                return false;
            }
        }

        long bytesPerPixel = bitCount / 8;
        long srcStride64 = (((long)width * bytesPerPixel) + 3L) & ~3L;
        long requiredSrcBytes64 = srcStride64 * height;
        if (srcStride64 > int.MaxValue ||
            !TryAdjustDirectColorOffset(dibBytes.Length, header.ClrUsed, ref pixelOffset64, requiredSrcBytes64))
        {
            return false;
        }

        long dstStride64 = (long)width * 4L;
        long dstBytes64 = dstStride64 * height;
        if (dstStride64 > int.MaxValue || dstBytes64 > MaxDecodedBgraBytes)
        {
            return false;
        }

        int pixelOffset = (int)pixelOffset64;
        int srcStride = (int)srcStride64;
        int dstStride = (int)dstStride64;
        byte[] output = new byte[(int)dstBytes64];

        if (bitCount == 24)
        {
            for (int dstRow = 0; dstRow < height; dstRow++)
            {
                int srcRow = isTopDown ? dstRow : (height - 1 - dstRow);
                int srcRowOffset = pixelOffset + (srcRow * srcStride);
                int dstRowOffset = dstRow * dstStride;

                for (int x = 0; x < width; x++)
                {
                    int srcIdx = srcRowOffset + (x * 3);
                    int dstIdx = dstRowOffset + (x * 4);
                    output[dstIdx] = dibBytes[srcIdx];
                    output[dstIdx + 1] = dibBytes[srcIdx + 1];
                    output[dstIdx + 2] = dibBytes[srcIdx + 2];
                    output[dstIdx + 3] = 255;
                }
            }
        }
        else if (compression == NativeMethods.BiRgb)
        {
            bool anyNonZeroAlpha = false;
            for (int dstRow = 0; dstRow < height; dstRow++)
            {
                int srcRow = isTopDown ? dstRow : (height - 1 - dstRow);
                int srcRowOffset = pixelOffset + (srcRow * srcStride);
                int dstRowOffset = dstRow * dstStride;
                dibBytes.Slice(srcRowOffset, dstStride).CopyTo(output.AsSpan(dstRowOffset, dstStride));

                if (!anyNonZeroAlpha)
                {
                    for (int aIdx = dstRowOffset + 3; aIdx < dstRowOffset + dstStride; aIdx += 4)
                    {
                        if (output[aIdx] != 0)
                        {
                            anyNonZeroAlpha = true;
                            break;
                        }
                    }
                }
            }

            if (!anyNonZeroAlpha)
            {
                for (int aIdx = 3; aIdx < output.Length; aIdx += 4)
                {
                    output[aIdx] = 255;
                }
            }
        }
        else
        {
            bool anyNonZeroAlpha = false;
            for (int dstRow = 0; dstRow < height; dstRow++)
            {
                int srcRow = isTopDown ? dstRow : (height - 1 - dstRow);
                int srcRowOffset = pixelOffset + (srcRow * srcStride);
                int dstRowOffset = dstRow * dstStride;

                for (int x = 0; x < width; x++)
                {
                    uint pixel = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(srcRowOffset + (x * 4), 4));
                    byte b = ExtractMaskedChannel(pixel, blueMask);
                    byte g = ExtractMaskedChannel(pixel, greenMask);
                    byte r = ExtractMaskedChannel(pixel, redMask);
                    byte a = alphaMask != 0 ? ExtractMaskedChannel(pixel, alphaMask) : (byte)255;
                    if (a != 0)
                    {
                        anyNonZeroAlpha = true;
                    }

                    int dstIdx = dstRowOffset + (x * 4);
                    output[dstIdx] = b;
                    output[dstIdx + 1] = g;
                    output[dstIdx + 2] = r;
                    output[dstIdx + 3] = a;
                }
            }

            if (alphaMask != 0 && !anyNonZeroAlpha)
            {
                for (int aIdx = 3; aIdx < output.Length; aIdx += 4)
                {
                    output[aIdx] = 255;
                }
            }
        }

        bitmap = new ClipboardBitmapData(width, height, dstStride, output);
        return true;
    }

    /// <summary>
    /// 构建 Unicode (fWide=1) CF_HDROP 载荷：20 字节 DROPFILES 头 + 规范化绝对路径双零结尾列表。
    /// </summary>
    public static byte[] BuildDropFilesPayload(IReadOnlyList<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        List<string> normalizedPaths = new(filePaths.Count);
        int totalChars = 1; // 末尾额外 '\0'

        foreach (string rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                throw new ArgumentException("File drop list must not contain empty or whitespace paths.", nameof(filePaths));
            }

            string fullPath = Path.GetFullPath(rawPath.Trim());
            normalizedPaths.Add(fullPath);
            totalChars = checked(totalChars + fullPath.Length + 1);
        }

        if (normalizedPaths.Count == 0)
        {
            throw new ArgumentException("File drop list must contain at least one path.", nameof(filePaths));
        }

        int payloadBytes = checked(DropFilesHeaderSize + (totalChars * sizeof(char)));
        byte[] buffer = new byte[payloadBytes];

        DropFiles header = new()
        {
            PFiles = DropFilesHeaderSize,
            Pt = new NativePoint { X = 0, Y = 0 },
            FNc = 0,
            FWide = 1
        };

        MemoryMarshal.Write(buffer.AsSpan(0, DropFilesHeaderSize), in header);

        Span<char> charDest = MemoryMarshal.Cast<byte, char>(buffer.AsSpan(DropFilesHeaderSize));
        int offset = 0;
        foreach (string path in normalizedPaths)
        {
            path.AsSpan().CopyTo(charDest[offset..]);
            offset += path.Length;
            charDest[offset++] = '\0';
        }

        charDest[offset] = '\0';
        return buffer;
    }

    public static bool TryParseDropFilesPayload(ReadOnlySpan<byte> payload, out IReadOnlyList<string> filePaths)
    {
        filePaths = [];
        if (payload.Length < DropFilesHeaderSize)
        {
            return false;
        }

        DropFiles header = MemoryMarshal.Read<DropFiles>(payload);
        if (header.PFiles < DropFilesHeaderSize || header.PFiles >= payload.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> body = payload[(int)header.PFiles..];
        List<string> parsed = [];

        if (header.FWide != 0)
        {
            ReadOnlySpan<char> chars = MemoryMarshal.Cast<byte, char>(body[..(body.Length & ~1)]);
            int start = 0;
            while (start < chars.Length)
            {
                int nullIdx = chars[start..].IndexOf('\0');
                if (nullIdx <= 0)
                {
                    break;
                }

                parsed.Add(chars.Slice(start, nullIdx).ToString());
                start += nullIdx + 1;
            }
        }
        else
        {
            int start = 0;
            while (start < body.Length)
            {
                int nullIdx = body[start..].IndexOf((byte)0);
                if (nullIdx <= 0)
                {
                    break;
                }

                parsed.Add(Encoding.Default.GetString(body.Slice(start, nullIdx)));
                start += nullIdx + 1;
            }
        }

        filePaths = parsed;
        return parsed.Count > 0;
    }

    public static byte[] BuildUnicodeTextPayload(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        int byteCount = checked((text.Length + 1) * sizeof(char));
        byte[] buffer = new byte[byteCount];
        Span<char> dest = MemoryMarshal.Cast<byte, char>(buffer);
        text.AsSpan().CopyTo(dest);
        dest[text.Length] = '\0';
        return buffer;
    }

    public static bool TryParseUnicodeTextPayload(ReadOnlySpan<byte> payload, out string? text)
    {
        text = null;
        if (payload.Length < sizeof(char))
        {
            return false;
        }

        ReadOnlySpan<char> chars = MemoryMarshal.Cast<byte, char>(payload[..(payload.Length & ~1)]);
        int nullIdx = chars.IndexOf('\0');
        text = (nullIdx >= 0 ? chars[..nullIdx] : chars).ToString();
        return true;
    }

    public static byte[] BuildDropEffectCopyPayload()
    {
        byte[] buffer = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, NativeMethods.DropEffectCopy);
        return buffer;
    }

    private static byte ExtractMaskedChannel(uint pixel, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        int shift = BitOperations.TrailingZeroCount(mask);
        uint maxVal = mask >> shift;
        uint value = (pixel & mask) >> shift;
        if (maxVal == 255u)
        {
            return (byte)value;
        }

        if (maxVal == 0u)
        {
            return 0;
        }

        return (byte)Math.Round((double)value * 255.0 / maxVal, MidpointRounding.AwayFromZero);
    }
}
