using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// MediaFoundation IMFSinkWriter 样本写入与错误映射共享辅助（零第三方依赖）。
/// </summary>
internal static unsafe class MfSampleWriterHelper
{
    private const int HResultDiskFull = unchecked((int)0x80070070);
    private const int HResultHandleDiskFull = unchecked((int)0x80070027);

    public static void WriteBytesSample(
        nint sinkWriterPtr,
        uint streamIndex,
        ReadOnlySpan<byte> payload,
        long sampleTimeHns,
        long sampleDurationHns,
        string writeErrorAction)
    {
        nint bufferPtr = nint.Zero;
        nint samplePtr = nint.Zero;

        try
        {
            int hr = MediaFoundationInterop.MFCreateMemoryBuffer((uint)payload.Length, out bufferPtr);
            if (hr < 0 || bufferPtr == nint.Zero)
            {
                throw CreateWriteException("创建 IMFMediaBuffer 失败", hr);
            }

            MediaResourceTracker.OnMfObjectAcquired();

            hr = MediaFoundationInterop.BufferLock(bufferPtr, out byte* destPtr, out uint maxLength, out _);
            if (hr < 0 || destPtr is null || maxLength < (uint)payload.Length)
            {
                throw CreateWriteException("锁定 IMFMediaBuffer 失败", hr);
            }

            try
            {
                payload.CopyTo(new Span<byte>(destPtr, payload.Length));
            }
            finally
            {
                _ = MediaFoundationInterop.BufferUnlock(bufferPtr);
            }

            hr = MediaFoundationInterop.BufferSetCurrentLength(bufferPtr, (uint)payload.Length);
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
                || (hr = MediaFoundationInterop.SinkWriterWriteSample(sinkWriterPtr, streamIndex, samplePtr)) < 0)
            {
                throw CreateWriteException(writeErrorAction, hr);
            }
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref samplePtr);
            ComInteropHelper.ReleaseMf(ref bufferPtr);
        }
    }

    public static RecordingErrorCode MapInitErrorCode(int hr)
    {
        return hr switch
        {
            HResultDiskFull or HResultHandleDiskFull => RecordingErrorCode.DiskFull,
            ComInteropHelper.HResultModNotFound or ComInteropHelper.HResultNotImplemented => RecordingErrorCode.MediaFeaturePackMissing,
            _ => RecordingErrorCode.EncoderInitFailed
        };
    }

    public static RecordingOperationException CreateWriteException(string action, int hr)
    {
        RecordingErrorCode code = hr is HResultDiskFull or HResultHandleDiskFull
            ? RecordingErrorCode.DiskFull
            : RecordingErrorCode.EncoderInitFailed;
        return new RecordingOperationException(code, $"{action}（HRESULT=0x{hr:X8}）。", hr);
    }

    public static void TryDeletePartialFile(string filePath)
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
