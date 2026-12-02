using System.Buffers.Binary;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Clipboard;

/// <summary>
/// 原生 Win32 OpenClipboard 重试退避参数。
/// </summary>
public sealed class Win32ClipboardOptions
{
    public const int DefaultMaxOpenAttempts = 10;
    public const int DefaultRetryDelayMs = 10;

    private int _maxOpenAttempts = DefaultMaxOpenAttempts;
    private int _retryDelayMs = DefaultRetryDelayMs;

    public static Win32ClipboardOptions Default => new();

    public int MaxOpenAttempts
    {
        get => _maxOpenAttempts;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "MaxOpenAttempts must be >= 1.");
            }

            _maxOpenAttempts = value;
        }
    }

    public int RetryDelayMs
    {
        get => _retryDelayMs;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "RetryDelayMs must be >= 0.");
            }

            _retryDelayMs = value;
        }
    }
}

internal interface IWin32ClipboardBackend
{
    uint RegisterFormat(string formatName);

    bool OpenClipboard(nint ownerHwnd);

    bool CloseClipboard();

    bool EmptyClipboard();

    bool IsFormatAvailable(uint format);

    nint GlobalAllocMoveable(nuint byteLength);

    nint GlobalLock(nint handle);

    bool GlobalUnlock(nint handle);

    nint GlobalFree(nint handle);

    nuint GlobalSize(nint handle);

    nint SetClipboardData(uint format, nint globalHandle);

    nint GetClipboardData(uint format);

    void WriteMemory(nint destination, ReadOnlySpan<byte> source);

    byte[] ReadMemory(nint source, int length);

    void Sleep(int milliseconds);

    IReadOnlyList<string> EnumerateFormatNames() => [];

    bool TryReadBitmapHandle(out ClipboardBitmapData? bitmap)
    {
        bitmap = null;
        return false;
    }
}

internal sealed unsafe class NativeWin32ClipboardBackend : IWin32ClipboardBackend
{
    public static NativeWin32ClipboardBackend Instance { get; } = new();

    private NativeWin32ClipboardBackend()
    {
    }

    public uint RegisterFormat(string formatName) => NativeMethods.RegisterClipboardFormatW(formatName);

    public bool OpenClipboard(nint ownerHwnd) => NativeMethods.OpenClipboard(ownerHwnd);

    public bool CloseClipboard() => NativeMethods.CloseClipboard();

    public bool EmptyClipboard() => NativeMethods.EmptyClipboard();

    public bool IsFormatAvailable(uint format) => NativeMethods.IsClipboardFormatAvailable(format);

    public nint GlobalAllocMoveable(nuint byteLength) =>
        NativeMethods.GlobalAlloc(NativeMethods.GmemMoveable | NativeMethods.GmemZeroInit, byteLength);

    public nint GlobalLock(nint handle) => NativeMethods.GlobalLock(handle);

    public bool GlobalUnlock(nint handle) => NativeMethods.GlobalUnlock(handle);

    public nint GlobalFree(nint handle) => NativeMethods.GlobalFree(handle);

    public nuint GlobalSize(nint handle) => NativeMethods.GlobalSize(handle);

    public nint SetClipboardData(uint format, nint globalHandle) => NativeMethods.SetClipboardData(format, globalHandle);

    public nint GetClipboardData(uint format) => NativeMethods.GetClipboardData(format);

    public void WriteMemory(nint destination, ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty)
        {
            return;
        }

