using System.Buffers.Binary;

namespace ScreenshotApp.Core.Recording.Gif;

/// <summary>
/// GIF89a 二进制头部与控制块写入辅助（逻辑屏幕描述符、全局调色板、Netscape 2.0 循环扩展、GCE、图像描述符与结束符）。
/// </summary>
internal static class Gif89aBlockWriter
{
    private static ReadOnlySpan<byte> Gif89aHeader => "GIF89a"u8;

    private static ReadOnlySpan<byte> NetscapeLoopExtension =>
    [
        0x21, 0xFF, 0x0B,
        (byte)'N', (byte)'E', (byte)'T', (byte)'S', (byte)'C', (byte)'A', (byte)'P', (byte)'E', (byte)'2', (byte)'.', (byte)'0',
        0x03, 0x01, 0x00, 0x00,
        0x00
    ];

    public static void WriteHeaderAndGlobalPalette(
        Stream output,
        int width,
        int height,
        ReadOnlySpan<byte> paletteRgb768,
        bool loopForever)
    {
        output.Write(Gif89aHeader);

        Span<byte> lsd = stackalloc byte[7];
        BinaryPrimitives.WriteUInt16LittleEndian(lsd[..2], (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(lsd.Slice(2, 2), (ushort)height);
        lsd[4] = 0xF7; // Global Color Table = 1, Color Res = 7 (8-bit), Sort = 0, Size = 7 (256 colors)
        lsd[5] = 0x00; // Background Color Index
        lsd[6] = 0x00; // Pixel Aspect Ratio
        output.Write(lsd);

        output.Write(paletteRgb768[..(256 * 3)]);

        if (loopForever)
        {
            output.Write(NetscapeLoopExtension);
        }
    }

    public static void WriteGraphicControlExtension(
        Stream output,
        ushort delayCentiseconds,
        bool useTransparency,
        byte transparentIndex)
    {
        Span<byte> gce = stackalloc byte[8];
        gce[0] = 0x21;
        gce[1] = 0xF9;
        gce[2] = 0x04;
        // Disposal Method = 1 (Do Not Dispose, 001 << 2 = 0x04)，配合透明色索引保留上一帧静态背景
        gce[3] = useTransparency ? (byte)0x05 : (byte)0x04;
        BinaryPrimitives.WriteUInt16LittleEndian(gce.Slice(4, 2), delayCentiseconds);
        gce[6] = transparentIndex;
        gce[7] = 0x00;
        output.Write(gce);
    }

    public static void WriteImageDescriptor(
        Stream output,
        int left,
        int top,
        int width,
        int height)
    {
        Span<byte> desc = stackalloc byte[10];
        desc[0] = 0x2C;
        BinaryPrimitives.WriteUInt16LittleEndian(desc.Slice(1, 2), (ushort)left);
        BinaryPrimitives.WriteUInt16LittleEndian(desc.Slice(3, 2), (ushort)top);
        BinaryPrimitives.WriteUInt16LittleEndian(desc.Slice(5, 2), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(desc.Slice(7, 2), (ushort)height);
        desc[9] = 0x00; // 无局部调色板、非隔行
        output.Write(desc);
    }

    public static void WriteTrailer(Stream output)
    {
        output.WriteByte(0x3B);
    }
}
