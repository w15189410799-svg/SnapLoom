using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenshotApp.Platform.Abstractions.Recording;

/// <summary>
/// 有界行读取结果（防止畸形超长无换行输入触发 OOM）。
/// </summary>
public readonly record struct BoundedLineReadResult(
    bool ReachedEof,
    bool ExceededLimit,
    string? Line);

/// <summary>
/// 主进程与 --recorder-worker 子进程之间基于 stdin/stdout 的行分隔 JSON（NDJSON）控制协议：
/// - 纯 System.Text.Json 零外部依赖；
/// - 强制单行 ≤ 64 KB（字符与 UTF-8 字节双封顶），畸形/超长/非法枚举安全返回失败而不抛未捕获异常。
/// </summary>
public static class RecordingIpcJsonProtocol
{
    public const int MaxLineLengthChars = 64 * 1024;
    public const int MaxLineBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    public static string SerializeCommand(RecordingWorkerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Enum.IsDefined(command.Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(command), command.Kind, "Unknown recording command kind.");
        }

        if (command.Kind == RecordingCommandKind.Start)
        {
            if (command.Start is null)
            {
                throw new ArgumentException("Start command requires a non-null Start payload.", nameof(command));
            }

            if (!Enum.IsDefined(command.Start.Format))
            {
                throw new ArgumentOutOfRangeException(nameof(command), command.Start.Format, "Unknown recording format.");
            }
        }

