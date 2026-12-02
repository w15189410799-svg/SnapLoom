using System.IO.Compression;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class OcrPackManagerTests
{
    [Fact]
    public async Task InstallFromRemote_ValidatesSha256AtomicallyCommitsAndSupportsMirrorFallback()
    {
        using TempPackWorkspace workspace = new();
        SyntheticPackFixture fixture = SyntheticPackFixture.Create();

        using InMemoryRangeHttpHandler handler = new();
        fixture.RegisterOn(handler, corruptPrimaryMirror: true);
        using HttpClient client = new(handler);

        int stopWorkerCalls = 0;
        OcrPackManager manager = new(
            fixture.Manifest,
            workspace.Locator,
            client,
            stopActiveWorkerAsync: _ =>
            {
                Interlocked.Increment(ref stopWorkerCalls);
                return Task.CompletedTask;
            });

        List<OcrPackTransferProgress> progressSnapshots = [];
        Progress<OcrPackTransferProgress> progress = new(p =>
        {
            lock (progressSnapshots)
            {
                progressSnapshots.Add(p);
            }
        });

        OcrPackOperationResult result = await manager.InstallFromRemoteAsync(progress);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.False(result.Cancelled);
        Assert.Equal(5, result.DownloadedFileCount);
        Assert.Equal(0, result.ReusedFileCount);
        Assert.Equal(1, stopWorkerCalls);
        Assert.True(workspace.Locator.Inspect().IsReady);
        Assert.Empty(Directory.GetDirectories(workspace.RootDir, ".staging-*"));
        Assert.Empty(Directory.GetDirectories(workspace.RootDir, ".backup-*"));
        Assert.NotEmpty(progressSnapshots);

        // 全部文件完好时再次调用校验/修复：零网络请求且不重启 Worker。
        int requestsBeforeVerify = handler.RequestCount;
        OcrPackOperationResult verifyResult = await manager.InstallFromRemoteAsync();
        Assert.True(verifyResult.Succeeded);
        Assert.Equal(5, verifyResult.ReusedFileCount);
        Assert.Equal(0, verifyResult.DownloadedFileCount);
        Assert.Equal(requestsBeforeVerify, handler.RequestCount);
        Assert.Equal(1, stopWorkerCalls);

        // 破坏单个文件后触发修复：复用其余 4 个文件，仅重下损坏的 1 个文件。
        string dictPath = Path.Combine(workspace.PackDir, OcrPackLocator.DictFileName);
        await File.WriteAllBytesAsync(dictPath, [0x00, 0x01, 0x02]);
        OcrPackOperationResult repairResult = await manager.InstallFromRemoteAsync();
        Assert.True(repairResult.Succeeded, repairResult.ErrorMessage);
        Assert.Equal(4, repairResult.ReusedFileCount);
        Assert.Equal(1, repairResult.DownloadedFileCount);
        Assert.Equal(2, stopWorkerCalls);
        Assert.Equal(fixture.Files[OcrPackLocator.DictFileName], await File.ReadAllBytesAsync(dictPath));
    }

    [Fact]
    public async Task InstallFromRemote_WhenSha256Tampered_AbortsPreservesExistingPackAndCleansStaging()
    {
        using TempPackWorkspace workspace = new();
        SyntheticPackFixture fixture = SyntheticPackFixture.Create(singleMirrorOnly: true);

        using InMemoryRangeHttpHandler handler = new();
        fixture.RegisterOn(handler, tamperDetFile: true);
        using HttpClient client = new(handler);

        int stopWorkerCalls = 0;
        OcrPackManager manager = new(
            fixture.Manifest,
            workspace.Locator,
            client,
            stopActiveWorkerAsync: _ =>
            {
                stopWorkerCalls++;
                return Task.CompletedTask;
            });

        OcrPackOperationResult result = await manager.InstallFromRemoteAsync();

        Assert.False(result.Succeeded);
        Assert.False(result.Cancelled);
        Assert.Contains("SHA-256", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, stopWorkerCalls);
        Assert.False(workspace.Locator.Inspect().IsReady);
        Assert.Empty(Directory.GetDirectories(workspace.RootDir, ".staging-*"));
    }

    [Fact]
    public async Task InstallFromRemote_WhenCancelledMidDownload_CleansStagingCompletely()
    {
        using TempPackWorkspace workspace = new();
        SyntheticPackFixture fixture = SyntheticPackFixture.Create(singleMirrorOnly: true);

        using CancellationTokenSource cts = new();
        using InMemoryRangeHttpHandler handler = new();
        fixture.RegisterOn(handler);
        int seenGets = 0;
        handler.CustomInterceptor = (req, _) =>
        {
            if (req.Method == HttpMethod.Get && Interlocked.Increment(ref seenGets) == 2)
            {
                cts.Cancel();
            }

            return Task.FromResult<HttpResponseMessage?>(null);
        };
        using HttpClient client = new(handler);

        OcrPackManager manager = new(fixture.Manifest, workspace.Locator, client);
        OcrPackOperationResult result = await manager.InstallFromRemoteAsync(cancellationToken: cts.Token);

        Assert.False(result.Succeeded);
        Assert.True(result.Cancelled);
        Assert.False(workspace.Locator.Inspect().IsReady);
        Assert.Empty(Directory.GetDirectories(workspace.RootDir, ".staging-*"));
    }

    [Fact]
    public async Task ImportFromDirectoryAndUninstall_ValidatesSha256AndInvokesWorkerStopBeforeDeletion()
    {
        using TempPackWorkspace workspace = new();
        SyntheticPackFixture fixture = SyntheticPackFixture.Create(singleMirrorOnly: true);

        string importDir = Path.Combine(workspace.RootDir, "local-source");
        Directory.CreateDirectory(importDir);

        using InMemoryRangeHttpHandler unusedHandler = new();
        using HttpClient client = new(unusedHandler);

        List<string> lifecycleEvents = [];
        OcrPackManager manager = new(
            fixture.Manifest,
            workspace.Locator,
            client,
            stopActiveWorkerAsync: _ =>
            {
                lifecycleEvents.Add("stop-worker:" + (Directory.Exists(workspace.PackDir) ? "exists" : "absent"));
                return Task.CompletedTask;
            });

        // 1. 缺文件目录拒绝导入
        OcrPackOperationResult missingResult = await manager.ImportFromDirectoryAsync(importDir);
        Assert.False(missingResult.Succeeded);
        Assert.Contains("缺少必需离线包文件", missingResult.ErrorMessage, StringComparison.Ordinal);

        // 2. 写入全部 5 个合法文件 -> 成功导入并通过 SHA-256 原子安装
        foreach ((string name, byte[] bytes) in fixture.Files)
        {
            await File.WriteAllBytesAsync(Path.Combine(importDir, name), bytes);
        }

        OcrPackOperationResult importResult = await manager.ImportFromDirectoryAsync(importDir);
        Assert.True(importResult.Succeeded, importResult.ErrorMessage);
        Assert.True(workspace.Locator.Inspect().IsReady);
        Assert.Equal(0, unusedHandler.RequestCount);
        Assert.Empty(Directory.GetDirectories(workspace.RootDir, ".staging-*"));

        // 3. 卸载前必须先调用停机回调（此时目录尚存），随后彻底删除 v6-tiny 目录
        OcrPackOperationResult uninstallResult = await manager.UninstallAsync();
        Assert.True(uninstallResult.Succeeded, uninstallResult.ErrorMessage);
        Assert.False(Directory.Exists(workspace.PackDir));
        Assert.False(workspace.Locator.Inspect().IsReady);
        Assert.Contains("stop-worker:exists", lifecycleEvents);
    }

    private sealed class TempPackWorkspace : IDisposable
    {
        public TempPackWorkspace()
        {
            RootDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_PackMgr_{Guid.NewGuid():N}");
            PackDir = Path.Combine(RootDir, OcrPackLocator.DefaultPackId);
            Directory.CreateDirectory(RootDir);
            Locator = new OcrPackLocator(PackDir);
        }

        public string RootDir { get; }
        public string PackDir { get; }
        public OcrPackLocator Locator { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootDir))
                {
                    Directory.Delete(RootDir, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private sealed class SyntheticPackFixture
    {
        private readonly byte[] _nupkgZip;

        private SyntheticPackFixture(Dictionary<string, byte[]> files, byte[] nupkgZip, OcrPackDescriptor manifest)
        {
            Files = files;
            _nupkgZip = nupkgZip;
            Manifest = manifest;
        }

        public Dictionary<string, byte[]> Files { get; }
        public OcrPackDescriptor Manifest { get; }

        public static SyntheticPackFixture Create(bool singleMirrorOnly = false)
        {
            Dictionary<string, byte[]> files = new(StringComparer.Ordinal)
            {
                [OcrPackLocator.DetModelFileName] = CreateBytes(2048, 1),
                [OcrPackLocator.RecModelFileName] = CreateBytes(4096, 2),
                [OcrPackLocator.DictFileName] = CreateBytes(512, 3),
                [OcrPackLocator.ClsModelFileName] = CreateBytes(1024, 4),
                [OcrPackLocator.OnnxRuntimeFileName] = CreateBytes(6144, 5)
            };

            byte[] nupkgZip = InMemoryRangeHttpHandler.BuildZipArchive(
                ("runtimes/linux-x64/native/libonnxruntime.so", CreateBytes(16384, 9), CompressionLevel.NoCompression),
                ("runtimes/win-x64/native/onnxruntime.dll", files[OcrPackLocator.OnnxRuntimeFileName], CompressionLevel.Optimal));

            List<OcrPackFileEntry> entries = [];
            foreach ((string name, byte[] bytes) in files)
            {
                bool isArchive = name == OcrPackLocator.OnnxRuntimeFileName;
                Uri primary = new(isArchive ? "https://mirror1.test/ort.nupkg" : $"https://mirror1.test/{name}");
                Uri fallback = new(isArchive ? "https://mirror2.test/ort.nupkg" : $"https://mirror2.test/{name}");
                IReadOnlyList<Uri> urls = singleMirrorOnly ? [primary] : [primary, fallback];

                entries.Add(new OcrPackFileEntry(
                    name,
                    bytes.Length,
                    OcrPackHashHelper.ComputeSha256Hex(bytes),
                    urls,
                    isArchive ? "runtimes/win-x64/native/onnxruntime.dll" : null));
            }

            return new SyntheticPackFixture(files, nupkgZip, new OcrPackDescriptor("v6-tiny", "PP-OCRv6 Tiny", entries));
        }

        public void RegisterOn(InMemoryRangeHttpHandler handler, bool corruptPrimaryMirror = false, bool tamperDetFile = false)
        {
            foreach ((string name, byte[] bytes) in Files)
            {
                if (name == OcrPackLocator.OnnxRuntimeFileName)
                {
                    handler.AddResource("https://mirror1.test/ort.nupkg", _nupkgZip, supportsRange: !corruptPrimaryMirror);
                    handler.AddResource("https://mirror2.test/ort.nupkg", _nupkgZip, supportsRange: true);
                    continue;
                }

                byte[] primaryPayload = bytes;
                if ((corruptPrimaryMirror || tamperDetFile) && name == OcrPackLocator.DetModelFileName)
                {
                    primaryPayload = bytes.ToArray();
                    primaryPayload[0] ^= 0xFF;
                }

                handler.AddResource($"https://mirror1.test/{name}", primaryPayload);
                handler.AddResource($"https://mirror2.test/{name}", bytes);
            }
        }

        private static byte[] CreateBytes(int length, int seed)
        {
            byte[] buf = new byte[length];
            new Random(seed).NextBytes(buf);
            return buf;
        }
    }
}
