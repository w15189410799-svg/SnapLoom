using System.Buffers.Binary;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Core.Recording.Audio;

/// <summary>
/// 标准 48kHz / 2ch / 16-bit PCM 流式 WAV 写入器：
/// - 构造时写入 44 字节 RIFF/WAVE 头；
/// - 正常 Complete() 或异常中断 Dispose() 时均自动 Seek 回文件头精确回填 RIFF/data 长度并 Flush，保证产物可完整播放。
/// </summary>
public sealed class WavStreamWriter : IDisposable
{
    public const int HeaderSizeBytes = 44;
    public const long MaxDataBytes = uint.MaxValue - HeaderSizeBytes;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly long _startPosition;
    private long _dataBytesWritten;
    private bool _completed;
    private bool _disposed;

    public WavStreamWriter(string outputFilePath)
        : this(CreateFileStream(outputFilePath, out string fullPath), leaveOpen: false, ownedFilePath: fullPath)
    {
    }

    public WavStreamWriter(Stream outputStream, bool leaveOpen = false)
        : this(outputStream, leaveOpen, ownedFilePath: null)
    {
    }

    private WavStreamWriter(Stream outputStream, bool leaveOpen, string? ownedFilePath)
    {
        ArgumentNullException.ThrowIfNull(outputStream);
        if (!outputStream.CanWrite || !outputStream.CanSeek)
        {
            throw new ArgumentException("WAV 流式写入器要求底层流同时支持写入与寻址（CanWrite & CanSeek）。", nameof(outputStream));
        }

        _stream = outputStream;
        _leaveOpen = leaveOpen;

        try
        {
            _startPosition = outputStream.Position;

            Span<byte> header = stackalloc byte[HeaderSizeBytes];
            WriteWavHeader(header, dataBytes: 0);
            _stream.Write(header);
        }
        catch
        {
            if (!_leaveOpen)
            {
                _stream.Dispose();
            }

            if (!string.IsNullOrEmpty(ownedFilePath))
            {
                TryDeleteFileQuietly(ownedFilePath);
            }

            throw;
        }
    }

    public long DataBytesWritten => _dataBytesWritten;

    public bool IsCompleted => _completed;

    public void WritePcm16(ReadOnlySpan<byte> pcm16Bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            throw new InvalidOperationException("WAV 写入器已完成封口，不能继续追加音频数据。");
        }

        if (pcm16Bytes.IsEmpty)
        {
            return;
        }

        if (pcm16Bytes.Length % AudioEncodingSpec.StandardBytesPerFrame != 0)
        {
            throw new ArgumentException(
                $"PCM16 立体声数据字节数（{pcm16Bytes.Length}）必须是 {AudioEncodingSpec.StandardBytesPerFrame} 的整数倍。",
                nameof(pcm16Bytes));
        }

        if (_dataBytesWritten > MaxDataBytes - pcm16Bytes.Length)
        {
            throw new InvalidOperationException(
                $"WAV 文件数据区即将超过 32-bit RIFF 上限（{MaxDataBytes} 字节），已拒绝继续写入。");
        }

        _stream.Write(pcm16Bytes);
        _dataBytesWritten += pcm16Bytes.Length;
    }

    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            return;
        }

        PatchHeaderAndFlush();
        _completed = true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_completed && _stream.CanWrite && _stream.CanSeek)
            {
                PatchHeaderAndFlush();
                _completed = true;
            }
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (!_leaveOpen)
            {
                _stream.Dispose();
            }
        }
    }

    private void PatchHeaderAndFlush()
    {
        uint dataSize = (uint)_dataBytesWritten;
        Span<byte> header = stackalloc byte[HeaderSizeBytes];
        WriteWavHeader(header, dataSize);

        _stream.Position = _startPosition;
        _stream.Write(header);
        _stream.Position = _startPosition + HeaderSizeBytes + _dataBytesWritten;
        _stream.Flush();
    }

    private static void WriteWavHeader(Span<byte> destination, uint dataBytes)
    {
        // "RIFF"
        destination[0] = (byte)'R';
        destination[1] = (byte)'I';
        destination[2] = (byte)'F';
        destination[3] = (byte)'F';
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), 36u + dataBytes);

        // "WAVE"
        destination[8] = (byte)'W';
        destination[9] = (byte)'A';
        destination[10] = (byte)'V';
        destination[11] = (byte)'E';

        // "fmt "
        destination[12] = (byte)'f';
        destination[13] = (byte)'m';
        destination[14] = (byte)'t';
        destination[15] = (byte)' ';
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(16, 4), 16u);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(20, 2), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(22, 2), (ushort)AudioEncodingSpec.StandardChannels);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(24, 4), (uint)AudioEncodingSpec.StandardSampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(28, 4), (uint)AudioEncodingSpec.StandardBytesPerSecond);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(32, 2), (ushort)AudioEncodingSpec.StandardBytesPerFrame);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(34, 2), (ushort)AudioEncodingSpec.StandardBitsPerSample);

        // "data"
        destination[36] = (byte)'d';
        destination[37] = (byte)'a';
        destination[38] = (byte)'t';
        destination[39] = (byte)'a';
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(40, 4), dataBytes);
    }

    private static FileStream CreateFileStream(string outputFilePath, out string fullPath)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath))
        {
            throw new ArgumentException("WAV 输出文件路径不能为空。", nameof(outputFilePath));
        }

        fullPath = Path.GetFullPath(outputFilePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return new FileStream(fullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
    }

    private static void TryDeleteFileQuietly(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
