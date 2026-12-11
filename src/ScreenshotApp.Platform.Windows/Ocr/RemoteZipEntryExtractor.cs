using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 当远端服务器不支持 HTTP 206 Partial Content（Range 请求）时抛出，供上层管理器切换至备用镜像源。
/// </summary>
public sealed class OcrPackRangeNotSupportedException : IOException
{
    public OcrPackRangeNotSupportedException(Uri uri, HttpStatusCode statusCode, string? message = null)
        : base(message ?? $"Remote server did not return HTTP 206 Partial Content for '{uri}' (HTTP {(int)statusCode}).")
    {
        RequestUri = uri;
        StatusCode = statusCode;
    }

    public Uri RequestUri { get; }

    public HttpStatusCode StatusCode { get; }
}

/// <summary>
/// 远端 ZIP 单条目提取传输统计。
/// </summary>
public readonly record struct RemoteZipExtractionResult(long CompressedBytesRead, long UncompressedBytesWritten);

/// <summary>
/// 纯托管 HTTP 206 Partial Content 远端 ZIP 单条目精准提取器：
/// 先通过 Range 读取 ZIP 尾部 EOCD 与 Central Directory，再仅下载目标条目的压缩分片并流式解压落盘，
/// 无需下载 147 MiB 全平台 NuGet 包即可精准提取 win-x64 onnxruntime.dll（仅约 5.65 MiB 流量）。
/// </summary>
public static partial class RemoteZipEntryExtractor
{
    private const int MaxTailFetchBytes = 65_650;

    public static async Task<RemoteZipExtractionResult> ExtractEntryToFileAsync(
        HttpClient httpClient,
        Uri archiveUri,
        string entryPath,
        string destinationFilePath,
        long? expectedUncompressedSize = null,
        Action<long, long>? onCompressedProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(archiveUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationFilePath);

        string normalizedTarget = NormalizeEntryPath(entryPath);
        (long archiveSize, long tailOffset, byte[] tailBytes) =
            await FetchTailAsync(httpClient, archiveUri, cancellationToken).ConfigureAwait(false);

        (ulong cdOffset, ulong cdSize) =
            await ResolveCentralDirectoryAsync(httpClient, archiveUri, archiveSize, tailOffset, tailBytes, cancellationToken)
                .ConfigureAwait(false);

        byte[] centralDirectory = await ReadArchiveSliceAsync(
            httpClient, archiveUri, archiveSize, tailOffset, tailBytes, cdOffset, (int)cdSize, cancellationToken)
            .ConfigureAwait(false);

        ZipEntryLocation entry = FindEntryInCentralDirectory(centralDirectory, normalizedTarget, archiveSize);
        if (expectedUncompressedSize is { } expected && entry.UncompressedSize != (ulong)expected)
        {
            throw new InvalidDataException(
                $"Archive entry '{entryPath}' uncompressed size mismatch: expected {expected} bytes, archive declares {entry.UncompressedSize} bytes.");
        }

        byte[] lfhHeader = await ReadArchiveSliceAsync(
            httpClient, archiveUri, archiveSize, tailOffset, tailBytes, entry.LocalHeaderOffset, 30, cancellationToken)
            .ConfigureAwait(false);

        if (BinaryPrimitives.ReadUInt32LittleEndian(lfhHeader.AsSpan(0, 4)) != LocalFileHeaderSignature)
        {
            throw new InvalidDataException("Invalid ZIP Local File Header signature.");
        }

        ushort lfhNameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfhHeader.AsSpan(26, 2));
        ushort lfhExtraLen = BinaryPrimitives.ReadUInt16LittleEndian(lfhHeader.AsSpan(28, 2));
        ulong dataStart = entry.LocalHeaderOffset + 30UL + lfhNameLen + lfhExtraLen;
        if (dataStart > (ulong)archiveSize || entry.CompressedSize > (ulong)archiveSize - dataStart)
        {
            throw new InvalidDataException("ZIP entry compressed data range exceeds archive size.");
        }

