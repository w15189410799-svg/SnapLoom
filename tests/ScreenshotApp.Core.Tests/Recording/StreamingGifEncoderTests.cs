using System.Text;
using ScreenshotApp.Core.Recording.Gif;
using SkiaSharp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording;

public sealed class StreamingGifEncoderTests
{
    [Fact]
    public void StreamingGifEncoder_SyntheticIdeSequence_DecodesCleanlyWithSkCodecZeroStaticNoiseAndPreservesDuration()
    {
        // 宽度 83 => 行宽 249 字节，刻意覆盖 SIMD(32B/16B) 主循环 + 标量尾部
        const int width = 83;
        const int height = 64;
        const int stride = (width * 4) + 8;

        string tempDir = CreateTempDir();
        try
        {
            byte[] gifBytes;
            List<double> reportedProgress = [];
            IProgress<double> progress = new ImmediateProgress(reportedProgress);

            using (StreamingGifEncoderSession session = new(width, height, tempDir, loopForever: true))
            {
                // 帧 0：亮块在 x=10
                session.AddFrame(CreateSyntheticIdeFrame(width, height, stride, blockX: 10), stride, delayCentiseconds: 8);
                // 帧 1 & 帧 2：与帧 0 完全静止，应自动合并延长（8 + 8 + 8 = 24 厘秒）
                session.AddFrame(CreateSyntheticIdeFrame(width, height, stride, blockX: 10), stride, delayCentiseconds: 8);
                session.AddFrame(CreateSyntheticIdeFrame(width, height, stride, blockX: 10), stride, delayCentiseconds: 8);
                // 帧 3：亮块移动到 x=30
                session.AddFrame(CreateSyntheticIdeFrame(width, height, stride, blockX: 30), stride, delayCentiseconds: 10);
                // 帧 4：亮块移动到 x=50
                session.AddFrame(CreateSyntheticIdeFrame(width, height, stride, blockX: 50), stride, delayCentiseconds: 12);

                Assert.Equal(5, session.FrameCount);
                Assert.Equal(3, session.StoredFrameCount);
                Assert.Equal(46, session.TotalDurationCentiseconds);

                using MemoryStream ms = new();
                session.Finish(ms, progress);
                gifBytes = ms.ToArray();
            }

            // 1. 临时文件严格 0 残留
            Assert.Empty(Directory.GetFiles(tempDir));

            // 2. GIF89a 魔数、Netscape 2.0 无限循环扩展与 0x3B 尾字节
            Assert.Equal("GIF89a", Encoding.ASCII.GetString(gifBytes, 0, 6));
            Assert.Contains("NETSCAPE2.0", Encoding.ASCII.GetString(gifBytes, 0, Math.Min(gifBytes.Length, 1024)), StringComparison.Ordinal);
            Assert.Equal((byte)0x3B, gifBytes[^1]);

            // 进度单调且达 1.0
            Assert.NotEmpty(reportedProgress);
            Assert.Equal(1.0, reportedProgress[^1]);
            for (int i = 1; i < reportedProgress.Count; i++)
            {
                Assert.True(reportedProgress[i] >= reportedProgress[i - 1]);
            }

            // 3. SkiaSharp.SKCodec 逐帧零报错解码回验
            using SKData data = SKData.CreateCopy(gifBytes);
            using SKCodec? codec = SKCodec.Create(data);
            Assert.NotNull(codec);
            Assert.Equal(width, codec.Info.Width);
            Assert.Equal(height, codec.Info.Height);
            Assert.Equal(3, codec.FrameCount);

            SKCodecFrameInfo[] frameInfos = codec.FrameInfo;
            Assert.Equal(3, frameInfos.Length);
            Assert.Equal(240, frameInfos[0].Duration);
            Assert.Equal(100, frameInfos[1].Duration);
            Assert.Equal(120, frameInfos[2].Duration);
            Assert.Equal(460, frameInfos.Sum(static f => f.Duration));

            SKImageInfo imageInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using SKBitmap frame0 = new(imageInfo);
            using SKBitmap frame1 = new(imageInfo);
            using SKBitmap frame2 = new(imageInfo);

            Assert.Equal(SKCodecResult.Success, codec.GetPixels(imageInfo, frame0.GetPixels(), new SKCodecOptions(0)));

            // Skia 需要将上一帧像素拷贝到目标图作为 priorFrame 底图再解码增量帧
            Assert.True(frame0.CopyTo(frame1));
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(imageInfo, frame1.GetPixels(), new SKCodecOptions(1, 0)));

            Assert.True(frame1.CopyTo(frame2));
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(imageInfo, frame2.GetPixels(), new SKCodecOptions(2, 1)));

