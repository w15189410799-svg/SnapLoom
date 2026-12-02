using System.IO.Compression;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class OcrMultiPackManagerTests
{
    [Fact]
    public async Task InstallMultipleOfficialPacks_ReusesSharedRuntimeWithZeroTrafficAndUninstallCleansConditionally()
    {
        using TempRootWorkspace workspace = new();
        SyntheticMultiPackFixture fixture = SyntheticMultiPackFixture.Create();

        List<string> requestedUrls = [];
        using InMemoryRangeHttpHandler handler = new();
        fixture.RegisterOn(handler);
        handler.CustomInterceptor = (req, _) =>
        {
            requestedUrls.Add(req.RequestUri?.AbsoluteUri ?? string.Empty);
            return Task.FromResult<HttpResponseMessage?>(null);
        };
        using HttpClient client = new(handler);

        int stopCalls = 0;
        OcrPackManager manager = new(
            fixture.Catalog,
            workspace.Locator,
            client,
            stopActiveWorkerAsync: _ =>
            {
                Interlocked.Increment(ref stopCalls);
                return Task.CompletedTask;
            });

        // 1. 首次安装 v6-tiny：下载 2 个共享运行时 + 3 个模型文件，分别落入 runtime\ 与 packs\v6-tiny\。
        OcrPackOperationResult v6Result = await manager.InstallFromRemoteAsync("v6-tiny");
        Assert.True(v6Result.Succeeded, v6Result.ErrorMessage);
        Assert.Equal(5, v6Result.DownloadedFileCount);
        Assert.Equal(0, v6Result.ReusedFileCount);
        Assert.True(workspace.Locator.InspectRuntime().IsReady);
        OcrPackStatus v6Status = workspace.Locator.InspectPack("v6-tiny");
        Assert.True(v6Status.IsReady);
        Assert.False(v6Status.IsLegacyLayout);
        Assert.Equal(workspace.Locator.RuntimeDirectory, v6Status.RuntimeDirectory);
        Assert.Equal(OcrModelPreset.PPOCRv6Tiny, v6Status.ModelPreset);

        // 2. 安装第二个包 v5-mobile：零流量复用共享 runtime\，仅下载 v5-mobile 专属 3 文件。
        requestedUrls.Clear();
        OcrPackOperationResult v5Result = await manager.InstallFromRemoteAsync("v5-mobile");
        Assert.True(v5Result.Succeeded, v5Result.ErrorMessage);
        Assert.Equal(3, v5Result.DownloadedFileCount);
        Assert.Equal(2, v5Result.ReusedFileCount);
        Assert.DoesNotContain(requestedUrls, u => u.Contains("ort.nupkg", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(requestedUrls, u => u.Contains(OcrPackLocator.ClsModelFileName, StringComparison.OrdinalIgnoreCase));

        OcrPackStatus v5Status = workspace.Locator.InspectPack("v5-mobile");
        Assert.True(v5Status.IsReady);
        Assert.Equal(OcrModelPreset.PPOCRv5, v5Status.ModelPreset);
        Assert.Equal(workspace.Locator.RuntimeDirectory, v5Status.RuntimeDirectory);

        // 3. 卸载 v6-tiny：删除 packs\v6-tiny\，但因 v5-mobile 仍在，共享 runtime\ 必须保留。
        OcrPackOperationResult uninstallV6 = await manager.UninstallPackAsync("v6-tiny");
        Assert.True(uninstallV6.Succeeded, uninstallV6.ErrorMessage);
        Assert.False(uninstallV6.RuntimeRemoved);
        Assert.False(workspace.Locator.InspectPack("v6-tiny").IsReady);
        Assert.True(workspace.Locator.InspectRuntime().IsReady);
        Assert.True(workspace.Locator.InspectPack("v5-mobile").IsReady);

        // 4. 卸载最后一个包 v5-mobile：已无任何语言包，自动连带清理共享 runtime\ 释放全部空间。
        OcrPackOperationResult uninstallV5 = await manager.UninstallPackAsync("v5-mobile");
        Assert.True(uninstallV5.Succeeded, uninstallV5.ErrorMessage);
        Assert.True(uninstallV5.RuntimeRemoved);
        Assert.False(workspace.Locator.InspectPack("v5-mobile").IsReady);
        Assert.False(Directory.Exists(workspace.Locator.RuntimeDirectory));
        Assert.True(stopCalls >= 4);
    }

    [Fact]
    public async Task LegacyV6TinyDirectory_IsRecognizedSeamlesslyAndReusedWithZeroTrafficWhenInstallingV5Mobile()
    {
        using TempRootWorkspace workspace = new();
        SyntheticMultiPackFixture fixture = SyntheticMultiPackFixture.Create();

        // 模拟旧版 Task 25~26 遗留布局：全部 5 文件位于 ocr-packs\v6-tiny\（无 runtime\ 与 packs\）。
        string legacyDir = workspace.Locator.LegacyV6TinyDirectory;
        Directory.CreateDirectory(legacyDir);
        foreach ((string name, byte[] bytes) in fixture.RuntimeFiles)
        {
            await File.WriteAllBytesAsync(Path.Combine(legacyDir, name), bytes);
        }

        foreach ((string name, byte[] bytes) in fixture.V6Files)
        {
            await File.WriteAllBytesAsync(Path.Combine(legacyDir, name), bytes);
        }

        OcrPackStatus legacyStatus = workspace.Locator.InspectPack("v6-tiny");
        Assert.True(legacyStatus.IsReady);
        Assert.True(legacyStatus.IsLegacyLayout);
        Assert.Equal(legacyDir, legacyStatus.PackDirectory);

        // 安装 v5-mobile 时应自动从旧 ocr-packs\v6-tiny\ 拷贝并校验复用 runtime\，不触发 runtime 网络下载。
        List<string> requestedUrls = [];
        using InMemoryRangeHttpHandler handler = new();
        fixture.RegisterOn(handler);
        handler.CustomInterceptor = (req, _) =>
        {
            requestedUrls.Add(req.RequestUri?.AbsoluteUri ?? string.Empty);
            return Task.FromResult<HttpResponseMessage?>(null);
        };
        using HttpClient client = new(handler);

        OcrPackManager manager = new(fixture.Catalog, workspace.Locator, client);
        OcrPackOperationResult v5Result = await manager.InstallFromRemoteAsync("v5-mobile");

        Assert.True(v5Result.Succeeded, v5Result.ErrorMessage);
        Assert.Equal(3, v5Result.DownloadedFileCount);
        Assert.Equal(2, v5Result.ReusedFileCount);
        Assert.True(workspace.Locator.InspectRuntime().IsReady);
        Assert.True(workspace.Locator.InspectPack("v5-mobile").IsReady);
        Assert.DoesNotContain(requestedUrls, u => u.Contains("ort.nupkg", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(requestedUrls, u => u.Contains(OcrPackLocator.ClsModelFileName, StringComparison.OrdinalIgnoreCase));

        // 卸载 v6-tiny 时应兼容清理旧目录 ocr-packs\v6-tiny\，且保留 runtime\ 给 v5-mobile。
        OcrPackOperationResult uninstallLegacy = await manager.UninstallPackAsync("v6-tiny");
        Assert.True(uninstallLegacy.Succeeded, uninstallLegacy.ErrorMessage);
        Assert.False(uninstallLegacy.RuntimeRemoved);
        Assert.False(Directory.Exists(legacyDir));
        Assert.True(workspace.Locator.InspectPack("v5-mobile").IsReady);
    }

    [Fact]
    public async Task ImportFromDirectory_WhenSourceLacksRuntime_ReusesExistingSharedRuntimeWithoutNetwork()
    {
        using TempRootWorkspace workspace = new();
        SyntheticMultiPackFixture fixture = SyntheticMultiPackFixture.Create();

        // 先在本地放置共享 runtime\。
        Directory.CreateDirectory(workspace.Locator.RuntimeDirectory);
        foreach ((string name, byte[] bytes) in fixture.RuntimeFiles)
        {
            await File.WriteAllBytesAsync(Path.Combine(workspace.Locator.RuntimeDirectory, name), bytes);
        }

        // 本地待导入目录仅包含 v5-mobile 的 3 个模型文件（无 runtime）。
        string importDir = Path.Combine(workspace.RootDir, "v5-import-only-models");
        Directory.CreateDirectory(importDir);
        foreach ((string name, byte[] bytes) in fixture.V5Files)
        {
            await File.WriteAllBytesAsync(Path.Combine(importDir, name), bytes);
        }

        using InMemoryRangeHttpHandler handler = new();
        using HttpClient client = new(handler);
        OcrPackManager manager = new(fixture.Catalog, workspace.Locator, client);

        Assert.Equal("v5-mobile", manager.TryDetectOfficialPackInDirectory(importDir));
        OcrPackOperationResult importResult = await manager.ImportFromDirectoryAsync("v5-mobile", importDir);
        Assert.True(importResult.Succeeded, importResult.ErrorMessage);
        Assert.Equal(0, handler.RequestCount);
        Assert.True(workspace.Locator.InspectPack("v5-mobile").IsReady);
    }

    [Fact]
    public void CustomPackJsonDiscovery_LoadsValidCommunityPacksAndSilentlyRejectsUnsafeOrBrokenManifests()
    {
        using TempRootWorkspace workspace = new();
        Directory.CreateDirectory(workspace.Locator.RuntimeDirectory);
        File.WriteAllBytes(Path.Combine(workspace.Locator.RuntimeDirectory, OcrPackLocator.OnnxRuntimeFileName), [1, 2]);
        File.WriteAllBytes(Path.Combine(workspace.Locator.RuntimeDirectory, OcrPackLocator.ClsModelFileName), [3, 4]);

        // 1. 合法社区韩语包
        string validDir = Path.Combine(workspace.Locator.PacksCollectionDirectory, "ko-community");
        Directory.CreateDirectory(validDir);
        File.WriteAllText(
            Path.Combine(validDir, "pack.json"),
            """
            {
              "id": "ko_v5-community",
              "displayName": "Korean PP-OCRv5",
              "languages": "ko,en",
              "preset": "PPOCRv5",
              "detFile": "ko_det.onnx",
              "recFile": "ko_rec.onnx",
              "dictFile": "ko_dict.txt"
            }
            """);
        File.WriteAllBytes(Path.Combine(validDir, "ko_det.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(validDir, "ko_rec.onnx"), [2]);
        File.WriteAllText(Path.Combine(validDir, "ko_dict.txt"), "가\n");

        // 2. 路径穿越攻击（detFile 含 ../）-> 必须静默拦截
        WriteCustomPack(workspace, "evil-traversal", """
            {"id":"evil-1","displayName":"Evil","languages":"ru","preset":"PPOCRv5","detFile":"../secret.onnx","recFile":"r.onnx","dictFile":"d.txt"}
            """);

        // 3. 官方保留 ID 冲突（id = v6-tiny / v5-mobile / runtime）-> 必须静默拦截
        WriteCustomPack(workspace, "conflict-official", """
            {"id":"v5-mobile","displayName":"Fake V5","languages":"ja","preset":"PPOCRv5","detFile":"a.onnx","recFile":"b.onnx","dictFile":"c.txt"}
            """);

        // 4. 非法 ID（大写 / 超长）与非法/数字 preset -> 必须静默拦截
        WriteCustomPack(workspace, "bad-preset", """
            {"id":"ru-pack","displayName":"Bad Preset","languages":"ru","preset":"PPOCRv99","detFile":"a.onnx","recFile":"b.onnx","dictFile":"c.txt"}
            """);
        WriteCustomPack(workspace, "numeric-preset", """
            {"id":"de-pack","displayName":"Num Preset","languages":"de","preset":1,"detFile":"a.onnx","recFile":"b.onnx","dictFile":"c.txt"}
            """);
        WriteCustomPack(workspace, "uppercase-id", """
            {"id":"Bad_ID","displayName":"Upper","languages":"fr","preset":"PPOCRv6Tiny","detFile":"a.onnx","recFile":"b.onnx","dictFile":"c.txt"}
            """);

        // 5. 损坏 JSON -> 静默跳过绝不抛异常
        WriteCustomPack(workspace, "corrupt-json", "{ not-valid-json");

        IReadOnlyList<OcrDiscoveredPack> customPacks = workspace.Locator.DiscoverCustomPacks();
        OcrDiscoveredPack onlyValid = Assert.Single(customPacks);
        Assert.Equal("ko_v5-community", onlyValid.Descriptor.PackId);
        Assert.Equal("Korean PP-OCRv5", onlyValid.Descriptor.DisplayName);
        Assert.Equal(OcrModelPreset.PPOCRv5, onlyValid.Descriptor.ModelPreset);
        Assert.True(onlyValid.Descriptor.IsCustomPack);
        Assert.True(onlyValid.Status.IsReady);
        Assert.Equal(Path.Combine(validDir, "ko_rec.onnx"), onlyValid.Status.RecModelPath);
    }

    [Fact]
    public async Task UninstallPack_CustomPackWithCollidingFolderNameAndUnknownId_NeverDeletesUnrelatedDirectories()
    {
        using TempRootWorkspace workspace = new();
        SyntheticMultiPackFixture fixture = SyntheticMultiPackFixture.Create();

        Directory.CreateDirectory(workspace.Locator.RuntimeDirectory);
        foreach ((string name, byte[] bytes) in fixture.RuntimeFiles)
        {
            await File.WriteAllBytesAsync(Path.Combine(workspace.Locator.RuntimeDirectory, name), bytes);
        }

        // 目录 packs\my-korean\ 声明 id="ko-v5"，而目录 packs\ko-v5\ 存放另一个社区包 id="ru-v5" 与用户文件。
        string koreanDir = Path.Combine(workspace.Locator.PacksCollectionDirectory, "my-korean");
        Directory.CreateDirectory(koreanDir);
        File.WriteAllText(
            Path.Combine(koreanDir, "pack.json"),
            """
            {"id":"ko-v5","displayName":"Korean V5","languages":"ko","preset":"PPOCRv5","detFile":"det.onnx","recFile":"rec.onnx","dictFile":"dict.txt"}
            """);
        File.WriteAllBytes(Path.Combine(koreanDir, "det.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(koreanDir, "rec.onnx"), [2]);
        File.WriteAllText(Path.Combine(koreanDir, "dict.txt"), "한\n");

        string collidingDir = Path.Combine(workspace.Locator.PacksCollectionDirectory, "ko-v5");
        Directory.CreateDirectory(collidingDir);
        File.WriteAllText(
            Path.Combine(collidingDir, "pack.json"),
            """
            {"id":"ru-v5","displayName":"Russian V5","languages":"ru","preset":"PPOCRv5","detFile":"r_det.onnx","recFile":"r_rec.onnx","dictFile":"r_dict.txt"}
            """);
        File.WriteAllBytes(Path.Combine(collidingDir, "r_det.onnx"), [3]);
        File.WriteAllBytes(Path.Combine(collidingDir, "r_rec.onnx"), [4]);
        File.WriteAllText(Path.Combine(collidingDir, "r_dict.txt"), "Я\n");
        string keepFile = Path.Combine(collidingDir, "user-keep.txt");
        File.WriteAllText(keepFile, "must-not-be-deleted");

        // 额外放置一个与未知包 ID 同名的普通用户目录。
        string unknownNamedDir = Path.Combine(workspace.Locator.PacksCollectionDirectory, "ghost-pack");
        Directory.CreateDirectory(unknownNamedDir);
        string ghostUserFile = Path.Combine(unknownNamedDir, "notes.txt");
        File.WriteAllText(ghostUserFile, "keep-me");

        using InMemoryRangeHttpHandler handler = new();
        using HttpClient client = new(handler);
        OcrPackManager manager = new(fixture.Catalog, workspace.Locator, client);

        // 1. 卸载 ko-v5：仅删 packs\my-korean\，绝不可误删同名 packs\ko-v5\（ru-v5）。
        OcrPackOperationResult uninstallKo = await manager.UninstallPackAsync("ko-v5");
        Assert.True(uninstallKo.Succeeded, uninstallKo.ErrorMessage);
        Assert.False(uninstallKo.RuntimeRemoved);
        Assert.False(Directory.Exists(koreanDir));
        Assert.True(Directory.Exists(collidingDir));
        Assert.True(File.Exists(keepFile));
        Assert.True(workspace.Locator.InspectPack("ru-v5").IsReady);
        Assert.True(workspace.Locator.InspectRuntime().IsReady);

        // 2. 卸载不存在的未知包 ID "ghost-pack"：返回失败且绝不误删同名目录 packs\ghost-pack\。
        OcrPackOperationResult uninstallUnknown = await manager.UninstallPackAsync("ghost-pack");
        Assert.False(uninstallUnknown.Succeeded);
        Assert.True(Directory.Exists(unknownNamedDir));
        Assert.True(File.Exists(ghostUserFile));
        Assert.True(workspace.Locator.InspectPack("ru-v5").IsReady);
        Assert.True(workspace.Locator.InspectRuntime().IsReady);
    }

    [Fact]
    public async Task UninstallLegacyV6Tiny_WhenCustomPackCoexistsWithoutRuntimeDir_MigratesRuntimeBeforeDeletingLegacyDir()
    {
        using TempRootWorkspace workspace = new();
        SyntheticMultiPackFixture fixture = SyntheticMultiPackFixture.Create();

        // 仅在旧版 ocr-packs\v6-tiny\ 放置完整 5 文件（尚无 runtime\ 目录）。
        string legacyDir = workspace.Locator.LegacyV6TinyDirectory;
        Directory.CreateDirectory(legacyDir);
        foreach ((string name, byte[] bytes) in fixture.RuntimeFiles)
        {
            await File.WriteAllBytesAsync(Path.Combine(legacyDir, name), bytes);
        }

        foreach ((string name, byte[] bytes) in fixture.V6Files)
        {
            await File.WriteAllBytesAsync(Path.Combine(legacyDir, name), bytes);
        }

        // 在 packs\ko-community\ 放入合法社区包（只读复用旧目录运行时）。
        string customDir = Path.Combine(workspace.Locator.PacksCollectionDirectory, "ko-community");
        Directory.CreateDirectory(customDir);
        File.WriteAllText(
            Path.Combine(customDir, "pack.json"),
            """
            {"id":"ko-v5","displayName":"Korean V5","languages":"ko","preset":"PPOCRv5","detFile":"det.onnx","recFile":"rec.onnx","dictFile":"dict.txt"}
            """);
        File.WriteAllBytes(Path.Combine(customDir, "det.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(customDir, "rec.onnx"), [2]);
        File.WriteAllText(Path.Combine(customDir, "dict.txt"), "가\n");

        Assert.False(workspace.Locator.InspectRuntime().IsReady);
        Assert.True(workspace.Locator.InspectPack("v6-tiny").IsLegacyLayout);
        Assert.True(workspace.Locator.InspectPack("ko-v5").IsReady);

        using InMemoryRangeHttpHandler handler = new();
        using HttpClient client = new(handler);
        OcrPackManager manager = new(fixture.Catalog, workspace.Locator, client);

        // 卸载 v6-tiny：必须先将共享运行时原子迁移至 runtime\，再删除旧目录，确保社区包继续完整可用。
        OcrPackOperationResult uninstallV6 = await manager.UninstallPackAsync("v6-tiny");
        Assert.True(uninstallV6.Succeeded, uninstallV6.ErrorMessage);
        Assert.False(uninstallV6.RuntimeRemoved);
        Assert.False(Directory.Exists(legacyDir));
        Assert.True(workspace.Locator.InspectRuntime().IsReady);
        Assert.Empty(Directory.GetDirectories(workspace.PacksRootDir, ".staging-*"));

        OcrPackStatus customAfter = workspace.Locator.InspectPack("ko-v5");
        Assert.True(customAfter.IsReady);
        Assert.Equal(workspace.Locator.RuntimeDirectory, customAfter.RuntimeDirectory);
        foreach ((string name, byte[] expectedBytes) in fixture.RuntimeFiles)
        {
            Assert.Equal(expectedBytes, await File.ReadAllBytesAsync(Path.Combine(workspace.Locator.RuntimeDirectory, name)));
        }
    }

    [Fact]
    public async Task UninstallLegacyV6Tiny_WhenLegacyRuntimeCorruptedAndCustomPackCoexists_AbortsWithoutDeletingLegacyDir()
    {
        using TempRootWorkspace workspace = new();
        SyntheticMultiPackFixture fixture = SyntheticMultiPackFixture.Create();

        string legacyDir = workspace.Locator.LegacyV6TinyDirectory;
        Directory.CreateDirectory(legacyDir);
        foreach ((string name, byte[] bytes) in fixture.RuntimeFiles)
        {
            byte[] payload = name == OcrPackLocator.OnnxRuntimeFileName ? [0xDE, 0xAD] : bytes;
            await File.WriteAllBytesAsync(Path.Combine(legacyDir, name), payload);
        }

        foreach ((string name, byte[] bytes) in fixture.V6Files)
        {
            await File.WriteAllBytesAsync(Path.Combine(legacyDir, name), bytes);
        }

        string customDir = Path.Combine(workspace.Locator.PacksCollectionDirectory, "ko-community");
        Directory.CreateDirectory(customDir);
        File.WriteAllText(
            Path.Combine(customDir, "pack.json"),
            """
            {"id":"ko-v5","displayName":"Korean V5","languages":"ko","preset":"PPOCRv5","detFile":"det.onnx","recFile":"rec.onnx","dictFile":"dict.txt"}
            """);
        File.WriteAllBytes(Path.Combine(customDir, "det.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(customDir, "rec.onnx"), [2]);
        File.WriteAllText(Path.Combine(customDir, "dict.txt"), "가\n");

        using InMemoryRangeHttpHandler handler = new();
        using HttpClient client = new(handler);
        OcrPackManager manager = new(fixture.Catalog, workspace.Locator, client);

        // 旧目录运行时校验失败时，必须中止卸载并保留旧目录，且不遗留 .staging-* 目录。
        OcrPackOperationResult result = await manager.UninstallPackAsync("v6-tiny");
        Assert.False(result.Succeeded);
        Assert.True(Directory.Exists(legacyDir));
        Assert.False(Directory.Exists(workspace.Locator.RuntimeDirectory));
        Assert.Empty(Directory.GetDirectories(workspace.PacksRootDir, ".staging-*"));
    }

    private static void WriteCustomPack(TempRootWorkspace workspace, string folderName, string json)
    {
        string dir = Path.Combine(workspace.Locator.PacksCollectionDirectory, folderName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "pack.json"), json);
    }

    private sealed class TempRootWorkspace : IDisposable
    {
        public TempRootWorkspace()
        {
            RootDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_MultiPack_{Guid.NewGuid():N}");
            PacksRootDir = Path.Combine(RootDir, "ocr-packs");
            Directory.CreateDirectory(PacksRootDir);
            Locator = OcrPackLocator.CreateForRoot(PacksRootDir);
        }

        public string RootDir { get; }
        public string PacksRootDir { get; }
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

    private sealed class SyntheticMultiPackFixture
    {
        private readonly byte[] _nupkgZip;

        private SyntheticMultiPackFixture(
            Dictionary<string, byte[]> runtimeFiles,
            Dictionary<string, byte[]> v6Files,
            Dictionary<string, byte[]> v5Files,
            byte[] nupkgZip,
            OcrPackCatalogDescriptor catalog)
        {
            RuntimeFiles = runtimeFiles;
            V6Files = v6Files;
            V5Files = v5Files;
            _nupkgZip = nupkgZip;
            Catalog = catalog;
        }

        public Dictionary<string, byte[]> RuntimeFiles { get; }
        public Dictionary<string, byte[]> V6Files { get; }
        public Dictionary<string, byte[]> V5Files { get; }
        public OcrPackCatalogDescriptor Catalog { get; }

        public static SyntheticMultiPackFixture Create()
        {
            Dictionary<string, byte[]> runtimeFiles = new(StringComparer.Ordinal)
            {
                [OcrPackLocator.ClsModelFileName] = CreateBytes(1024, 11),
                [OcrPackLocator.OnnxRuntimeFileName] = CreateBytes(4096, 12)
            };

            Dictionary<string, byte[]> v6Files = new(StringComparer.Ordinal)
            {
                [OcrPackLocator.DetModelFileName] = CreateBytes(1536, 21),
                [OcrPackLocator.RecModelFileName] = CreateBytes(2048, 22),
                [OcrPackLocator.DictFileName] = CreateBytes(512, 23)
            };

            Dictionary<string, byte[]> v5Files = new(StringComparer.Ordinal)
            {
                ["ch_PP-OCRv5_det_mobile.onnx"] = CreateBytes(2560, 31),
                ["ch_PP-OCRv5_rec_mobile.onnx"] = CreateBytes(3072, 32),
                ["ppocrv5_dict.txt"] = CreateBytes(768, 33)
            };

            byte[] nupkgZip = InMemoryRangeHttpHandler.BuildZipArchive(
                ("runtimes/linux-x64/native/libonnxruntime.so", CreateBytes(8192, 99), CompressionLevel.NoCompression),
                ("runtimes/win-x64/native/onnxruntime.dll", runtimeFiles[OcrPackLocator.OnnxRuntimeFileName], CompressionLevel.Optimal));

            OcrRuntimeDescriptor runtime = new(
            [
                MakeEntry(OcrPackLocator.ClsModelFileName, runtimeFiles[OcrPackLocator.ClsModelFileName]),
                MakeEntry(OcrPackLocator.OnnxRuntimeFileName, runtimeFiles[OcrPackLocator.OnnxRuntimeFileName], isArchive: true)
            ]);

            OcrPackDescriptor v6 = new(
                "v6-tiny",
                "PP-OCRv6 Tiny",
                [.. v6Files.Select(kv => MakeEntry(kv.Key, kv.Value))],
                ModelPreset: OcrModelPreset.PPOCRv6Tiny,
                Languages: "zh-Hans,en",
                DetModelFileName: OcrPackLocator.DetModelFileName,
                RecModelFileName: OcrPackLocator.RecModelFileName,
                DictFileName: OcrPackLocator.DictFileName,
                ShortLabel: "中英极速");

            OcrPackDescriptor v5 = new(
                "v5-mobile",
                "PP-OCRv5 Mobile",
                [.. v5Files.Select(kv => MakeEntry(kv.Key, kv.Value))],
                ModelPreset: OcrModelPreset.PPOCRv5,
                Languages: "zh-Hans,zh-Hant,ja,en",
                DetModelFileName: "ch_PP-OCRv5_det_mobile.onnx",
                RecModelFileName: "ch_PP-OCRv5_rec_mobile.onnx",
                DictFileName: "ppocrv5_dict.txt",
                ShortLabel: "中日英繁");

            return new SyntheticMultiPackFixture(runtimeFiles, v6Files, v5Files, nupkgZip, new OcrPackCatalogDescriptor(runtime, [v6, v5]));
        }

        public void RegisterOn(InMemoryRangeHttpHandler handler)
        {
            handler.AddResource("https://local.test/ort.nupkg", _nupkgZip, supportsRange: true);
            handler.AddResource($"https://local.test/{OcrPackLocator.ClsModelFileName}", RuntimeFiles[OcrPackLocator.ClsModelFileName]);
            foreach ((string name, byte[] bytes) in V6Files)
            {
                handler.AddResource($"https://local.test/{name}", bytes);
            }

            foreach ((string name, byte[] bytes) in V5Files)
            {
                handler.AddResource($"https://local.test/{name}", bytes);
            }
        }

        private static OcrPackFileEntry MakeEntry(string name, byte[] bytes, bool isArchive = false)
        {
            return new OcrPackFileEntry(
                name,
                bytes.Length,
                OcrPackHashHelper.ComputeSha256Hex(bytes),
                [new Uri(isArchive ? "https://local.test/ort.nupkg" : $"https://local.test/{name}")],
                isArchive ? "runtimes/win-x64/native/onnxruntime.dll" : null);
        }

        private static byte[] CreateBytes(int length, int seed)
        {
            byte[] buf = new byte[length];
            new Random(seed).NextBytes(buf);
            return buf;
        }
    }
}
