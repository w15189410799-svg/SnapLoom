using System.Buffers.Binary;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Clipboard;
using ScreenshotApp.Platform.Windows.Interop;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Clipboard;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NativeClipboardTestGroup
{
    public const string Name = "NativeWin32Clipboard";
}

[Collection(NativeClipboardTestGroup.Name)]
public sealed class Win32ClipboardServiceTests
{
    [Fact]
    public void OpenClipboardContention_RetriesWithBackoffAndSucceedsOnLaterAttempt()
    {
        FakeClipboardBackend backend = new() { FailOpenCount = 3 };
        Win32ClipboardOptions options = new() { MaxOpenAttempts = 5, RetryDelayMs = 7 };

        using Win32ClipboardService service = new(options, backend, createOwnerWindow: false);
        Assert.True(service.SetText("#FF8800"));

        Assert.Equal(4, backend.OpenCallCount);
        Assert.Equal(1, backend.CloseCallCount);
        Assert.Equal([7, 7, 7], backend.SleepDelays);
        Assert.Empty(backend.FreedHandles); // 成功转交系统，严禁 GlobalFree
        _ = Assert.Single(backend.SystemOwnedHandles);
    }

    [Fact]
    public void OpenClipboardContention_WhenExhausted_ReturnsFalseWithoutCallingClose()
    {
        FakeClipboardBackend backend = new() { FailOpenCount = 10 };
        Win32ClipboardOptions options = new() { MaxOpenAttempts = 3, RetryDelayMs = 5 };

        using Win32ClipboardService service = new(options, backend, createOwnerWindow: false);
        Assert.False(service.SetText("blocked"));

        Assert.Equal(3, backend.OpenCallCount);
        Assert.Equal(0, backend.CloseCallCount);
        Assert.Equal([5, 5], backend.SleepDelays);
    }

    [Fact]
    public void SetClipboardDataFailure_FreesAllocatedGlobalMemoryAndClosesClipboard()
    {
        FakeClipboardBackend backend = new() { FailSetDataOnCallNumber = 1 };
        using Win32ClipboardService service = new(Win32ClipboardOptions.Default, backend, createOwnerWindow: false);

        Assert.False(service.SetText("will-fail"));

        nint allocated = Assert.Single(backend.AllocatedHandles);
        nint freed = Assert.Single(backend.FreedHandles);
        Assert.Equal(allocated, freed);
        Assert.Empty(backend.SystemOwnedHandles);
        Assert.Equal(1, backend.CloseCallCount);
    }

    [Fact]
    public void GlobalLockFailure_FreesAllocatedGlobalMemoryWithoutLeaking()
    {
        FakeClipboardBackend backend = new() { FailGlobalLock = true };
        using Win32ClipboardService service = new(Win32ClipboardOptions.Default, backend, createOwnerWindow: false);

        Assert.False(service.SetText("lock-fail"));

        nint allocated = Assert.Single(backend.AllocatedHandles);
        Assert.Equal(allocated, Assert.Single(backend.FreedHandles));
        Assert.Equal(1, backend.CloseCallCount);
    }

    [Fact]
    public void SetImage_AtomicallyWritesBothPngAndCfDibFormats()
    {
        FakeClipboardBackend backend = new();
        using Win32ClipboardService service = new(Win32ClipboardOptions.Default, backend, createOwnerWindow: false);

        byte[] bgra = [10, 20, 30, 255, 40, 50, 60, 255];
        byte[] fakePng = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3, 4];

        Assert.True(service.SetImage(bgra, width: 2, height: 1, stride: 8, fakePng));

