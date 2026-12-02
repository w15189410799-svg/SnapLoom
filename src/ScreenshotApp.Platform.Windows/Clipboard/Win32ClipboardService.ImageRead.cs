using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Clipboard;

/// <summary>
/// Win32ClipboardService 图像读取与诊断扩展：
/// 兼容 "PNG" / "image/png" / "JFIF" / "image/jpeg" / "image/webp" / "image/gif" / "image/bmp"、
/// CF_DIBV5（含 BI_RGB / BI_BITFIELDS / BI_ALPHABITFIELDS / BI_PNG / BI_JPEG）、CF_DIB（1/4/8/16/24/32bpp）、
/// CF_BITMAP（GetDIBits 兜底）以及 CF_HDROP 单张图片文件，并输出结构化失败诊断。
/// </summary>
public sealed partial class Win32ClipboardService
{
    public const string MimePngFormatName = "image/png";
    public const string JfifFormatName = "JFIF";
    public const string MimeJpegFormatName = "image/jpeg";
    public const string MimeWebpFormatName = "image/webp";
    public const string MimeGifFormatName = "image/gif";
    public const string MimeBmpFormatName = "image/bmp";

    private uint _mimePngFormatId;
    private (uint FormatId, string FormatName)[] _encodedImageFormats = [];

    internal uint MimePngFormatId => _mimePngFormatId;

    internal uint JfifFormatId => _encodedImageFormats.Length > 0 ? _encodedImageFormats[0].FormatId : 0u;

    private void InitializeExtendedImageFormats()
    {
        _mimePngFormatId = _backend.RegisterFormat(MimePngFormatName);
        _encodedImageFormats =
        [
            (_backend.RegisterFormat(JfifFormatName), JfifFormatName),
            (_backend.RegisterFormat(MimeJpegFormatName), MimeJpegFormatName),
            (_backend.RegisterFormat(MimeWebpFormatName), MimeWebpFormatName),
            (_backend.RegisterFormat(MimeGifFormatName), MimeGifFormatName),
            (_backend.RegisterFormat(MimeBmpFormatName), MimeBmpFormatName)
        ];
    }

    public ClipboardImageReadResult TryGetImageWithDiagnostics()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (!TryOpenClipboardWithRetry())
        {
            return ClipboardImageReadResult.Failure(
                ClipboardImageFailureKind.ClipboardBusy,
                [],
                $"OpenClipboard failed after {_options.MaxOpenAttempts} attempts.");
        }

        IReadOnlyList<string> availableFormats;
        IReadOnlyList<string>? dropPaths = null;
        bool sawImageFormatCandidate = false;
        string? primarySourceFormat = null;

        try
        {
            availableFormats = _backend.EnumerateFormatNames();

            byte[]? validPngBytes = TryReadValidPng(ref sawImageFormatCandidate, ref primarySourceFormat);
            byte[]? encodedImageBytes = null;
            if (validPngBytes is null)
            {
                encodedImageBytes = TryReadRegisteredEncodedImage(ref sawImageFormatCandidate, ref primarySourceFormat);
            }

            // 始终尝试按 CF_DIBV5 -> CF_DIB -> CF_BITMAP 逐级解析后备位图，
            // 确保 PNG / 编码流损坏时上层仍能安全回退。
            bool hasBitmap = TryReadParsedBitmapOrEmbeddedCompressed(
                ref sawImageFormatCandidate,
                out ClipboardBitmapData? bitmap,
                out byte[]? embeddedCompressedBytes,
                out string? bitmapSourceFormat);

            if (encodedImageBytes is null && embeddedCompressedBytes is not null)
            {
                encodedImageBytes = embeddedCompressedBytes;
                primarySourceFormat ??= bitmapSourceFormat;
            }

            if (validPngBytes is not null || encodedImageBytes is not null || hasBitmap)
            {
                string source = primarySourceFormat ?? bitmapSourceFormat ?? "ClipboardImage";
                ClipboardImageData data = new(
                    validPngBytes ?? ReadOnlyMemory<byte>.Empty,
                    bitmap,
                    encodedImageBytes ?? ReadOnlyMemory<byte>.Empty,
                    source);
                return ClipboardImageReadResult.Success(data, availableFormats, $"Loaded from {source}.");
            }

            if (_backend.IsFormatAvailable(NativeMethods.CfHDrop))
            {
                byte[]? rawDrop = ReadGlobalMemoryFormat(NativeMethods.CfHDrop);
                if (rawDrop is not null && ClipboardPayloadCodec.TryParseDropFilesPayload(rawDrop, out IReadOnlyList<string> parsedPaths))
                {
                    dropPaths = parsedPaths;
                }
            }
        }
        finally
        {
            // 严禁在持有全局剪贴板锁期间做磁盘文件 I/O，先关闭剪贴板再读取 CF_HDROP 单图文件。
            _ = _backend.CloseClipboard();
        }

