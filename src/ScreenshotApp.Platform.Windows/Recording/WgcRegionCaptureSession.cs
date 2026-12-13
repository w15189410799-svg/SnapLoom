using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 原生 Windows.Graphics.Capture 区域采集会话：
/// - 完全脱离 WPF UI 线程（CreateFreeThreaded）；
/// - 按物理像素定位主覆盖显示器并偶数对齐裁剪，GPU 侧 CopySubresourceRegion 1:1 裁剪至 Staging 纹理；
/// - Win11 下通过 QI(IGraphicsCaptureSession3) 抑制黄框，Win10 优雅忽略；
/// - 预分配双缓冲（零逐帧大数组 GC 分配），全部原生句柄纳入 MediaResourceTracker 并在 Dispose 严格归零。
/// </summary>
public sealed unsafe class WgcRegionCaptureSession : IRecordingFrameSource
{
    private readonly object _d3dLock = new();
    private readonly object _bufferSwapLock = new();
    private readonly int _cropX;
    private readonly int _cropY;
    private readonly int _stride;
    private byte[] _frontBuffer;
    private byte[] _backBuffer;
    private bool _hasFrame;

    private nint _d3dDevice;
    private nint _d3dContext;
    private nint _stagingTexture;

    private IDirect3DDevice? _winrtDevice;
    private bool _trackedWinrtDevice;
    private GraphicsCaptureItem? _captureItem;
    private Direct3D11CaptureFramePool? _framePool;
    private bool _trackedFramePool;
    private GraphicsCaptureSession? _captureSession;
    private bool _trackedCaptureSession;
    private SizeInt32 _lastContentSize;

    private int _started;
    private int _disposed;

