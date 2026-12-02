using System.Buffers.Binary;
using System.Text.Json;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 主进程与独立 OcrWorker 间共享的紧凑长度前缀二进制 IPC 协议：
/// - 12 字节固定帧头（Magic + Version + MessageType + Reserved + PayloadLength）；
/// - RecognizeRequest 传输裸 BGRA 像素尺寸与字节流（零 PNG/Base64 编解码开销）；
/// - RecognizeResponse / Pong / Error 传输 UTF-8 JSON；
/// - 强制单帧载荷上限，阻断畸形/超长包导致 OOM。
/// </summary>
internal static class OcrWorkerProtocol
{
    public const uint FrameMagic = 0x52434F53u; // "SOCR" in little-endian
    public const byte ProtocolVersion = 1;
    public const int FrameHeaderLength = 12;
    public const int ImageHeaderLength = 12;
    public const int MaxFramePayloadBytes = 64 * 1024 * 1024;
    public const int MaxImageDimension = 16384;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static byte[] SerializeJson<T>(T value)
    {
        return JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
    }

    public static T DeserializeJson<T>(ReadOnlySpan<byte> payload)
    {
        T? value = JsonSerializer.Deserialize<T>(payload, JsonOptions);
        if (value is null)
        {
            throw new InvalidDataException($"Failed to deserialize {typeof(T).Name} JSON payload.");
        }

        return value;
    }

    public static async Task WriteFrameAsync(
        Stream stream,
        OcrWorkerMessageType type,
        ReadOnlyMemory<byte> payload,
        int maxPayloadBytes = MaxFramePayloadBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateMaxPayloadBytes(maxPayloadBytes);

        if (payload.Length > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Frame payload length ({payload.Length} bytes) exceeds limit ({maxPayloadBytes} bytes).");
        }

        byte[] header = new byte[FrameHeaderLength];
        WriteFrameHeader(header, type, payload.Length);

        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        if (!payload.IsEmpty)
        {
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task WriteRecognizeRequestAsync(
        Stream stream,
        int width,
        int height,
        int stride,
        byte[] bgraPixels,
        int maxPayloadBytes = MaxFramePayloadBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(bgraPixels);
        ValidateMaxPayloadBytes(maxPayloadBytes);
        ValidateImageDimensions(width, height, stride, bgraPixels.LongLength);

        int compactStride = checked(width * 4);
        long compactPixelBytesLong = (long)compactStride * height;
        long totalPayloadLong = ImageHeaderLength + compactPixelBytesLong;
        if (totalPayloadLong > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Recognize request payload ({totalPayloadLong} bytes) exceeds frame limit ({maxPayloadBytes} bytes).");
        }

        int totalPayloadLength = (int)totalPayloadLong;
        byte[] combinedHeader = new byte[FrameHeaderLength + ImageHeaderLength];
        WriteFrameHeader(combinedHeader.AsSpan(0, FrameHeaderLength), OcrWorkerMessageType.RecognizeRequest, totalPayloadLength);
        BinaryPrimitives.WriteInt32LittleEndian(combinedHeader.AsSpan(FrameHeaderLength, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(combinedHeader.AsSpan(FrameHeaderLength + 4, 4), height);
        BinaryPrimitives.WriteInt32LittleEndian(combinedHeader.AsSpan(FrameHeaderLength + 8, 4), compactStride);

        await stream.WriteAsync(combinedHeader, cancellationToken).ConfigureAwait(false);

        if (stride == compactStride)
        {
            await stream.WriteAsync(
                bgraPixels.AsMemory(0, (int)compactPixelBytesLong),
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            for (int y = 0; y < height; y++)
            {
                int rowOffset = checked(y * stride);
                await stream.WriteAsync(
                    bgraPixels.AsMemory(rowOffset, compactStride),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<OcrWorkerFrame?> TryReadFrameAsync(
        Stream stream,
        int maxPayloadBytes = MaxFramePayloadBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateMaxPayloadBytes(maxPayloadBytes);

        byte[] header = new byte[FrameHeaderLength];
        int firstRead = await stream.ReadAsync(header.AsMemory(0, FrameHeaderLength), cancellationToken).ConfigureAwait(false);
        if (firstRead == 0)
        {
            return null;
        }

        if (firstRead < FrameHeaderLength)
        {
            await ReadExactlyAsync(stream, header.AsMemory(firstRead), cancellationToken).ConfigureAwait(false);
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        if (magic != FrameMagic)
        {
            throw new InvalidDataException($"Invalid OCR worker frame magic: 0x{magic:X8}.");
        }

        byte version = header[4];
        if (version != ProtocolVersion)
        {
            throw new InvalidDataException($"Unsupported OCR worker protocol version: {version}.");
        }

        OcrWorkerMessageType type = (OcrWorkerMessageType)header[5];
        if (!Enum.IsDefined(type))
        {
            throw new InvalidDataException($"Unknown OCR worker message type: {(byte)type}.");
        }

        int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
        if (payloadLength < 0 || payloadLength > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Invalid OCR worker frame payload length: {payloadLength} (limit: {maxPayloadBytes}).");
        }

        if (payloadLength == 0)
        {
            return new OcrWorkerFrame(type, []);
        }

        byte[] payload = new byte[payloadLength];
        await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return new OcrWorkerFrame(type, payload);
    }

    public static OcrWorkerImageFrame DecodeRecognizeRequest(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < ImageHeaderLength)
        {
            throw new InvalidDataException(
                $"RecognizeRequest payload too short ({payload.Length} bytes).");
        }

        int width = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0, 4));
        int height = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4));
        int stride = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(8, 4));
        int pixelByteLength = payload.Length - ImageHeaderLength;

        ValidateImageDimensions(width, height, stride, pixelByteLength);

        long expectedRowStorage = (long)stride * height;
        if (pixelByteLength > expectedRowStorage)
        {
            throw new InvalidDataException(
                $"RecognizeRequest pixel buffer ({pixelByteLength} bytes) exceeds stride * height ({expectedRowStorage} bytes).");
        }

        byte[] pixels;
        if (pixelByteLength == expectedRowStorage)
        {
            pixels = payload.Slice(ImageHeaderLength).ToArray();
        }
        else
        {
            // Pad final row to full stride so native image wrappers never over-read trailing row bytes.
            pixels = new byte[checked((int)expectedRowStorage)];
            payload.Slice(ImageHeaderLength).CopyTo(pixels);
        }

        return new OcrWorkerImageFrame(width, height, stride, pixels);
    }

    private static void WriteFrameHeader(Span<byte> destination, OcrWorkerMessageType type, int payloadLength)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0, 4), FrameMagic);
        destination[4] = ProtocolVersion;
        destination[5] = (byte)type;
        destination[6] = 0;
        destination[7] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(8, 4), payloadLength);
    }

