namespace ScreenshotApp.Core.Recording;

/// <summary>
/// MP4 FastStart 重排执行结果状态。
/// </summary>
public enum Mp4FastStartStatus
{
    Relocated = 0,
    AlreadyFastStart = 1,
    SkippedSafely = 2
}

/// <summary>
/// MP4 FastStart 重排结构化结果。
/// </summary>
public sealed record Mp4FastStartResult(
    Mp4FastStartStatus Status,
    string? Reason = null)
{
    public bool Succeeded => Status is Mp4FastStartStatus.Relocated or Mp4FastStartStatus.AlreadyFastStart;
}

/// <summary>
/// 纯 Core 轻量 MP4 moov FastStart 前置重排器：
/// - 兼容 32-bit 与 64-bit extended size 顶层 atom；
/// - 若 moov 已位于 mdat 之前，直接零写入返回 AlreadyFastStart；
/// - 若 moov 位于 mdat 之后，递归修正 moov 树内全部 stco/co64 chunk offset，流式写入同目录 .faststart.tmp 后原子替换；
/// - 任何非标、截断、溢出或 IO 异常均安全清理临时文件并保证原 MP4 文件 100% 完好无损。
/// </summary>
public static class Mp4FastStartRelocator
{
    public const int MaxSupportedMoovBytes = 64 * 1024 * 1024;
    private const int CopyBufferSize = 64 * 1024;

    public static Mp4FastStartResult Relocate(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, "目标 MP4/M4A 文件不存在。");
        }

        string fullPath = Path.GetFullPath(filePath);
        string directory = Path.GetDirectoryName(fullPath) ?? ".";
        string fileName = Path.GetFileName(fullPath);
        string tempPath = Path.Combine(directory, $"{fileName}.{Guid.NewGuid():N}.faststart.tmp");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            List<Mp4AtomInfo> atoms;
            long originalFileLength;
            byte[] moovBytes;
            Mp4AtomInfo moovAtom;
            Mp4AtomInfo firstMdatAtom;

            using (FileStream source = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                originalFileLength = source.Length;
                if (!Mp4BoxPatcher.TryReadTopLevelAtoms(source, out atoms, out string? parseError))
                {
                    return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, parseError);
                }

                if (!TryValidateLayout(atoms, out moovAtom, out firstMdatAtom, out string? layoutError))
                {
                    return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, layoutError);
                }

                if (moovAtom.Offset < firstMdatAtom.Offset)
                {
                    return new Mp4FastStartResult(Mp4FastStartStatus.AlreadyFastStart);
                }

                if (moovAtom.IsZeroSizeToEof)
                {
                    return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, "moov 使用 size=0 隐式尾长，安全跳过重排。");
                }

                if (moovAtom.Size > MaxSupportedMoovBytes)
                {
                    return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, "moov 体积超出安全上限，跳过重排。");
                }

                moovBytes = new byte[(int)moovAtom.Size];
                source.Position = moovAtom.Offset;
                source.ReadExactly(moovBytes, 0, moovBytes.Length);

                if (!Mp4BoxPatcher.TryPatchMoovChunkOffsets(
                        moovBytes,
                        moovAtom.HeaderSize,
                        firstMdatAtom.Offset,
                        moovAtom.Offset,
                        moovAtom.Size,
                        out string? patchError))
                {
                    return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, patchError);
                }

                cancellationToken.ThrowIfCancellationRequested();

                using FileStream destination = new(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: CopyBufferSize);

                byte[] copyBuffer = new byte[CopyBufferSize];

                // 1. 写入首 mdat 之前的全部前置盒（如 ftyp / free）
                CopyRange(source, destination, 0, firstMdatAtom.Offset, copyBuffer, cancellationToken);

                // 2. 前置写入已修正偏移的 moov 盒
                destination.Write(moovBytes, 0, moovBytes.Length);

                // 3. 写入 [firstMdat .. originalMoov) 区段（含 mdat）
                CopyRange(source, destination, firstMdatAtom.Offset, moovAtom.Offset - firstMdatAtom.Offset, copyBuffer, cancellationToken);

                // 4. 写入原 moov 之后的尾随盒（若有）
                long tailStart = moovAtom.Offset + moovAtom.Size;
                long tailLength = originalFileLength - tailStart;
                if (tailLength > 0)
                {
                    CopyRange(source, destination, tailStart, tailLength, copyBuffer, cancellationToken);
                }

                destination.Flush(flushToDisk: true);
                if (destination.Length != originalFileLength)
                {
                    throw new IOException("FastStart 临时文件字节长度与原文件不一致。");
                }
            }

            File.Move(tempPath, fullPath, overwrite: true);
            return new Mp4FastStartResult(Mp4FastStartStatus.Relocated);
        }
        catch (OperationCanceledException)
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
        catch (IOException ex)
        {
            TryDeleteQuietly(tempPath);
            return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDeleteQuietly(tempPath);
            return new Mp4FastStartResult(Mp4FastStartStatus.SkippedSafely, ex.Message);
        }
    }

    private static bool TryValidateLayout(
        List<Mp4AtomInfo> atoms,
        out Mp4AtomInfo moovAtom,
        out Mp4AtomInfo firstMdatAtom,
        out string? error)
    {
        moovAtom = default;
        firstMdatAtom = default;
        error = null;

        if (atoms.Count == 0 || atoms[0].Type != Mp4BoxPatcher.BoxFtyp)
        {
            error = "MP4/M4A 首个顶层盒不是 ftyp，跳过 FastStart 重排。";
            return false;
        }

        int moovCount = 0;
        bool sawMdat = false;

        for (int i = 0; i < atoms.Count; i++)
        {
            Mp4AtomInfo atom = atoms[i];
            if (atom.Type is Mp4BoxPatcher.BoxMoof or Mp4BoxPatcher.BoxMfra)
            {
                error = "检测到分片 MP4（moof/mfra），安全跳过 FastStart 重排。";
                return false;
            }

            if (atom.Type == Mp4BoxPatcher.BoxMoov)
            {
                moovCount++;
                moovAtom = atom;
            }
            else if (atom.Type == Mp4BoxPatcher.BoxMdat && !sawMdat)
            {
                sawMdat = true;
                firstMdatAtom = atom;
            }
        }

        if (moovCount != 1)
        {
            error = moovCount == 0
                ? "未检测到 moov 盒，跳过 FastStart 重排。"
                : "检测到多个 moov 盒，安全跳过 FastStart 重排。";
            return false;
        }

        if (!sawMdat)
        {
            error = "未检测到 mdat 盒，跳过 FastStart 重排。";
            return false;
        }

        return true;
    }

    private static void CopyRange(
        Stream source,
        Stream destination,
        long startOffset,
        long byteCount,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        if (byteCount <= 0)
        {
            return;
        }

        source.Position = startOffset;
        long remaining = byteCount;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int toRead = (int)Math.Min(remaining, buffer.Length);
            int read = source.Read(buffer, 0, toRead);
            if (read == 0)
            {
                throw new EndOfStreamException("拷贝 MP4/M4A 数据区段时提前遇到文件尾。");
            }

            destination.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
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
