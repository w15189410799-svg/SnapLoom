using System.Runtime.InteropServices;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 原生 MediaFoundation P/Invoke、GUID 常量与纯 vtable COM 调用封装（零第三方 NuGet）。
/// </summary>
internal static unsafe partial class MediaFoundationInterop
{
    public const uint MfVersion = 0x00020070u;
    public const uint MfStartupNoSocket = 0x00000001u;

    public const uint MftEnumFlagSyncMft = 0x00000001u;
    public const uint MftEnumFlagAsyncMft = 0x00000002u;
    public const uint MftEnumFlagHardware = 0x00000004u;
    public const uint MftEnumFlagLocalMft = 0x00000010u;
    public const uint MftEnumFlagSortAndFilter = 0x00000040u;

    public const uint MfVideoInterlaceProgressive = 2u;
    public const uint MfVideoTransferMatrixBt709 = 1u;
    public const uint MfVideoPrimariesBt709 = 2u;
    public const uint MfVideoTransFunc709 = 5u;
    public const uint MfNominalRange16To235 = 2u;

    public const uint AvEncCommonRateControlModeQuality = 3u;
    public const uint AvEncH264VProfileBase = 66u;
    public const uint MfAacPayloadTypeRaw = 0u;
    public const uint MfAacProfileLevelIndicationLcL2 = 0x29u;

    public static readonly Guid MftCategoryVideoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid MftCategoryAudioEncoder = new("91c64bd0-f91e-4d8c-9276-db248279d975");

    public static readonly Guid MfMediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid MfMediaTypeAudio = new("73647561-0000-0010-8000-00aa00389b71");
    public static readonly Guid MfVideoFormatNv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    public static readonly Guid MfVideoFormatH264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid MfAudioFormatPcm = new("00000001-0000-0010-8000-00aa00389b71");
    public static readonly Guid MfAudioFormatAac = new("00001610-0000-0010-8000-00aa00389b71");

    public static readonly Guid MfMtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MfMtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MfMtAudioNumChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid MfMtAudioSamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid MfMtAudioAvgBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    public static readonly Guid MfMtAudioBlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    public static readonly Guid MfMtAudioBitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    public static readonly Guid MfMtAacPayloadType = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188");
    public static readonly Guid MfMtAacAudioProfileLevelIndication = new("7632f0e6-9538-4d61-acda-ea29c8c14456");
    public static readonly Guid MfMtFrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MfMtFrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MfMtInterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MfMtAvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MfMtPixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39b34");
    public static readonly Guid MfMtDefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MfMtMpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");

    public static readonly Guid MfMtYuvMatrix = new("65df2370-c773-4c33-aa64-843e068efb0c");
    public static readonly Guid MfMtVideoPrimaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    public static readonly Guid MfMtTransferFunction = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    public static readonly Guid MfMtVideoNominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");

    public static readonly Guid MfReadWriteEnableHardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0");
    public static readonly Guid MfSinkWriterDisableThrottling = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
    public static readonly Guid MfTranscodeContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    public static readonly Guid MfTranscodeContainerTypeMpeg4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");

    public static readonly Guid CodecApiAvEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid CodecApiAvEncCommonQuality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");
    public static readonly Guid CodecApiAvEncMpvDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid IidICodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    [StructLayout(LayoutKind.Sequential)]
    public struct MftRegisterTypeInfo
    {
        public Guid MajorType;
        public Guid Subtype;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VariantUInt32
    {
        public ushort Vt;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public nint Data1;
        public nint Data2;
    }

    public static ulong PackTwoUInt32(uint high, uint low)
    {
        return ((ulong)high << 32) | low;
    }

    [LibraryImport("mfplat.dll")]
    public static partial int MFStartup(uint version, uint dwFlags);

    [LibraryImport("mfplat.dll")]
    public static partial int MFShutdown();

    [LibraryImport("mfplat.dll")]
    public static partial int MFTEnumEx(
        Guid guidCategory,
        uint flags,
        MftRegisterTypeInfo* pInputType,
        MftRegisterTypeInfo* pOutputType,
        nint** pppMftActivate,
        uint* pcMftActivate);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateAttributes(out nint ppMfAttributes, uint cInitialSize);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateMediaType(out nint ppMfType);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateSample(out nint ppIMfSample);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateMemoryBuffer(uint cbMaxLength, out nint ppBuffer);

    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MFCreateSinkWriterFromURL(
        string? pwszOutputUrl,
        nint pByteStream,
        nint pAttributes,
        out nint ppSinkWriter);

    public static int AttributesSetUInt32(nint attributesPtr, Guid key, uint value)
    {
        nint* vtable = *(nint**)attributesPtr;
        delegate* unmanaged[Stdcall]<nint, Guid*, uint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)vtable[21];
        return fn(attributesPtr, &key, value);
    }

    public static int AttributesSetUInt64(nint attributesPtr, Guid key, ulong value)
    {
        nint* vtable = *(nint**)attributesPtr;
        delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int> fn =
            (delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)vtable[22];
        return fn(attributesPtr, &key, value);
    }