    public WgcRegionCaptureSession(RecordingRegion region, bool captureCursor = true)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            throw new RecordingOperationException(
                RecordingErrorCode.CaptureAccessDenied,
                "当前 Windows 版本不支持免线程依赖的 Windows Graphics Capture（需 Windows 10 2004 及以上）。");
        }

        if (!region.IsValid)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.InvalidRequest,
                $"录制选区尺寸无效（{region.Width}×{region.Height}）。");
        }

        IReadOnlyList<MonitorSurfaceInfo> monitors = WgcInterop.EnumerateMonitorSurfaces();
        if (!WgcInterop.TryResolveMonitorCrop(region, monitors, out ResolvedMonitorCrop resolved))
        {
            throw new RecordingOperationException(
                RecordingErrorCode.RegionOutOfBounds,
                $"录制选区 ({region.Left}, {region.Top}, {region.Width}×{region.Height}) 未有效覆盖任何显示器。");
        }

        Width = resolved.Width;
        Height = resolved.Height;
        _cropX = resolved.CropX;
        _cropY = resolved.CropY;
        _stride = checked(Width * 4);
        int bufferSize = checked(_stride * Height);
        _frontBuffer = new byte[bufferSize];
        _backBuffer = new byte[bufferSize];

        try
        {
            InitializeCapturePipeline(resolved.HMonitor, captureCursor);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    public bool IsBorderSuppressed { get; private set; }

    public bool HasFrame
    {
        get
        {
            lock (_bufferSwapLock)
            {
                return _hasFrame;
            }
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            return;
        }

        lock (_d3dLock)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (Interlocked.Exchange(ref _started, 1) == 0)
            {
                _captureSession?.StartCapture();
            }
        }
    }

    public bool TryCopyLatestBgraFrame(Span<byte> destination, int destinationStride)
    {
        if (destinationStride < _stride)
        {
            throw new ArgumentException($"目标行步长（{destinationStride}）小于帧有效行宽（{_stride}）。", nameof(destinationStride));
        }

        long requiredBytes = ((long)(Height - 1) * destinationStride) + _stride;
        if (destination.Length < requiredBytes)
        {
            throw new ArgumentException($"目标 BGRA 缓冲长度不足，至少需要 {requiredBytes} 字节。", nameof(destination));
        }

        lock (_bufferSwapLock)
        {
            if (!_hasFrame)
            {
                return false;
            }

            if (destinationStride == _stride)
            {
                _frontBuffer.AsSpan().CopyTo(destination);
            }
            else
            {
                for (int y = 0; y < Height; y++)
                {
                    _frontBuffer.AsSpan(y * _stride, _stride)
                        .CopyTo(destination.Slice(y * destinationStride, _stride));
                }
            }

            return true;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Direct3D11CaptureFramePool? pool = _framePool;
        if (pool is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            try
            {
                pool.FrameArrived -= OnFrameArrived;
            }
            catch (COMException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        lock (_d3dLock)
        {
            DisposeWinRtSafe(_captureSession);
            _captureSession = null;
            if (_trackedCaptureSession)
            {
                _trackedCaptureSession = false;
                MediaResourceTracker.OnWgcSessionReleased();
            }

            DisposeWinRtSafe(_framePool);
            _framePool = null;
            if (_trackedFramePool)
            {
                _trackedFramePool = false;
                MediaResourceTracker.OnWgcSessionReleased();
            }

            _captureItem = null;

            DisposeWinRtSafe(_winrtDevice);
            _winrtDevice = null;
            if (_trackedWinrtDevice)
            {
                _trackedWinrtDevice = false;
                MediaResourceTracker.OnDxgiObjectReleased();
            }

            ComInteropHelper.ReleaseD3D11(ref _stagingTexture);
            ComInteropHelper.ReleaseD3D11(ref _d3dContext);
            ComInteropHelper.ReleaseD3D11(ref _d3dDevice);
        }
    }

    private static void DisposeWinRtSafe(IDisposable? resource)
    {
        if (resource is null)
        {
            return;
        }

        try
        {
            resource.Dispose();
        }
        catch (COMException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    [SupportedOSPlatform("windows10.0.19041.0")]
    private void InitializeCapturePipeline(nint hMonitor, bool captureCursor)
    {
        int d3dHr = D3D11Interop.CreateDeviceWithWarpFallback(out _d3dDevice, out _d3dContext);
        if (d3dHr < 0 || _d3dDevice == nint.Zero || _d3dContext == nint.Zero)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.CaptureAccessDenied,
                $"创建 Direct3D11 采集设备失败（HRESULT=0x{d3dHr:X8}）。",
                d3dHr);
        }

        D3D11Interop.TryEnableMultithreadProtection(_d3dDevice);
        CreateWinRtDirect3DDevice();
        CreateStagingTexture();

        int itemHr = WgcInterop.CreateCaptureItemForMonitor(hMonitor, out _captureItem);
        if (itemHr < 0 || _captureItem is null)
        {
            RecordingErrorCode code = itemHr == ComInteropHelper.HResultAccessDenied
                ? RecordingErrorCode.CaptureAccessDenied
                : RecordingErrorCode.CaptureAccessDenied;
            throw new RecordingOperationException(
                code,
                $"无法为目标显示器创建 WGC 采集会话（HRESULT=0x{itemHr:X8}）。",
                itemHr);
        }

        _lastContentSize = _captureItem.Size;
        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice!,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            numberOfBuffers: 2,
            _lastContentSize);
        MediaResourceTracker.OnWgcSessionAcquired();
        _trackedFramePool = true;

        _captureSession = _framePool.CreateCaptureSession(_captureItem);
        MediaResourceTracker.OnWgcSessionAcquired();
        _trackedCaptureSession = true;

        try
        {
            _captureSession.IsCursorCaptureEnabled = captureCursor;
        }
        catch (NotImplementedException)
        {
        }
        catch (InvalidCastException)
        {
        }

        IsBorderSuppressed = WgcInterop.TryDisableCaptureBorder(_captureSession);
        _framePool.FrameArrived += OnFrameArrived;
    }

    [SupportedOSPlatform("windows10.0.19041.0")]
    private void CreateWinRtDirect3DDevice()
    {
        nint dxgiDevice = nint.Zero;
        nint inspectableDevice = nint.Zero;

        try
        {
            int qiHr = ComInteropHelper.QueryInterface(_d3dDevice, D3D11Interop.IidIDxgiDevice, out dxgiDevice);
            if (qiHr < 0 || dxgiDevice == nint.Zero)
            {
                throw new RecordingOperationException(
                    RecordingErrorCode.CaptureAccessDenied,
                    $"获取 IDXGIDevice 失败（HRESULT=0x{qiHr:X8}）。",
                    qiHr);
            }

            MediaResourceTracker.OnDxgiObjectAcquired();

            int winrtHr = D3D11Interop.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out inspectableDevice);
            if (winrtHr < 0 || inspectableDevice == nint.Zero)
            {
                throw new RecordingOperationException(
                    RecordingErrorCode.CaptureAccessDenied,
                    $"创建 WinRT IDirect3DDevice 失败（HRESULT=0x{winrtHr:X8}）。",
                    winrtHr);
            }

            MediaResourceTracker.OnDxgiObjectAcquired();
            _winrtDevice = MarshalInspectable<IDirect3DDevice>.FromAbi(inspectableDevice);
            MediaResourceTracker.OnDxgiObjectAcquired();
            _trackedWinrtDevice = true;
        }
        finally
        {
            ComInteropHelper.ReleaseDxgi(ref inspectableDevice);
            ComInteropHelper.ReleaseDxgi(ref dxgiDevice);
        }
    }

    private void CreateStagingTexture()
    {
        D3D11Interop.D3D11Texture2DDesc desc = new()
        {
            Width = (uint)Width,
            Height = (uint)Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatB8G8R8A8UNorm,
            SampleDesc = new D3D11Interop.D3D11SampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging,
            BindFlags = 0,
            CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
            MiscFlags = 0
        };

        int hr = D3D11Interop.DeviceCreateTexture2D(_d3dDevice, ref desc, out _stagingTexture);
        if (hr < 0 || _stagingTexture == nint.Zero)
        {
            throw new RecordingOperationException(
                RecordingErrorCode.CaptureAccessDenied,
                $"创建 D3D11 CPU Staging 纹理失败（HRESULT=0x{hr:X8}）。",
                hr);
        }
    }

    [SupportedOSPlatform("windows10.0.19041.0")]
    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        lock (_d3dLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _d3dContext == nint.Zero || _stagingTexture == nint.Zero)
            {
                return;
            }

            nint srcTexture = nint.Zero;
            try
            {
                using Direct3D11CaptureFrame? frame = sender.TryGetNextFrame();
                if (frame is null)
                {
                    return;
                }

                SizeInt32 contentSize = frame.ContentSize;
                if (contentSize.Width > 0 && contentSize.Height > 0
                    && (contentSize.Width != _lastContentSize.Width || contentSize.Height != _lastContentSize.Height)
                    && _winrtDevice is not null)
                {
                    _lastContentSize = contentSize;
                    sender.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, contentSize);
                }

                int texHr = WgcInterop.ExtractD3D11TextureFromSurface(frame.Surface, out srcTexture);
                if (texHr < 0 || srcTexture == nint.Zero)
                {
                    return;
                }

                D3D11Interop.Texture2DGetDesc(srcTexture, out D3D11Interop.D3D11Texture2DDesc srcDesc);
                if (_cropX + Width > srcDesc.Width || _cropY + Height > srcDesc.Height)
                {
                    return;
                }

                D3D11Interop.D3D11Box srcBox = new()
                {
                    Left = (uint)_cropX,
                    Top = (uint)_cropY,
                    Front = 0,
                    Right = (uint)(_cropX + Width),
                    Bottom = (uint)(_cropY + Height),
                    Back = 1
                };

                D3D11Interop.ContextCopySubresourceRegion(
                    _d3dContext,
                    _stagingTexture,
                    0,
                    0,
                    0,
                    0,
                    srcTexture,
                    0,
                    ref srcBox);

                int mapHr = D3D11Interop.ContextMap(
                    _d3dContext,
                    _stagingTexture,
                    0,
                    D3D11Interop.D3D11MapRead,
                    0,
                    out D3D11Interop.D3D11MappedSubresource mapped);

                if (mapHr < 0 || mapped.DataPointer == nint.Zero)
                {
                    return;
                }

                try
                {
                    byte* srcBase = (byte*)mapped.DataPointer;
                    int rowPitch = (int)mapped.RowPitch;
                    for (int y = 0; y < Height; y++)
                    {
                        new ReadOnlySpan<byte>(srcBase + ((long)y * rowPitch), _stride)
                            .CopyTo(_backBuffer.AsSpan(y * _stride, _stride));
                    }
                }
                finally
                {
                    D3D11Interop.ContextUnmap(_d3dContext, _stagingTexture, 0);
                }

                lock (_bufferSwapLock)
                {
                    (_frontBuffer, _backBuffer) = (_backBuffer, _frontBuffer);
                    _hasFrame = true;
                }
            }
            catch (COMException)
            {
                // 锁屏/UAC 安全桌面切换、显示器热插拔或 GPU TDR 时静默丢弃异常帧，严禁逃逸出自由线程回调。
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                ComInteropHelper.ReleaseD3D11(ref srcTexture);
            }
        }
    }
}
