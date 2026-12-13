using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 零第三方 NuGet 原生 MediaFoundation H.264 MP4 编码器：
/// - 仅接收上游已转好的 BT.709 NV12 帧（严禁直喂 RGB32）；
/// - 双端写入 BT.709 四元色彩标签，Quality=78 在 SetInputMediaType 时前置传入；
/// - 硬件 MFT 初始化或 BeginWriting 失败时自动释放并无缝降级至微软软件 H.264 MFT；
/// - 非核心调优（如 B 帧数量）严格 Best-Effort，全部 COM 指针与 MFStartup/MFShutdown 纳入 MediaResourceTracker 归零追踪。
/// </summary>
public sealed unsafe class MfH264Mp4Encoder : IMp4Nv12Encoder
{
    public const int DefaultQuality = 78;

    private const int HResultDiskFull = unchecked((int)0x80070070);
    private const int HResultHandleDiskFull = unchecked((int)0x80070027);

    private readonly int _expectedNv12Bytes;
    private nint _sinkWriter;
    private uint _streamIndex;
    private bool _mfStarted;
    private bool _finalized;
    private int _disposed;

    public MfH264Mp4Encoder(
        string outputFilePath,
        int width,
        int height,
        int fps,
        int quality = DefaultQuality,
        bool allowHardware = true)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath))
        {
            throw new RecordingOperationException(RecordingErrorCode.InvalidRequest, "MP4 输出文件路径不能为空。");
        }

        if (width < 2 || (width & 1) != 0 || height < 2 || (height & 1) != 0)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.InvalidRequest,
                $"H.264 NV12 编码要求宽高均为不小于 2 的偶数，实际为 {width}×{height}。");
        }

        if (fps is < 1 or > 120)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.InvalidRequest,
                $"MP4 帧率必须在 [1, 120] 范围内，实际为 {fps}。");
        }

        long requiredBytes = ((long)width * height * 3) / 2;
        if (requiredBytes > int.MaxValue)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.InvalidRequest,
                $"MP4 NV12 帧缓冲尺寸溢出（{width}×{height}）。");
        }

        _expectedNv12Bytes = (int)requiredBytes;

        MediaFoundationProbeResult probe = MediaFoundationProbe.Probe();
        if (probe.MissingMediaFeaturePack)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.MediaFeaturePackMissing,
                probe.DiagnosticSummary);
        }

        if (!probe.IsMp4Available)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.EncoderInitFailed,
                probe.DiagnosticSummary);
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
                    MapInitErrorCode(startupHr),
                    $"MediaFoundation MFStartup 失败（HRESULT=0x{startupHr:X8}）。",
                    startupHr);
            }

            _mfStarted = true;
            MediaResourceTracker.OnMfObjectAcquired();

            int clampedQuality = Math.Clamp(quality, 1, 100);
            bool tryHardware = allowHardware && probe.HasHardwareH264Encoder;
            int lastHr = ComInteropHelper.HResultOk;

            if (tryHardware
                && TryInitializeSinkWriter(fullPath, width, height, fps, clampedQuality, enableHardware: true, out _sinkWriter, out _streamIndex, out lastHr))
            {
                UsedHardwareEncoder = true;
                return;
            }

            if (tryHardware)
            {
                TryDeletePartialFile(fullPath);
            }

            if (TryInitializeSinkWriter(fullPath, width, height, fps, clampedQuality, enableHardware: false, out _sinkWriter, out _streamIndex, out lastHr))
            {
                UsedHardwareEncoder = false;
                return;
            }

            TryDeletePartialFile(fullPath);
            throw new RecordingOperationException(
                MapInitErrorCode(lastHr),
                $"MediaFoundation H.264 编码器初始化失败（HRESULT=0x{lastHr:X8}）。",
                lastHr);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool UsedHardwareEncoder { get; }

    public void WriteNv12Frame(ReadOnlySpan<byte> nv12Bytes, long sampleTimeHns, long sampleDurationHns)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_finalized)
        {
            throw new InvalidOperationException("MP4 编码器已完成封装，不能继续写入帧。");
        }

        if (nv12Bytes.Length != _expectedNv12Bytes)
        {
            throw new ArgumentException(
                $"NV12 帧字节数不匹配：期望 {_expectedNv12Bytes}，实际 {nv12Bytes.Length}。",
                nameof(nv12Bytes));
        }

        if (sampleDurationHns <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleDurationHns), sampleDurationHns, "帧时长（100ns 单位）必须大于 0。");
        }

        nint bufferPtr = nint.Zero;
        nint samplePtr = nint.Zero;

        try
        {
            int hr = MediaFoundationInterop.MFCreateMemoryBuffer((uint)_expectedNv12Bytes, out bufferPtr);
            if (hr < 0 || bufferPtr == nint.Zero)
            {
                throw CreateWriteException("创建 IMFMediaBuffer 失败", hr);
            }

            MediaResourceTracker.OnMfObjectAcquired();

            hr = MediaFoundationInterop.BufferLock(bufferPtr, out byte* destPtr, out uint maxLength, out _);
            if (hr < 0 || destPtr is null || maxLength < (uint)_expectedNv12Bytes)
            {
                throw CreateWriteException("锁定 IMFMediaBuffer 失败", hr);
            }

            try
            {
                nv12Bytes.CopyTo(new Span<byte>(destPtr, _expectedNv12Bytes));
            }
            finally
            {
                _ = MediaFoundationInterop.BufferUnlock(bufferPtr);
            }

            hr = MediaFoundationInterop.BufferSetCurrentLength(bufferPtr, (uint)_expectedNv12Bytes);
            if (hr < 0)
            {
                throw CreateWriteException("设置 IMFMediaBuffer 长度失败", hr);
            }

            hr = MediaFoundationInterop.MFCreateSample(out samplePtr);
            if (hr < 0 || samplePtr == nint.Zero)
            {
                throw CreateWriteException("创建 IMFSample 失败", hr);
            }

            MediaResourceTracker.OnMfObjectAcquired();

            if ((hr = MediaFoundationInterop.SampleAddBuffer(samplePtr, bufferPtr)) < 0
                || (hr = MediaFoundationInterop.SampleSetSampleTime(samplePtr, sampleTimeHns)) < 0
                || (hr = MediaFoundationInterop.SampleSetSampleDuration(samplePtr, sampleDurationHns)) < 0
                || (hr = MediaFoundationInterop.SinkWriterWriteSample(_sinkWriter, _streamIndex, samplePtr)) < 0)
            {
                throw CreateWriteException("写入 H.264 视频帧失败", hr);
            }
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref samplePtr);
            ComInteropHelper.ReleaseMf(ref bufferPtr);
        }
    }

    public void FinalizeVideo()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_finalized)
        {
            return;
        }

        _finalized = true;
        int hr = MediaFoundationInterop.SinkWriterFinalize(_sinkWriter);
        if (hr < 0)
        {
            throw CreateWriteException("封装 MP4 视频尾部（Finalize）失败", hr);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        ComInteropHelper.ReleaseMf(ref _sinkWriter);

        if (_mfStarted)
        {
            _mfStarted = false;
            _ = MediaFoundationInterop.MFShutdown();
            MediaResourceTracker.OnMfObjectReleased();
        }
    }

    private static bool TryInitializeSinkWriter(
        string outputFilePath,
        int width,
        int height,
        int fps,
        int quality,
        bool enableHardware,
        out nint sinkWriterPtr,
        out uint streamIndex,
        out int lastHr)
    {
        sinkWriterPtr = nint.Zero;
        streamIndex = 0;

        nint writerAttrs = nint.Zero;
        nint writerPtr = nint.Zero;
        nint outputType = nint.Zero;
        nint inputType = nint.Zero;
        nint encodingParams = nint.Zero;

        try
        {
            if ((lastHr = MfMediaTypeBuilder.CreateSinkWriterAttributes(enableHardware, out writerAttrs)) < 0)
            {
                return false;
            }

            lastHr = MediaFoundationInterop.MFCreateSinkWriterFromURL(outputFilePath, nint.Zero, writerAttrs, out writerPtr);
            if (lastHr < 0 || writerPtr == nint.Zero)
            {
                return false;
            }

            MediaResourceTracker.OnMfObjectAcquired();

            if ((lastHr = MfMediaTypeBuilder.CreateOutputH264MediaType(width, height, fps, out outputType)) < 0
                || (lastHr = MediaFoundationInterop.SinkWriterAddStream(writerPtr, outputType, out streamIndex)) < 0
                || (lastHr = MfMediaTypeBuilder.CreateInputNv12MediaType(width, height, fps, out inputType)) < 0
                || (lastHr = MfMediaTypeBuilder.CreateEncodingParameters(quality, out encodingParams)) < 0
                || (lastHr = MediaFoundationInterop.SinkWriterSetInputMediaType(writerPtr, streamIndex, inputType, encodingParams)) < 0)
            {
                return false;
            }

            TryApplyBestEffortEncoderTuning(writerPtr, streamIndex);

            if ((lastHr = MediaFoundationInterop.SinkWriterBeginWriting(writerPtr)) < 0)
            {
                return false;
            }

            sinkWriterPtr = writerPtr;
            writerPtr = nint.Zero;
            return true;
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref encodingParams);
            ComInteropHelper.ReleaseMf(ref inputType);
            ComInteropHelper.ReleaseMf(ref outputType);
            ComInteropHelper.ReleaseMf(ref writerAttrs);
            ComInteropHelper.ReleaseMf(ref writerPtr);
        }
    }

    private static void TryApplyBestEffortEncoderTuning(nint writerPtr, uint streamIndex)
    {
        nint codecApiPtr = nint.Zero;
        try
        {
            int hr = MediaFoundationInterop.SinkWriterGetServiceForStream(
                writerPtr,
                streamIndex,
                Guid.Empty,
                MediaFoundationInterop.IidICodecApi,
                out codecApiPtr);
            if (hr < 0 || codecApiPtr == nint.Zero)
            {
                return;
            }

            MediaResourceTracker.OnMfObjectAcquired();
            // 非核心调优项严格 Best-Effort，防止 NVENC 等硬编因返回 E_INVALIDARG 中止初始化
            _ = MediaFoundationInterop.CodecApiSetUInt32(
                codecApiPtr,
                MediaFoundationInterop.CodecApiAvEncMpvDefaultBPictureCount,
                0u);
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref codecApiPtr);
        }
    }

    private static RecordingErrorCode MapInitErrorCode(int hr)
    {
        return hr switch
        {
            HResultDiskFull or HResultHandleDiskFull => RecordingErrorCode.DiskFull,
            ComInteropHelper.HResultModNotFound or ComInteropHelper.HResultNotImplemented => RecordingErrorCode.MediaFeaturePackMissing,
            _ => RecordingErrorCode.EncoderInitFailed
        };
    }

    private static RecordingOperationException CreateWriteException(string action, int hr)
    {
        RecordingErrorCode code = hr is HResultDiskFull or HResultHandleDiskFull
            ? RecordingErrorCode.DiskFull
            : RecordingErrorCode.EncoderInitFailed;
        return new RecordingOperationException(code, $"{action}（HRESULT=0x{hr:X8}）。", hr);
    }

    private static void TryDeletePartialFile(string filePath)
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