    public static int AttributesSetGuid(nint attributesPtr, Guid key, Guid value)
    {
        nint* vtable = *(nint**)attributesPtr;
        delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)vtable[24];
        return fn(attributesPtr, &key, &value);
    }

    public static int SinkWriterAddStream(nint writerPtr, nint targetMediaTypePtr, out uint streamIndex)
    {
        nint* vtable = *(nint**)writerPtr;
        delegate* unmanaged[Stdcall]<nint, nint, uint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)vtable[3];
        uint index = 0;
        int hr = fn(writerPtr, targetMediaTypePtr, &index);
        streamIndex = index;
        return hr;
    }

    public static int SinkWriterSetInputMediaType(
        nint writerPtr,
        uint streamIndex,
        nint inputMediaTypePtr,
        nint encodingParametersPtr)
    {
        nint* vtable = *(nint**)writerPtr;
        delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)vtable[4];
        return fn(writerPtr, streamIndex, inputMediaTypePtr, encodingParametersPtr);
    }

    public static int SinkWriterBeginWriting(nint writerPtr)
    {
        nint* vtable = *(nint**)writerPtr;
        delegate* unmanaged[Stdcall]<nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int>)vtable[5];
        return fn(writerPtr);
    }

    public static int SinkWriterWriteSample(nint writerPtr, uint streamIndex, nint samplePtr)
    {
        nint* vtable = *(nint**)writerPtr;
        delegate* unmanaged[Stdcall]<nint, uint, nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint, nint, int>)vtable[6];
        return fn(writerPtr, streamIndex, samplePtr);
    }

    public static int SinkWriterFinalize(nint writerPtr)
    {
        nint* vtable = *(nint**)writerPtr;
        delegate* unmanaged[Stdcall]<nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int>)vtable[11];
        return fn(writerPtr);
    }

    public static int SinkWriterGetServiceForStream(
        nint writerPtr,
        uint streamIndex,
        Guid serviceGuid,
        Guid riid,
        out nint servicePtr)
    {
        nint* vtable = *(nint**)writerPtr;
        delegate* unmanaged[Stdcall]<nint, uint, Guid*, Guid*, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint, Guid*, Guid*, nint*, int>)vtable[12];
        nint ptr = nint.Zero;
        int hr = fn(writerPtr, streamIndex, &serviceGuid, &riid, &ptr);
        servicePtr = hr >= 0 ? ptr : nint.Zero;
        return hr;
    }

    public static int SampleSetSampleTime(nint samplePtr, long hnsSampleTime)
    {
        nint* vtable = *(nint**)samplePtr;
        delegate* unmanaged[Stdcall]<nint, long, int> fn =
            (delegate* unmanaged[Stdcall]<nint, long, int>)vtable[36];
        return fn(samplePtr, hnsSampleTime);
    }

    public static int SampleSetSampleDuration(nint samplePtr, long hnsSampleDuration)
    {
        nint* vtable = *(nint**)samplePtr;
        delegate* unmanaged[Stdcall]<nint, long, int> fn =
            (delegate* unmanaged[Stdcall]<nint, long, int>)vtable[38];
        return fn(samplePtr, hnsSampleDuration);
    }

    public static int SampleAddBuffer(nint samplePtr, nint bufferPtr)
    {
        nint* vtable = *(nint**)samplePtr;
        delegate* unmanaged[Stdcall]<nint, nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, int>)vtable[42];
        return fn(samplePtr, bufferPtr);
    }

    public static int BufferLock(nint bufferPtr, out byte* dataPtr, out uint maxLength, out uint currentLength)
    {
        nint* vtable = *(nint**)bufferPtr;
        delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)vtable[3];
        byte* data = null;
        uint maxLen = 0;
        uint curLen = 0;
        int hr = fn(bufferPtr, &data, &maxLen, &curLen);
        dataPtr = data;
        maxLength = maxLen;
        currentLength = curLen;
        return hr;
    }

    public static int BufferUnlock(nint bufferPtr)
    {
        nint* vtable = *(nint**)bufferPtr;
        delegate* unmanaged[Stdcall]<nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int>)vtable[4];
        return fn(bufferPtr);
    }

    public static int BufferSetCurrentLength(nint bufferPtr, uint currentLength)
    {
        nint* vtable = *(nint**)bufferPtr;
        delegate* unmanaged[Stdcall]<nint, uint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint, int>)vtable[6];
        return fn(bufferPtr, currentLength);
    }

    public static int CodecApiSetUInt32(nint codecApiPtr, Guid apiKey, uint value)
    {
        nint* vtable = *(nint**)codecApiPtr;
        delegate* unmanaged[Stdcall]<nint, Guid*, VariantUInt32*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, Guid*, VariantUInt32*, int>)vtable[9];
        VariantUInt32 variant = new()
        {
            Vt = 19, // VT_UI4
            Data1 = (nint)value
        };
        return fn(codecApiPtr, &apiKey, &variant);
    }
}
