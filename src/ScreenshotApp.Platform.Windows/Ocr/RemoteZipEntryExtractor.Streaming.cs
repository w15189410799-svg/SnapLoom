using System.IO.Compression;
using System.Net.Http.Headers;

namespace ScreenshotApp.Platform.Windows.Ocr;

public static partial class RemoteZipEntryExtractor
{
    private static async Task<RemoteZipExtractionResult> StreamExtractEntryAsync(
        HttpClient httpClient,
        Uri archiveUri,
        ZipEntryLocation entry,
        ulong dataStart,
        string destinationFilePath,
        Action<long, long>? onCompressedProgress,
        CancellationToken cancellationToken)
    {
        if (entry.CompressedSize == 0)
        {
            if (entry.UncompressedSize != 0)
            {
                throw new InvalidDataException("ZIP entry has zero compressed size but non-zero uncompressed size.");
            }

            await File.WriteAllBytesAsync(destinationFilePath, [], cancellationToken).ConfigureAwait(false);
            return new RemoteZipExtractionResult(0, 0);
        }

        long rangeStart = checked((long)dataStart);
        long rangeEnd = checked((long)(dataStart + entry.CompressedSize - 1UL));
        long expectedCompressed = checked((long)entry.CompressedSize);
        long expectedUncompressed = checked((long)entry.UncompressedSize);

        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, archiveUri);
        request.Headers.Range = new RangeHeaderValue(rangeStart, rangeEnd);
        using HttpResponseMessage response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        EnsurePartialContent(archiveUri, response, rangeStart, rangeEnd);
        await using Stream networkStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using BoundedProgressStream bounded = new(networkStream, expectedCompressed, onCompressedProgress);

        await using FileStream output = new(
            destinationFilePath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536, useAsync: true);

        long written = entry.CompressionMethod == CompressionStored
            ? await CopyBoundedAsync(bounded, output, expectedUncompressed, cancellationToken).ConfigureAwait(false)
            : await DecompressDeflateBoundedAsync(bounded, output, expectedUncompressed, cancellationToken).ConfigureAwait(false);

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);

        if (written != expectedUncompressed)
        {
            throw new InvalidDataException(
                $"Extracted entry size mismatch: expected {expectedUncompressed} bytes, wrote {written} bytes.");
        }

        if (bounded.BytesRead < expectedCompressed && entry.CompressionMethod == CompressionStored)
        {
            throw new InvalidDataException("Unexpected EOF while reading stored ZIP entry.");
        }

        return new RemoteZipExtractionResult(bounded.BytesRead, written);
    }

    private static async Task<long> DecompressDeflateBoundedAsync(
        Stream compressedSource,
        Stream destination,
        long maxUncompressedBytes,
        CancellationToken cancellationToken)
    {
        using DeflateStream deflate = new(compressedSource, CompressionMode.Decompress, leaveOpen: true);
        return await CopyBoundedAsync(deflate, destination, maxUncompressedBytes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<long> CopyBoundedAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[65536];
        long total = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Decompressed stream exceeded declared size ({maxBytes} bytes).");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return total;
    }

    private sealed class BoundedProgressStream(Stream inner, long maxBytes, Action<long, long>? onProgress) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => maxBytes;
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            long remaining = maxBytes - BytesRead;
            if (remaining <= 0)
            {
                return 0;
            }

            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = inner.Read(buffer[..toRead]);
            if (read > 0)
            {
                BytesRead += read;
                onProgress?.Invoke(BytesRead, maxBytes);
            }

            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            long remaining = maxBytes - BytesRead;
            if (remaining <= 0)
            {
                return 0;
            }

            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = await inner.ReadAsync(buffer[..toRead], cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                BytesRead += read;
                onProgress?.Invoke(BytesRead, maxBytes);
            }

            return read;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
