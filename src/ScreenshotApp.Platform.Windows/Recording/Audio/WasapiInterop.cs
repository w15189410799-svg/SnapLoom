using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Platform.Windows.Recording.Audio;

/// <summary>
/// 纯 unsafe COM vtable WASAPI 互操作定义（零 NAudio / CSCore 等第三方依赖）。
/// </summary>
internal static unsafe partial class WasapiInterop
{
    public const uint CoInitMultithreaded = 0x0u;
    public const uint ClsCtxAll = 23u;

    public const int EDataFlowRender = 0;
    public const int ERoleConsole = 0;
    public const int AudClntShareModeShared = 0;

    public const uint AudClntStreamFlagsLoopback = 0x00020000u;
    public const uint AudClntBufferFlagsSilent = 0x2u;

    public const ushort WaveFormatTagPcm = 0x0001;
    public const ushort WaveFormatTagIeeeFloat = 0x0003;
    public const ushort WaveFormatTagExtensible = 0xFFFE;

    public const int HResultCoENotInitialized = unchecked((int)0x800401F0);
    public const int HResultNotFound = unchecked((int)0x80070490);
    public const int HResultAudClntSBufferEmpty = 0x08890001;
    public const int HResultAudClntEDeviceInvalidated = unchecked((int)0x88890004);
    public const int HResultAudClntEEndpointCreateFailed = unchecked((int)0x8889000F);
    public const int HResultAudClntEServiceNotRunning = unchecked((int)0x88890010);
    public const int HResultAudClntEResourcesInvalidated = unchecked((int)0x88890026);

    public static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid IidIMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    public static readonly Guid IidIMMDevice = new("D666063F-1587-4E43-81F1-B948E807363F");
    public static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");

    public static readonly Guid KsDataFormatSubtypePcm = new("00000001-0000-0010-8000-00AA00389B71");
    public static readonly Guid KsDataFormatSubtypeIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort CbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WaveFormatExtensible
    {
        public WaveFormatEx Format;
        public ushort ValidBitsPerSample;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(
        Guid* rclsid,
        nint pUnkOuter,
        uint dwClsContext,
        Guid* riid,
        out nint ppv);

    public static bool IsDeviceInvalidatedHResult(int hr)
    {
        return hr is HResultAudClntEDeviceInvalidated
            or HResultAudClntEServiceNotRunning
            or HResultAudClntEEndpointCreateFailed
            or HResultAudClntEResourcesInvalidated;
    }

    public static bool TryParseMixFormat(nint mixFormatPtr, out AudioPcmFormat format)
    {
        format = default;
        if (mixFormatPtr == nint.Zero)
        {
            return false;
        }

        WaveFormatEx* wfex = (WaveFormatEx*)mixFormatPtr;
        bool isIeeeFloat;

        if (wfex->FormatTag == WaveFormatTagIeeeFloat)
        {
            isIeeeFloat = true;
        }
        else if (wfex->FormatTag == WaveFormatTagPcm)
        {
            isIeeeFloat = false;
        }
        else if (wfex->FormatTag == WaveFormatTagExtensible && wfex->CbSize >= 22)
        {
            WaveFormatExtensible* ext = (WaveFormatExtensible*)mixFormatPtr;
            if (ext->SubFormat == KsDataFormatSubtypeIeeeFloat)
            {
                isIeeeFloat = true;
            }
            else if (ext->SubFormat == KsDataFormatSubtypePcm)
            {
                isIeeeFloat = false;
            }
            else
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (wfex->SamplesPerSec > int.MaxValue)
        {
            return false;
        }

        AudioPcmFormat parsed = new(
            SampleRate: (int)wfex->SamplesPerSec,
            Channels: wfex->Channels,
            BitsPerSample: wfex->BitsPerSample,
            IsIeeeFloat: isIeeeFloat);

        if (!parsed.IsValid)
        {
            return false;
        }

        format = parsed;
        return true;
    }

    public static int CreateDeviceEnumerator(out nint enumeratorPtr)
    {
        Guid clsid = ClsidMMDeviceEnumerator;
        Guid iid = IidIMMDeviceEnumerator;
        return CoCreateInstance(&clsid, nint.Zero, ClsCtxAll, &iid, out enumeratorPtr);
    }

    public static int DeviceEnumeratorGetDefaultAudioEndpoint(
        nint enumeratorPtr,
        int dataFlow,
        int role,
        out nint devicePtr)
    {
        nint* vtable = *(nint**)enumeratorPtr;
        delegate* unmanaged[Stdcall]<nint, int, int, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)vtable[4];
        nint ptr = nint.Zero;
        int hr = fn(enumeratorPtr, dataFlow, role, &ptr);
        devicePtr = hr >= 0 ? ptr : nint.Zero;
        return hr;
    }

    public static int DeviceActivate(nint devicePtr, Guid iid, uint clsCtx, out nint interfacePtr)
    {
        nint* vtable = *(nint**)devicePtr;
        delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)vtable[3];
        nint ptr = nint.Zero;
        int hr = fn(devicePtr, &iid, clsCtx, nint.Zero, &ptr);
        interfacePtr = hr >= 0 ? ptr : nint.Zero;
        return hr;
    }

