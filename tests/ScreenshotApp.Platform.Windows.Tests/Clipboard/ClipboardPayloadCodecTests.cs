using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Clipboard;
using ScreenshotApp.Platform.Windows.Interop;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Clipboard;

public sealed class ClipboardPayloadCodecTests
{
    [Fact]
    public void BuildAndParseDib24_OddWidth_HandlesStridePaddingAndBottomUpOrder()
    {
        // 宽度 3（3*3=9 字节 -> 需 4 字节对齐填充至 12 字节/行），高度 2
        const int width = 3;
        const int height = 2;
        const int stride = width * 4;
        byte[] bgra = new byte[stride * height];

        // 顶行 y=0: (10,20,30), (40,50,60), (70,80,90)
        SetBgra(bgra, stride, 0, 0, 10, 20, 30, 255);
        SetBgra(bgra, stride, 1, 0, 40, 50, 60, 255);
        SetBgra(bgra, stride, 2, 0, 70, 80, 90, 255);
        // 底行 y=1: (110,120,130), (140,150,160), (170,180,190)
        SetBgra(bgra, stride, 0, 1, 110, 120, 130, 255);
        SetBgra(bgra, stride, 1, 1, 140, 150, 160, 255);
        SetBgra(bgra, stride, 2, 1, 170, 180, 190, 255);

        byte[] dib = ClipboardPayloadCodec.BuildDib24FromBgra32(bgra, width, height, stride);
        Assert.Equal(40 + (12 * 2), dib.Length);

        BitmapInfoHeader header = MemoryMarshal.Read<BitmapInfoHeader>(dib);
        Assert.Equal(40u, header.Size);
        Assert.Equal(width, header.Width);
        Assert.Equal(height, header.Height); // 正值 bottom-up
        Assert.Equal((ushort)24, header.BitCount);
        Assert.Equal(NativeMethods.BiRgb, header.Compression);

        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib, out ClipboardBitmapData? parsed));
        Assert.NotNull(parsed);
        Assert.Equal(width, parsed.Width);
        Assert.Equal(height, parsed.Height);
        Assert.Equal(stride, parsed.Stride);
        Assert.Equal(bgra, parsed.Bgra32Pixels.ToArray());
    }

    [Fact]
    public void TryParseDib_32bppBiRgbAllZeroAlphaTopDown_NormalizesAlphaToOpaque()
    {
        byte[] dib = new byte[40 + (2 * 1 * 4)];
        BitmapInfoHeader header = new()
        {
            Size = 40,
            Width = 2,
            Height = -1, // top-down
            Planes = 1,
            BitCount = 32,
            Compression = NativeMethods.BiRgb
        };
        MemoryMarshal.Write(dib.AsSpan(0, 40), in header);

        // 两个像素 Alpha 均留 0
        dib[40] = 11;
        dib[41] = 22;
        dib[42] = 33;
        dib[43] = 0;
        dib[44] = 44;
        dib[45] = 55;
        dib[46] = 66;
        dib[47] = 0;

        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib, out ClipboardBitmapData? parsed));
        Assert.NotNull(parsed);
        byte[] px = parsed.Bgra32Pixels.ToArray();
        Assert.Equal([11, 22, 33, 255, 44, 55, 66, 255], px);
    }

    [Fact]
    public void TryParseDib_32bppBitfieldsV5Header_ExtractsMaskedChannels()
    {
        // BITMAPV5HEADER 大小 124 字节，使用 RGBA 顺序掩码验证通用掩码提取
        byte[] dib = new byte[124 + 4];
        BitmapInfoHeader header = new()
        {
            Size = 124,
            Width = 1,
            Height = 1,
            Planes = 1,
            BitCount = 32,
            Compression = NativeMethods.BiBitfields
        };
        MemoryMarshal.Write(dib.AsSpan(0, 40), in header);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(40, 4), 0x000000FFu); // R in lowest byte
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(44, 4), 0x0000FF00u); // G
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(48, 4), 0x00FF0000u); // B
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(52, 4), 0xFF000000u); // A

        // R=0x12, G=0x34, B=0x56, A=0xFE
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(124, 4), 0xFE563412u);

        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib, out ClipboardBitmapData? parsed));
        Assert.NotNull(parsed);
        Assert.Equal([0x56, 0x34, 0x12, 0xFE], parsed.Bgra32Pixels.ToArray());
    }

    [Fact]
    public void TryParseDib_32bppBitfields40ByteHeader_ReadsTrailingRgbMasksAndNormalizesAlpha()
    {
        // BITMAPINFOHEADER (40 字节) + 12 字节 R/G/B 掩码 + 4 字节像素
        byte[] dib = new byte[40 + 12 + 4];
        BitmapInfoHeader header = new()
        {
            Size = 40,
            Width = 1,
            Height = -1,
            Planes = 1,
            BitCount = 32,
            Compression = NativeMethods.BiBitfields
        };
        MemoryMarshal.Write(dib.AsSpan(0, 40), in header);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(40, 4), 0x00FF0000u); // R
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(44, 4), 0x0000FF00u); // G
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(48, 4), 0x000000FFu); // B

        // B=0x78, G=0x56, R=0x34, unused byte=0x00 -> Alpha 应为 255
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(52, 4), 0x00345678u);

        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib, out ClipboardBitmapData? parsed));
        Assert.NotNull(parsed);
        Assert.Equal([0x78, 0x56, 0x34, 255], parsed.Bgra32Pixels.ToArray());
    }

    [Fact]
    public void TryValidatePngPayload_AcceptsValidPngWithGlobalSizePaddingAndRejectsCorruptPayloads()
    {
        byte[] validPng = BuildMinimalStructuralPng(2, 1);
        Assert.True(ClipboardPayloadCodec.TryValidatePngPayload(validPng, out int exactLen));
        Assert.Equal(validPng.Length, exactLen);

        // 模拟 GlobalSize 向上对齐多出 7 字节尾随 0 填充 -> 应返回精确 IEND 截断长度
        byte[] padded = new byte[validPng.Length + 7];
        validPng.CopyTo(padded, 0);
        Assert.True(ClipboardPayloadCodec.TryValidatePngPayload(padded, out int trimmedLen));
        Assert.Equal(validPng.Length, trimmedLen);

        // 非法签名、截断缺少 IEND、零尺寸 IHDR 均应拒绝
        Assert.False(ClipboardPayloadCodec.TryValidatePngPayload([1, 2, 3, 4, 5, 6, 7, 8], out _));
        Assert.False(ClipboardPayloadCodec.TryValidatePngPayload(validPng.AsSpan(..^4), out _));
        Assert.False(ClipboardPayloadCodec.TryValidatePngPayload(BuildMinimalStructuralPng(0, 1), out _));
    }

    [Fact]
    public void TryParseDib_MalformedOrTruncatedPayloads_ReturnsFalseSafely()
    {
        Assert.False(ClipboardPayloadCodec.TryParseDibToBgra32([], out _));
        Assert.False(ClipboardPayloadCodec.TryParseDibToBgra32(new byte[39], out _));

        // 声明 100x100 但缓冲区截断
        byte[] truncated = new byte[44];
        BitmapInfoHeader header = new()
        {
            Size = 40,
            Width = 100,
            Height = 100,
            Planes = 1,
            BitCount = 24,
            Compression = NativeMethods.BiRgb
        };
        MemoryMarshal.Write(truncated.AsSpan(0, 40), in header);
        Assert.False(ClipboardPayloadCodec.TryParseDibToBgra32(truncated, out _));
    }

    [Fact]
    public void BuildAndParseDropFiles_MultipleUnicodePaths_RoundTripsWithDoubleNullTerminator()
    {
        string path1 = Path.Combine(Path.GetTempPath(), "shot_01_中文.png");
        string path2 = Path.Combine(Path.GetTempPath(), "shot_02.png");

        byte[] payload = ClipboardPayloadCodec.BuildDropFilesPayload([path1, path2]);

        DropFiles header = MemoryMarshal.Read<DropFiles>(payload);
        Assert.Equal((uint)ClipboardPayloadCodec.DropFilesHeaderSize, header.PFiles);
        Assert.Equal(1, header.FWide);

        // 末尾必须双 '\0' (4 字节全 0)
        Assert.Equal(0, payload[^1]);
        Assert.Equal(0, payload[^2]);
        Assert.Equal(0, payload[^3]);
        Assert.Equal(0, payload[^4]);

        Assert.True(ClipboardPayloadCodec.TryParseDropFilesPayload(payload, out IReadOnlyList<string> parsed));
        Assert.Equal([Path.GetFullPath(path1), Path.GetFullPath(path2)], parsed);
    }

    [Fact]
    public void BuildDropFiles_EmptyOrWhitespaceInput_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => ClipboardPayloadCodec.BuildDropFilesPayload([]));
        Assert.Throws<ArgumentException>(() => ClipboardPayloadCodec.BuildDropFilesPayload(["   "]));
    }

    [Fact]
    public void BuildAndParseUnicodeText_RoundTripsEmptyAsciiAndUnicode()
    {
        foreach (string sample in new[] { "", "#1A2B3C", "RGB(12, 34, 56)", "截图测试_🎉" })
        {
            byte[] payload = ClipboardPayloadCodec.BuildUnicodeTextPayload(sample);
            Assert.True(ClipboardPayloadCodec.TryParseUnicodeTextPayload(payload, out string? parsed));
            Assert.Equal(sample, parsed);
        }
    }

    [Fact]
    public void BuildDropEffectCopyPayload_WritesDropEffectCopyUInt32()
    {
        byte[] payload = ClipboardPayloadCodec.BuildDropEffectCopyPayload();
        Assert.Equal(sizeof(uint), payload.Length);
        Assert.Equal(NativeMethods.DropEffectCopy, BinaryPrimitives.ReadUInt32LittleEndian(payload));
    }

    [Fact]
    public void TryParseDib_Indexed1bpp4bpp8bppPaletteFormats_DecodesExpectedBgraPixels()
    {
        // 8bpp 2x1 调色板 DIB (2 项颜色表: 0=红, 1=绿)
        byte[] dib8 = new byte[40 + (2 * 4) + 4];
        BitmapInfoHeader h8 = new()
        {
            Size = 40,
            Width = 2,
            Height = -1,
            Planes = 1,
            BitCount = 8,
            Compression = NativeMethods.BiRgb,
            ClrUsed = 2
        };
        MemoryMarshal.Write(dib8.AsSpan(0, 40), in h8);
        // entry 0: B=10, G=20, R=240
        dib8[40] = 10;
        dib8[41] = 20;
        dib8[42] = 240;
        // entry 1: B=30, G=220, R=40
        dib8[44] = 30;
        dib8[45] = 220;
        dib8[46] = 40;
        // pixels: [0, 1]
        dib8[48] = 0;
        dib8[49] = 1;

        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib8, out ClipboardBitmapData? parsed8));
        Assert.NotNull(parsed8);
        Assert.Equal([10, 20, 240, 255, 30, 220, 40, 255], parsed8.Bgra32Pixels.ToArray());

        // 4bpp 2x1 调色板 DIB (高半字节像素0=index 1, 低半字节像素1=index 0)
        byte[] dib4 = new byte[40 + (2 * 4) + 4];
        BitmapInfoHeader h4 = h8 with { BitCount = 4 };
        MemoryMarshal.Write(dib4.AsSpan(0, 40), in h4);
        dib8.AsSpan(40, 8).CopyTo(dib4.AsSpan(40, 8));
        dib4[48] = 0x10;

        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib4, out ClipboardBitmapData? parsed4));
        Assert.NotNull(parsed4);
        Assert.Equal([30, 220, 40, 255, 10, 20, 240, 255], parsed4.Bgra32Pixels.ToArray());

        // 1bpp 2x1 调色板 DIB (bit7=1, bit6=0)
        byte[] dib1 = new byte[40 + (2 * 4) + 4];
        BitmapInfoHeader h1 = h8 with { BitCount = 1 };
        MemoryMarshal.Write(dib1.AsSpan(0, 40), in h1);
        dib8.AsSpan(40, 8).CopyTo(dib1.AsSpan(40, 8));
        dib1[48] = 0x80;

        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib1, out ClipboardBitmapData? parsed1));
        Assert.NotNull(parsed1);
        Assert.Equal([30, 220, 40, 255, 10, 20, 240, 255], parsed1.Bgra32Pixels.ToArray());
    }

    [Fact]
    public void TryParseDib_16bppRgb555Rgb565And32bppAlphaBitfieldsAndV5ZeroMasks_DecodesCorrectly()
    {
        // 1. 16bpp BI_RGB (RGB555): 纯红 R=31, G=0, B=0 -> 0x7C00
        byte[] dib555 = new byte[40 + 4];
        BitmapInfoHeader h555 = new()
        {
            Size = 40,
            Width = 1,
            Height = -1,
            Planes = 1,
            BitCount = 16,
            Compression = NativeMethods.BiRgb
        };
        MemoryMarshal.Write(dib555.AsSpan(0, 40), in h555);
        BinaryPrimitives.WriteUInt16LittleEndian(dib555.AsSpan(40, 2), 0x7C00);
        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib555, out ClipboardBitmapData? parsed555));
        Assert.Equal([0, 0, 255, 255], parsed555!.Bgra32Pixels.ToArray());

        // 2. 16bpp BI_BITFIELDS (RGB565): 纯绿 R=0, G=63, B=0 -> 0x07E0
        byte[] dib565 = new byte[40 + 12 + 4];
        BitmapInfoHeader h565 = h555 with { Compression = NativeMethods.BiBitfields };
        MemoryMarshal.Write(dib565.AsSpan(0, 40), in h565);
        BinaryPrimitives.WriteUInt32LittleEndian(dib565.AsSpan(40, 4), 0xF800u);
        BinaryPrimitives.WriteUInt32LittleEndian(dib565.AsSpan(44, 4), 0x07E0u);
        BinaryPrimitives.WriteUInt32LittleEndian(dib565.AsSpan(48, 4), 0x001Fu);
        BinaryPrimitives.WriteUInt16LittleEndian(dib565.AsSpan(52, 2), 0x07E0);
        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dib565, out ClipboardBitmapData? parsed565));
        Assert.Equal([0, 255, 0, 255], parsed565!.Bgra32Pixels.ToArray());

        // 3. 32bpp BI_ALPHABITFIELDS (40 字节头 + 16 字节 RGBA 掩码)
        byte[] dibAlphaBf = new byte[40 + 16 + 4];
        BitmapInfoHeader hAlpha = new()
        {
            Size = 40,
            Width = 1,
            Height = -1,
            Planes = 1,
            BitCount = 32,
            Compression = NativeMethods.BiAlphaBitfields
        };
        MemoryMarshal.Write(dibAlphaBf.AsSpan(0, 40), in hAlpha);
        BinaryPrimitives.WriteUInt32LittleEndian(dibAlphaBf.AsSpan(40, 4), 0x00FF0000u);
        BinaryPrimitives.WriteUInt32LittleEndian(dibAlphaBf.AsSpan(44, 4), 0x0000FF00u);
        BinaryPrimitives.WriteUInt32LittleEndian(dibAlphaBf.AsSpan(48, 4), 0x000000FFu);
        BinaryPrimitives.WriteUInt32LittleEndian(dibAlphaBf.AsSpan(52, 4), 0xFF000000u);
        BinaryPrimitives.WriteUInt32LittleEndian(dibAlphaBf.AsSpan(56, 4), 0x80112233u);
        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dibAlphaBf, out ClipboardBitmapData? parsedAlpha));
        Assert.Equal([0x33, 0x22, 0x11, 0x80], parsedAlpha!.Bgra32Pixels.ToArray());

        // 4. BITMAPV5HEADER + BI_BITFIELDS 但掩码字段留 0 且 ClrUsed 非 0 无颜色表 -> 回退标准 BGRA 掩码与直读偏移
        byte[] dibV5Quirk = new byte[124 + 4];
        BitmapInfoHeader hV5 = new()
        {
            Size = 124,
            Width = 1,
            Height = -1,
            Planes = 1,
            BitCount = 32,
            Compression = NativeMethods.BiBitfields,
            ClrUsed = 16
        };
        MemoryMarshal.Write(dibV5Quirk.AsSpan(0, 40), in hV5);
        BinaryPrimitives.WriteUInt32LittleEndian(dibV5Quirk.AsSpan(124, 4), 0x00AA5511u);
        Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(dibV5Quirk, out ClipboardBitmapData? parsedQuirk));
        Assert.Equal([0x11, 0x55, 0xAA, 255], parsedQuirk!.Bgra32Pixels.ToArray());
    }

    [Fact]
    public void TryExtractEmbeddedCompressedDibAndValidateEncodedImages_HandlesBiPngJpegAndExtensions()
    {
        byte[] png = BuildMinimalStructuralPng(2, 1);
        byte[] dibPng = new byte[124 + png.Length + 4];
        BitmapInfoHeader hPng = new()
        {
            Size = 124,
            Width = 2,
            Height = 1,
            Planes = 1,
            BitCount = 0,
            Compression = NativeMethods.BiPng,
            SizeImage = (uint)png.Length
        };
        MemoryMarshal.Write(dibPng.AsSpan(0, 40), in hPng);
        png.CopyTo(dibPng, 124);

        Assert.True(ClipboardPayloadCodec.TryExtractEmbeddedCompressedDib(dibPng, out byte[]? extracted));
        Assert.Equal(png, extracted);

        byte[] paddedJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0xFF, 0xD9, 0x00, 0x00];
        Assert.True(ClipboardPayloadCodec.TryValidateEncodedImagePayload(paddedJpeg, out int jpegLen));
        Assert.Equal(12, jpegLen);

        Assert.True(ClipboardPayloadCodec.IsSupportedImageFileExtension(@"C:\temp\photo.JPG"));
        Assert.True(ClipboardPayloadCodec.IsSupportedImageFileExtension(@"C:\temp\shot.webp"));
        Assert.False(ClipboardPayloadCodec.IsSupportedImageFileExtension(@"C:\temp\notes.txt"));
        Assert.False(ClipboardPayloadCodec.IsSupportedImageFileExtension(""));
    }

    private static void SetBgra(byte[] buffer, int stride, int x, int y, byte b, byte g, byte r, byte a)
    {
        int idx = (y * stride) + (x * 4);
        buffer[idx] = b;
        buffer[idx + 1] = g;
        buffer[idx + 2] = r;
        buffer[idx + 3] = a;
    }

    internal static byte[] BuildMinimalStructuralPng(uint width, uint height)
    {
        byte[] ihdrData = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdrData.AsSpan(0, 4), width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdrData.AsSpan(4, 4), height);
        ihdrData[8] = 8; // bit depth
        ihdrData[9] = 2; // RGB

        byte[] idatData = [0x78, 0x9C, 0x63, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01];

        using MemoryStream ms = new();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(ms, "IHDR", ihdrData);
        WriteChunk(ms, "IDAT", idatData);
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteChunk(MemoryStream ms, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBytes, (uint)data.Length);
        ms.Write(lenBytes);
        ms.Write([(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]]);
        ms.Write(data);
        ms.Write([0, 0, 0, 0]); // structural CRC placeholder
    }
}
