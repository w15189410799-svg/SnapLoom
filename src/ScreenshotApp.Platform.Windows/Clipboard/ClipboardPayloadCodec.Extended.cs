using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Clipboard;

/// <summary>
/// 剪贴板图像格式扩展编解码：
/// - 完整支持 1/4/8bpp 调色板 DIB、16bpp BI_RGB/BI_BITFIELDS、32bpp BI_BITFIELDS/BI_ALPHABITFIELDS；
/// - 支持提取 CF_DIBV5 内嵌 BI_PNG / BI_JPEG 压缩流；
/// - 支持常见编码图像格式魔数校验（PNG/JPEG/GIF/WebP/BMP）与 CF_HDROP 单图文件扩展名判定。
/// </summary>
internal static unsafe partial class ClipboardPayloadCodec
{
    public const long MaxSupportedImageFileBytes = 64L * 1024L * 1024L;
    private const long MaxDecodedBgraBytes = 256L * 1024L * 1024L;

    private static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".bmp",
        ".webp",
        ".gif",
        ".tif",
        ".tiff",
        ".ico"
    };

    public static bool IsSupportedImageFileExtension(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        string extension = Path.GetExtension(filePath.Trim());
        return !string.IsNullOrEmpty(extension) && SupportedImageExtensions.Contains(extension);
    }

    /// <summary>
    /// 校验常见编码图像字节流（PNG / JPEG / GIF / WebP / BMP），并尽可能截去 GlobalSize 向上对齐引入的尾随空字节。
    /// </summary>
    public static bool TryValidateEncodedImagePayload(ReadOnlySpan<byte> payload, out int validByteLength)
    {
        validByteLength = 0;
        if (payload.Length < 12)
        {
            return false;
        }

        if (TryValidatePngPayload(payload, out validByteLength))
        {
            return true;
        }

        // JPEG: FF D8 FF ...
        if (payload[0] == 0xFF && payload[1] == 0xD8 && payload[2] == 0xFF)
        {
            validByteLength = TrimTrailingZeroPadding(payload, minLength: 4);
            return validByteLength >= 4;
        }

        // GIF87a / GIF89a
        if (payload.Length >= 14 &&
            payload[0] == (byte)'G' && payload[1] == (byte)'I' && payload[2] == (byte)'F' &&
            payload[3] == (byte)'8' && (payload[4] == (byte)'7' || payload[4] == (byte)'9') &&
            payload[5] == (byte)'a')
        {
            validByteLength = TrimTrailingZeroPadding(payload, minLength: 14);
            return validByteLength >= 14;
        }

        // RIFF....WEBP
        if (payload.Length >= 16 &&
            payload[0] == (byte)'R' && payload[1] == (byte)'I' && payload[2] == (byte)'F' && payload[3] == (byte)'F' &&
            payload[8] == (byte)'W' && payload[9] == (byte)'E' && payload[10] == (byte)'B' && payload[11] == (byte)'P')
        {
            uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            long expectedTotal = 8L + riffSize;
            if (expectedTotal >= 16 && expectedTotal <= payload.Length)
            {
                validByteLength = (int)expectedTotal;
                return true;
            }

            validByteLength = TrimTrailingZeroPadding(payload, minLength: 16);
            return validByteLength >= 16;
        }

        // BMP: 'B''M' + bfSize
        if (payload.Length >= 54 && payload[0] == (byte)'B' && payload[1] == (byte)'M')
        {
            uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(2, 4));
            if (declaredSize >= 54 && declaredSize <= (uint)payload.Length)
            {
                validByteLength = (int)declaredSize;
                return true;
            }

            validByteLength = payload.Length;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 提取 CF_DIB / CF_DIBV5 中压缩类型为 BI_PNG 或 BI_JPEG 的内嵌编码图像流。
    /// </summary>
    public static bool TryExtractEmbeddedCompressedDib(ReadOnlySpan<byte> dibBytes, out byte[]? encodedBytes)
    {
        encodedBytes = null;
        if (dibBytes.Length < BitmapInfoHeaderSize)
        {
            return false;
        }

        BitmapInfoHeader header = MemoryMarshal.Read<BitmapInfoHeader>(dibBytes);
        if (header.Size < BitmapInfoHeaderSize || header.Size >= dibBytes.Length)
        {
            return false;
        }

        if (header.Compression is not (NativeMethods.BiPng or NativeMethods.BiJpeg))
        {
            return false;
        }

        int offset = (int)header.Size;
        int available = dibBytes.Length - offset;
        int sliceLen = header.SizeImage > 0 && header.SizeImage <= (uint)available
            ? (int)header.SizeImage
            : available;

        ReadOnlySpan<byte> embedded = dibBytes.Slice(offset, sliceLen);
        if (!TryValidateEncodedImagePayload(embedded, out int validLen))
        {
            return false;
        }

        encodedBytes = embedded[..validLen].ToArray();
        return true;
    }

    /// <summary>
    /// 解析 1/4/8bpp 索引色（调色板）或 16bpp BI_RGB / BI_BITFIELDS / BI_ALPHABITFIELDS DIB 为顶部向下 BGRA32。
    /// </summary>
    private static bool TryParseExtendedDibToBgra32(
        ReadOnlySpan<byte> dibBytes,
        in BitmapInfoHeader header,
        out ClipboardBitmapData? bitmap)
    {
        bitmap = null;

        int width = header.Width;
        bool isTopDown = header.Height < 0;
        int height = Math.Abs(header.Height);
        ushort bitCount = header.BitCount;
        uint compression = header.Compression;

        long dstStride64 = (long)width * 4L;
        long dstBytes64 = dstStride64 * height;
        if (dstStride64 > int.MaxValue || dstBytes64 > MaxDecodedBgraBytes)
        {
            return false;
        }

        if (bitCount is 1 or 4 or 8)
        {
            if (compression != NativeMethods.BiRgb)
            {
                return false;
            }

            uint maxPaletteEntries = 1u << bitCount;
            uint paletteEntries = header.ClrUsed > 0 ? Math.Min(header.ClrUsed, maxPaletteEntries) : maxPaletteEntries;
            long paletteOffset64 = header.Size;
            long paletteBytes64 = (long)paletteEntries * 4L;
            long pixelOffset64 = paletteOffset64 + paletteBytes64;

            long rowBits64 = (long)width * bitCount;
            long srcStride64 = ((rowBits64 + 31L) / 32L) * 4L;
            long requiredSrcBytes64 = srcStride64 * height;

            if (paletteEntries == 0 ||
                pixelOffset64 > int.MaxValue ||
                srcStride64 > int.MaxValue ||
                requiredSrcBytes64 > int.MaxValue ||
                pixelOffset64 + requiredSrcBytes64 > dibBytes.Length)
            {
                return false;
            }

            int paletteOffset = (int)paletteOffset64;
            int pixelOffset = (int)pixelOffset64;
            int srcStride = (int)srcStride64;
            int dstStride = (int)dstStride64;
            byte[] output = new byte[(int)dstBytes64];

            for (int dstRow = 0; dstRow < height; dstRow++)
            {
                int srcRow = isTopDown ? dstRow : (height - 1 - dstRow);
                int srcRowOffset = pixelOffset + (srcRow * srcStride);
                int dstRowOffset = dstRow * dstStride;

                for (int x = 0; x < width; x++)
                {
                    int colorIndex = bitCount switch
                    {
                        8 => dibBytes[srcRowOffset + x],
                        4 => (x & 1) == 0
                            ? (dibBytes[srcRowOffset + (x >> 1)] >> 4) & 0x0F
                            : dibBytes[srcRowOffset + (x >> 1)] & 0x0F,
                        _ => (dibBytes[srcRowOffset + (x >> 3)] >> (7 - (x & 7))) & 0x01
                    };

                    int dstIdx = dstRowOffset + (x * 4);
                    if ((uint)colorIndex < paletteEntries)
                    {
                        int palIdx = paletteOffset + (colorIndex * 4);
                        output[dstIdx] = dibBytes[palIdx];
                        output[dstIdx + 1] = dibBytes[palIdx + 1];
                        output[dstIdx + 2] = dibBytes[palIdx + 2];
                    }

                    output[dstIdx + 3] = 255;
                }
            }

            bitmap = new ClipboardBitmapData(width, height, dstStride, output);
            return true;
        }

        if (bitCount == 16)
        {
            if (compression is not (NativeMethods.BiRgb or NativeMethods.BiBitfields or NativeMethods.BiAlphaBitfields))
            {
                return false;
            }

            long pixelOffset64 = header.Size;
            uint redMask = 0x7C00u;
            uint greenMask = 0x03E0u;
            uint blueMask = 0x001Fu;
            uint alphaMask = 0u;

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
                    defaultRedMask: 0x7C00u,
                    defaultGreenMask: 0x03E0u,
                    defaultBlueMask: 0x001Fu))
                {
                    return false;
                }
            }

            long srcStride64 = (((long)width * 2L) + 3L) & ~3L;
            long requiredSrcBytes64 = srcStride64 * height;
            if (!TryAdjustDirectColorOffset(dibBytes.Length, header.ClrUsed, ref pixelOffset64, requiredSrcBytes64))
            {
                return false;
            }

            int pixelOffset = (int)pixelOffset64;
            int srcStride = (int)srcStride64;
            int dstStride = (int)dstStride64;
            byte[] output = new byte[(int)dstBytes64];
            bool anyNonZeroAlpha = false;

            for (int dstRow = 0; dstRow < height; dstRow++)
            {
                int srcRow = isTopDown ? dstRow : (height - 1 - dstRow);
                int srcRowOffset = pixelOffset + (srcRow * srcStride);
                int dstRowOffset = dstRow * dstStride;

                for (int x = 0; x < width; x++)
                {
                    ushort pixel = BinaryPrimitives.ReadUInt16LittleEndian(dibBytes.Slice(srcRowOffset + (x * 2), 2));
                    byte b = ExtractMaskedChannel(pixel, blueMask);
                    byte g = ExtractMaskedChannel(pixel, greenMask);
                    byte r = ExtractMaskedChannel(pixel, redMask);
                    byte a = alphaMask != 0u ? ExtractMaskedChannel(pixel, alphaMask) : (byte)255;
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

            if (alphaMask != 0u && !anyNonZeroAlpha)
            {
                for (int aIdx = 3; aIdx < output.Length; aIdx += 4)
                {
                    output[aIdx] = 255;
                }
            }

            bitmap = new ClipboardBitmapData(width, height, dstStride, output);
            return true;
        }

        return false;
    }

    private static bool TryReadChannelMasks(
        ReadOnlySpan<byte> dibBytes,
        uint headerSize,
        int trailingMaskCount,
        ref long pixelOffset64,
        ref uint redMask,
        ref uint greenMask,
        ref uint blueMask,
        ref uint alphaMask,
        uint defaultRedMask,
        uint defaultGreenMask,
        uint defaultBlueMask)
    {
        if (headerSize == BitmapInfoHeaderSize)
        {
            int maskBytes = trailingMaskCount * 4;
            if (dibBytes.Length < BitmapInfoHeaderSize + maskBytes)
            {
                return false;
            }

            redMask = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(40, 4));
            greenMask = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(44, 4));
            blueMask = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(48, 4));
            alphaMask = trailingMaskCount >= 4
                ? BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(52, 4))
                : 0u;
            pixelOffset64 += maskBytes;
        }
        else if (headerSize >= 52)
        {
            redMask = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(40, 4));
            greenMask = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(44, 4));
            blueMask = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(48, 4));
            alphaMask = headerSize >= 56
                ? BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(52, 4))
                : 0u;
        }
        else
        {
            return false;
        }

        // 兼容部分软件在 BITMAPV4/V5 头中声明 BI_BITFIELDS 却未填充掩码字段的情况，回退标准通道掩码。
        if (redMask == 0u && greenMask == 0u && blueMask == 0u)
        {
            redMask = defaultRedMask;
            greenMask = defaultGreenMask;
            blueMask = defaultBlueMask;
        }

        return true;
    }

    private static bool TryAdjustDirectColorOffset(
        int dibLength,
        uint clrUsed,
        ref long pixelOffset64,
        long requiredSrcBytes64)
    {
        if (pixelOffset64 < 0 || requiredSrcBytes64 <= 0 || requiredSrcBytes64 > int.MaxValue)
        {
            return false;
        }

        if (clrUsed > 0)
        {
            long withColorTable = pixelOffset64 + ((long)clrUsed * 4L);
            if (withColorTable + requiredSrcBytes64 <= dibLength)
            {
                pixelOffset64 = withColorTable;
                return true;
            }
        }

        return pixelOffset64 + requiredSrcBytes64 <= dibLength;
    }

    private static int TrimTrailingZeroPadding(ReadOnlySpan<byte> payload, int minLength)
    {
        int end = payload.Length;
        while (end > minLength && payload[end - 1] == 0)
        {
            end--;
        }

        return end;
    }
}