        return await StreamExtractEntryAsync(
            httpClient,
            archiveUri,
            entry,
            dataStart,
            destinationFilePath,
            onCompressedProgress,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(long ArchiveSize, long TailOffset, byte[] TailBytes)> FetchTailAsync(
        HttpClient httpClient,
        Uri archiveUri,
        CancellationToken cancellationToken)
    {
        long? headLength = await TryHeadContentLengthAsync(httpClient, archiveUri, cancellationToken).ConfigureAwait(false);
        if (headLength is { } totalLength)
        {
            if (totalLength < MinEocdSize)
            {
                throw new InvalidDataException($"Remote ZIP archive is too small ({totalLength} bytes).");
            }

            int tailSize = (int)Math.Min(totalLength, MaxTailFetchBytes);
            long tailOffset = totalLength - tailSize;
            byte[] tail = await FetchExactRangeBytesAsync(
                httpClient, archiveUri, tailOffset, totalLength - 1, cancellationToken).ConfigureAwait(false);
            return (totalLength, tailOffset, tail);
        }

        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, archiveUri);
        request.Headers.Range = new RangeHeaderValue(null, MaxTailFetchBytes);
        using HttpResponseMessage response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        EnsurePartialContent(archiveUri, response);
        ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
        if (range?.Length is not { } resolvedTotal || range.From is not { } resolvedFrom || resolvedTotal < MinEocdSize)
        {
            throw new InvalidDataException("Remote server returned HTTP 206 without a valid Content-Range header.");
        }

        byte[] suffixBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (suffixBytes.Length < MinEocdSize || resolvedFrom + suffixBytes.Length > resolvedTotal)
        {
            throw new InvalidDataException("Truncated or invalid suffix range payload from remote ZIP.");
        }

        return (resolvedTotal, resolvedFrom, suffixBytes);
    }

    private static async Task<long?> TryHeadContentLengthAsync(
        HttpClient httpClient,
        Uri archiveUri,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage head = CreateRequest(HttpMethod.Head, archiveUri);
        using HttpResponseMessage response = await httpClient
            .SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return response.Content.Headers.ContentLength;
    }

    private static async Task<byte[]> ReadArchiveSliceAsync(
        HttpClient httpClient,
        Uri archiveUri,
        long archiveSize,
        long tailOffset,
        byte[] tailBytes,
        ulong sliceOffset,
        int sliceLength,
        CancellationToken cancellationToken)
    {
        if (sliceOffset > (ulong)archiveSize || (ulong)sliceLength > (ulong)archiveSize - sliceOffset)
        {
            throw new InvalidDataException("Requested ZIP slice exceeds archive bounds.");
        }

        long start = checked((long)sliceOffset);
        if (start >= tailOffset && start + sliceLength <= tailOffset + tailBytes.Length)
        {
            byte[] sliced = new byte[sliceLength];
            Buffer.BlockCopy(tailBytes, (int)(start - tailOffset), sliced, 0, sliceLength);
            return sliced;
        }

        return await FetchExactRangeBytesAsync(
            httpClient, archiveUri, start, start + sliceLength - 1, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> FetchExactRangeBytesAsync(
        HttpClient httpClient,
        Uri archiveUri,
        long start,
        long end,
        CancellationToken cancellationToken)
    {
        int expectedLength = checked((int)(end - start + 1));
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, archiveUri);
        request.Headers.Range = new RangeHeaderValue(start, end);
        using HttpResponseMessage response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        EnsurePartialContent(archiveUri, response, start, end);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        byte[] buffer = new byte[expectedLength];
        int filled = 0;
        while (filled < expectedLength)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(filled, expectedLength - filled), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new InvalidDataException($"Unexpected EOF in HTTP 206 range [{start}-{end}]: got {filled}/{expectedLength} bytes.");
            }

            filled += read;
        }

        return buffer;
    }

    private static void EnsurePartialContent(Uri uri, HttpResponseMessage response, long? expectedStart = null, long? expectedEnd = null)
    {
        if (response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            throw new OcrPackRangeNotSupportedException(uri, response.StatusCode);
        }

        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            if (response.IsSuccessStatusCode)
            {
                throw new OcrPackRangeNotSupportedException(uri, response.StatusCode);
            }

            response.EnsureSuccessStatusCode();
        }

        if (expectedStart is { } start && expectedEnd is { } end && response.Content.Headers.ContentRange is { } range)
        {
            if (range.From != start || range.To != end)
            {
                throw new InvalidDataException(
                    $"Server returned unexpected Content-Range ({range.From}-{range.To}) for requested range ({start}-{end}).");
            }
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri)
    {
        HttpRequestMessage request = new(method, uri);
        request.Headers.UserAgent.ParseAdd("SnapLoom/1.9.0");
        return request;
    }

    private static string NormalizeEntryPath(string path) => path.Replace('\\', '/').TrimStart('/');
}
