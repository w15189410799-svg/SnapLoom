namespace ScreenshotApp.Core.Recording.Gif;

/// <summary>
/// 纯 Core 流式两遍法高质量 GIF89a 编码会话（峰值内存低，支持任意时长录屏）：
/// - 录制期（AddFrame）：仅保留双帧比对缓冲 + 1.43 MB 的 33³ Wu 直方图，将去重后的紧凑 RGB24 帧流式写入私有临时文件；
/// - 停止后（Finish）：
///   Pass 1 基于累加直方图求解最优 255 实体色 + 索引 255 透明色全局调色板，构建 256 KB 6-bit Redmean 懒缓存 LUT；
///   Pass 2 顺序回读磁盘帧，执行 SIMD 脏矩形裁剪、透明差分（静态背景 0 雪花）、色差阈值（> 9）自适应 Bayer 4×4 抖动与零分配哈希 LZW 编码；
/// - 无论正常完成、取消或异常退出，Dispose() 均保证 0 临时文件残留。
/// </summary>
public sealed class StreamingGifEncoderSession : IDisposable
{
    public const int MaxSingleFrameDelayCentiseconds = ushort.MaxValue;

    private readonly bool _loopForever;
    private readonly int _frameRgbByteLength;
    private readonly WuColorQuantizer _quantizer = new();
    private readonly List<StoredFrameEntry> _storedFrames = [];
    private byte[] _previousRgbFrame;
    private byte[] _currentRgbFrame;
    private bool _hasPreviousFrame;
    private FileStream? _tempFileStream;
    private bool _finished;
    private bool _disposed;

    public StreamingGifEncoderSession(int width, int height, string tempDirectory, bool loopForever = true)
    {
        if (width < 1 || width > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, $"GIF 宽度必须在 [1, {ushort.MaxValue}] 内。");
        }