    private static void ValidateMaxPayloadBytes(int maxPayloadBytes)
    {
        if (maxPayloadBytes <= 0 || maxPayloadBytes > MaxFramePayloadBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxPayloadBytes),
                maxPayloadBytes,
                $"Frame payload limit must be within [1, {MaxFramePayloadBytes}].");
        }
    }

    private static void ValidateImageDimensions(int width, int height, int stride, long pixelByteLength)
    {
        if (width <= 0 || width > MaxImageDimension)
        {
            throw new InvalidDataException($"Image width {width} is out of valid range [1, {MaxImageDimension}].");
        }

        if (height <= 0 || height > MaxImageDimension)
        {
            throw new InvalidDataException($"Image height {height} is out of valid range [1, {MaxImageDimension}].");
        }

        long minRowBytes = (long)width * 4L;
        if (stride < minRowBytes || stride > (long)MaxImageDimension * 4L * 2L)
        {
            throw new InvalidDataException($"Image stride {stride} is invalid for width {width}.");
        }

        long requiredBytes = ((long)(height - 1) * stride) + minRowBytes;
        if (pixelByteLength < requiredBytes)
        {
            throw new InvalidDataException(
                $"Pixel payload length ({pixelByteLength} bytes) is smaller than required ({requiredBytes} bytes).");
        }
    }

    private static async Task ReadExactlyAsync(
        Stream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int bytesRead = await stream.ReadAsync(buffer.Slice(offset), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                throw new EndOfStreamException(
                    $"Unexpected EOF while reading OCR worker frame (read {offset}/{buffer.Length} bytes).");
            }

            offset += bytesRead;
        }
    }
}
