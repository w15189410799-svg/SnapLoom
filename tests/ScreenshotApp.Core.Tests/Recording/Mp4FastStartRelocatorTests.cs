using System.Buffers.Binary;
using System.Text;
using ScreenshotApp.Core.Recording;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording;

public sealed class Mp4FastStartRelocatorTests
{
    [Fact]
    public void Relocate_StandardMp4WithStcoAndCo64_MovesMoovBeforeMdatAndPatchesAllChunkOffsets()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mp4Path = Path.Combine(tempDir, "sample.mp4");

            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("isom\0\0\x02\0isomiso2mp41"));
            byte[] mdatPayload = new byte[512];
            for (int i = 0; i < mdatPayload.Length; i++)
            {
                mdatPayload[i] = (byte)((i * 37) & 0xFF);
            }

            byte[] mdat = BuildBox("mdat", mdatPayload);

            // 两个 chunk 分别指向 mdat 数据区起始与中段
            uint stcoOffset0 = (uint)(ftyp.Length + 8);
            uint stcoOffset1 = (uint)(ftyp.Length + 8 + 128);
            ulong co64Offset0 = (ulong)(ftyp.Length + 8 + 256);
            ulong co64Offset1 = (ulong)(ftyp.Length + 8 + 384);

            byte[] track1 = WrapStblTrack(BuildStco(stcoOffset0, stcoOffset1));
            byte[] track2 = WrapStblTrack(BuildCo64(co64Offset0, co64Offset1));
            byte[] moov = BuildBox("moov", Concat(track1, track2));

            byte[] original = Concat(ftyp, mdat, moov);
            File.WriteAllBytes(mp4Path, original);

            Mp4FastStartResult result = Mp4FastStartRelocator.Relocate(mp4Path);

            Assert.True(result.Succeeded, result.Reason);
            Assert.Equal(Mp4FastStartStatus.Relocated, result.Status);

            // 临时文件 0 残留
            Assert.Single(Directory.GetFiles(tempDir));

            byte[] relocated = File.ReadAllBytes(mp4Path);
            Assert.Equal(original.Length, relocated.Length);

            List<(string Type, long Offset, long Size, int HeaderSize)> atoms = ParseTopLevelBoxes(relocated);
            Assert.Equal(["ftyp", "moov", "mdat"], atoms.Select(static a => a.Type).ToArray());

            // 核对 mdat 负载字节 100% 完好无损
            var mdatInfo = atoms[2];
            byte[] relocatedMdatPayload = relocated.AsSpan((int)(mdatInfo.Offset + mdatInfo.HeaderSize), mdatPayload.Length).ToArray();
            Assert.Equal(mdatPayload, relocatedMdatPayload);

            // 核对 moov 内全部 stco 与 co64 偏移精准增加 moov.Length
            var moovInfo = atoms[1];
            Assert.Equal(moov.Length, moovInfo.Size);
            ReadOnlySpan<byte> relocatedMoov = relocated.AsSpan((int)moovInfo.Offset, (int)moovInfo.Size);

            uint[] patchedStco = ReadFirstStcoOffsets(relocatedMoov);
            ulong[] patchedCo64 = ReadFirstCo64Offsets(relocatedMoov);

            Assert.Equal([stcoOffset0 + (uint)moov.Length, stcoOffset1 + (uint)moov.Length], patchedStco);
            Assert.Equal([co64Offset0 + (ulong)moov.Length, co64Offset1 + (ulong)moov.Length], patchedCo64);

            // 再次调用应直接识别为 AlreadyFastStart
            Mp4FastStartResult second = Mp4FastStartRelocator.Relocate(mp4Path);
            Assert.Equal(Mp4FastStartStatus.AlreadyFastStart, second.Status);
            Assert.Equal(relocated, File.ReadAllBytes(mp4Path));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Relocate_Extended64BitMdatBox_MovesMoovAndPatchesOffsetsAccurately()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mp4Path = Path.Combine(tempDir, "ext64.mp4");
            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("isom\0\0\x02\0isom"));
            byte[] mdatPayload = new byte[64];
            Array.Fill(mdatPayload, (byte)0x5A);
            byte[] mdat64 = BuildExtended64Box("mdat", mdatPayload);

            ulong chunkOffset = (ulong)(ftyp.Length + 16);
            byte[] moov = BuildBox("moov", WrapStblTrack(BuildCo64(chunkOffset)));

            File.WriteAllBytes(mp4Path, Concat(ftyp, mdat64, moov));

            Mp4FastStartResult result = Mp4FastStartRelocator.Relocate(mp4Path);
            Assert.Equal(Mp4FastStartStatus.Relocated, result.Status);

            byte[] relocated = File.ReadAllBytes(mp4Path);
            List<(string Type, long Offset, long Size, int HeaderSize)> atoms = ParseTopLevelBoxes(relocated);
            Assert.Equal(["ftyp", "moov", "mdat"], atoms.Select(static a => a.Type).ToArray());
            Assert.Equal(16, atoms[2].HeaderSize);

            ulong[] patchedCo64 = ReadFirstCo64Offsets(relocated.AsSpan((int)atoms[1].Offset, (int)atoms[1].Size));
            Assert.Equal([chunkOffset + (ulong)moov.Length], patchedCo64);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Relocate_MalformedOrTruncatedFiles_SkipsSafelyAndPreservesOriginalBytes()
    {
        string tempDir = CreateTempDir();
        try
        {
            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("isom\0\0\x02\0isom"));
            byte[] mdat = BuildBox("mdat", new byte[64]);
            byte[] badStcoPayload = new byte[12]; // 声明 5 项但仅给 4 字节数据（越界）
            BinaryPrimitives.WriteUInt32BigEndian(badStcoPayload.AsSpan(4, 4), 5);
            byte[] corruptMoov = BuildBox("moov", WrapStblTrack(BuildBox("stco", badStcoPayload)));

            byte[][] badSamples =
            [
                // 截断随机字节
                Encoding.ASCII.GetBytes("NOT_AN_MP4_FILE_DATA"),
                // 缺少 moov
                Concat(ftyp, mdat),
                // 尾部截断 3 字节
                Concat(ftyp, mdat, [0x01, 0x02, 0x03]),
                // moov 内 stco 表越界损坏
                Concat(ftyp, mdat, corruptMoov)
            ];

            for (int i = 0; i < badSamples.Length; i++)
            {
                string path = Path.Combine(tempDir, $"bad_{i}.mp4");
                byte[] originalBytes = badSamples[i];
                File.WriteAllBytes(path, originalBytes);

                Mp4FastStartResult result = Mp4FastStartRelocator.Relocate(path);
                Assert.Equal(Mp4FastStartStatus.SkippedSafely, result.Status);
                Assert.False(result.Succeeded);
                Assert.Equal(originalBytes, File.ReadAllBytes(path));
            }

            // 确认所有异常场景后均无任何 .faststart.tmp 残留
            Assert.Empty(Directory.GetFiles(tempDir, "*.faststart.tmp"));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Relocate_MoovWithZeroTerminatedUdtaBox_RelocatesSuccessfullyAndPreservesUdtaPayload()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mp4Path = Path.Combine(tempDir, "with_udta.mp4");
            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("isom\0\0\x02\0isom"));
            byte[] mdat = BuildBox("mdat", new byte[128]);
            uint stcoOffset = (uint)(ftyp.Length + 8);

            // 标准 QuickTime/MP4 udta 盒允许以 4 字节 0x00000000 终结符结束
            byte[] udtaChild = BuildBox("name", Encoding.ASCII.GetBytes("SnapLoom"));
            byte[] udta = BuildBox("udta", Concat(udtaChild, [0x00, 0x00, 0x00, 0x00]));
            byte[] track = WrapStblTrack(BuildStco(stcoOffset));
            byte[] moov = BuildBox("moov", Concat(track, udta));

            File.WriteAllBytes(mp4Path, Concat(ftyp, mdat, moov));

            Mp4FastStartResult result = Mp4FastStartRelocator.Relocate(mp4Path);

            Assert.True(result.Succeeded, result.Reason);
            Assert.Equal(Mp4FastStartStatus.Relocated, result.Status);

            byte[] relocated = File.ReadAllBytes(mp4Path);
            List<(string Type, long Offset, long Size, int HeaderSize)> atoms = ParseTopLevelBoxes(relocated);
            Assert.Equal(["ftyp", "moov", "mdat"], atoms.Select(static a => a.Type).ToArray());

            ReadOnlySpan<byte> relocatedMoov = relocated.AsSpan((int)atoms[1].Offset, (int)atoms[1].Size);
            Assert.Equal([stcoOffset + (uint)moov.Length], ReadFirstStcoOffsets(relocatedMoov));
            Assert.True(relocatedMoov.IndexOf(udta) >= 0);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Relocate_CmovMissingChunkTableFragmentedOrMisorderedFtyp_SkipsSafelyPreservingBytes()
    {
        string tempDir = CreateTempDir();
        try
        {
            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("isom\0\0\x02\0isom"));
            byte[] mdat = BuildBox("mdat", new byte[64]);
            uint validOffset = (uint)(ftyp.Length + 8);
            byte[] validTrack = WrapStblTrack(BuildStco(validOffset));
            byte[] validMoov = BuildBox("moov", validTrack);

            byte[] cmovMoov = BuildBox("moov", Concat(BuildBox("cmov", new byte[16]), validTrack));
            byte[] noChunkTableMoov = BuildBox("moov", BuildBox("mvhd", new byte[24]));
            byte[] moof = BuildBox("moof", new byte[16]);
            byte[] mfra = BuildBox("mfra", new byte[16]);

            byte[][] guardedSamples =
            [
                // 含压缩 cmov 盒
                Concat(ftyp, mdat, cmovMoov),
                // moov 不含任何 stco/co64 表
                Concat(ftyp, mdat, noChunkTableMoov),
                // 分片 MP4：含顶层 moof
                Concat(ftyp, mdat, moof, validMoov),
                // 分片 MP4：含顶层 mfra
                Concat(ftyp, mdat, validMoov, mfra),
                // ftyp 不在首个顶层盒（避免 moov 被插到 ftyp 之前）
                Concat(mdat, ftyp, validMoov)
            ];

            for (int i = 0; i < guardedSamples.Length; i++)
            {
                string path = Path.Combine(tempDir, $"guarded_{i}.mp4");
                byte[] original = guardedSamples[i];
                File.WriteAllBytes(path, original);

                Mp4FastStartResult result = Mp4FastStartRelocator.Relocate(path);
                Assert.Equal(Mp4FastStartStatus.SkippedSafely, result.Status);
                Assert.False(result.Succeeded);
                Assert.Equal(original, File.ReadAllBytes(path));
            }

            Assert.Empty(Directory.GetFiles(tempDir, "*.faststart.tmp"));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Relocate_DualTrackMp4WithStco_PatchesBothVideoAndAudioTracks()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mp4Path = Path.Combine(tempDir, "dual_stco.mp4");
            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("mp42\0\0\0\0mp42isom"));
            byte[] mdat = BuildBox("mdat", new byte[1024]);

            uint videoOff0 = (uint)(ftyp.Length + 8);
            uint videoOff1 = (uint)(ftyp.Length + 8 + 256);
            uint audioOff0 = (uint)(ftyp.Length + 8 + 512);
            uint audioOff1 = (uint)(ftyp.Length + 8 + 768);

            byte[] videoTrack = WrapTypedStblTrack("vide", BuildStco(videoOff0, videoOff1));
            byte[] audioTrack = WrapTypedStblTrack("soun", BuildStco(audioOff0, audioOff1));
            byte[] moov = BuildBox("moov", Concat(videoTrack, audioTrack));

            File.WriteAllBytes(mp4Path, Concat(ftyp, mdat, moov));

            Mp4FastStartResult result = Mp4FastStartRelocator.Relocate(mp4Path);
            Assert.Equal(Mp4FastStartStatus.Relocated, result.Status);

            byte[] relocated = File.ReadAllBytes(mp4Path);
            List<(string Type, long Offset, long Size, int HeaderSize)> atoms = ParseTopLevelBoxes(relocated);
            Assert.Equal(["ftyp", "moov", "mdat"], atoms.Select(static a => a.Type).ToArray());

            ReadOnlySpan<byte> relocatedMoov = relocated.AsSpan((int)atoms[1].Offset, (int)atoms[1].Size);
            List<uint[]> allStcos = ReadAllStcoOffsets(relocatedMoov);
            Assert.Equal(2, allStcos.Count);
            Assert.Equal([videoOff0 + (uint)moov.Length, videoOff1 + (uint)moov.Length], allStcos[0]);
            Assert.Equal([audioOff0 + (uint)moov.Length, audioOff1 + (uint)moov.Length], allStcos[1]);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Relocate_DualTrackMp4WithCo64_PatchesBothVideoAndAudio64BitOffsets()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mp4Path = Path.Combine(tempDir, "dual_co64.mp4");
            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("isom\0\0\x02\0isomiso2mp41"));
            byte[] mdat64 = BuildExtended64Box("mdat", new byte[1024]);

            ulong videoOff0 = (ulong)(ftyp.Length + 16);
            ulong videoOff1 = (ulong)(ftyp.Length + 16 + 300);
            ulong audioOff0 = (ulong)(ftyp.Length + 16 + 600);
            ulong audioOff1 = (ulong)(ftyp.Length + 16 + 900);

            byte[] videoTrack = WrapTypedStblTrack("vide", BuildCo64(videoOff0, videoOff1));
            byte[] audioTrack = WrapTypedStblTrack("soun", BuildCo64(audioOff0, audioOff1));
            byte[] moov = BuildBox("moov", Concat(videoTrack, audioTrack));

            File.WriteAllBytes(mp4Path, Concat(ftyp, mdat64, moov));

            Mp4FastStartResult result = Mp4FastStartRelocator.Relocate(mp4Path);
            Assert.Equal(Mp4FastStartStatus.Relocated, result.Status);

            byte[] relocated = File.ReadAllBytes(mp4Path);
            List<(string Type, long Offset, long Size, int HeaderSize)> atoms = ParseTopLevelBoxes(relocated);
            Assert.Equal(["ftyp", "moov", "mdat"], atoms.Select(static a => a.Type).ToArray());

            ReadOnlySpan<byte> relocatedMoov = relocated.AsSpan((int)atoms[1].Offset, (int)atoms[1].Size);
            List<ulong[]> allCo64s = ReadAllCo64Offsets(relocatedMoov);
            Assert.Equal(2, allCo64s.Count);
            Assert.Equal([videoOff0 + (ulong)moov.Length, videoOff1 + (ulong)moov.Length], allCo64s[0]);
            Assert.Equal([audioOff0 + (ulong)moov.Length, audioOff1 + (ulong)moov.Length], allCo64s[1]);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Relocate_SingleTrackM4aAudioFile_MovesMoovBeforeMdatAndIsIdempotent()
    {
        string tempDir = CreateTempDir();
        try
        {
            string m4aPath = Path.Combine(tempDir, "audio_only.m4a");
            byte[] ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("M4A \0\0\0\0M4A mp42isom"));
            byte[] mdatPayload = new byte[256];
            for (int i = 0; i < mdatPayload.Length; i++)
            {
                mdatPayload[i] = (byte)(i ^ 0xA5);
            }

            byte[] mdat = BuildBox("mdat", mdatPayload);
            uint audioOff0 = (uint)(ftyp.Length + 8);
            uint audioOff1 = (uint)(ftyp.Length + 8 + 128);
            byte[] moov = BuildBox("moov", WrapTypedStblTrack("soun", BuildStco(audioOff0, audioOff1)));

            File.WriteAllBytes(m4aPath, Concat(ftyp, mdat, moov));

            Mp4FastStartResult first = Mp4FastStartRelocator.Relocate(m4aPath);
            Assert.Equal(Mp4FastStartStatus.Relocated, first.Status);

            byte[] relocated = File.ReadAllBytes(m4aPath);
            List<(string Type, long Offset, long Size, int HeaderSize)> atoms = ParseTopLevelBoxes(relocated);
            Assert.Equal(["ftyp", "moov", "mdat"], atoms.Select(static a => a.Type).ToArray());
            Assert.Equal(mdatPayload, relocated.AsSpan((int)(atoms[2].Offset + atoms[2].HeaderSize), mdatPayload.Length).ToArray());

            ReadOnlySpan<byte> relocatedMoov = relocated.AsSpan((int)atoms[1].Offset, (int)atoms[1].Size);
            Assert.Equal([audioOff0 + (uint)moov.Length, audioOff1 + (uint)moov.Length], ReadFirstStcoOffsets(relocatedMoov));

            Mp4FastStartResult second = Mp4FastStartRelocator.Relocate(m4aPath);
            Assert.Equal(Mp4FastStartStatus.AlreadyFastStart, second.Status);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static byte[] WrapTypedStblTrack(string handlerType, byte[] chunkTableBox)
    {
        byte[] hdlrPayload = new byte[24];
        Encoding.ASCII.GetBytes(handlerType, hdlrPayload.AsSpan(8, 4));
        byte[] hdlr = BuildBox("hdlr", hdlrPayload);
        byte[] stbl = BuildBox("stbl", chunkTableBox);
        byte[] minf = BuildBox("minf", stbl);
        byte[] mdia = BuildBox("mdia", Concat(hdlr, minf));
        return BuildBox("trak", mdia);
    }

    private static byte[] WrapStblTrack(byte[] chunkTableBox)
    {
        byte[] stbl = BuildBox("stbl", chunkTableBox);
        byte[] minf = BuildBox("minf", stbl);
        byte[] mdia = BuildBox("mdia", minf);
        return BuildBox("trak", mdia);
    }

    private static byte[] BuildStco(params uint[] offsets)
    {
        byte[] payload = new byte[8 + (offsets.Length * 4)];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), (uint)offsets.Length);
        for (int i = 0; i < offsets.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8 + (i * 4), 4), offsets[i]);
        }

        return BuildBox("stco", payload);
    }

    private static byte[] BuildCo64(params ulong[] offsets)
    {
        byte[] payload = new byte[8 + (offsets.Length * 8)];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), (uint)offsets.Length);
        for (int i = 0; i < offsets.Length; i++)
        {
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(8 + (i * 8), 8), offsets[i]);
        }

        return BuildBox("co64", payload);
    }

    private static byte[] BuildBox(string fourCc, byte[] payload)
    {
        byte[] box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
        Encoding.ASCII.GetBytes(fourCc, box.AsSpan(4, 4));
        payload.CopyTo(box, 8);
        return box;
    }

    private static byte[] BuildExtended64Box(string fourCc, byte[] payload)
    {
        byte[] box = new byte[16 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), 1u);
        Encoding.ASCII.GetBytes(fourCc, box.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(8, 8), (ulong)box.Length);
        payload.CopyTo(box, 16);
        return box;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        byte[] result = new byte[parts.Sum(static p => p.Length)];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }

    private static List<(string Type, long Offset, long Size, int HeaderSize)> ParseTopLevelBoxes(ReadOnlySpan<byte> data)
    {
        List<(string, long, long, int)> list = [];
        int offset = 0;
        while (offset < data.Length)
        {
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            string type = Encoding.ASCII.GetString(data.Slice(offset + 4, 4));
            long size = size32 == 1
                ? (long)BinaryPrimitives.ReadUInt64BigEndian(data.Slice(offset + 8, 8))
                : size32;
            int headerSize = size32 == 1 ? 16 : 8;
            list.Add((type, offset, size, headerSize));
            offset += (int)size;
        }

        return list;
    }

    private static uint[] ReadFirstStcoOffsets(ReadOnlySpan<byte> moov)
    {
        int idx = moov.IndexOf("stco"u8);
        Assert.True(idx >= 4);
        int payloadStart = idx + 4;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(moov.Slice(payloadStart + 4, 4));
        uint[] values = new uint[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt32BigEndian(moov.Slice(payloadStart + 8 + (i * 4), 4));
        }

        return values;
    }

    private static ulong[] ReadFirstCo64Offsets(ReadOnlySpan<byte> moov)
    {
        List<ulong[]> tables = ReadAllCo64Offsets(moov);
        Assert.NotEmpty(tables);
        return tables[0];
    }

    private static List<uint[]> ReadAllStcoOffsets(ReadOnlySpan<byte> moov)
    {
        List<uint[]> results = [];
        int searchOffset = 0;
        while (searchOffset < moov.Length)
        {
            int rel = moov[searchOffset..].IndexOf("stco"u8);
            if (rel < 0)
            {
                break;
            }

            int idx = searchOffset + rel;
            Assert.True(idx >= 4);
            int payloadStart = idx + 4;
            uint count = BinaryPrimitives.ReadUInt32BigEndian(moov.Slice(payloadStart + 4, 4));
            uint[] values = new uint[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = BinaryPrimitives.ReadUInt32BigEndian(moov.Slice(payloadStart + 8 + (i * 4), 4));
            }

            results.Add(values);
            searchOffset = payloadStart + 8 + (int)(count * 4);
        }

        return results;
    }

    private static List<ulong[]> ReadAllCo64Offsets(ReadOnlySpan<byte> moov)
    {
        List<ulong[]> results = [];
        int searchOffset = 0;
        while (searchOffset < moov.Length)
        {
            int rel = moov[searchOffset..].IndexOf("co64"u8);
            if (rel < 0)
            {
                break;
            }

            int idx = searchOffset + rel;
            Assert.True(idx >= 4);
            int payloadStart = idx + 4;
            uint count = BinaryPrimitives.ReadUInt32BigEndian(moov.Slice(payloadStart + 4, 4));
            ulong[] values = new ulong[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = BinaryPrimitives.ReadUInt64BigEndian(moov.Slice(payloadStart + 8 + (i * 8), 8));
            }

            results.Add(values);
            searchOffset = payloadStart + 8 + (int)(count * 8);
        }

        return results;
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"SnapLoom_Mp4Test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
