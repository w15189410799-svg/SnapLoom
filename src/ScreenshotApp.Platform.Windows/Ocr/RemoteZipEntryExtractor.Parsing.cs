using System.Buffers.Binary;
using System.Text;

namespace ScreenshotApp.Platform.Windows.Ocr;

public static partial class RemoteZipEntryExtractor
{
    private const int MinEocdSize = 22;
    private const int MaxCentralDirectoryBytes = 32 * 1024 * 1024;
    private const uint EocdSignature = 0x06054b50u;
    private const uint Zip64LocatorSignature = 0x07064b50u;
    private const uint Zip64EocdSignature = 0x06064b50u;
    private const uint CentralDirHeaderSignature = 0x02014b50u;
    private const uint LocalFileHeaderSignature = 0x04034b50u;
    private const ushort CompressionStored = 0;
    private const ushort CompressionDeflate = 8;

    private readonly record struct ZipEntryLocation(
        ushort CompressionMethod,
        ulong CompressedSize,
        ulong UncompressedSize,
        ulong LocalHeaderOffset);

    private static async Task<(ulong CdOffset, ulong CdSize)> ResolveCentralDirectoryAsync(
        HttpClient httpClient,
        Uri archiveUri,
        long archiveSize,
        long tailOffset,
        byte[] tailBytes,
        CancellationToken cancellationToken)
    {
        int eocdPos = -1;
        for (int i = tailBytes.Length - MinEocdSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.AsSpan(i, 4)) == EocdSignature)
            {
                ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tailBytes.AsSpan(i + 20, 2));
                if (i + MinEocdSize + commentLen == tailBytes.Length)
                {
                    eocdPos = i;
                    break;
                }
            }
        }

        if (eocdPos < 0)
        {
            throw new InvalidDataException("ZIP End of Central Directory (EOCD) record not found.");
        }

        ushort diskNumber = BinaryPrimitives.ReadUInt16LittleEndian(tailBytes.AsSpan(eocdPos + 4, 2));
        ushort cdDisk = BinaryPrimitives.ReadUInt16LittleEndian(tailBytes.AsSpan(eocdPos + 6, 2));
        if ((diskNumber != 0 && diskNumber != 0xFFFF) || (cdDisk != 0 && cdDisk != 0xFFFF))
        {
            throw new InvalidDataException("Multi-disk ZIP archives are not supported.");
        }

        ulong totalEntries = BinaryPrimitives.ReadUInt16LittleEndian(tailBytes.AsSpan(eocdPos + 10, 2));
        ulong cdSize = BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.AsSpan(eocdPos + 12, 4));
        ulong cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.AsSpan(eocdPos + 16, 4));

        if (cdOffset == 0xFFFFFFFFu || cdSize == 0xFFFFFFFFu || totalEntries == 0xFFFFu)
        {
            if (eocdPos < 20 || BinaryPrimitives.ReadUInt32LittleEndian(tailBytes.AsSpan(eocdPos - 20, 4)) != Zip64LocatorSignature)
            {
                throw new InvalidDataException("ZIP64 EOCD Locator not found.");
            }

            ulong zip64EocdOffset = BinaryPrimitives.ReadUInt64LittleEndian(tailBytes.AsSpan(eocdPos - 12, 8));
            if (zip64EocdOffset > (ulong)archiveSize || 56UL > (ulong)archiveSize - zip64EocdOffset)
            {
                throw new InvalidDataException("ZIP64 EOCD offset is outside archive bounds.");
            }

            byte[] zip64Eocd = await ReadArchiveSliceAsync(
                httpClient, archiveUri, archiveSize, tailOffset, tailBytes, zip64EocdOffset, 56, cancellationToken)
                .ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip64Eocd.AsSpan(0, 4)) != Zip64EocdSignature)
            {
                throw new InvalidDataException("Invalid ZIP64 EOCD signature.");
            }

            cdSize = BinaryPrimitives.ReadUInt64LittleEndian(zip64Eocd.AsSpan(40, 8));
            cdOffset = BinaryPrimitives.ReadUInt64LittleEndian(zip64Eocd.AsSpan(48, 8));
        }

        if (cdSize == 0 || cdSize > MaxCentralDirectoryBytes)
        {
            throw new InvalidDataException($"ZIP Central Directory size ({cdSize} bytes) is invalid or exceeds safety limit.");
        }

        if (cdOffset > (ulong)archiveSize || cdSize > (ulong)archiveSize - cdOffset)
        {
            throw new InvalidDataException("ZIP Central Directory range exceeds archive size.");
        }

        return (cdOffset, cdSize);
    }

    private static ZipEntryLocation FindEntryInCentralDirectory(byte[] cd, string normalizedTarget, long archiveSize)
    {
        int offset = 0;
        while (offset + 46 <= cd.Length)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset, 4)) != CentralDirHeaderSignature)
            {
                throw new InvalidDataException("Corrupt ZIP Central Directory entry signature.");
            }

            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 10, 2));
            ulong compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 20, 4));
            ulong uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 24, 4));
            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 28, 2));
            ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 30, 2));
            ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(offset + 32, 2));
            ulong localHeaderOffset = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(offset + 42, 4));

            int nextOffset = offset + 46 + nameLen + extraLen + commentLen;
            if (nextOffset > cd.Length || nextOffset <= offset)
            {
                throw new InvalidDataException("Truncated ZIP Central Directory entry.");
            }

            string name = NormalizeEntryPath(Encoding.UTF8.GetString(cd, offset + 46, nameLen));
            if (string.Equals(name, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                if (uncompressedSize == 0xFFFFFFFFu || compressedSize == 0xFFFFFFFFu || localHeaderOffset == 0xFFFFFFFFu)
                {
                    ReadZip64ExtraField(
                        cd.AsSpan(offset + 46 + nameLen, extraLen),
                        ref uncompressedSize,
                        ref compressedSize,
                        ref localHeaderOffset);
                }

                if (method is not (CompressionStored or CompressionDeflate))
                {
                    throw new NotSupportedException($"Unsupported ZIP compression method {method} for '{normalizedTarget}'.");
                }

                if (method == CompressionStored && compressedSize != uncompressedSize)
                {
                    throw new InvalidDataException("Stored ZIP entry has mismatched compressed and uncompressed sizes.");
                }

                if (localHeaderOffset > (ulong)archiveSize || 30UL > (ulong)archiveSize - localHeaderOffset)
                {
                    throw new InvalidDataException("ZIP entry Local File Header offset exceeds archive size.");
                }

                return new ZipEntryLocation(method, compressedSize, uncompressedSize, localHeaderOffset);
            }

            offset = nextOffset;
        }

        throw new FileNotFoundException($"Archive entry '{normalizedTarget}' was not found in remote ZIP.");
    }

    private static void ReadZip64ExtraField(
        ReadOnlySpan<byte> extra,
        ref ulong uncompressedSize,
        ref ulong compressedSize,
        ref ulong localHeaderOffset)
    {
        int pos = 0;
        while (pos + 4 <= extra.Length)
        {
            ushort headerId = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(pos, 2));
            ushort dataSize = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(pos + 2, 2));
            pos += 4;
            if (pos + dataSize > extra.Length)
            {
                break;
            }

            if (headerId == 0x0001)
            {
                ReadOnlySpan<byte> field = extra.Slice(pos, dataSize);
                int f = 0;
                if (uncompressedSize == 0xFFFFFFFFu && f + 8 <= field.Length)
                {
                    uncompressedSize = BinaryPrimitives.ReadUInt64LittleEndian(field.Slice(f, 8));
                    f += 8;
                }

                if (compressedSize == 0xFFFFFFFFu && f + 8 <= field.Length)
                {
                    compressedSize = BinaryPrimitives.ReadUInt64LittleEndian(field.Slice(f, 8));
                    f += 8;
                }

                if (localHeaderOffset == 0xFFFFFFFFu && f + 8 <= field.Length)
                {
                    localHeaderOffset = BinaryPrimitives.ReadUInt64LittleEndian(field.Slice(f, 8));
                }

                return;
            }

            pos += dataSize;
        }

        throw new InvalidDataException("ZIP64 extra field missing required 64-bit offsets/sizes.");
    }
}
