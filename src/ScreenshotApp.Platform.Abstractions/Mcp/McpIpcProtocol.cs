using System.Buffers.Binary;
using System.Text.Json;

namespace ScreenshotApp.Platform.Abstractions.Mcp;

/// <summary>
/// 本地 MCP 桥接进程与主进程之间共享的紧凑长度前缀二进制/JSON 帧协议：
/// - 12 字节固定帧头（Magic "SMCP" + Version + MessageType + Reserved(2B) + PayloadLength）；
/// - 强制单帧上限 8 MB，彻底阻断畸形/恶意超长包触发 OOM。
/// </summary>
public static class McpIpcProtocol
{
    public const uint FrameMagic = 0x50434D53u; // "SMCP" in little-endian
    public const byte ProtocolVersion = 1;
    public const int FrameHeaderLength = 12;
    public const int MaxFramePayloadBytes = 8 * 1024 * 1024;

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
            throw new InvalidDataException($"Failed to deserialize {typeof(T).Name} MCP IPC payload.");
        }

        return value;
    }

    public static McpIpcFrame CreateJsonFrame<T>(McpIpcMessageType type, T payload)
    {
        return new McpIpcFrame(type, SerializeJson(payload));
    }

    public static async Task WriteFrameAsync(
        Stream stream,
        McpIpcMessageType type,
        ReadOnlyMemory<byte> payload,
        int maxPayloadBytes = MaxFramePayloadBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateMaxPayloadBytes(maxPayloadBytes);

        if (payload.Length > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"MCP IPC frame payload length ({payload.Length} bytes) exceeds limit ({maxPayloadBytes} bytes).");
        }

        const int SingleWriteMergeThresholdBytes = 64 * 1024;
        if (payload.Length <= SingleWriteMergeThresholdBytes)
        {
            byte[] combined = new byte[FrameHeaderLength + payload.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(combined.AsSpan(0, 4), FrameMagic);
            combined[4] = ProtocolVersion;
            combined[5] = (byte)type;
            combined[6] = 0;
            combined[7] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(combined.AsSpan(8, 4), payload.Length);
            if (!payload.IsEmpty)
            {
                payload.Span.CopyTo(combined.AsSpan(FrameHeaderLength));
            }

            await stream.WriteAsync(combined, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            byte[] header = new byte[FrameHeaderLength];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), FrameMagic);
            header[4] = ProtocolVersion;
            header[5] = (byte)type;
            header[6] = 0;
            header[7] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), payload.Length);

            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static Task WriteFrameAsync(
        Stream stream,
        McpIpcFrame frame,
        int maxPayloadBytes = MaxFramePayloadBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return WriteFrameAsync(stream, frame.Type, frame.Payload, maxPayloadBytes, cancellationToken);
    }

    public static async Task<McpIpcFrame?> TryReadFrameAsync(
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
            throw new InvalidDataException($"Invalid MCP IPC frame magic: 0x{magic:X8}.");
        }

        byte version = header[4];
        if (version != ProtocolVersion)
        {
            throw new InvalidDataException($"Unsupported MCP IPC protocol version: {version}.");
        }

        McpIpcMessageType type = (McpIpcMessageType)header[5];
        if (!Enum.IsDefined(type))
        {
            throw new InvalidDataException($"Unknown MCP IPC message type: {(byte)type}.");
        }

        int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
        if (payloadLength < 0 || payloadLength > maxPayloadBytes)
        {
            throw new InvalidDataException(
                $"Invalid MCP IPC frame payload length: {payloadLength} (limit: {maxPayloadBytes}).");
        }

        if (payloadLength == 0)
        {
            return new McpIpcFrame(type, []);
        }

        byte[] payload = new byte[payloadLength];
        await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return new McpIpcFrame(type, payload);
    }

    private static void ValidateMaxPayloadBytes(int maxPayloadBytes)
    {
        if (maxPayloadBytes <= 0 || maxPayloadBytes > MaxFramePayloadBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxPayloadBytes),
                maxPayloadBytes,
                $"MCP IPC frame payload limit must be within [1, {MaxFramePayloadBytes}].");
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
                    $"Unexpected EOF while reading MCP IPC frame (read {offset}/{buffer.Length} bytes).");
            }

            offset += bytesRead;
        }
    }
}
