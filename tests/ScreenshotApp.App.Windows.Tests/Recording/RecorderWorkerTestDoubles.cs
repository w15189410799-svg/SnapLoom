using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading.Channels;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Tests.Recording;

internal sealed class FakeRecordingFrameSource : IRecordingFrameSource
{
    private readonly int _stride;
    private readonly int _maxDynamicFrames;
    private int _reads;

    public FakeRecordingFrameSource(int width, int height, int maxDynamicFrames = int.MaxValue)
    {
        Width = width;
        Height = height;
        _stride = width * 4;
        _maxDynamicFrames = maxDynamicFrames;
    }

    public int Width { get; }

    public int Height { get; }

    public bool HasFrame { get; set; } = true;

    public bool Started { get; private set; }

    public bool Disposed { get; private set; }

    public void Start()
    {
        Started = true;
    }

    public bool TryCopyLatestBgraFrame(Span<byte> destination, int destinationStride)
    {
        if (!HasFrame)
        {
            return false;
        }

        int frameNumber = Interlocked.Increment(ref _reads);
        if (frameNumber > _maxDynamicFrames)
        {
            // 模拟 WGC 静态桌面无脏帧推送（测试 CFR 复用上一帧）
            return false;
        }

        for (int y = 0; y < Height; y++)
        {
            Span<byte> row = destination.Slice(y * destinationStride, _stride);
            for (int x = 0; x < Width; x++)
            {
                int idx = x * 4;
                bool activeBox = (x >= (frameNumber * 4) % Math.Max(1, Width - 8))
                    && (x < ((frameNumber * 4) % Math.Max(1, Width - 8)) + 8)
                    && (y >= 4 && y < Math.Min(Height, 20));
                row[idx] = activeBox ? (byte)220 : (byte)((x * 3) & 0xFF);
                row[idx + 1] = activeBox ? (byte)60 : (byte)((y * 5) & 0xFF);
                row[idx + 2] = activeBox ? (byte)30 : (byte)(((frameNumber * 17) + x) & 0xFF);
                row[idx + 3] = 255;
            }
        }

        return true;
    }

    public void Dispose()
    {
        Disposed = true;
    }
}

internal sealed class StubMp4Nv12Encoder : IMp4Nv12Encoder
{
    private readonly object _gate = new();
    private readonly string _outputPath;

    public StubMp4Nv12Encoder(string outputPath, bool usedHardware = false)
    {
        _outputPath = outputPath;
        UsedHardwareEncoder = usedHardware;
        File.WriteAllBytes(_outputPath, [0x00, 0x00, 0x00, 0x08, (byte)'f', (byte)'r', (byte)'e', (byte)'e']);
    }

    public bool UsedHardwareEncoder { get; }

    public bool HasAudioStream { get; init; }

    public int AudioBitrateBytesPerSecond { get; init; }

    public List<(int ByteLength, long SampleTimeHns, long DurationHns)> WrittenFrames { get; } = [];

    public List<(int ByteLength, long SampleTimeHns, long DurationHns)> WrittenAudioPackets { get; } = [];

    public List<byte[]> WrittenAudioBytes { get; } = [];

    public bool Finalized { get; private set; }

    public bool Disposed { get; private set; }

    public void WriteNv12Frame(ReadOnlySpan<byte> nv12Bytes, long sampleTimeHns, long sampleDurationHns)
    {
        lock (_gate)
        {
            WrittenFrames.Add((nv12Bytes.Length, sampleTimeHns, sampleDurationHns));
        }
    }

    public void WritePcm16Audio(ReadOnlySpan<byte> pcm16Bytes, long sampleTimeHns, long sampleDurationHns)
    {
        if (!HasAudioStream)
        {
            throw new InvalidOperationException("StubMp4Nv12Encoder audio stream is disabled.");
        }

        lock (_gate)
        {
            WrittenAudioPackets.Add((pcm16Bytes.Length, sampleTimeHns, sampleDurationHns));
            WrittenAudioBytes.Add(pcm16Bytes.ToArray());
        }
    }

    public void FinalizeVideo()
    {
        Finalized = true;
        // 写入 ftyp + mdat + moov（含 stco 指向 mdat 载荷），验证 FastStart 将 moov 重排至 mdat 之前
        byte[] ftyp = CreateBox("ftyp", [
            (byte)'i', (byte)'s', (byte)'o', (byte)'m',
            0, 0, 2, 0,
            (byte)'i', (byte)'s', (byte)'o', (byte)'m'
        ]);
        byte[] mdat = CreateBox("mdat", new byte[32]);
        uint mdatPayloadOffset = (uint)(ftyp.Length + 8);
        byte[] stcoPayload = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(stcoPayload.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(stcoPayload.AsSpan(8, 4), mdatPayloadOffset);
        byte[] moov = CreateBox("moov", CreateBox("trak", CreateBox("mdia", CreateBox("minf", CreateBox("stbl", CreateBox("stco", stcoPayload))))));

        using FileStream fs = new(_outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(ftyp);
        fs.Write(mdat);
        fs.Write(moov);
    }

    public void Dispose()
    {
        Disposed = true;
    }

    private static byte[] CreateBox(string fourCc, byte[] payload)
    {
        byte[] box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
        Encoding.ASCII.GetBytes(fourCc, box.AsSpan(4, 4));
        payload.CopyTo(box.AsSpan(8));
        return box;
    }
}

internal sealed class AsyncLineInputReader : TextReader
{
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private string? _currentLine;
    private int _position;

    public void EnqueueCommand(RecordingWorkerCommand command)
    {
        _lines.Writer.TryWrite(RecordingIpcJsonProtocol.SerializeCommand(command) + "\n");
    }

    public void Complete()
    {
        _lines.Writer.TryComplete();
    }

    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0)
        {
            return 0;
        }

        while (_currentLine is null || _position >= _currentLine.Length)
        {
            if (!await _lines.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return 0;
            }

            if (_lines.Reader.TryRead(out string? next))
            {
                _currentLine = next;
                _position = 0;
            }
        }

        int copy = Math.Min(buffer.Length, _currentLine.Length - _position);
        _currentLine.AsSpan(_position, copy).CopyTo(buffer.Span);
        _position += copy;
        return copy;
    }
}

internal sealed class RecordingEventCaptureWriter : TextWriter
{
    private readonly StringBuilder _lineBuffer = new();
    private readonly object _gate = new();

    public override Encoding Encoding => Encoding.UTF8;

    public List<RecordingWorkerEvent> Events { get; } = [];

    public Action<RecordingWorkerEvent>? OnEvent { get; set; }

    public override void Write(char value)
    {
        RecordingWorkerEvent? parsed = null;
        lock (_gate)
        {
            if (value == '\n')
            {
                string line = _lineBuffer.ToString().TrimEnd('\r');
                _lineBuffer.Clear();
                if (RecordingIpcJsonProtocol.TryDeserializeEvent(line, out RecordingWorkerEvent? evt, out _))
                {
                    Events.Add(evt);
                    parsed = evt;
                }
            }
            else
            {
                _lineBuffer.Append(value);
            }
        }

        if (parsed is not null)
        {
            OnEvent?.Invoke(parsed);
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
        {
            return;
        }

        for (int i = 0; i < value.Length; i++)
        {
            Write(value[i]);
        }
    }

    public override void WriteLine(string? value)
    {
        Write(value);
        Write('\n');
    }

    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.ToString());
        Write('\n');
        return Task.CompletedTask;
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