        if (height < 1 || height > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, $"GIF 高度必须在 [1, {ushort.MaxValue}] 内。");
        }

        if (string.IsNullOrWhiteSpace(tempDirectory))
        {
            throw new ArgumentException("必须指定有效的 GIF 临时帧缓冲目录。", nameof(tempDirectory));
        }

        Width = width;
        Height = height;
        _loopForever = loopForever;
        _frameRgbByteLength = checked(width * height * 3);
        _previousRgbFrame = new byte[_frameRgbByteLength];
        _currentRgbFrame = new byte[_frameRgbByteLength];

        Directory.CreateDirectory(tempDirectory);
        TempFrameFilePath = Path.Combine(tempDirectory, $"snaploom_gif_{Guid.NewGuid():N}.raw");

        try
        {
            _tempFileStream = new FileStream(
                TempFrameFilePath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 65536);
        }
        catch
        {
            CleanupTempFile();
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    public int FrameCount { get; private set; }

    public int StoredFrameCount => _storedFrames.Count;

    public long TotalDurationCentiseconds { get; private set; }

    internal string TempFrameFilePath { get; }

    public void AddFrame(ReadOnlySpan<byte> bgraFrame, int stride, int delayCentiseconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("GIF 编码会话已完成，不能继续追加帧。");
        }

        if (delayCentiseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(delayCentiseconds), delayCentiseconds, "帧延迟（厘秒）必须大于 0。");
        }

        _quantizer.AddBgraFrameAndPackRgb24(bgraFrame, Width, Height, stride, _currentRgbFrame);

        if (_hasPreviousFrame && GifFrameDiffMath.AreFramesIdentical(_previousRgbFrame, _currentRgbFrame))
        {
            MergeDelayIntoLastFrame(delayCentiseconds);
        }
        else
        {
            long diskOffset = _tempFileStream!.Position;
            _tempFileStream.Write(_currentRgbFrame, 0, _frameRgbByteLength);
            AppendFrameEntries(diskOffset, delayCentiseconds);

            (_previousRgbFrame, _currentRgbFrame) = (_currentRgbFrame, _previousRgbFrame);
            _hasPreviousFrame = true;
        }

        FrameCount++;
        TotalDurationCentiseconds += delayCentiseconds;
    }

    public void Finish(
        Stream output,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("GIF 编码会话已完成，禁止重复调用 Finish。");
        }

        if (_storedFrames.Count == 0)
        {
            throw new InvalidOperationException("至少需要添加 1 帧后才能完成 GIF 编码。");
        }

        _finished = true;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Pass 1：基于增量累加直方图求解最优 255 实体色全局调色板与 6-bit 感知加权 LUT
            GifQuantizedPalette palette = _quantizer.BuildPalette(WuColorQuantizer.MaxOpaqueColors);
            GifPaletteLookup lookup = new(palette);
            progress?.Report(0.15);

            Gif89aBlockWriter.WriteHeaderAndGlobalPalette(output, Width, Height, palette.PaletteRgb768, _loopForever);

            // Pass 2：顺序回读磁盘帧，执行 SIMD 脏矩形 + 透明差分 + 自适应 Bayer 抖动 + 哈希 LZW
            _tempFileStream!.Flush();
            byte[] indexedBuffer = new byte[checked(Width * Height)];
            GifLzwEncoder lzw = new();
            int totalStored = _storedFrames.Count;

            for (int i = 0; i < totalStored; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StoredFrameEntry entry = _storedFrames[i];

                if (i == 0)
                {
                    ReadFrameAt(entry.DiskOffset, _currentRgbFrame);
                    EncodeFullFirstFrame(lookup, lzw, entry.DelayCentiseconds, indexedBuffer, output);
                    (_previousRgbFrame, _currentRgbFrame) = (_currentRgbFrame, _previousRgbFrame);
                }
                else if (entry.IsDuplicateHold)
                {
                    EncodeTransparentHoldFrame(lzw, entry.DelayCentiseconds, indexedBuffer, output);
                }
                else
                {
                    ReadFrameAt(entry.DiskOffset, _currentRgbFrame);
                    GifDirtyRect dirty = GifFrameDiffMath.ComputeDirtyRect(_previousRgbFrame, _currentRgbFrame, Width, Height);
                    if (dirty.IsEmpty)
                    {
                        EncodeTransparentHoldFrame(lzw, entry.DelayCentiseconds, indexedBuffer, output);
                    }
                    else
                    {
                        EncodeDeltaDirtyFrame(lookup, lzw, dirty, entry.DelayCentiseconds, indexedBuffer, output);
                        (_previousRgbFrame, _currentRgbFrame) = (_currentRgbFrame, _previousRgbFrame);
                    }
                }

                progress?.Report(0.15 + (0.85 * (i + 1) / totalStored));
            }

            Gif89aBlockWriter.WriteTrailer(output);
            output.Flush();
            progress?.Report(1.0);
        }
        finally
        {
            CleanupTempFile();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CleanupTempFile();
    }

    private void MergeDelayIntoLastFrame(int additionalDelay)
    {
        int remaining = additionalDelay;
        int lastIndex = _storedFrames.Count - 1;
        StoredFrameEntry last = _storedFrames[lastIndex];

        int headRoom = MaxSingleFrameDelayCentiseconds - last.DelayCentiseconds;
        if (headRoom > 0)
        {
            int merged = Math.Min(headRoom, remaining);
            _storedFrames[lastIndex] = last with { DelayCentiseconds = (ushort)(last.DelayCentiseconds + merged) };
            remaining -= merged;
        }

        while (remaining > 0)
        {
            ushort chunk = (ushort)Math.Min(remaining, MaxSingleFrameDelayCentiseconds);
            _storedFrames.Add(new StoredFrameEntry(last.DiskOffset, chunk, IsDuplicateHold: true));
            remaining -= chunk;
        }
    }

    private void AppendFrameEntries(long diskOffset, int delayCentiseconds)
    {
        int remaining = delayCentiseconds;
        ushort firstChunk = (ushort)Math.Min(remaining, MaxSingleFrameDelayCentiseconds);
        _storedFrames.Add(new StoredFrameEntry(diskOffset, firstChunk, IsDuplicateHold: false));
        remaining -= firstChunk;

        while (remaining > 0)
        {
            ushort chunk = (ushort)Math.Min(remaining, MaxSingleFrameDelayCentiseconds);
            _storedFrames.Add(new StoredFrameEntry(diskOffset, chunk, IsDuplicateHold: true));
            remaining -= chunk;
        }
    }

    private void ReadFrameAt(long diskOffset, byte[] destination)
    {
        _tempFileStream!.Position = diskOffset;
        _tempFileStream.ReadExactly(destination, 0, _frameRgbByteLength);
    }

    private void EncodeFullFirstFrame(
        GifPaletteLookup lookup,
        GifLzwEncoder lzw,
        ushort delayCentiseconds,
        byte[] indexedBuffer,
        Stream output)
    {
        int src = 0;
        int dst = 0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                indexedBuffer[dst++] = lookup.MapPixelWithAdaptiveBayer(
                    _currentRgbFrame[src],
                    _currentRgbFrame[src + 1],
                    _currentRgbFrame[src + 2],
                    x,
                    y);
                src += 3;
            }
        }

        Gif89aBlockWriter.WriteGraphicControlExtension(output, delayCentiseconds, useTransparency: false, WuColorQuantizer.TransparentColorIndex);
        Gif89aBlockWriter.WriteImageDescriptor(output, 0, 0, Width, Height);
        lzw.Encode(indexedBuffer.AsSpan(0, dst), output);
    }

    private void EncodeDeltaDirtyFrame(
        GifPaletteLookup lookup,
        GifLzwEncoder lzw,
        GifDirtyRect dirty,
        ushort delayCentiseconds,
        byte[] indexedBuffer,
        Stream output)
    {
        int rowBytes = Width * 3;
        int dst = 0;

        for (int y = dirty.Top; y < dirty.Top + dirty.Height; y++)
        {
            int src = (y * rowBytes) + (dirty.Left * 3);
            for (int x = dirty.Left; x < dirty.Left + dirty.Width; x++)
            {
                byte r = _currentRgbFrame[src];
                byte g = _currentRgbFrame[src + 1];
                byte b = _currentRgbFrame[src + 2];

                if (r == _previousRgbFrame[src]
                    && g == _previousRgbFrame[src + 1]
                    && b == _previousRgbFrame[src + 2])
                {
                    indexedBuffer[dst++] = WuColorQuantizer.TransparentColorIndex;
                }
                else
                {
                    indexedBuffer[dst++] = lookup.MapPixelWithAdaptiveBayer(r, g, b, x, y);
                }

                src += 3;
            }
        }

        Gif89aBlockWriter.WriteGraphicControlExtension(output, delayCentiseconds, useTransparency: true, WuColorQuantizer.TransparentColorIndex);
        Gif89aBlockWriter.WriteImageDescriptor(output, dirty.Left, dirty.Top, dirty.Width, dirty.Height);
        lzw.Encode(indexedBuffer.AsSpan(0, dst), output);
    }

    private static void EncodeTransparentHoldFrame(
        GifLzwEncoder lzw,
        ushort delayCentiseconds,
        byte[] indexedBuffer,
        Stream output)
    {
        indexedBuffer[0] = WuColorQuantizer.TransparentColorIndex;
        Gif89aBlockWriter.WriteGraphicControlExtension(output, delayCentiseconds, useTransparency: true, WuColorQuantizer.TransparentColorIndex);
        Gif89aBlockWriter.WriteImageDescriptor(output, 0, 0, 1, 1);
        lzw.Encode(indexedBuffer.AsSpan(0, 1), output);
    }

    private void CleanupTempFile()
    {
        FileStream? stream = _tempFileStream;
        _tempFileStream = null;
        if (stream is not null)
        {
            try
            {
                stream.Dispose();
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        try
        {
            if (File.Exists(TempFrameFilePath))
            {
                File.Delete(TempFrameFilePath);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private readonly record struct StoredFrameEntry(long DiskOffset, ushort DelayCentiseconds, bool IsDuplicateHold);
}
