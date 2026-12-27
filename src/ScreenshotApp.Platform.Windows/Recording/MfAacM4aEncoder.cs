using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 零第三方 NuGet 原生 MediaFoundation 单流 AAC (.m4a) 编码器：
/// - 接收 48kHz / 2ch / 16-bit PCM 样本并由 Microsoft AAC Encoder MFT 封装为标准 MPEG-4 Audio (.m4a)；
/// - 具备 Media Feature Pack 缺失检测、磁盘满 HRESULT 映射、写锁并发串行保护与 MediaResourceTracker 归零追踪。
/// </summary>
public sealed class MfAacM4aEncoder : IAudioFileEncoder
{
    private readonly object _writeLock = new();
    private nint _sinkWriter;
    private uint _audioStreamIndex;
    private bool _mfStarted;
    private bool _finalized;
    private bool _disposed;

    public MfAacM4aEncoder(
        string outputFilePath,
        int audioBitrateBytesPerSecond = AudioEncodingSpec.DefaultAacBitrateBytesPerSecond)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath))
        {
            throw new RecordingOperationException(RecordingErrorCode.InvalidRequest, "M4A 输出文件路径不能为空。");
        }

        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();
        if (probe.MissingMediaFeaturePack)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.MediaFeaturePackMissing,
                probe.DiagnosticSummary);
        }

        if (!probe.IsAacAvailable)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.EncoderInitFailed,
                "当前系统未检测到可用的 Media Foundation AAC 音频编码器，建议改用 WAV 格式。");
        }

        string fullPath = Path.GetFullPath(outputFilePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            int startupHr = MediaFoundationInterop.MFStartup(
                MediaFoundationInterop.MfVersion,
                MediaFoundationInterop.MfStartupNoSocket);
            if (startupHr < 0)
            {
                throw new RecordingOperationException(
                    MfSampleWriterHelper.MapInitErrorCode(startupHr),
                    $"MediaFoundation MFStartup 失败（HRESULT=0x{startupHr:X8}）。",
                    startupHr);
            }

            _mfStarted = true;
            MediaResourceTracker.OnMfObjectAcquired();

            if (!TryInitializeSinkWriter(fullPath, audioBitrateBytesPerSecond, out _sinkWriter, out _audioStreamIndex, out int lastHr))
            {
                MfSampleWriterHelper.TryDeletePartialFile(fullPath);
                throw new RecordingOperationException(
                    MfSampleWriterHelper.MapInitErrorCode(lastHr),
                    $"MediaFoundation AAC (.m4a) 编码器初始化失败（HRESULT=0x{lastHr:X8}）。",
                    lastHr);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void WritePcm16(ReadOnlySpan<byte> pcm16Bytes, long sampleTimeHns, long sampleDurationHns)
    {
        if (pcm16Bytes.IsEmpty || pcm16Bytes.Length % AudioEncodingSpec.StandardBytesPerFrame != 0)
        {
            throw new ArgumentException(
                $"PCM16 立体声音频字节数必须为非零且是 {AudioEncodingSpec.StandardBytesPerFrame} 的整数倍，实际为 {pcm16Bytes.Length}。",
                nameof(pcm16Bytes));
        }

        if (sampleDurationHns <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleDurationHns), sampleDurationHns, "音频样本时长（100ns 单位）必须大于 0。");
        }

        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finalized)
            {
                throw new InvalidOperationException("M4A 编码器已完成封装，不能继续写入音频数据。");
            }

            MfSampleWriterHelper.WriteBytesSample(
                _sinkWriter,
                _audioStreamIndex,
                pcm16Bytes,
                sampleTimeHns,
                sampleDurationHns,
                "写入 AAC 音频帧失败");
        }
    }

    public void FinalizeAudio()
    {
        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finalized)
            {
                return;
            }

            _finalized = true;
            int hr = MediaFoundationInterop.SinkWriterFinalize(_sinkWriter);
            if (hr < 0)
            {
                throw MfSampleWriterHelper.CreateWriteException("封装 M4A 音频尾部（Finalize）失败", hr);
            }
        }
    }

    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ComInteropHelper.ReleaseMf(ref _sinkWriter);

            if (_mfStarted)
            {
                _mfStarted = false;
                _ = MediaFoundationInterop.MFShutdown();
                MediaResourceTracker.OnMfObjectReleased();
            }
        }
    }

    private static bool TryInitializeSinkWriter(
        string outputFilePath,
        int audioBitrateBytesPerSecond,
        out nint sinkWriterPtr,
        out uint audioStreamIndex,
        out int lastHr)
    {
        sinkWriterPtr = nint.Zero;
        audioStreamIndex = 0;

        nint writerAttrs = nint.Zero;
        nint writerPtr = nint.Zero;
        nint audioOutputType = nint.Zero;
        nint audioInputType = nint.Zero;

        try
        {
            if ((lastHr = MfMediaTypeBuilder.CreateSinkWriterAttributes(enableHardware: false, out writerAttrs)) < 0)
            {
                return false;
            }

            lastHr = MediaFoundationInterop.MFCreateSinkWriterFromURL(outputFilePath, nint.Zero, writerAttrs, out writerPtr);
            if (lastHr < 0 || writerPtr == nint.Zero)
            {
                return false;
            }

            MediaResourceTracker.OnMfObjectAcquired();

            if ((lastHr = MfMediaTypeBuilder.CreateAacOutputMediaType(audioBitrateBytesPerSecond, out audioOutputType)) < 0
                || (lastHr = MediaFoundationInterop.SinkWriterAddStream(writerPtr, audioOutputType, out audioStreamIndex)) < 0
                || (lastHr = MfMediaTypeBuilder.CreatePcm16AudioInputMediaType(out audioInputType)) < 0
                || (lastHr = MediaFoundationInterop.SinkWriterSetInputMediaType(writerPtr, audioStreamIndex, audioInputType, nint.Zero)) < 0
                || (lastHr = MediaFoundationInterop.SinkWriterBeginWriting(writerPtr)) < 0)
            {
                return false;
            }

            sinkWriterPtr = writerPtr;
            writerPtr = nint.Zero;
            return true;
        }
        finally
        {
            // 释放顺序：严格先释放 IMFSinkWriter，再释放 IMFMediaType 与 IMFAttributes
            ComInteropHelper.ReleaseMf(ref writerPtr);
            ComInteropHelper.ReleaseMf(ref audioInputType);
            ComInteropHelper.ReleaseMf(ref audioOutputType);
            ComInteropHelper.ReleaseMf(ref writerAttrs);
        }
    }
}