    public static int AudioClientInitialize(
        nint audioClientPtr,
        int shareMode,
        uint streamFlags,
        long hnsBufferDuration,
        long hnsPeriodicity,
        nint waveFormatPtr)
    {
        nint* vtable = *(nint**)audioClientPtr;
        delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, Guid*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, Guid*, int>)vtable[3];
        return fn(audioClientPtr, shareMode, streamFlags, hnsBufferDuration, hnsPeriodicity, waveFormatPtr, null);
    }

    public static int AudioClientGetBufferSize(nint audioClientPtr, out uint numBufferFrames)
    {
        nint* vtable = *(nint**)audioClientPtr;
        delegate* unmanaged[Stdcall]<nint, uint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint*, int>)vtable[4];
        uint frames = 0;
        int hr = fn(audioClientPtr, &frames);
        numBufferFrames = frames;
        return hr;
    }

    public static int AudioClientGetMixFormat(nint audioClientPtr, out nint mixFormatPtr)
    {
        nint* vtable = *(nint**)audioClientPtr;
        delegate* unmanaged[Stdcall]<nint, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtable[8];
        nint ptr = nint.Zero;
        int hr = fn(audioClientPtr, &ptr);
        mixFormatPtr = hr >= 0 ? ptr : nint.Zero;
        return hr;
    }

    public static int AudioClientStart(nint audioClientPtr)
    {
        nint* vtable = *(nint**)audioClientPtr;
        delegate* unmanaged[Stdcall]<nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int>)vtable[10];
        return fn(audioClientPtr);
    }

    public static int AudioClientStop(nint audioClientPtr)
    {
        nint* vtable = *(nint**)audioClientPtr;
        delegate* unmanaged[Stdcall]<nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int>)vtable[11];
        return fn(audioClientPtr);
    }

    public static int AudioClientReset(nint audioClientPtr)
    {
        nint* vtable = *(nint**)audioClientPtr;
        delegate* unmanaged[Stdcall]<nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int>)vtable[12];
        return fn(audioClientPtr);
    }

    public static int AudioClientGetService(nint audioClientPtr, Guid iid, out nint servicePtr)
    {
        nint* vtable = *(nint**)audioClientPtr;
        delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtable[14];
        nint ptr = nint.Zero;
        int hr = fn(audioClientPtr, &iid, &ptr);
        servicePtr = hr >= 0 ? ptr : nint.Zero;
        return hr;
    }

    public static int CaptureClientGetBuffer(
        nint captureClientPtr,
        out byte* dataPtr,
        out uint numFramesToRead,
        out uint flags)
    {
        nint* vtable = *(nint**)captureClientPtr;
        delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int>)vtable[3];
        byte* data = null;
        uint frames = 0;
        uint dwFlags = 0;
        ulong devicePos = 0;
        ulong qpcPos = 0;
        int hr = fn(captureClientPtr, &data, &frames, &dwFlags, &devicePos, &qpcPos);
        dataPtr = data;
        numFramesToRead = frames;
        flags = dwFlags;
        return hr;
    }

    public static int CaptureClientReleaseBuffer(nint captureClientPtr, uint numFramesRead)
    {
        nint* vtable = *(nint**)captureClientPtr;
        delegate* unmanaged[Stdcall]<nint, uint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint, int>)vtable[4];
        return fn(captureClientPtr, numFramesRead);
    }

    public static int CaptureClientGetNextPacketSize(nint captureClientPtr, out uint numFramesInNextPacket)
    {
        nint* vtable = *(nint**)captureClientPtr;
        delegate* unmanaged[Stdcall]<nint, uint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint*, int>)vtable[5];
        uint frames = 0;
        int hr = fn(captureClientPtr, &frames);
        numFramesInNextPacket = frames;
        return hr;
    }
}
