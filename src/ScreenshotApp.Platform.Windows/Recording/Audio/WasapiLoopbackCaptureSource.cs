using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording.Audio;

/// <summary>
/// 纯 COM vtable WASAPI 单路系统内录（Loopback）采集源：
/// - 仅以 eRender + eConsole + AUDCLNT_STREAMFLAGS_LOOPBACK 共享模式初始化，绝不创建 Silent Render Client；
/// - StartAndDrainPreRoll() 启动后立即排空任何已积压预缓冲，消除 ~90ms pre-roll 偏移；
/// - 遇 AUDCLNT_BUFFERFLAGS_SILENT 严禁解引用 ppData；
/// - 遇设备热插拔失效（0x88890004 / 0x88890010 / 0x8889000F）立即反序释放归零并允许按需重连。
/// </summary>
public sealed unsafe class WasapiLoopbackCaptureSource : ISystemAudioCaptureSource
{
    public const long DefaultBufferDurationHns = 1_000_000L; // 100ms
    private const int MaxPreRollDrainIterations = 128;

    private readonly object _gate = new();
    private readonly long _bufferDurationHns;

    private nint _device;
    private nint _audioClient;
    private nint _captureClient;
    private AudioPcmFormat _format;
    private int _bufferFrameCount;
    private bool _started;
    private bool _isDeviceInvalidated;
    private int _coInitThreadId = -1;
    private bool _disposed;