        if (dropPaths is { Count: > 0 })
        {
            return TryLoadImageFromFileDropList(dropPaths, availableFormats);
        }

        if (availableFormats.Count == 0 && !sawImageFormatCandidate)
        {
            return ClipboardImageReadResult.Failure(
                ClipboardImageFailureKind.EmptyClipboard,
                availableFormats,
                "Clipboard has no available formats.");
        }

        if (sawImageFormatCandidate)
        {
            return ClipboardImageReadResult.Failure(
                ClipboardImageFailureKind.UnsupportedOrCorruptImage,
                availableFormats,
                $"Clipboard exposed image format(s) [{string.Join(", ", availableFormats)}], but payload could not be parsed.");
        }

        return ClipboardImageReadResult.Failure(
            ClipboardImageFailureKind.NoImageFormat,
            availableFormats,
            $"No supported image format found. Available: [{string.Join(", ", availableFormats)}].");
    }

    private byte[]? TryReadValidPng(ref bool sawImageFormatCandidate, ref string? sourceFormat)
    {
        if (_pngFormatId != 0 && _backend.IsFormatAvailable(_pngFormatId))
        {
            sawImageFormatCandidate = true;
            byte[]? rawPng = ReadGlobalMemoryFormat(_pngFormatId);
            if (rawPng is not null && ClipboardPayloadCodec.TryValidatePngPayload(rawPng, out int validLen))
            {
                sourceFormat = PngFormatName;
                return validLen == rawPng.Length ? rawPng : rawPng[..validLen];
            }
        }

        if (_mimePngFormatId != 0 && _backend.IsFormatAvailable(_mimePngFormatId))
        {
            sawImageFormatCandidate = true;
            byte[]? rawMimePng = ReadGlobalMemoryFormat(_mimePngFormatId);
            if (rawMimePng is not null && ClipboardPayloadCodec.TryValidatePngPayload(rawMimePng, out int validLen))
            {
                sourceFormat = MimePngFormatName;
                return validLen == rawMimePng.Length ? rawMimePng : rawMimePng[..validLen];
            }
        }

        return null;
    }

    private byte[]? TryReadRegisteredEncodedImage(ref bool sawImageFormatCandidate, ref string? sourceFormat)
    {
        foreach ((uint formatId, string formatName) in _encodedImageFormats)
        {
            if (formatId == 0 || !_backend.IsFormatAvailable(formatId))
            {
                continue;
            }

            sawImageFormatCandidate = true;
            byte[]? raw = ReadGlobalMemoryFormat(formatId);
            if (raw is not null && ClipboardPayloadCodec.TryValidateEncodedImagePayload(raw, out int validLen))
            {
                sourceFormat = formatName;
                return validLen == raw.Length ? raw : raw[..validLen];
            }
        }

        return null;
    }

    private bool TryReadParsedBitmapOrEmbeddedCompressed(
        ref bool sawImageFormatCandidate,
        out ClipboardBitmapData? bitmap,
        out byte[]? embeddedCompressedBytes,
        out string? sourceFormat)
    {
        bitmap = null;
        embeddedCompressedBytes = null;
        sourceFormat = null;

        if (_backend.IsFormatAvailable(NativeMethods.CfDibV5))
        {
            sawImageFormatCandidate = true;
            byte[]? dibV5Bytes = ReadGlobalMemoryFormat(NativeMethods.CfDibV5);
            if (dibV5Bytes is { Length: > 0 })
            {
                if (ClipboardPayloadCodec.TryParseDibToBgra32(dibV5Bytes, out bitmap))
                {
                    sourceFormat = "CF_DIBV5";
                    return true;
                }

                if (ClipboardPayloadCodec.TryExtractEmbeddedCompressedDib(dibV5Bytes, out embeddedCompressedBytes))
                {
                    sourceFormat = "CF_DIBV5(Compressed)";
                }
            }
        }

        if (_backend.IsFormatAvailable(NativeMethods.CfDib))
        {
            sawImageFormatCandidate = true;
            byte[]? dibBytes = ReadGlobalMemoryFormat(NativeMethods.CfDib);
            if (dibBytes is { Length: > 0 })
            {
                if (ClipboardPayloadCodec.TryParseDibToBgra32(dibBytes, out bitmap))
                {
                    sourceFormat = "CF_DIB";
                    return true;
                }

                if (embeddedCompressedBytes is null &&
                    ClipboardPayloadCodec.TryExtractEmbeddedCompressedDib(dibBytes, out embeddedCompressedBytes))
                {
                    sourceFormat = "CF_DIB(Compressed)";
                }
            }
        }

        if (_backend.IsFormatAvailable(NativeMethods.CfBitmap))
        {
            sawImageFormatCandidate = true;
            if (_backend.TryReadBitmapHandle(out bitmap))
            {
                sourceFormat = "CF_BITMAP";
                return true;
            }
        }

        return false;
    }

    private static ClipboardImageReadResult TryLoadImageFromFileDropList(
        IReadOnlyList<string> filePaths,
        IReadOnlyList<string> availableFormats)
    {
        if (filePaths.Count > 1)
        {
            bool anyImageFile = false;
            foreach (string path in filePaths)
            {
                if (ClipboardPayloadCodec.IsSupportedImageFileExtension(path))
                {
                    anyImageFile = true;
                    break;
                }
            }

            return ClipboardImageReadResult.Failure(
                anyImageFile ? ClipboardImageFailureKind.MultipleFilesNotSupported : ClipboardImageFailureKind.NoImageFormat,
                availableFormats,
                $"CF_HDROP contains {filePaths.Count} files; single-image pin requires exactly 1 image file.");
        }

        string singlePath = filePaths[0];
        if (!ClipboardPayloadCodec.IsSupportedImageFileExtension(singlePath))
        {
            return ClipboardImageReadResult.Failure(
                ClipboardImageFailureKind.NoImageFormat,
                availableFormats,
                $"CF_HDROP file '{Path.GetFileName(singlePath)}' is not a supported image extension.");
        }

        try
        {
            if (!File.Exists(singlePath))
            {
                return ClipboardImageReadResult.Failure(
                    ClipboardImageFailureKind.FileReadFailed,
                    availableFormats,
                    $"CF_HDROP image file does not exist: '{singlePath}'.");
            }

            FileInfo info = new(singlePath);
            if (info.Length == 0)
            {
                return ClipboardImageReadResult.Failure(
                    ClipboardImageFailureKind.UnsupportedOrCorruptImage,
                    availableFormats,
                    $"CF_HDROP image file is empty: '{singlePath}'.");
            }

            if (info.Length > ClipboardPayloadCodec.MaxSupportedImageFileBytes)
            {
                return ClipboardImageReadResult.Failure(
                    ClipboardImageFailureKind.FileTooLarge,
                    availableFormats,
                    $"CF_HDROP image file exceeds {ClipboardPayloadCodec.MaxSupportedImageFileBytes / (1024 * 1024)} MB limit.");
            }

            byte[] fileBytes = File.ReadAllBytes(singlePath);
            string source = $"CF_HDROP({Path.GetFileName(singlePath)})";
            ClipboardImageData data = new(
                ReadOnlyMemory<byte>.Empty,
                Bitmap: null,
                EncodedImageBytes: fileBytes,
                SourceFormat: source);

            return ClipboardImageReadResult.Success(data, availableFormats, $"Loaded image file '{singlePath}' ({fileBytes.Length} bytes).");
        }
        catch (Exception ex)
        {
            return ClipboardImageReadResult.Failure(
                ClipboardImageFailureKind.FileReadFailed,
                availableFormats,
                $"Failed to read CF_HDROP image file '{singlePath}': {ex.Message}");
        }
    }
}
