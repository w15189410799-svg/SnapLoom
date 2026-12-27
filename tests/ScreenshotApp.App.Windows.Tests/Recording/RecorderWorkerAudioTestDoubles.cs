using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Recording.Audio;

namespace ScreenshotApp.App.Windows.Tests.Recording;

internal readonly record struct FakeAudioPacket(
    byte[]? Payload,
    int Frames,
    bool IsSilent,
    bool IsEmpty,
    bool IsDeviceInvalidated)
{
    public static FakeAudioPacket Data(byte[] payload, int frames) =>
        new(payload, frames, IsSilent: false, IsEmpty: false, IsDeviceInvalidated: false);

    public static FakeAudioPacket Silent(int frames) =>
        new(null, frames, IsSilent: true, IsEmpty: false, IsDeviceInvalidated: false);

    public static FakeAudioPacket Empty() =>
        new(null, 0, IsSilent: false, IsEmpty: true, IsDeviceInvalidated: false);

    public static FakeAudioPacket DeviceInvalidated() =>
        new(null, 0, IsSilent: false, IsEmpty: false, IsDeviceInvalidated: true);
}

internal sealed class FakeSystemAudioCaptureSource : ISystemAudioCaptureSource
{
    private readonly ConcurrentQueue<FakeAudioPacket> _packets = new();
    private AudioPcmFormat _format;
    private volatile bool _isDeviceInvalidated;

    public FakeSystemAudioCaptureSource(AudioPcmFormat? initialFormat = null)
    {
        _format = initialFormat ?? AudioPcmFormat.StandardStereoPcm16;
    }

    public AudioPcmFormat Format => _format;

    public bool IsDeviceInvalidated => _isDeviceInvalidated;

    public int StartAndDrainPreRollCalls { get; private set; }

    public int ReconnectCalls { get; private set; }

    public bool Disposed { get; private set; }

    public Action? OnStartAndDrainPreRoll { get; set; }

    public Func<int, (bool Succeeded, AudioPcmFormat NewFormat)>? OnReconnect { get; set; }

    public void Enqueue(FakeAudioPacket packet) => _packets.Enqueue(packet);

    public void StartAndDrainPreRoll()
    {
        StartAndDrainPreRollCalls++;
        OnStartAndDrainPreRoll?.Invoke();
    }

    public bool TryReadPacket(
        Span<byte> destination,
        out int bytesRead,
        out int framesRead,
        out bool isSilent,
        out bool deviceInvalidated)
    {
        bytesRead = 0;
        framesRead = 0;
        isSilent = false;
        deviceInvalidated = false;

        if (_isDeviceInvalidated)
        {
            deviceInvalidated = true;
            return false;
        }

        if (!_packets.TryDequeue(out FakeAudioPacket packet))
        {
            return false;
        }

        if (packet.IsDeviceInvalidated)
        {
            _isDeviceInvalidated = true;
            deviceInvalidated = true;
            return false;
        }

        if (packet.IsEmpty)
        {
            return false;
        }

        if (packet.IsSilent)
        {
            isSilent = true;
            framesRead = packet.Frames;
            return true;
        }

        byte[] payload = packet.Payload!;
        payload.CopyTo(destination);
        bytesRead = payload.Length;
        framesRead = packet.Frames;
        return true;
    }

    public bool TryReconnectDefaultRenderDevice()
    {
        int attempt = ++ReconnectCalls;
        if (OnReconnect is null)
        {
            _isDeviceInvalidated = false;
            return true;
        }

        (bool succeeded, AudioPcmFormat newFormat) = OnReconnect(attempt);
        if (succeeded)
        {
            _format = newFormat;
            _isDeviceInvalidated = false;
            return true;
        }

        _isDeviceInvalidated = true;
        return false;
    }

    public void Dispose()
    {
        Disposed = true;
    }

    public static byte[] CreateStereoPcm16ToneBytes(int frames, short amplitude = 12_000)
    {
        byte[] bytes = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            short sample = (i & 1) == 0 ? amplitude : (short)-amplitude;
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4, 2), sample);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan((i * 4) + 2, 2), sample);
        }

        return bytes;
    }

    public static byte[] CreateMonoFloat32ToneBytes(int frames, float amplitude = 0.5f)
    {
        byte[] bytes = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            float sample = (i & 1) == 0 ? amplitude : -amplitude;
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), sample);
        }

        return bytes;
    }
}

internal sealed class StubM4aAudioEncoder : IAudioFileEncoder
{
    private readonly object _gate = new();
    private readonly string _outputPath;

    public StubM4aAudioEncoder(string outputPath, int bitrateBytesPerSecond)
    {
        _outputPath = outputPath;
        BitrateBytesPerSecond = bitrateBytesPerSecond;
        File.WriteAllBytes(_outputPath, [0x00, 0x00, 0x00, 0x08, (byte)'f', (byte)'r', (byte)'e', (byte)'e']);
    }

    public int BitrateBytesPerSecond { get; }

    public List<(int ByteLength, long SampleTimeHns, long DurationHns)> WrittenPackets { get; } = [];

    public List<byte[]> WrittenAudioBytes { get; } = [];

    public bool Finalized { get; private set; }

    public bool Disposed { get; private set; }

    public void WritePcm16(ReadOnlySpan<byte> pcm16Bytes, long sampleTimeHns, long sampleDurationHns)
    {
        lock (_gate)
        {
            WrittenPackets.Add((pcm16Bytes.Length, sampleTimeHns, sampleDurationHns));
            WrittenAudioBytes.Add(pcm16Bytes.ToArray());
        }
    }

    public void FinalizeAudio()
    {
        Finalized = true;
        byte[] ftyp = CreateBox("ftyp", [
            (byte)'M', (byte)'4', (byte)'A', (byte)' ',
            0, 0, 2, 0,
            (byte)'M', (byte)'4', (byte)'A', (byte)' '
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

    public static List<string> ReadTopLevelBoxTypes(string filePath)
    {
        byte[] data = File.ReadAllBytes(filePath);
        List<string> types = [];
        int offset = 0;
        while (offset + 8 <= data.Length)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            if (size < 8 || offset + size > data.Length)
            {
                break;
            }

            types.Add(Encoding.ASCII.GetString(data, offset + 4, 4));
            offset += (int)size;
        }

        return types;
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