    public WasapiLoopbackCaptureSource(long bufferDurationHns = DefaultBufferDurationHns)
    {
        if (bufferDurationHns <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferDurationHns), bufferDurationHns, "WASAPI 缓冲时长必须大于 0。");
        }

        _bufferDurationHns = bufferDurationHns;

        if (!TryInitializeDefaultEndpoint(out int hr, out string? error))
        {
            Dispose();
            RecordingErrorCode code = hr == WasapiInterop.HResultNotFound
                ? RecordingErrorCode.AudioDeviceUnavailable
                : RecordingErrorCode.EncoderInitFailed;
            throw new RecordingOperationException(
                code,
                error ?? $"WASAPI Loopback 初始化失败（HRESULT=0x{hr:X8}）。",
                hr);
        }
    }

    private WasapiLoopbackCaptureSource(long bufferDurationHns, bool deferThrow)
    {
        _ = deferThrow;
        _bufferDurationHns = bufferDurationHns;
    }

    public AudioPcmFormat Format
    {
        get
        {
            lock (_gate)
            {
                return _format;
            }
        }
    }

    public int BufferFrameCount
    {
        get
        {
            lock (_gate)
            {
                return _bufferFrameCount;
            }
        }
    }

    public int RecommendedPacketBufferBytes
    {
        get
        {
            lock (_gate)
            {
                int frames = Math.Max(_bufferFrameCount, _format.SampleRate / 10);
                return Math.Max(4096, frames * Math.Max(1, _format.BytesPerFrame));
            }
        }
    }

    public bool IsDeviceInvalidated
    {
        get
        {
            lock (_gate)
            {
                return _isDeviceInvalidated;
            }
        }
    }

    public static bool TryCreate(
        out WasapiLoopbackCaptureSource? source,
        out int hResult,
        out string? errorMessage,
        long bufferDurationHns = DefaultBufferDurationHns)
    {
        source = null;
        if (bufferDurationHns <= 0)
        {
            hResult = ComInteropHelper.HResultInvalidArg;
            errorMessage = "WASAPI 缓冲时长必须大于 0。";
            return false;
        }

        WasapiLoopbackCaptureSource candidate = new(bufferDurationHns, deferThrow: true);
        if (candidate.TryInitializeDefaultEndpoint(out hResult, out errorMessage))
        {
            source = candidate;
            return true;
        }

        candidate.Dispose();
        return false;
    }

    public void StartAndDrainPreRoll()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isDeviceInvalidated || _audioClient == nint.Zero || _captureClient == nint.Zero)
            {
                return;
            }

            if (!TryStartAndDrainPreRollLocked(out int startHr)
                && startHr < 0
                && !WasapiInterop.IsDeviceInvalidatedHResult(startHr))
            {
                throw new RecordingOperationException(
                    RecordingErrorCode.EncoderInitFailed,
                    $"IAudioClient::Start 失败（HRESULT=0x{startHr:X8}）。",
                    startHr);
            }
        }
    }

    public bool TryReadPacket(
        Span<byte> destination,
        out int bytesRead,
        out int framesRead,
        out bool isSilent,
        out bool deviceInvalidated)
    {
        bytesRead = 0;
        framesRead = 0;
        isSilent = false;
        deviceInvalidated = false;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isDeviceInvalidated || _captureClient == nint.Zero)
            {
                deviceInvalidated = true;
                return false;
            }

            int hr = WasapiInterop.CaptureClientGetNextPacketSize(_captureClient, out uint nextPacketFrames);
            if (WasapiInterop.IsDeviceInvalidatedHResult(hr))
            {
                InvalidateAndReleaseLocked();
                deviceInvalidated = true;
                return false;
            }

            if (hr < 0 || nextPacketFrames == 0)
            {
                return false;
            }

            hr = WasapiInterop.CaptureClientGetBuffer(
                _captureClient,
                out byte* dataPtr,
                out uint numFramesToRead,
                out uint flags);

            if (WasapiInterop.IsDeviceInvalidatedHResult(hr))
            {
                InvalidateAndReleaseLocked();
                deviceInvalidated = true;
                return false;
            }

            if (hr == WasapiInterop.HResultAudClntSBufferEmpty || hr < 0)
            {
                return false;
            }

            uint framesToRelease = numFramesToRead;
            bool shouldThrowBufferTooSmall = false;
            long requiredBytes = 0;
            bool hasPacket = false;

            try
            {
                if (numFramesToRead == 0)
                {
                    return false;
                }

                if ((flags & WasapiInterop.AudClntBufferFlagsSilent) != 0 || dataPtr is null)
                {
                    // 严禁读取 ppData 内存：系统标记静音时直接释放包并上报静音帧数
                    isSilent = true;
                    framesRead = (int)numFramesToRead;
                    hasPacket = true;
                }
                else
                {
                    requiredBytes = (long)numFramesToRead * _format.BytesPerFrame;
                    if (requiredBytes > destination.Length)
                    {
                        framesToRelease = 0;
                        shouldThrowBufferTooSmall = true;
                    }
                    else
                    {
                        new ReadOnlySpan<byte>(dataPtr, (int)requiredBytes).CopyTo(destination);
                        bytesRead = (int)requiredBytes;
                        framesRead = (int)numFramesToRead;
                        hasPacket = true;
                    }
                }
            }
            finally
            {
                int releaseHr = WasapiInterop.CaptureClientReleaseBuffer(_captureClient, framesToRelease);
                if (WasapiInterop.IsDeviceInvalidatedHResult(releaseHr))
                {
                    InvalidateAndReleaseLocked();
                    deviceInvalidated = true;
                }
            }

            if (shouldThrowBufferTooSmall)
            {
                throw new ArgumentException(
                    $"WASAPI 目标接收缓冲不足：需要至少 {requiredBytes} 字节，实际 {destination.Length}。",
                    nameof(destination));
            }

            return hasPacket;
        }
    }

    public bool TryReconnectDefaultRenderDevice()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            ReleasePipelineHandlesLocked();
            if (!TryInitializeDefaultEndpoint(out _, out _))
            {
                _isDeviceInvalidated = true;
                ReleasePipelineHandlesLocked();
                return false;
            }

            return TryStartAndDrainPreRollLocked(out _);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleasePipelineHandlesLocked();

            if (_coInitThreadId == Environment.CurrentManagedThreadId)
            {
                _coInitThreadId = -1;
                WasapiInterop.CoUninitialize();
            }
        }
    }

    private bool TryStartAndDrainPreRollLocked(out int startHr)
    {
        startHr = ComInteropHelper.HResultOk;
        if (!_started)
        {
            startHr = WasapiInterop.AudioClientStart(_audioClient);
            if (startHr < 0)
            {
                InvalidateAndReleaseLocked();
                return false;
            }

            _started = true;
        }

        for (int i = 0; i < MaxPreRollDrainIterations; i++)
        {
            int nextHr = WasapiInterop.CaptureClientGetNextPacketSize(_captureClient, out uint packetFrames);
            if (WasapiInterop.IsDeviceInvalidatedHResult(nextHr))
            {
                startHr = nextHr;
                InvalidateAndReleaseLocked();
                return false;
            }

            if (nextHr < 0 || packetFrames == 0)
            {
                return true;
            }

            int getHr = WasapiInterop.CaptureClientGetBuffer(
                _captureClient,
                out _,
                out uint framesToRead,
                out _);

            if (WasapiInterop.IsDeviceInvalidatedHResult(getHr))
            {
                startHr = getHr;
                InvalidateAndReleaseLocked();
                return false;
            }

            if (getHr == WasapiInterop.HResultAudClntSBufferEmpty || getHr < 0)
            {
                return true;
            }

            int releaseHr = WasapiInterop.CaptureClientReleaseBuffer(_captureClient, framesToRead);
            if (WasapiInterop.IsDeviceInvalidatedHResult(releaseHr))
            {
                startHr = releaseHr;
                InvalidateAndReleaseLocked();
                return false;
            }

            if (framesToRead == 0)
            {
                return true;
            }
        }

        return !_isDeviceInvalidated && _captureClient != nint.Zero;
    }

    private bool TryInitializeDefaultEndpoint(out int hr, out string? errorMessage)
    {
        errorMessage = null;
        nint enumerator = nint.Zero;
        nint device = nint.Zero;
        nint audioClient = nint.Zero;
        nint captureClient = nint.Zero;
        nint mixFormatPtr = nint.Zero;

        try
        {
            hr = CreateDeviceEnumeratorWithComFallback(out enumerator);
            if (hr < 0 || enumerator == nint.Zero)
            {
                errorMessage = $"创建 IMMDeviceEnumerator 失败（HRESULT=0x{hr:X8}）。";
                return false;
            }

            MediaResourceTracker.OnWasapiObjectAcquired();

            hr = WasapiInterop.DeviceEnumeratorGetDefaultAudioEndpoint(
                enumerator,
                WasapiInterop.EDataFlowRender,
                WasapiInterop.ERoleConsole,
                out device);
            if (hr < 0 || device == nint.Zero)
            {
                errorMessage = hr == WasapiInterop.HResultNotFound
                    ? "未检测到可用的系统默认音频播放设备。"
                    : $"获取默认音频播放设备失败（HRESULT=0x{hr:X8}）。";
                return false;
            }

            MediaResourceTracker.OnWasapiObjectAcquired();

            hr = WasapiInterop.DeviceActivate(
                device,
                WasapiInterop.IidIAudioClient,
                WasapiInterop.ClsCtxAll,
                out audioClient);
            if (hr < 0 || audioClient == nint.Zero)
            {
                errorMessage = $"激活 IAudioClient 失败（HRESULT=0x{hr:X8}）。";
                return false;
            }

            MediaResourceTracker.OnWasapiObjectAcquired();

            hr = WasapiInterop.AudioClientGetMixFormat(audioClient, out mixFormatPtr);
            if (hr < 0 || mixFormatPtr == nint.Zero)
            {
                errorMessage = $"读取设备混音格式 GetMixFormat 失败（HRESULT=0x{hr:X8}）。";
                return false;
            }

            if (!WasapiInterop.TryParseMixFormat(mixFormatPtr, out AudioPcmFormat parsedFormat))
            {
                hr = ComInteropHelper.HResultInvalidArg;
                errorMessage = "当前默认音频设备返回了不受支持的 WASAPI 混音格式。";
                return false;
            }

            hr = WasapiInterop.AudioClientInitialize(
                audioClient,
                WasapiInterop.AudClntShareModeShared,
                WasapiInterop.AudClntStreamFlagsLoopback,
                _bufferDurationHns,
                hnsPeriodicity: 0,
                mixFormatPtr);
            if (hr < 0)
            {
                errorMessage = $"IAudioClient::Initialize(Loopback) 失败（HRESULT=0x{hr:X8}）。";
                return false;
            }

            hr = WasapiInterop.AudioClientGetBufferSize(audioClient, out uint bufferFrames);
            if (hr < 0)
            {
                errorMessage = $"IAudioClient::GetBufferSize 失败（HRESULT=0x{hr:X8}）。";
                return false;
            }

            hr = WasapiInterop.AudioClientGetService(
                audioClient,
                WasapiInterop.IidIAudioCaptureClient,
                out captureClient);
            if (hr < 0 || captureClient == nint.Zero)
            {
                errorMessage = $"获取 IAudioCaptureClient 失败（HRESULT=0x{hr:X8}）。";
                return false;
            }

            MediaResourceTracker.OnWasapiObjectAcquired();

            _device = device;
            _audioClient = audioClient;
            _captureClient = captureClient;
            _format = parsedFormat;
            _bufferFrameCount = (int)Math.Min(bufferFrames, int.MaxValue);
            _started = false;
            _isDeviceInvalidated = false;

            device = nint.Zero;
            audioClient = nint.Zero;
            captureClient = nint.Zero;
            return true;
        }
        finally
        {
            if (mixFormatPtr != nint.Zero)
            {
                Marshal.FreeCoTaskMem(mixFormatPtr);
            }

            // 异常或失败路径严格反序释放
            ComInteropHelper.ReleaseWasapi(ref captureClient);
            ComInteropHelper.ReleaseWasapi(ref audioClient);
            ComInteropHelper.ReleaseWasapi(ref device);
            ComInteropHelper.ReleaseWasapi(ref enumerator);
        }
    }

    private int CreateDeviceEnumeratorWithComFallback(out nint enumeratorPtr)
    {
        int hr = WasapiInterop.CreateDeviceEnumerator(out enumeratorPtr);
        if (hr != WasapiInterop.HResultCoENotInitialized)
        {
            return hr;
        }

        int coInitHr = WasapiInterop.CoInitializeEx(nint.Zero, WasapiInterop.CoInitMultithreaded);
        if (coInitHr >= 0)
        {
            _coInitThreadId = Environment.CurrentManagedThreadId;
        }

        return WasapiInterop.CreateDeviceEnumerator(out enumeratorPtr);
    }

    private void InvalidateAndReleaseLocked()
    {
        _isDeviceInvalidated = true;
        ReleasePipelineHandlesLocked();
    }

    private void ReleasePipelineHandlesLocked()
    {
        if (_started && _audioClient != nint.Zero)
        {
            _ = WasapiInterop.AudioClientStop(_audioClient);
            _started = false;
        }

        // 严格反序：Stop -> Release(IAudioCaptureClient) -> Release(IAudioClient) -> Release(IMMDevice)
        ComInteropHelper.ReleaseWasapi(ref _captureClient);
        ComInteropHelper.ReleaseWasapi(ref _audioClient);
        ComInteropHelper.ReleaseWasapi(ref _device);
    }
}