        Assert.Equal(1, backend.OpenCallCount);
        Assert.Equal(1, backend.EmptyCallCount);
        Assert.Equal(1, backend.CloseCallCount);
        Assert.True(backend.ClipboardData.ContainsKey(service.PngFormatId));
        Assert.True(backend.ClipboardData.ContainsKey(NativeMethods.CfDib));
        Assert.Equal(fakePng, backend.ClipboardData[service.PngFormatId]);
        Assert.Empty(backend.FreedHandles);
    }

    [Fact]
    public void SetFileDropList_AtomicallyWritesCfHDropAndPreferredDropEffectCopy()
    {
        FakeClipboardBackend backend = new();
        using Win32ClipboardService service = new(Win32ClipboardOptions.Default, backend, createOwnerWindow: false);

        string p1 = Path.Combine(Path.GetTempPath(), "a.png");
        string p2 = Path.Combine(Path.GetTempPath(), "b.png");
        Assert.True(service.SetFileDropList([p1, p2]));

        Assert.True(backend.ClipboardData.ContainsKey(NativeMethods.CfHDrop));
        Assert.True(backend.ClipboardData.ContainsKey(service.PreferredDropEffectFormatId));
        Assert.Equal(
            NativeMethods.DropEffectCopy,
            BinaryPrimitives.ReadUInt32LittleEndian(backend.ClipboardData[service.PreferredDropEffectFormatId]));

        Assert.True(service.TryGetFileDropList(out IReadOnlyList<string> paths, out uint dropEffect));
        Assert.Equal([Path.GetFullPath(p1), Path.GetFullPath(p2)], paths);
        Assert.Equal(NativeMethods.DropEffectCopy, dropEffect);
    }

    [Fact]
    public void MultiFormatWriteFailure_RollsBackWithEmptyClipboardLeavingNoPartialState()
    {
        // 1. SetFileDropList：第 1 项 CF_HDROP 成功、第 2 项 Preferred DropEffect 失败 -> 必须回滚清空
        FakeClipboardBackend dropBackend = new() { FailSetDataOnCallNumber = 2 };
        using Win32ClipboardService dropService = new(Win32ClipboardOptions.Default, dropBackend, createOwnerWindow: false);

        Assert.False(dropService.SetFileDropList([Path.Combine(Path.GetTempPath(), "partial.png")]));
        Assert.Equal(2, dropBackend.EmptyCallCount); // 初始清空 + 失败回滚清空
        Assert.Empty(dropBackend.ClipboardData);
        _ = Assert.Single(dropBackend.FreedHandles); // 第 2 项失败释放自身 HGLOBAL

        // 2. SetImage：第 1 项 PNG 成功、第 2 项 CF_DIB 失败 -> 必须回滚清空
        FakeClipboardBackend imgBackend = new() { FailSetDataOnCallNumber = 2 };
        using Win32ClipboardService imgService = new(Win32ClipboardOptions.Default, imgBackend, createOwnerWindow: false);

        byte[] bgra = [10, 20, 30, 255];
        byte[] validPng = ClipboardPayloadCodecTests.BuildMinimalStructuralPng(1, 1);
        Assert.False(imgService.SetImage(bgra, width: 1, height: 1, stride: 4, validPng));
        Assert.Equal(2, imgBackend.EmptyCallCount);
        Assert.Empty(imgBackend.ClipboardData);
    }

    [Fact]
    public void SetImagePng_ValidPayload_WritesPngFormatAndReadsBack()
    {
        FakeClipboardBackend backend = new();
        using Win32ClipboardService service = new(Win32ClipboardOptions.Default, backend, createOwnerWindow: false);

        byte[] validPng = ClipboardPayloadCodecTests.BuildMinimalStructuralPng(2, 2);
        Assert.True(service.SetImagePng(validPng));

        Assert.True(backend.ClipboardData.ContainsKey(service.PngFormatId));
        Assert.False(backend.ClipboardData.ContainsKey(NativeMethods.CfDib));
        Assert.True(service.TryGetImage(out ClipboardImageData? read));
        Assert.NotNull(read);
        Assert.True(read.HasPng);
        Assert.False(read.HasBitmap);
        Assert.Equal(validPng, read.PngBytes.ToArray());
    }

    [Fact]
    public void TryGetImage_PrefersValidPngAndFallsBackThroughCorruptPngAndUnparseableDibV5ToCfDib()
    {
        FakeClipboardBackend backend = new();
        using Win32ClipboardService service = new(Win32ClipboardOptions.Default, backend, createOwnerWindow: false);

        byte[] bgra = [5, 15, 25, 255];
        byte[] validDib = ClipboardPayloadCodec.BuildDib24FromBgra32(bgra, 1, 1, 4);

        // 1. 仅 CF_DIB
        backend.ClipboardData[NativeMethods.CfDib] = validDib;
        Assert.True(service.TryGetImage(out ClipboardImageData? fromDib));
        Assert.NotNull(fromDib);
        Assert.False(fromDib.HasPng);
        Assert.True(fromDib.HasBitmap);
        Assert.Equal(bgra, fromDib.Bitmap!.Bgra32Pixels.ToArray());

        // 2. CF_DIBV5 存在但损坏/不支持压缩 -> 必须回退解析 CF_DIB
        backend.ClipboardData[NativeMethods.CfDibV5] = [1, 2, 3, 4, 5, 6];
        Assert.True(service.TryGetImage(out ClipboardImageData? fallbackFromBadDibV5));
        Assert.NotNull(fallbackFromBadDibV5);
        Assert.False(fallbackFromBadDibV5.HasPng);
        Assert.True(fallbackFromBadDibV5.HasBitmap);
        Assert.Equal(bgra, fallbackFromBadDibV5.Bitmap!.Bgra32Pixels.ToArray());

        // 3. 损坏/非 PNG 签名的 "PNG" 载荷 -> 必须丢弃损坏 PNG 并回退 CF_DIB
        backend.ClipboardData[service.PngFormatId] = [0x01, 0x02, 0x03, 0x04];
        Assert.True(service.TryGetImage(out ClipboardImageData? fallbackFromBadPng));
        Assert.NotNull(fallbackFromBadPng);
        Assert.False(fallbackFromBadPng.HasPng);
        Assert.True(fallbackFromBadPng.HasBitmap);
        Assert.Equal(bgra, fallbackFromBadPng.Bitmap!.Bgra32Pixels.ToArray());

        // 4. 结构合法的 "PNG" + 合法 CF_DIB -> 保留 PNG 同时携带后备 Bitmap 供上层解码失败回退
        byte[] validPng = ClipboardPayloadCodecTests.BuildMinimalStructuralPng(1, 1);
        backend.ClipboardData[service.PngFormatId] = validPng;
        Assert.True(service.TryGetImage(out ClipboardImageData? fromPngWithFallback));
        Assert.NotNull(fromPngWithFallback);
        Assert.True(fromPngWithFallback.HasPng);
        Assert.True(fromPngWithFallback.HasBitmap);
        Assert.Equal(validPng, fromPngWithFallback.PngBytes.ToArray());
        Assert.Equal(bgra, fromPngWithFallback.Bitmap!.Bgra32Pixels.ToArray());
    }

    [Fact]
    public void TryGetImageWithDiagnostics_SupportsMimePngJfifCfBitmapAndSingleFileHDropAndReportsDiagnostics()
    {
        FakeClipboardBackend backend = new();
        using Win32ClipboardService service = new(Win32ClipboardOptions.Default, backend, createOwnerWindow: false);

        // 1. 空剪贴板 -> EmptyClipboard
        ClipboardImageReadResult emptyResult = service.TryGetImageWithDiagnostics();
        Assert.False(emptyResult.Succeeded);
        Assert.Equal(ClipboardImageFailureKind.EmptyClipboard, emptyResult.FailureKind);

        // 2. 纯文本 -> NoImageFormat 且携带可用格式名诊断
        Assert.True(service.SetText("hello world"));
        ClipboardImageReadResult textResult = service.TryGetImageWithDiagnostics();
        Assert.False(textResult.Succeeded);
        Assert.Equal(ClipboardImageFailureKind.NoImageFormat, textResult.FailureKind);
        Assert.Contains("CF_UNICODETEXT", textResult.AvailableFormats);

        // 3. "image/png" MIME 注册格式（Electron / Chromium / Qt 常见）
        byte[] validPng = ClipboardPayloadCodecTests.BuildMinimalStructuralPng(2, 2);
        backend.ClipboardData.Clear();
        backend.ClipboardData[service.MimePngFormatId] = validPng;
        ClipboardImageReadResult mimePngResult = service.TryGetImageWithDiagnostics();
        Assert.True(mimePngResult.Succeeded);
        Assert.NotNull(mimePngResult.ImageData);
        Assert.True(mimePngResult.ImageData.HasPng);
        Assert.Equal(Win32ClipboardService.MimePngFormatName, mimePngResult.ImageData.SourceFormat);
        Assert.Equal(validPng, mimePngResult.ImageData.PngBytes.ToArray());

        // 4. "JFIF" 注册格式
        byte[] fakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0xFF, 0xD9];
        backend.ClipboardData.Clear();
        backend.ClipboardData[service.JfifFormatId] = fakeJpeg;
        ClipboardImageReadResult jfifResult = service.TryGetImageWithDiagnostics();
        Assert.True(jfifResult.Succeeded);
        Assert.NotNull(jfifResult.ImageData);
        Assert.True(jfifResult.ImageData.HasEncodedImage);
        Assert.Equal(fakeJpeg, jfifResult.ImageData.EncodedImageBytes.ToArray());

        // 5. CF_BITMAP GDI 回退
        byte[] bitmapPixels = [1, 2, 3, 255];
        backend.ClipboardData.Clear();
        backend.ClipboardData[NativeMethods.CfBitmap] = [1];
        backend.BitmapHandleResult = new ClipboardBitmapData(1, 1, 4, bitmapPixels);
        ClipboardImageReadResult cfBitmapResult = service.TryGetImageWithDiagnostics();
        Assert.True(cfBitmapResult.Succeeded);
        Assert.NotNull(cfBitmapResult.ImageData);
        Assert.True(cfBitmapResult.ImageData.HasBitmap);
        Assert.Equal(bitmapPixels, cfBitmapResult.ImageData.Bitmap!.Bgra32Pixels.ToArray());
        backend.BitmapHandleResult = null;

        // 6. CF_HDROP 单张图片文件（资源管理器 Ctrl+C 单图文件 / 连拍队列单图）
        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_ClipHDrop_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string imgPath = Path.Combine(tempDir, "sample.png");
            string imgPath2 = Path.Combine(tempDir, "sample2.png");
            string txtPath = Path.Combine(tempDir, "readme.txt");
            File.WriteAllBytes(imgPath, validPng);
            File.WriteAllBytes(imgPath2, validPng);
            File.WriteAllText(txtPath, "not an image");

            Assert.True(service.SetFileDropList([imgPath]));
            ClipboardImageReadResult singleDropResult = service.TryGetImageWithDiagnostics();
            Assert.True(singleDropResult.Succeeded);
            Assert.NotNull(singleDropResult.ImageData);
            Assert.True(singleDropResult.ImageData.HasEncodedImage);
            Assert.Equal(validPng, singleDropResult.ImageData.EncodedImageBytes.ToArray());
            Assert.Contains("CF_HDROP", singleDropResult.ImageData.SourceFormat, StringComparison.Ordinal);

            // 多文件 CF_HDROP -> MultipleFilesNotSupported
            Assert.True(service.SetFileDropList([imgPath, imgPath2]));
            ClipboardImageReadResult multiDropResult = service.TryGetImageWithDiagnostics();
            Assert.False(multiDropResult.Succeeded);
            Assert.Equal(ClipboardImageFailureKind.MultipleFilesNotSupported, multiDropResult.FailureKind);

            // 非图片单文件 CF_HDROP -> NoImageFormat
            Assert.True(service.SetFileDropList([txtPath]));
            ClipboardImageReadResult txtDropResult = service.TryGetImageWithDiagnostics();
            Assert.False(txtDropResult.Succeeded);
            Assert.Equal(ClipboardImageFailureKind.NoImageFormat, txtDropResult.FailureKind);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }

        // 7. 损坏图像格式 -> UnsupportedOrCorruptImage
        backend.ClipboardData.Clear();
        backend.ClipboardData[service.PngFormatId] = [0xDE, 0xAD, 0xBE, 0xEF];
        ClipboardImageReadResult corruptResult = service.TryGetImageWithDiagnostics();
        Assert.False(corruptResult.Succeeded);
        Assert.Equal(ClipboardImageFailureKind.UnsupportedOrCorruptImage, corruptResult.FailureKind);
        Assert.Contains("PNG", corruptResult.AvailableFormats);

        // 8. 剪贴板忙 -> ClipboardBusy
        FakeClipboardBackend busyBackend = new() { FailOpenCount = 10 };
        using Win32ClipboardService busyService = new(new Win32ClipboardOptions { MaxOpenAttempts = 2, RetryDelayMs = 0 }, busyBackend, createOwnerWindow: false);
        ClipboardImageReadResult busyResult = busyService.TryGetImageWithDiagnostics();
        Assert.False(busyResult.Succeeded);
        Assert.Equal(ClipboardImageFailureKind.ClipboardBusy, busyResult.FailureKind);
    }

    [Fact]
    public void DisposedService_ThrowsObjectDisposedException()
    {
        Win32ClipboardService service = new(Win32ClipboardOptions.Default, new FakeClipboardBackend(), createOwnerWindow: false);
        service.Dispose();

        Assert.Throws<ObjectDisposedException>(() => service.SetText("x"));
        Assert.Throws<ObjectDisposedException>(() => service.SetImagePng([1, 2, 3]));
        Assert.Throws<ObjectDisposedException>(() => service.SetFileDropList(["a.png"]));
        Assert.Throws<ObjectDisposedException>(() => service.TryGetImage(out _));
    }

    [Fact]
    public void RealWin32Clipboard_RoundTripsTextSingleImageAndMultiFileHDrop_AndRestoresHostClipboard()
    {
        using Win32ClipboardService service = new();

        uint[] snapshotFormats =
        [
            NativeMethods.CfUnicodeText,
            NativeMethods.CfHDrop,
            service.PreferredDropEffectFormatId,
            service.PngFormatId,
            NativeMethods.CfDibV5,
            NativeMethods.CfDib
        ];

        List<(uint Format, byte[] Payload)> hostSnapshot = [];
        foreach (uint fmt in snapshotFormats)
        {
            if (fmt != 0 && service.TryReadRawFormat(fmt, out byte[]? existing) && existing is { Length: > 0 })
            {
                hostSnapshot.Add((fmt, existing));
            }
        }

        try
        {
            // 1. 纯文本 CF_UNICODETEXT 实机往返
            Assert.True(service.SetText("#00A8FF"));
            Assert.True(service.TryGetText(out string? readText));
            Assert.Equal("#00A8FF", readText);

            // 2. 单图 "PNG" + CF_DIB 双格式实机往返
            byte[] bgra = [12, 34, 56, 255, 78, 90, 123, 255];
            byte[] validPng = ClipboardPayloadCodecTests.BuildMinimalStructuralPng(2, 1);
            Assert.True(service.SetImage(bgra, width: 2, height: 1, stride: 8, validPng));

            Assert.True(service.TryReadRawFormat(service.PngFormatId, out byte[]? readPng));
            Assert.NotNull(readPng);
            Assert.True(readPng.Length >= validPng.Length);
            Assert.Equal(validPng, readPng[..validPng.Length]);

            Assert.True(service.TryReadRawFormat(NativeMethods.CfDib, out byte[]? readDib));
            Assert.NotNull(readDib);
            Assert.True(ClipboardPayloadCodec.TryParseDibToBgra32(readDib, out ClipboardBitmapData? parsedDib));
            Assert.NotNull(parsedDib);
            Assert.Equal(bgra, parsedDib.Bgra32Pixels.ToArray());

            Assert.True(service.TryGetImage(out ClipboardImageData? readImg));
            Assert.NotNull(readImg);
            Assert.True(readImg.HasPng);
            Assert.Equal(validPng, readImg.PngBytes.ToArray());
            Assert.True(readImg.HasBitmap);
            Assert.Equal(bgra, readImg.Bitmap!.Bgra32Pixels.ToArray());

            // 3. SetImagePng 纯 PNG 实机往返
            Assert.True(service.SetImagePng(validPng));
            Assert.True(service.TryGetImage(out ClipboardImageData? readPngOnly));
            Assert.NotNull(readPngOnly);
            Assert.True(readPngOnly.HasPng);
            Assert.Equal(validPng, readPngOnly.PngBytes.ToArray());

            // 4. 多图 CF_HDROP + Preferred DropEffect (DROPEFFECT_COPY) 实机往返
            string fileA = Path.Combine(Path.GetTempPath(), "screenshotapp_test_1_中文.png");
            string fileB = Path.Combine(Path.GetTempPath(), "screenshotapp_test_2.png");
            Assert.True(service.SetFileDropList([fileA, fileB]));

            Assert.True(service.TryGetFileDropList(out IReadOnlyList<string> readPaths, out uint readDropEffect));
            Assert.Equal([Path.GetFullPath(fileA), Path.GetFullPath(fileB)], readPaths);
            Assert.Equal(NativeMethods.DropEffectCopy, readDropEffect);
        }
        finally
        {
            // 恢复宿主剪贴板原始内容（或清空临时测试数据），避免遗留假文件路径污染宿主桌面。
            if (hostSnapshot.Count > 0)
            {
                _ = service.WriteRawFormats(hostSnapshot);
            }
            else
            {
                _ = service.ClearClipboard();
            }
        }
    }

    private sealed class FakeClipboardBackend : IWin32ClipboardBackend
    {
        private readonly Dictionary<string, uint> _registeredFormats = new(StringComparer.Ordinal);
        private readonly Dictionary<nint, byte[]> _allocations = [];
        private uint _nextFormatId = 0xC000u;
        private nint _nextHandle = new(0x1000);
        private int _setDataCalls;

        public int FailOpenCount { get; set; }

        public int? FailSetDataOnCallNumber { get; set; }

        public bool FailGlobalLock { get; set; }

        public ClipboardBitmapData? BitmapHandleResult { get; set; }

        public int OpenCallCount { get; private set; }

        public int CloseCallCount { get; private set; }

        public int EmptyCallCount { get; private set; }

        public List<int> SleepDelays { get; } = [];

        public List<nint> AllocatedHandles { get; } = [];

        public List<nint> FreedHandles { get; } = [];

        public List<nint> SystemOwnedHandles { get; } = [];

        public Dictionary<uint, byte[]> ClipboardData { get; } = [];

        public uint RegisterFormat(string formatName)
        {
            if (!_registeredFormats.TryGetValue(formatName, out uint id))
            {
                id = _nextFormatId++;
                _registeredFormats[formatName] = id;
            }

            return id;
        }

        public bool OpenClipboard(nint ownerHwnd)
        {
            OpenCallCount++;
            return OpenCallCount > FailOpenCount;
        }

        public bool CloseClipboard()
        {
            CloseCallCount++;
            return true;
        }

        public bool EmptyClipboard()
        {
            EmptyCallCount++;
            ClipboardData.Clear();
            return true;
        }

        public bool IsFormatAvailable(uint format) => ClipboardData.ContainsKey(format);

        public nint GlobalAllocMoveable(nuint byteLength)
        {
            nint handle = _nextHandle;
            _nextHandle += 16;
            _allocations[handle] = new byte[(int)byteLength];
            AllocatedHandles.Add(handle);
            return handle;
        }

        public nint GlobalLock(nint handle)
        {
            if (FailGlobalLock || !_allocations.ContainsKey(handle))
            {
                return nint.Zero;
            }

            return handle;
        }

        public bool GlobalUnlock(nint handle) => true;

        public nint GlobalFree(nint handle)
        {
            FreedHandles.Add(handle);
            _ = _allocations.Remove(handle);
            return nint.Zero;
        }

        public nuint GlobalSize(nint handle)
        {
            return _allocations.TryGetValue(handle, out byte[]? data)
                ? (nuint)data.Length
                : 0;
        }

        public nint SetClipboardData(uint format, nint globalHandle)
        {
            _setDataCalls++;
            if (FailSetDataOnCallNumber == _setDataCalls)
            {
                return nint.Zero;
            }

            SystemOwnedHandles.Add(globalHandle);
            ClipboardData[format] = _allocations[globalHandle].ToArray();
            return globalHandle;
        }

        public nint GetClipboardData(uint format)
        {
            if (!ClipboardData.TryGetValue(format, out byte[]? data))
            {
                return nint.Zero;
            }

            nint handle = _nextHandle;
            _nextHandle += 16;
            _allocations[handle] = data.ToArray();
            return handle;
        }

        public void WriteMemory(nint destination, ReadOnlySpan<byte> source)
        {
            source.CopyTo(_allocations[destination]);
        }

        public byte[] ReadMemory(nint source, int length)
        {
            return _allocations[source][..length].ToArray();
        }

        public void Sleep(int milliseconds)
        {
            SleepDelays.Add(milliseconds);
        }

        public IReadOnlyList<string> EnumerateFormatNames()
        {
            List<string> names = [];
            foreach (uint fmt in ClipboardData.Keys)
            {
                string name = fmt switch
                {
                    NativeMethods.CfBitmap => "CF_BITMAP",
                    NativeMethods.CfDib => "CF_DIB",
                    NativeMethods.CfUnicodeText => "CF_UNICODETEXT",
                    NativeMethods.CfHDrop => "CF_HDROP",
                    NativeMethods.CfDibV5 => "CF_DIBV5",
                    _ => _registeredFormats.FirstOrDefault(kv => kv.Value == fmt).Key ?? $"Format({fmt})"
                };
                names.Add(name);
            }

            return names;
        }

        public bool TryReadBitmapHandle(out ClipboardBitmapData? bitmap)
        {
            bitmap = BitmapHandleResult;
            return bitmap is not null;
        }
    }
}
