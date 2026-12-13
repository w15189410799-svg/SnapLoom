using System.Buffers.Binary;

namespace ScreenshotApp.Core.Recording;

internal readonly record struct Mp4AtomInfo(
    uint Type,
    long Offset,
    long Size,
    int HeaderSize,
    bool IsZeroSizeToEof);

/// <summary>
/// ISO BMFF 顶层盒解析与 moov 容器树 stco/co64 chunk offset 修正器。
/// </summary>
internal static class Mp4BoxPatcher
{
    internal const uint BoxFtyp = 0x66747970u; // "ftyp"
    internal const uint BoxMdat = 0x6D646174u; // "mdat"
    internal const uint BoxMoov = 0x6D6F6F76u; // "moov"
    internal const uint BoxStco = 0x7374636Fu; // "stco"
    internal const uint BoxCo64 = 0x636F3634u; // "co64"
    internal const uint BoxCmov = 0x636D6F76u; // "cmov"
    internal const uint BoxMoof = 0x6D6F6F66u; // "moof"
    internal const uint BoxMfra = 0x6D667261u; // "mfra"

    private const int MaxContainerDepth = 16;

    internal static bool TryReadTopLevelAtoms(Stream stream, out List<Mp4AtomInfo> atoms, out string? error)
    {
        atoms = [];
        error = null;

        long fileLength = stream.Length;
        if (fileLength < 16)
        {
            error = "MP4 文件过小，跳过 FastStart 重排。";
            return false;
        }

        Span<byte> header = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];
        long offset = 0;

        while (offset < fileLength)
        {
            if (fileLength - offset < 8)
            {
                error = "MP4 顶层盒尾部存在截断字节。";
                return false;
            }

            stream.Position = offset;
            if (!TryReadExact(stream, header))
            {
                error = "读取 MP4 顶层盒头失败。";
                return false;
            }

            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(4, 4));
            long boxSize;
            int headerSize;
            bool isZeroSize = false;

            if (size32 == 1)
            {
                if (fileLength - offset < 16 || !TryReadExact(stream, extSize))
                {
                    error = "MP4 64-bit 扩展盒头截断。";
                    return false;
                }

                ulong largeSize = BinaryPrimitives.ReadUInt64BigEndian(extSize);
                if (largeSize < 16 || largeSize > (ulong)(fileLength - offset))
                {
                    error = "MP4 64-bit 扩展盒长度越界。";
                    return false;
                }

                boxSize = (long)largeSize;
                headerSize = 16;
            }
            else if (size32 == 0)
            {
                boxSize = fileLength - offset;
                headerSize = 8;
                isZeroSize = true;
            }
            else if (size32 < 8)
            {
                error = $"MP4 顶层盒长度非法（{size32}）。";
                return false;
            }
            else
            {
                boxSize = size32;
                headerSize = 8;
            }

            if (boxSize > fileLength - offset)
            {
                error = "MP4 顶层盒声明长度超出文件末尾。";
                return false;
            }