        source.CopyTo(new Span<byte>((void*)destination, source.Length));
    }

    public byte[] ReadMemory(nint source, int length)
    {
        if (length <= 0)
        {
            return [];
        }

        byte[] copy = new byte[length];
        new ReadOnlySpan<byte>((void*)source, length).CopyTo(copy);
        return copy;
    }

    public void Sleep(int milliseconds)
    {
        if (milliseconds > 0)
        {
            Thread.Sleep(milliseconds);
        }
    }

    public IReadOnlyList<string> EnumerateFormatNames()
    {
        List<string> formats = [];
        uint fmt = 0;
        char* nameBuffer = stackalloc char[128];

        while ((fmt = NativeMethods.EnumClipboardFormats(fmt)) != 0)
        {
            formats.Add(FormatClipboardFormatName(fmt, nameBuffer, 128));
        }

        return formats;
    }

    public bool TryReadBitmapHandle(out ClipboardBitmapData? bitmap)
    {
        bitmap = null;
        nint hBitmap = NativeMethods.GetClipboardData(NativeMethods.CfBitmap);
        if (hBitmap == nint.Zero)
        {
            return false;
        }

        GdiBitmap gdiBitmap = default;
        if (NativeMethods.GetObjectW(hBitmap, sizeof(GdiBitmap), &gdiBitmap) == 0 ||
            gdiBitmap.Width <= 0 ||
            gdiBitmap.Height <= 0)
        {
            return false;
        }

        long stride64 = (long)gdiBitmap.Width * 4L;
        long totalBytes64 = stride64 * gdiBitmap.Height;
        if (stride64 > int.MaxValue || totalBytes64 > 256L * 1024L * 1024L)
        {
            return false;
        }

        nint screenDc = NativeMethods.GetDC(nint.Zero);
        if (screenDc == nint.Zero)
        {
            return false;
        }

        try
        {
            BitmapInfo bmi = new()
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)sizeof(BitmapInfoHeader),
                    Width = gdiBitmap.Width,
                    Height = -gdiBitmap.Height, // 顶部向下 BGRA32
                    Planes = 1,
                    BitCount = 32,
                    Compression = NativeMethods.BiRgb
                }
            };

            byte[] pixels = new byte[(int)totalBytes64];
            fixed (byte* dstPtr = pixels)
            {
                int scanLines = NativeMethods.GetDIBits(
                    screenDc,
                    hBitmap,
                    start: 0u,
                    cLines: (uint)gdiBitmap.Height,
                    lpvBits: dstPtr,
                    lpbmi: &bmi,
                    usage: NativeMethods.DibRgbColors);
                if (scanLines == 0)
                {
                    return false;
                }
            }

            bool anyNonZeroAlpha = false;
            for (int aIdx = 3; aIdx < pixels.Length; aIdx += 4)
            {
                if (pixels[aIdx] != 0)
                {
                    anyNonZeroAlpha = true;
                    break;
                }
            }

            if (!anyNonZeroAlpha)
            {
                for (int aIdx = 3; aIdx < pixels.Length; aIdx += 4)
                {
                    pixels[aIdx] = 255;
                }
            }

            bitmap = new ClipboardBitmapData(gdiBitmap.Width, gdiBitmap.Height, (int)stride64, pixels);
            return true;
        }
        finally
        {
            _ = NativeMethods.ReleaseDC(nint.Zero, screenDc);
        }
    }

    private static string FormatClipboardFormatName(uint format, char* buffer, int capacity)
    {
        return format switch
        {
            1u => "CF_TEXT",
            2u => "CF_BITMAP",
            7u => "CF_OEMTEXT",
            8u => "CF_DIB",
            13u => "CF_UNICODETEXT",
            15u => "CF_HDROP",
            16u => "CF_LOCALE",
            17u => "CF_DIBV5",
            _ => ResolveRegisteredFormatName(format, buffer, capacity)
        };
    }

    private static string ResolveRegisteredFormatName(uint format, char* buffer, int capacity)
    {
        int length = NativeMethods.GetClipboardFormatNameW(format, buffer, capacity);
        return length > 0
            ? new string(buffer, 0, length)
            : $"Format({format})";
    }
}

/// <summary>
/// 严禁 OleSetClipboard / WPF Clipboard 的纯原生 Win32 OpenClipboard 剪贴板服务。
/// 特性：
/// - 配合短间隔重试退避应对其他进程（剪贴板历史 / RDP / 微信等）瞬时占锁；
/// - 单图写入原子提供 "PNG" + 24bpp BI_RGB CF_DIB 双格式，兼顾透明/无损与旧软件兼容性；
/// - 多图写入原子提供 Unicode CF_HDROP + Preferred DropEffect (DROPEFFECT_COPY)，防止目标软件移动/删除缓存文件；
/// - 文本写入采用 CF_UNICODETEXT；
/// - 严格遵守 GlobalAlloc 所有权规则：SetClipboardData 成功则交由系统接管，失败/异常路径必调用 GlobalFree 防泄漏。
/// </summary>
public sealed partial class Win32ClipboardService : IClipboardService, IDisposable
{
    public const string PngFormatName = "PNG";
    public const string PreferredDropEffectFormatName = "Preferred DropEffect";

