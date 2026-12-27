using System.Buffers.Binary;
using System.Text;
using ScreenshotApp.Core.Recording.Audio;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording.Audio;

public sealed class WavStreamWriterTests : IDisposable
{
    private readonly string _tempDir;

    public WavStreamWriterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_WavTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Complete_WritesValid44ByteRiffHeaderAndExactPcmPayload()
    {
        string wavPath = Path.Combine(_tempDir, "normal.wav");
        byte[] chunk1 = CreateSyntheticPcm16(480);
        byte[] chunk2 = CreateSyntheticPcm16(240);

        using (WavStreamWriter writer = new(wavPath))
        {
            writer.WritePcm16(chunk1);
            writer.WritePcm16(chunk2);
            writer.Complete();

            Assert.True(writer.IsCompleted);
            Assert.Equal(chunk1.Length + chunk2.Length, writer.DataBytesWritten);
        }

        byte[] raw = File.ReadAllBytes(wavPath);
        uint expectedDataBytes = (uint)(chunk1.Length + chunk2.Length);
        AssertValidStandardWavHeader(raw, expectedDataBytes);
        Assert.Equal(chunk1, raw.AsSpan(44, chunk1.Length).ToArray());
        Assert.Equal(chunk2, raw.AsSpan(44 + chunk1.Length, chunk2.Length).ToArray());
    }

    [Fact]
    public void DisposeWithoutComplete_SimulatingExceptionAbort_AutoPatchesHeaderForPlayableWav()
    {
        string wavPath = Path.Combine(_tempDir, "aborted.wav");
        byte[] pcm = CreateSyntheticPcm16(960);

        Action abortAction = () =>
        {
            using WavStreamWriter writer = new(wavPath);
            writer.WritePcm16(pcm);
            throw new InvalidOperationException("模拟录制中途异常中断");
        };

        Assert.Throws<InvalidOperationException>(abortAction);

        byte[] raw = File.ReadAllBytes(wavPath);
        AssertValidStandardWavHeader(raw, (uint)pcm.Length);
        Assert.Equal(pcm, raw.AsSpan(44, pcm.Length).ToArray());
    }

    [Fact]
    public void WritePcm16_UnalignedLengthOrAfterComplete_Throws()
    {
        using MemoryStream ms = new();
        using WavStreamWriter writer = new(ms, leaveOpen: true);

        Assert.Throws<ArgumentException>(() => writer.WritePcm16(new byte[3]));

        writer.WritePcm16(new byte[8]);
        writer.Complete();

        Assert.Throws<InvalidOperationException>(() => writer.WritePcm16(new byte[4]));
        AssertValidStandardWavHeader(ms.ToArray(), expectedDataBytes: 8u);
    }

    [Fact]
    public void Constructor_WhenHeaderWriteThrowsIOException_DisposesOwnedStreamOnlyWhenNotLeftOpen()
    {
        FaultyHeaderStream ownedStream = new();
        Assert.Throws<IOException>(() => new WavStreamWriter(ownedStream, leaveOpen: false));
        Assert.True(ownedStream.IsDisposed);

        FaultyHeaderStream borrowedStream = new();
        Assert.Throws<IOException>(() => new WavStreamWriter(borrowedStream, leaveOpen: true));
        Assert.False(borrowedStream.IsDisposed);
        borrowedStream.Dispose();
    }

    private sealed class FaultyHeaderStream : Stream
    {
        public bool IsDisposed { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => true;

        public override bool CanWrite => true;

        public override long Length => 0;

        public override long Position { get; set; }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => 0;

        public override void SetLength(long value)
        {
        }

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("模拟磁盘满导致 WAV 头写入失败");

        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("模拟磁盘满导致 WAV 头写入失败");

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private static byte[] CreateSyntheticPcm16(int frames)
    {
        byte[] bytes = new byte[frames * 4];
        for (int i = 0; i < frames; i++)
        {
            short v = (short)((i * 97) % 16_000);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4, 2), v);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan((i * 4) + 2, 2), (short)-v);
        }

        return bytes;
    }

    private static void AssertValidStandardWavHeader(byte[] raw, uint expectedDataBytes)
    {
        Assert.Equal(44 + (int)expectedDataBytes, raw.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(raw, 0, 4));
        Assert.Equal(36u + expectedDataBytes, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(raw, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(raw, 12, 4));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(16, 4)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(20, 2)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(22, 2)));
        Assert.Equal(48_000u, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(24, 4)));
        Assert.Equal(192_000u, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(28, 4)));
        Assert.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(32, 2)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(34, 2)));
        Assert.Equal("data", Encoding.ASCII.GetString(raw, 36, 4));
        Assert.Equal(expectedDataBytes, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(40, 4)));
    }
}