            atoms.Add(new Mp4AtomInfo(type, offset, boxSize, headerSize, isZeroSize));
            offset += boxSize;
        }

        return offset == fileLength;
    }

    internal static bool TryPatchMoovChunkOffsets(
        Span<byte> moovBoxBytes,
        int moovHeaderSize,
        long insertOffset,
        long originalMoovOffset,
        long moovSize,
        out string? error)
    {
        error = null;
        if (moovHeaderSize < 8 || moovHeaderSize > moovBoxBytes.Length)
        {
            error = "moov 盒头长度非法。";
            return false;
        }

        int chunkTableCount = 0;
        if (!TryPatchContainerChildren(
                moovBoxBytes[moovHeaderSize..],
                insertOffset,
                originalMoovOffset,
                moovSize,
                depth: 1,
                ref chunkTableCount,
                out error))
        {
            return false;
        }

        if (chunkTableCount == 0)
        {
            error = "moov 内未发现 stco/co64 chunk offset 表，安全跳过 FastStart 重排。";
            return false;
        }

        return true;
    }

    private static bool TryPatchContainerChildren(
        Span<byte> childrenSpan,
        long insertOffset,
        long originalMoovOffset,
        long moovSize,
        int depth,
        ref int chunkTableCount,
        out string? error)
    {
        error = null;
        if (depth > MaxContainerDepth)
        {
            error = "moov 容器嵌套深度超限。";
            return false;
        }

        int offset = 0;
        while (offset < childrenSpan.Length)
        {
            if (childrenSpan.Length - offset < 8)
            {
                error = "moov 子盒头部截断。";
                return false;
            }

            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(childrenSpan.Slice(offset, 4));
            uint type = BinaryPrimitives.ReadUInt32BigEndian(childrenSpan.Slice(offset + 4, 4));
            int headerSize;
            long boxSize;

            if (size32 == 1)
            {
                if (childrenSpan.Length - offset < 16)
                {
                    error = "moov 64-bit 子盒头部截断。";
                    return false;
                }

                ulong largeSize = BinaryPrimitives.ReadUInt64BigEndian(childrenSpan.Slice(offset + 8, 8));
                if (largeSize < 16 || largeSize > (ulong)(childrenSpan.Length - offset))
                {
                    error = "moov 64-bit 子盒长度越界。";
                    return false;
                }

                headerSize = 16;
                boxSize = (long)largeSize;
            }
            else if (size32 == 0)
            {
                headerSize = 8;
                boxSize = childrenSpan.Length - offset;
            }
            else if (size32 < 8 || size32 > (uint)(childrenSpan.Length - offset))
            {
                error = "moov 子盒长度非法或越界。";
                return false;
            }
            else
            {
                headerSize = 8;
                boxSize = size32;
            }

            Span<byte> payload = childrenSpan.Slice(offset + headerSize, (int)(boxSize - headerSize));
            if (type == BoxCmov)
            {
                error = "检测到压缩 moov（cmov），安全跳过 FastStart 重排。";
                return false;
            }

            if (type == BoxStco)
            {
                if (!TryPatchStco(payload, insertOffset, originalMoovOffset, moovSize, out error))
                {
                    return false;
                }

                chunkTableCount++;
            }
            else if (type == BoxCo64)
            {
                if (!TryPatchCo64(payload, insertOffset, originalMoovOffset, moovSize, out error))
                {
                    return false;
                }

                chunkTableCount++;
            }
            else if (IsSampleTableContainerBox(type))
            {
                if (!TryPatchContainerChildren(
                        payload,
                        insertOffset,
                        originalMoovOffset,
                        moovSize,
                        depth + 1,
                        ref chunkTableCount,
                        out error))
                {
                    return false;
                }
            }

            offset += (int)boxSize;
        }

        return offset == childrenSpan.Length;
    }

    private static bool TryPatchStco(
        Span<byte> payload,
        long insertOffset,
        long originalMoovOffset,
        long moovSize,
        out string? error)
    {
        error = null;
        if (payload.Length < 8)
        {
            error = "stco 盒载荷不完整。";
            return false;
        }

        uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
        long requiredBytes = 8L + ((long)entryCount * 4L);
        if (requiredBytes > payload.Length)
        {
            error = "stco 表项数量超出盒边界。";
            return false;
        }

        ulong shift = (ulong)moovSize;
        ulong moovStart = (ulong)originalMoovOffset;
        ulong moovEnd = moovStart + shift;
        ulong insertStart = (ulong)insertOffset;

        for (uint i = 0; i < entryCount; i++)
        {
            int pos = 8 + (int)(i * 4);
            uint current = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(pos, 4));
            if (current >= moovStart && current < moovEnd)
            {
                error = "stco 偏移指向 moov 内部，结构异常。";
                return false;
            }

            if (current >= insertStart && current < moovStart)
            {
                ulong updated = current + shift;
                if (updated > uint.MaxValue)
                {
                    error = "stco 32-bit chunk offset 溢出，放弃 FastStart 重排。";
                    return false;
                }

                BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(pos, 4), (uint)updated);
            }
        }

        return true;
    }

    private static bool TryPatchCo64(
        Span<byte> payload,
        long insertOffset,
        long originalMoovOffset,
        long moovSize,
        out string? error)
    {
        error = null;
        if (payload.Length < 8)
        {
            error = "co64 盒载荷不完整。";
            return false;
        }

        uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
        long requiredBytes = 8L + ((long)entryCount * 8L);
        if (requiredBytes > payload.Length)
        {
            error = "co64 表项数量超出盒边界。";
            return false;
        }

        ulong shift = (ulong)moovSize;
        ulong moovStart = (ulong)originalMoovOffset;
        ulong moovEnd = moovStart + shift;
        ulong insertStart = (ulong)insertOffset;

        for (uint i = 0; i < entryCount; i++)
        {
            int pos = 8 + (int)(i * 8);
            ulong current = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(pos, 8));
            if (current >= moovStart && current < moovEnd)
            {
                error = "co64 偏移指向 moov 内部，结构异常。";
                return false;
            }

            if (current >= insertStart && current < moovStart)
            {
                if (current > ulong.MaxValue - shift)
                {
                    error = "co64 64-bit chunk offset 溢出，放弃 FastStart 重排。";
                    return false;
                }

                BinaryPrimitives.WriteUInt64BigEndian(payload.Slice(pos, 8), current + shift);
            }
        }

        return true;
    }

    private static bool IsSampleTableContainerBox(uint type)
    {
        return type is BoxMoov
            or 0x7472616Bu // trak
            or 0x6D646961u // mdia
            or 0x6D696E66u // minf
            or 0x7374626Cu; // stbl
    }

    private static bool TryReadExact(Stream stream, Span<byte> buffer)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = stream.Read(buffer[totalRead..]);
            if (read == 0)
            {
                return false;
            }

            totalRead += read;
        }

        return true;
    }
}