    private readonly IWin32ClipboardBackend _backend;
    private readonly Win32ClipboardOptions _options;
    private readonly Win32MessageWindow? _ownerWindow;
    private readonly uint _pngFormatId;
    private readonly uint _preferredDropEffectFormatId;
    private int _disposed;

    public Win32ClipboardService(Win32ClipboardOptions? options = null)
        : this(options ?? Win32ClipboardOptions.Default, NativeWin32ClipboardBackend.Instance, createOwnerWindow: true)
    {
    }

    internal Win32ClipboardService(
        Win32ClipboardOptions options,
        IWin32ClipboardBackend backend,
        bool createOwnerWindow)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(backend);

        _options = options;
        _backend = backend;

        if (createOwnerWindow)
        {
            _ownerWindow = new Win32MessageWindow(
                "ScreenshotApp_Clipboard",
                messageOnly: true,
                static (_, _, _, _) => (false, nint.Zero));
        }

        _pngFormatId = _backend.RegisterFormat(PngFormatName);
        _preferredDropEffectFormatId = _backend.RegisterFormat(PreferredDropEffectFormatName);
        InitializeExtendedImageFormats();
    }

    internal uint PngFormatId => _pngFormatId;

    internal uint PreferredDropEffectFormatId => _preferredDropEffectFormatId;

    public bool SetImagePng(ReadOnlySpan<byte> pngBytes)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (pngBytes.IsEmpty)
        {
            throw new ArgumentException("PNG byte payload must not be empty.", nameof(pngBytes));
        }

        if (_pngFormatId == 0)
        {
            return false;
        }

        byte[] pngCopy = pngBytes.ToArray();
        return ExecuteWriteTransaction([(_pngFormatId, pngCopy)]);
    }

    public bool SetImage(
        ReadOnlySpan<byte> bgra32Pixels,
        int width,
        int height,
        int stride,
        ReadOnlySpan<byte> pngBytes)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        byte[] dibPayload = ClipboardPayloadCodec.BuildDib24FromBgra32(bgra32Pixels, width, height, stride);

        List<(uint Format, byte[] Payload)> entries = new(2);
        if (!pngBytes.IsEmpty && _pngFormatId != 0)
        {
            entries.Add((_pngFormatId, pngBytes.ToArray()));
        }

        entries.Add((NativeMethods.CfDib, dibPayload));
        return ExecuteWriteTransaction(entries);
    }

    public bool SetFileDropList(IReadOnlyList<string> filePaths)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        byte[] dropFilesPayload = ClipboardPayloadCodec.BuildDropFilesPayload(filePaths);
        List<(uint Format, byte[] Payload)> entries = new(2)
        {
            (NativeMethods.CfHDrop, dropFilesPayload)
        };

        if (_preferredDropEffectFormatId != 0)
        {
            entries.Add((_preferredDropEffectFormatId, ClipboardPayloadCodec.BuildDropEffectCopyPayload()));
        }

        return ExecuteWriteTransaction(entries);
    }

    public bool SetText(string text)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        byte[] textPayload = ClipboardPayloadCodec.BuildUnicodeTextPayload(text);
        return ExecuteWriteTransaction([(NativeMethods.CfUnicodeText, textPayload)]);
    }

    public bool TryGetImage(out ClipboardImageData? imageData)
    {
        ClipboardImageReadResult result = TryGetImageWithDiagnostics();
        imageData = result.ImageData;
        return result.Succeeded;
    }

    internal bool TryGetText(out string? text)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        text = null;
        if (!TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            if (!_backend.IsFormatAvailable(NativeMethods.CfUnicodeText))
            {
                return false;
            }

            byte[]? raw = ReadGlobalMemoryFormat(NativeMethods.CfUnicodeText);
            return raw is not null && ClipboardPayloadCodec.TryParseUnicodeTextPayload(raw, out text);
        }
        finally
        {
            _ = _backend.CloseClipboard();
        }
    }

    internal bool TryGetFileDropList(out IReadOnlyList<string> filePaths, out uint preferredDropEffect)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        filePaths = [];
        preferredDropEffect = 0;

        if (!TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            if (!_backend.IsFormatAvailable(NativeMethods.CfHDrop))
            {
                return false;
            }

            byte[]? rawDrop = ReadGlobalMemoryFormat(NativeMethods.CfHDrop);
            if (rawDrop is null || !ClipboardPayloadCodec.TryParseDropFilesPayload(rawDrop, out filePaths))
            {
                return false;
            }

            if (_preferredDropEffectFormatId != 0 && _backend.IsFormatAvailable(_preferredDropEffectFormatId))
            {
                byte[]? effectBytes = ReadGlobalMemoryFormat(_preferredDropEffectFormatId);
                if (effectBytes is { Length: >= sizeof(uint) })
                {
                    preferredDropEffect = BinaryPrimitives.ReadUInt32LittleEndian(effectBytes);
                }
            }

            return true;
        }
        finally
        {
            _ = _backend.CloseClipboard();
        }
    }

    internal bool TryReadRawFormat(uint format, out byte[]? payload)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        payload = null;
        if (format == 0 || !TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            if (!_backend.IsFormatAvailable(format))
            {
                return false;
            }

            payload = ReadGlobalMemoryFormat(format);
            return payload is not null;
        }
        finally
        {
            _ = _backend.CloseClipboard();
        }
    }

    internal bool ClearClipboard()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (!TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            return _backend.EmptyClipboard();
        }
        finally
        {
            _ = _backend.CloseClipboard();
        }
    }

    internal bool WriteRawFormats(IReadOnlyList<(uint Format, byte[] Payload)> entries)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return ExecuteWriteTransaction(entries);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _ownerWindow?.Dispose();
        }
    }

    private bool ExecuteWriteTransaction(IReadOnlyList<(uint Format, byte[] Payload)> entries)
    {
        if (!TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            if (!_backend.EmptyClipboard())
            {
                return false;
            }

            bool allSucceeded = true;
            foreach ((uint format, byte[] payload) in entries)
            {
                if (!WriteGlobalMemoryFormat(format, payload))
                {
                    allSucceeded = false;
                    break;
                }
            }

            if (!allSucceeded)
            {
                // 多格式事务中途失败时清空剪贴板回滚，防止留下缺少配套格式（如 DROPEFFECT_COPY）的残缺状态。
                _ = _backend.EmptyClipboard();
            }

            return allSucceeded;
        }
        finally
        {
            _ = _backend.CloseClipboard();
        }
    }

    private bool TryOpenClipboardWithRetry()
    {
        nint ownerHwnd = _ownerWindow is not null && Volatile.Read(ref _disposed) == 0
            ? _ownerWindow.Handle
            : nint.Zero;

        for (int attempt = 0; attempt < _options.MaxOpenAttempts; attempt++)
        {
            if (_backend.OpenClipboard(ownerHwnd))
            {
                return true;
            }

            if (attempt + 1 < _options.MaxOpenAttempts)
            {
                _backend.Sleep(_options.RetryDelayMs);
            }
        }

        return false;
    }

    private bool WriteGlobalMemoryFormat(uint format, ReadOnlySpan<byte> data)
    {
        nint hGlobal = _backend.GlobalAllocMoveable((nuint)data.Length);
        if (hGlobal == nint.Zero)
        {
            return false;
        }

        bool ownedBySystem = false;
        try
        {
            nint lockedPtr = _backend.GlobalLock(hGlobal);
            if (lockedPtr == nint.Zero)
            {
                return false;
            }

            try
            {
                _backend.WriteMemory(lockedPtr, data);
            }
            finally
            {
                _ = _backend.GlobalUnlock(hGlobal);
            }

            nint result = _backend.SetClipboardData(format, hGlobal);
            if (result != nint.Zero)
            {
                // SetClipboardData 成功后系统正式接管 HGLOBAL 所有权，严禁再调用 GlobalFree。
                ownedBySystem = true;
                return true;
            }

            return false;
        }
        finally
        {
            if (!ownedBySystem)
            {
                _ = _backend.GlobalFree(hGlobal);
            }
        }
    }

    private byte[]? ReadGlobalMemoryFormat(uint format)
    {
        nint hGlobal = _backend.GetClipboardData(format);
        if (hGlobal == nint.Zero)
        {
            return null;
        }

        nuint size = _backend.GlobalSize(hGlobal);
        if (size == 0 || size > int.MaxValue)
        {
            return null;
        }

        nint lockedPtr = _backend.GlobalLock(hGlobal);
        if (lockedPtr == nint.Zero)
        {
            return null;
        }

        try
        {
            return _backend.ReadMemory(lockedPtr, (int)size);
        }
        finally
        {
            _ = _backend.GlobalUnlock(hGlobal);
        }
    }
}
