using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// MediaFoundation 媒体类型与编码属性构造器：
/// - 输出 H.264 + 输入 NV12 双端显式写入 BT.709 四元色彩标签；
/// - 将 Quality 码率控制与质量值提前打包为 pEncodingParameters 传入 SetInputMediaType。
/// </summary>
internal static class MfMediaTypeBuilder
{
    public static int CreateSinkWriterAttributes(bool enableHardware, out nint attributesPtr)
    {
        attributesPtr = nint.Zero;
        int hr = MediaFoundationInterop.MFCreateAttributes(out nint ptr, 3);
        if (hr < 0 || ptr == nint.Zero)
        {
            return hr < 0 ? hr : ComInteropHelper.HResultInvalidArg;
        }

        MediaResourceTracker.OnMfObjectAcquired();
        try
        {
            hr = MediaFoundationInterop.AttributesSetUInt32(
                ptr,
                MediaFoundationInterop.MfReadWriteEnableHardwareTransforms,
                enableHardware ? 1u : 0u);
            if (hr < 0)
            {
                return hr;
            }

            hr = MediaFoundationInterop.AttributesSetGuid(
                ptr,
                MediaFoundationInterop.MfTranscodeContainerType,
                MediaFoundationInterop.MfTranscodeContainerTypeMpeg4);
            if (hr < 0)
            {
                return hr;
            }

            // 禁用 SinkWriter 内部人为限速（Best-Effort）
            _ = MediaFoundationInterop.AttributesSetUInt32(
                ptr,
                MediaFoundationInterop.MfSinkWriterDisableThrottling,
                1u);

            attributesPtr = ptr;
            ptr = nint.Zero;
            return ComInteropHelper.HResultOk;
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref ptr);
        }
    }

    public static int CreateOutputH264MediaType(int width, int height, int fps, out nint mediaTypePtr)
    {
        mediaTypePtr = nint.Zero;
        int hr = MediaFoundationInterop.MFCreateMediaType(out nint ptr);
        if (hr < 0 || ptr == nint.Zero)
        {
            return hr < 0 ? hr : ComInteropHelper.HResultInvalidArg;
        }

        MediaResourceTracker.OnMfObjectAcquired();
        try
        {
            if ((hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtMajorType, MediaFoundationInterop.MfMediaTypeVideo)) < 0
                || (hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtSubtype, MediaFoundationInterop.MfVideoFormatH264)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAvgBitrate, EstimateNominalBitrate(width, height, fps))) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtInterlaceMode, MediaFoundationInterop.MfVideoInterlaceProgressive)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt64(ptr, MediaFoundationInterop.MfMtFrameSize, MediaFoundationInterop.PackTwoUInt32((uint)width, (uint)height))) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt64(ptr, MediaFoundationInterop.MfMtFrameRate, MediaFoundationInterop.PackTwoUInt32((uint)fps, 1u))) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt64(ptr, MediaFoundationInterop.MfMtPixelAspectRatio, MediaFoundationInterop.PackTwoUInt32(1u, 1u))) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtMpeg2Profile, MediaFoundationInterop.AvEncH264VProfileBase)) < 0
                || (hr = ApplyBt709ColorAttributes(ptr)) < 0)
            {
                return hr;
            }

            mediaTypePtr = ptr;
            ptr = nint.Zero;
            return ComInteropHelper.HResultOk;
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref ptr);
        }
    }

    public static int CreateInputNv12MediaType(int width, int height, int fps, out nint mediaTypePtr)
    {
        mediaTypePtr = nint.Zero;
        int hr = MediaFoundationInterop.MFCreateMediaType(out nint ptr);
        if (hr < 0 || ptr == nint.Zero)
        {
            return hr < 0 ? hr : ComInteropHelper.HResultInvalidArg;
        }

        MediaResourceTracker.OnMfObjectAcquired();
        try
        {
            if ((hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtMajorType, MediaFoundationInterop.MfMediaTypeVideo)) < 0
                || (hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtSubtype, MediaFoundationInterop.MfVideoFormatNv12)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtInterlaceMode, MediaFoundationInterop.MfVideoInterlaceProgressive)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt64(ptr, MediaFoundationInterop.MfMtFrameSize, MediaFoundationInterop.PackTwoUInt32((uint)width, (uint)height))) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt64(ptr, MediaFoundationInterop.MfMtFrameRate, MediaFoundationInterop.PackTwoUInt32((uint)fps, 1u))) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt64(ptr, MediaFoundationInterop.MfMtPixelAspectRatio, MediaFoundationInterop.PackTwoUInt32(1u, 1u))) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtDefaultStride, (uint)width)) < 0
                || (hr = ApplyBt709ColorAttributes(ptr)) < 0)
            {
                return hr;
            }

            mediaTypePtr = ptr;
            ptr = nint.Zero;
            return ComInteropHelper.HResultOk;
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref ptr);
        }
    }

    public static int CreateEncodingParameters(int quality, out nint attributesPtr)
    {
        attributesPtr = nint.Zero;
        int hr = MediaFoundationInterop.MFCreateAttributes(out nint ptr, 2);
        if (hr < 0 || ptr == nint.Zero)
        {
            return hr < 0 ? hr : ComInteropHelper.HResultInvalidArg;
        }

        MediaResourceTracker.OnMfObjectAcquired();
        try
        {
            uint clampedQuality = (uint)Math.Clamp(quality, 1, 100);
            if ((hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.CodecApiAvEncCommonRateControlMode, MediaFoundationInterop.AvEncCommonRateControlModeQuality)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.CodecApiAvEncCommonQuality, clampedQuality)) < 0)
            {
                return hr;
            }

            attributesPtr = ptr;
            ptr = nint.Zero;
            return ComInteropHelper.HResultOk;
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref ptr);
        }
    }

    public static int CreateAacOutputMediaType(int bitrateBytesPerSecond, out nint mediaTypePtr)
    {
        mediaTypePtr = nint.Zero;
        int hr = MediaFoundationInterop.MFCreateMediaType(out nint ptr);
        if (hr < 0 || ptr == nint.Zero)
        {
            return hr < 0 ? hr : ComInteropHelper.HResultInvalidArg;
        }

        MediaResourceTracker.OnMfObjectAcquired();
        try
        {
            uint normalizedBitrate = (uint)AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(bitrateBytesPerSecond);
            if ((hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtMajorType, MediaFoundationInterop.MfMediaTypeAudio)) < 0
                || (hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtSubtype, MediaFoundationInterop.MfAudioFormatAac)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioBitsPerSample, (uint)AudioEncodingSpec.StandardBitsPerSample)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioSamplesPerSecond, (uint)AudioEncodingSpec.StandardSampleRate)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioNumChannels, (uint)AudioEncodingSpec.StandardChannels)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioAvgBytesPerSecond, normalizedBitrate)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAacPayloadType, MediaFoundationInterop.MfAacPayloadTypeRaw)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAacAudioProfileLevelIndication, MediaFoundationInterop.MfAacProfileLevelIndicationLcL2)) < 0)
            {
                return hr;
            }

            mediaTypePtr = ptr;
            ptr = nint.Zero;
            return ComInteropHelper.HResultOk;
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref ptr);
        }
    }

    public static int CreatePcm16AudioInputMediaType(out nint mediaTypePtr)
    {
        mediaTypePtr = nint.Zero;
        int hr = MediaFoundationInterop.MFCreateMediaType(out nint ptr);
        if (hr < 0 || ptr == nint.Zero)
        {
            return hr < 0 ? hr : ComInteropHelper.HResultInvalidArg;
        }

        MediaResourceTracker.OnMfObjectAcquired();
        try
        {
            if ((hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtMajorType, MediaFoundationInterop.MfMediaTypeAudio)) < 0
                || (hr = MediaFoundationInterop.AttributesSetGuid(ptr, MediaFoundationInterop.MfMtSubtype, MediaFoundationInterop.MfAudioFormatPcm)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioBitsPerSample, (uint)AudioEncodingSpec.StandardBitsPerSample)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioSamplesPerSecond, (uint)AudioEncodingSpec.StandardSampleRate)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioNumChannels, (uint)AudioEncodingSpec.StandardChannels)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioBlockAlignment, (uint)AudioEncodingSpec.StandardBytesPerFrame)) < 0
                || (hr = MediaFoundationInterop.AttributesSetUInt32(ptr, MediaFoundationInterop.MfMtAudioAvgBytesPerSecond, (uint)AudioEncodingSpec.StandardBytesPerSecond)) < 0)
            {
                return hr;
            }

            mediaTypePtr = ptr;
            ptr = nint.Zero;
            return ComInteropHelper.HResultOk;
        }
        finally
        {
            ComInteropHelper.ReleaseMf(ref ptr);
        }
    }

    private static int ApplyBt709ColorAttributes(nint mediaTypePtr)
    {
        int hr;
        if ((hr = MediaFoundationInterop.AttributesSetUInt32(mediaTypePtr, MediaFoundationInterop.MfMtYuvMatrix, MediaFoundationInterop.MfVideoTransferMatrixBt709)) < 0
            || (hr = MediaFoundationInterop.AttributesSetUInt32(mediaTypePtr, MediaFoundationInterop.MfMtVideoPrimaries, MediaFoundationInterop.MfVideoPrimariesBt709)) < 0
            || (hr = MediaFoundationInterop.AttributesSetUInt32(mediaTypePtr, MediaFoundationInterop.MfMtTransferFunction, MediaFoundationInterop.MfVideoTransFunc709)) < 0
            || (hr = MediaFoundationInterop.AttributesSetUInt32(mediaTypePtr, MediaFoundationInterop.MfMtVideoNominalRange, MediaFoundationInterop.MfNominalRange16To235)) < 0)
        {
            return hr;
        }

        return ComInteropHelper.HResultOk;
    }

    private static uint EstimateNominalBitrate(int width, int height, int fps)
    {
        long estimated = ((long)width * height * fps) / 4;
        return (uint)Math.Clamp(estimated, 1_000_000L, 40_000_000L);
    }
}