        return SerializeSingleLine(command, nameof(RecordingWorkerCommand));
    }

    public static string SerializeEvent(RecordingWorkerEvent workerEvent)
    {
        ArgumentNullException.ThrowIfNull(workerEvent);
        if (!Enum.IsDefined(workerEvent.Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(workerEvent), workerEvent.Kind, "Unknown recording event kind.");
        }

        if (!Enum.IsDefined(workerEvent.ErrorCode))
        {
            throw new ArgumentOutOfRangeException(nameof(workerEvent), workerEvent.ErrorCode, "Unknown recording error code.");
        }

        return SerializeSingleLine(workerEvent, nameof(RecordingWorkerEvent));
    }

    public static bool TryDeserializeCommand(
        string? line,
        [NotNullWhen(true)] out RecordingWorkerCommand? command,
        out string? error)
    {
        if (line is null)
        {
            command = null;
            error = "Recording IPC command line is null.";
            return false;
        }

        return TryDeserializeCommand(line.AsSpan(), out command, out error);
    }

    public static bool TryDeserializeCommand(
        ReadOnlySpan<char> line,
        [NotNullWhen(true)] out RecordingWorkerCommand? command,
        out string? error)
    {
        command = null;
        if (!TryNormalizeSingleLine(line, out ReadOnlySpan<char> normalized, out error))
        {
            return false;
        }

        try
        {
            RecordingWorkerCommand? parsed = JsonSerializer.Deserialize<RecordingWorkerCommand>(normalized, JsonOptions);
            if (parsed is null)
            {
                error = "Deserialized recording command is null.";
                return false;
            }

            if (!Enum.IsDefined(parsed.Kind))
            {
                error = $"Unsupported recording command kind: {parsed.Kind}.";
                return false;
            }

            if (parsed.Kind == RecordingCommandKind.Start)
            {
                if (parsed.Start is null)
                {
                    error = "Start command is missing the 'start' request payload.";
                    return false;
                }

                if (!Enum.IsDefined(parsed.Start.Format))
                {
                    error = $"Unsupported recording format: {parsed.Start.Format}.";
                    return false;
                }
            }

            command = parsed;
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Malformed recording command JSON: {ex.Message}";
            return false;
        }
        catch (NotSupportedException ex)
        {
            error = $"Unsupported recording command JSON payload: {ex.Message}";
            return false;
        }
    }

    public static bool TryDeserializeEvent(
        string? line,
        [NotNullWhen(true)] out RecordingWorkerEvent? workerEvent,
        out string? error)
    {
        if (line is null)
        {
            workerEvent = null;
            error = "Recording IPC event line is null.";
            return false;
        }

        return TryDeserializeEvent(line.AsSpan(), out workerEvent, out error);
    }

    public static bool TryDeserializeEvent(
        ReadOnlySpan<char> line,
        [NotNullWhen(true)] out RecordingWorkerEvent? workerEvent,
        out string? error)
    {
        workerEvent = null;
        if (!TryNormalizeSingleLine(line, out ReadOnlySpan<char> normalized, out error))
        {
            return false;
        }

        try
        {
            RecordingWorkerEvent? parsed = JsonSerializer.Deserialize<RecordingWorkerEvent>(normalized, JsonOptions);
            if (parsed is null)
            {
                error = "Deserialized recording event is null.";
                return false;
            }

            if (!Enum.IsDefined(parsed.Kind))
            {
                error = $"Unsupported recording event kind: {parsed.Kind}.";
                return false;
            }

            if (!Enum.IsDefined(parsed.ErrorCode))
            {
                error = $"Unsupported recording error code: {parsed.ErrorCode}.";
                return false;
            }

            workerEvent = parsed;
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Malformed recording event JSON: {ex.Message}";
            return false;
        }
        catch (NotSupportedException ex)
        {
            error = $"Unsupported recording event JSON payload: {ex.Message}";
            return false;
        }
    }

    public static async Task WriteCommandLineAsync(
        TextWriter writer,
        RecordingWorkerCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        string line = SerializeCommand(command);
        await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task WriteEventLineAsync(
        TextWriter writer,
        RecordingWorkerEvent workerEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        string line = SerializeEvent(workerEvent);
        await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<BoundedLineReadResult> ReadBoundedLineAsync(
        TextReader reader,
        int maxChars = MaxLineLengthChars,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (maxChars <= 0 || maxChars > MaxLineLengthChars)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars), maxChars, $"Line limit must be within [1, {MaxLineLengthChars}].");
        }

        StringBuilder sb = new(256);
        char[] singleChar = new char[1];
        bool sawAnyChar = false;
        bool exceeded = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await reader.ReadAsync(singleChar.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (!sawAnyChar)
                {
                    return new BoundedLineReadResult(ReachedEof: true, ExceededLimit: false, Line: null);
                }

                break;
            }

            sawAnyChar = true;
            char ch = singleChar[0];
            if (ch == '\n')
            {
                break;
            }

            if (ch == '\r')
            {
                continue;
            }

            if (!exceeded)
            {
                if (sb.Length >= maxChars)
                {
                    exceeded = true;
                    sb.Clear();
                }
                else
                {
                    sb.Append(ch);
                }
            }
        }

        if (exceeded)
        {
            return new BoundedLineReadResult(ReachedEof: false, ExceededLimit: true, Line: null);
        }

        return new BoundedLineReadResult(ReachedEof: false, ExceededLimit: false, Line: sb.ToString());
    }

    private static string SerializeSingleLine<T>(T payload, string typeName)
    {
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        if (json.Length > MaxLineLengthChars)
        {
            throw new InvalidDataException(
                $"Serialized {typeName} length ({json.Length} chars) exceeds NDJSON limit ({MaxLineLengthChars} chars).");
        }

        int byteCount = Encoding.UTF8.GetByteCount(json);
        if (byteCount > MaxLineBytes)
        {
            throw new InvalidDataException(
                $"Serialized {typeName} UTF-8 size ({byteCount} bytes) exceeds NDJSON limit ({MaxLineBytes} bytes).");
        }

        return json;
    }

    private static bool TryNormalizeSingleLine(
        ReadOnlySpan<char> line,
        out ReadOnlySpan<char> normalized,
        out string? error)
    {
        if (line.Length > 0 && line[^1] == '\n')
        {
            line = line[..^1];
            if (line.Length > 0 && line[^1] == '\r')
            {
                line = line[..^1];
            }
        }

        if (line.Length > MaxLineLengthChars)
        {
            normalized = default;
            error = $"Recording IPC line exceeds maximum length ({MaxLineLengthChars} chars).";
            return false;
        }

        if (line.IndexOfAny('\r', '\n') >= 0)
        {
            normalized = default;
            error = "Recording IPC line must not contain embedded line breaks.";
            return false;
        }

        ReadOnlySpan<char> trimmed = line.Trim();
        if (trimmed.IsEmpty)
        {
            normalized = default;
            error = "Recording IPC line is empty.";
            return false;
        }

        int utf8Bytes = Encoding.UTF8.GetByteCount(trimmed);
        if (utf8Bytes > MaxLineBytes)
        {
            normalized = default;
            error = $"Recording IPC line UTF-8 size ({utf8Bytes} bytes) exceeds limit ({MaxLineBytes} bytes).";
            return false;
        }

        normalized = trimmed;
        error = null;
        return true;
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options = new()
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        return options;
    }
}
