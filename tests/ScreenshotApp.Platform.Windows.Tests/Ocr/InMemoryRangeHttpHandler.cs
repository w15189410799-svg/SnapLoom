using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

/// <summary>
/// 100% 离线内存假 HTTP 服务器（支持 HEAD、全量 GET、HTTP 206 Range 显式与后缀区间、非 206 模拟与请求拦截钩子）。
/// </summary>
internal sealed class InMemoryRangeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _disableRangeUrls = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _disableHeadUrls = new(StringComparer.OrdinalIgnoreCase);
    private long _totalBytesSent;

    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage?>>? CustomInterceptor { get; set; }

    public long TotalBytesSent => Interlocked.Read(ref _totalBytesSent);

    public int RequestCount { get; private set; }

    public void AddResource(string url, byte[] payload, bool supportsRange = true, bool supportsHead = true)
    {
        _resources[url] = payload;
        if (!supportsRange)
        {
            _disableRangeUrls.Add(url);
        }

        if (!supportsHead)
        {
            _disableHeadUrls.Add(url);
        }
    }

    public static byte[] BuildZipArchive(params (string EntryPath, byte[] Content, CompressionLevel Level)[] entries)
    {
        using MemoryStream ms = new();
        using (ZipArchive archive = new(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string path, byte[] content, CompressionLevel level) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(path, level);
                using Stream entryStream = entry.Open();
                entryStream.Write(content, 0, content.Length);
            }
        }

        return ms.ToArray();
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequestCount++;

        if (CustomInterceptor is not null)
        {
            HttpResponseMessage? custom = await CustomInterceptor(request, cancellationToken).ConfigureAwait(false);
            if (custom is not null)
            {
                return custom;
            }
        }

        string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
        if (!_resources.TryGetValue(url, out byte[]? data))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (request.Method == HttpMethod.Head)
        {
            if (_disableHeadUrls.Contains(url))
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            HttpResponseMessage headResp = new(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
            headResp.Content.Headers.ContentLength = data.Length;
            headResp.Headers.AcceptRanges.Add("bytes");
            return headResp;
        }

        if (request.Headers.Range is { Ranges.Count: 1 } rangeHeader && !_disableRangeUrls.Contains(url))
        {
            RangeItemHeaderValue range = rangeHeader.Ranges.First();
            long start;
            long end;

            if (range.From is null && range.To is { } suffixLen)
            {
                long count = Math.Min(suffixLen, data.Length);
                start = data.Length - count;
                end = data.Length - 1;
            }
            else if (range.From is { } from)
            {
                start = from;
                end = range.To ?? (data.Length - 1);
            }
            else
            {
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            }

            if (start < 0 || end < start || end >= data.Length)
            {
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            }

            int length = (int)(end - start + 1);
            byte[] slice = new byte[length];
            Buffer.BlockCopy(data, (int)start, slice, 0, length);
            Interlocked.Add(ref _totalBytesSent, length);

            HttpResponseMessage partial = new(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(slice)
            };
            partial.Content.Headers.ContentLength = length;
            partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, data.Length);
            return partial;
        }

        Interlocked.Add(ref _totalBytesSent, data.Length);
        HttpResponseMessage full = new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(data)
        };
        full.Content.Headers.ContentLength = data.Length;
        return full;
    }
}