            // 4. 校验静态深色 IDE 背景区域（顶部 y=0..11）帧间 0.0000% 差异（零雪花）且高色准接近 #1E1E1E
            for (int y = 0; y < 12; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    SKColor c0 = frame0.GetPixel(x, y);
                    SKColor c1 = frame1.GetPixel(x, y);
                    SKColor c2 = frame2.GetPixel(x, y);

                    Assert.Equal(c0, c1);
                    Assert.Equal(c1, c2);

                    Assert.InRange(Math.Abs(c0.Red - 30), 0, 3);
                    Assert.InRange(Math.Abs(c0.Green - 30), 0, 3);
                    Assert.InRange(Math.Abs(c0.Blue - 30), 0, 3);
                }
            }

            // 5. 校验局部亮块在每帧正确迁移，且旧位置被恢复回深色背景
            SKColor f0Block = frame0.GetPixel(15, 22);
            SKColor f1OldBlock = frame1.GetPixel(15, 22);
            SKColor f1NewBlock = frame1.GetPixel(35, 22);
            SKColor f2NewBlock = frame2.GetPixel(55, 22);

            Assert.True(f0Block.Red > 220 && f0Block.Green > 180);
            Assert.InRange(Math.Abs(f1OldBlock.Red - 30), 0, 3);
            Assert.True(f1NewBlock.Red > 220 && f1NewBlock.Green > 180);
            Assert.True(f2NewBlock.Red > 220 && f2NewBlock.Green > 180);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void StreamingGifEncoder_CancelOrDisposeWithoutFinish_LeavesZeroTempFiles()
    {
        const int width = 32;
        const int height = 32;
        const int stride = width * 4;
        string tempDir = CreateTempDir();
        try
        {
            // 场景 A：未调用 Finish 直接 Dispose
            using (StreamingGifEncoderSession abandoned = new(width, height, tempDir))
            {
                abandoned.AddFrame(CreateSyntheticIdeFrame(width, height, stride, blockX: 4), stride, 10);
                Assert.Single(Directory.GetFiles(tempDir));
            }

            Assert.Empty(Directory.GetFiles(tempDir));

            // 场景 B：Finish 期间被 CancellationToken 取消
            using CancellationTokenSource cts = new();
            cts.Cancel();
            using (StreamingGifEncoderSession cancelled = new(width, height, tempDir))
            {
                cancelled.AddFrame(CreateSyntheticIdeFrame(width, height, stride, blockX: 4), stride, 10);
                using MemoryStream ms = new();
                Assert.Throws<OperationCanceledException>(() => cancelled.Finish(ms, cancellationToken: cts.Token));
            }

            Assert.Empty(Directory.GetFiles(tempDir));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void StreamingGifEncoder_ExcessiveStaticDelay_SplitsCleanlyPreservingTotalDuration()
    {
        const int width = 16;
        const int height = 16;
        const int stride = width * 4;
        string tempDir = CreateTempDir();
        try
        {
            byte[] frame = CreateSyntheticIdeFrame(width, height, stride, blockX: 2);
            byte[] gifBytes;

            using (StreamingGifEncoderSession session = new(width, height, tempDir))
            {
                session.AddFrame(frame, stride, 50_000);
                session.AddFrame(frame, stride, 30_000); // 合计 80_000 > 65_535，拆为 65_535 + 14_465

                Assert.Equal(2, session.StoredFrameCount);
                Assert.Equal(80_000, session.TotalDurationCentiseconds);

                using MemoryStream ms = new();
                session.Finish(ms);
                gifBytes = ms.ToArray();
            }

            Assert.Empty(Directory.GetFiles(tempDir));

            using SKData data = SKData.CreateCopy(gifBytes);
            using SKCodec? codec = SKCodec.Create(data);
            Assert.NotNull(codec);
            Assert.Equal(2, codec.FrameCount);
            Assert.Equal(800_000, codec.FrameInfo.Sum(static f => f.Duration));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void GifFrameDiffMath_ComputeDirtyRect_FindsExactMinimalBoundingBoxAcrossSimdAndScalarTail()
    {
        const int width = 45; // 135 字节/行
        const int height = 20;
        byte[] prev = new byte[width * height * 3];
        byte[] curr = new byte[width * height * 3];

        Assert.True(GifFrameDiffMath.ComputeDirtyRect(prev, curr, width, height).IsEmpty);

        // 仅修改 (x=7, y=3) 的 B 通道 与 (x=42, y=15) 的 R 通道
        curr[(((3 * width) + 7) * 3) + 2] = 99;
        curr[((15 * width) + 42) * 3] = 200;

        GifDirtyRect dirty = GifFrameDiffMath.ComputeDirtyRect(prev, curr, width, height);
        Assert.Equal(new GifDirtyRect(7, 3, 36, 13), dirty);
    }

    private static byte[] CreateSyntheticIdeFrame(int width, int height, int stride, int blockX)
    {
        byte[] bgra = new byte[height * stride];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte r = 30;
                byte g = 30;
                byte b = 30;

                // 底部 y=42..60 为平滑彩色渐变带（触发色差 > 9 自适应 Bayer 抖动）
                if (y >= 42 && y < 60)
                {
                    r = (byte)((x * 255) / Math.Max(1, width - 1));
                    g = (byte)(((y - 42) * 255) / 18);
                    b = (byte)(255 - r);
                }

                // 中部局部移动亮块（12×12）
                if (y >= 16 && y < 28 && x >= blockX && x < blockX + 12)
                {
                    r = 250;
                    g = 210;
                    b = 70;
                }

                int offset = (y * stride) + (x * 4);
                bgra[offset] = b;
                bgra[offset + 1] = g;
                bgra[offset + 2] = r;
                bgra[offset + 3] = 255;
            }
        }

        return bgra;
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"SnapLoom_GifTest_{Guid.NewGuid():N}");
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

    private sealed class ImmediateProgress(List<double> sink) : IProgress<double>
    {
        public void Report(double value) => sink.Add(value);
    }
}
