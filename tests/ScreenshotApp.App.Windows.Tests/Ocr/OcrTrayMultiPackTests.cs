using System.IO;
using System.Net;
using System.Net.Http;
using ScreenshotApp.App.Windows.Ocr;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Ocr;

public sealed class OcrTrayMultiPackTests
{
    [Fact]
    public async Task MultiPackTraySwitch_PersistsActivePackIdAndUninstallSwitchesToRemainingThenSystemFallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_TrayMulti_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);
            object persistLock = new();
            AppConfig currentConfig = AppConfig.CreateDefault() with
            {
                Ocr = new OcrPreferences
                {
                    EngineMode = OcrEngineMode.HighAccuracyOnnx,
                    ActivePackId = "v6-tiny"
                }
            };
            store.Save(currentConfig);

            string packsRoot = Path.Combine(tempDir, "ocr-packs");
            OcrPackLocator locator = OcrPackLocator.CreateForRoot(packsRoot, OcrPackCatalog.OfficialPacks);
            SeedRuntime(locator);
            SeedV6Tiny(locator);
            SeedV5Mobile(locator);
            SeedCustomKoreanPack(locator);

            using OcrEngineRouter router = new(
                new StubOcrService(() => true, "system-fallback"),
                new StubOcrService(() => locator.InspectPack("v6-tiny").IsReady || locator.InspectPack("v5-mobile").IsReady, "onnx"),
                currentConfig.Ocr.EngineMode);

            using HttpClient httpClient = new(new NotFoundHttpHandler());
            OcrPackManager manager = new(OcrPackCatalog.Default, locator, httpClient);
            List<(string Title, string Message, TrayBalloonIcon Icon)> balloons = [];
            int openDirClicks = 0;

            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: mode =>
                {
                    lock (persistLock)
                    {
                        currentConfig = (currentConfig with
                        {
                            Ocr = (currentConfig.Ocr with { EngineMode = mode }).Normalize()
                        }).Normalize();
                        store.Save(currentConfig);
                    }
                },
                isSystemChineseOnlyProvider: () => false,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)),
                persistActivePackId: packId =>
                {
                    lock (persistLock)
                    {
                        currentConfig = (currentConfig with
                        {
                            Ocr = (currentConfig.Ocr with { ActivePackId = packId }).Normalize()
                        }).Normalize();
                        store.Save(currentConfig);
                    }
                },
                openPacksDirectory: () => openDirClicks++);

            // 1. 初始顶层菜单列出全部 3 个已装语言包（官方 v6-tiny / v5-mobile + 社区韩语包），并高亮当前激活包
            TrayMenuItem initialMenu = controller.BuildTrayMenuItem();
            Assert.Equal("状态：高精度已就绪（PP-OCRv6 Tiny · 中英极速）", initialMenu.Children[0].Text);
            Assert.True(Assert.Single(initialMenu.Children, i => i.Text == "PP-OCRv6 Tiny（中英极速）").IsChecked);
            TrayMenuItem v5Item = Assert.Single(initialMenu.Children, i => i.Text == "PP-OCRv5 Mobile（中日英繁）");
            Assert.False(v5Item.IsChecked);
            TrayMenuItem customItem = Assert.Single(initialMenu.Children, i => i.Text.Contains("Korean Custom", StringComparison.Ordinal));
            Assert.False(customItem.IsChecked);

            // 点击打开语言包目录项
            TrayMenuItem manageMenu = Assert.Single(initialMenu.Children, i => i.Text == OcrTrayController.ManagePacksSubMenuTitle);
            TrayMenuItem openDirItem = Assert.Single(manageMenu.Children, i => i.Text == "打开语言包目录");
            openDirItem.OnClick!.Invoke();
            Assert.Equal(1, openDirClicks);

            // 2. 一键切换至 PP-OCRv5 Mobile -> 立即生效并持久化 ActivePackId = "v5-mobile"
            v5Item.OnClick!.Invoke();
            Assert.Equal("v5-mobile", router.ActivePackId);
            Assert.Equal("v5-mobile", store.Load().Config.Ocr.ActivePackId);

            TrayMenuItem afterSwitchMenu = controller.BuildTrayMenuItem();
            Assert.Equal("状态：高精度已就绪（PP-OCRv5 Mobile · 中日英繁）", afterSwitchMenu.Children[0].Text);
            Assert.True(Assert.Single(afterSwitchMenu.Children, i => i.Text == "PP-OCRv5 Mobile（中日英繁）").IsChecked);

            // 3. 切换至社区自定义包 -> 同样可热切换与持久化
            customItem.OnClick!.Invoke();
            Assert.Equal("ko-custom", router.ActivePackId);
            Assert.Equal("ko-custom", store.Load().Config.Ocr.ActivePackId);
            Assert.Contains("Korean Custom", controller.BuildTrayMenuItem().Children[0].Text, StringComparison.Ordinal);

            // 4. 卸载当前活跃的社区包 -> 保留共享 runtime\，自动切换回剩余默认已装包 v6-tiny 并持久化
            await controller.StartUninstallPackAsync("ko-custom").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(locator.InspectRuntime().IsReady);
            Assert.Equal("v6-tiny", router.ActivePackId);
            Assert.Equal("v6-tiny", store.Load().Config.Ocr.ActivePackId);
            Assert.Equal(OcrEngineMode.HighAccuracyOnnx, router.Mode);

            // 5. 切回 v5-mobile 后再卸载 v6-tiny（非活跃包）-> 保持 v5-mobile 活跃不变且保留 runtime\
            controller.SelectActivePack("v5-mobile");
            await controller.StartUninstallPackAsync("v6-tiny").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("v5-mobile", router.ActivePackId);
            Assert.Equal("v5-mobile", store.Load().Config.Ocr.ActivePackId);
            Assert.True(locator.InspectRuntime().IsReady);
            Assert.Equal(OcrEngineMode.HighAccuracyOnnx, router.Mode);

            // 6. 卸载最后一个剩余包 v5-mobile -> 连带清理共享 runtime\，自动切回 Auto 与默认 v6-tiny 并回退系统引擎
            await controller.StartUninstallPackAsync("v5-mobile").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(Directory.Exists(locator.RuntimeDirectory));
            Assert.Equal("v6-tiny", router.ActivePackId);
            Assert.Equal("v6-tiny", store.Load().Config.Ocr.ActivePackId);
            Assert.Equal(OcrEngineMode.Auto, router.Mode);
            Assert.Equal(OcrEngineMode.Auto, store.Load().Config.Ocr.EngineMode);

            OcrRecognitionResult fallbackResult = await router.RecognizeAsync(new OcrImageInput(4, 4, 16, new byte[64]));
            Assert.Equal(OcrStatus.Success, fallbackResult.Status);
            Assert.Equal("system-fallback", fallbackResult.Lines[0].Text);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    [Fact]
    public async Task DownloadNewOfficialPack_ReusesSharedRuntimeAndAutoActivatesAndPersistsPackId()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_TrayDownloadV5_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);
            AppConfig currentConfig = AppConfig.CreateDefault();
            store.Save(currentConfig);

            byte[] runtimeDll = [10, 20, 30, 40];
            byte[] clsOnnx = [50, 60, 70];
            byte[] v5Det = [1, 2, 3, 4, 5];
            byte[] v5Rec = [6, 7, 8, 9, 10, 11];
            byte[] v5Dict = "あいう\n"u8.ToArray();

            OcrRuntimeDescriptor runtimeDesc = new(
            [
                new OcrPackFileEntry(OcrPackLocator.OnnxRuntimeFileName, runtimeDll.Length, OcrPackHashHelper.ComputeSha256Hex(runtimeDll), [new Uri("https://local.test/ort.dll")]),
                new OcrPackFileEntry(OcrPackLocator.ClsModelFileName, clsOnnx.Length, OcrPackHashHelper.ComputeSha256Hex(clsOnnx), [new Uri("https://local.test/cls.onnx")])
            ]);
            OcrPackDescriptor v6Desc = new(
                "v6-tiny", "PP-OCRv6 Tiny",
                [new OcrPackFileEntry("PP-OCRv6_det_tiny.onnx", 1, OcrPackHashHelper.ComputeSha256Hex([1]), [new Uri("https://local.test/v6det")])],
                ShortLabel: "中英极速");
            OcrPackDescriptor v5Desc = new(
                "v5-mobile", "PP-OCRv5 Mobile",
                [
                    new OcrPackFileEntry("ch_PP-OCRv5_det_mobile.onnx", v5Det.Length, OcrPackHashHelper.ComputeSha256Hex(v5Det), [new Uri("https://local.test/v5det")]),
                    new OcrPackFileEntry("ch_PP-OCRv5_rec_mobile.onnx", v5Rec.Length, OcrPackHashHelper.ComputeSha256Hex(v5Rec), [new Uri("https://local.test/v5rec")]),
                    new OcrPackFileEntry("ppocrv5_dict.txt", v5Dict.Length, OcrPackHashHelper.ComputeSha256Hex(v5Dict), [new Uri("https://local.test/v5dict")])
                ],
                ModelPreset: OcrModelPreset.PPOCRv5,
                Languages: "zh-Hans,zh-Hant,ja,en",
                DetModelFileName: "ch_PP-OCRv5_det_mobile.onnx",
                RecModelFileName: "ch_PP-OCRv5_rec_mobile.onnx",
                DictFileName: "ppocrv5_dict.txt",
                ShortLabel: "中日英繁");

            OcrPackCatalogDescriptor catalog = new(runtimeDesc, [v6Desc, v5Desc]);
            OcrPackLocator locator = OcrPackLocator.CreateForRoot(Path.Combine(tempDir, "ocr-packs"), catalog.OfficialPacks);
            Directory.CreateDirectory(locator.RuntimeDirectory);
            await File.WriteAllBytesAsync(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.OnnxRuntimeFileName), runtimeDll);
            await File.WriteAllBytesAsync(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.ClsModelFileName), clsOnnx);

            Dictionary<string, byte[]> httpMap = new(StringComparer.OrdinalIgnoreCase)
            {
                ["https://local.test/v5det"] = v5Det,
                ["https://local.test/v5rec"] = v5Rec,
                ["https://local.test/v5dict"] = v5Dict
            };
            using HttpClient httpClient = new(new MapHttpHandler(httpMap));
            OcrPackManager manager = new(catalog, locator, httpClient);
            using OcrEngineRouter router = new(
                new StubOcrService(() => true, "system"),
                new StubOcrService(() => locator.InspectPack("v5-mobile").IsReady, "onnx"),
                OcrEngineMode.Auto);

            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: _ => { },
                persistActivePackId: packId =>
                {
                    currentConfig = (currentConfig with { Ocr = (currentConfig.Ocr with { ActivePackId = packId }).Normalize() }).Normalize();
                    store.Save(currentConfig);
                });

            await controller.StartDownloadOrRepairAsync("v5-mobile").WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(locator.InspectPack("v5-mobile").IsReady);
            Assert.Equal("v5-mobile", router.ActivePackId);
            Assert.Equal("v5-mobile", store.Load().Config.Ocr.ActivePackId);
            Assert.Equal("状态：高精度已就绪（PP-OCRv5 Mobile · 中日英繁）", controller.BuildTrayMenuItem().Children[0].Text);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static void SeedRuntime(OcrPackLocator locator)
    {
        Directory.CreateDirectory(locator.RuntimeDirectory);
        File.WriteAllBytes(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.OnnxRuntimeFileName), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(locator.RuntimeDirectory, OcrPackLocator.ClsModelFileName), [4, 5, 6]);
    }

    private static void SeedV6Tiny(OcrPackLocator locator)
    {
        string dir = locator.GetPackDirectory("v6-tiny");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, OcrPackCatalog.V6TinyDetFileName), [1]);
        File.WriteAllBytes(Path.Combine(dir, OcrPackCatalog.V6TinyRecFileName), [2]);
        File.WriteAllText(Path.Combine(dir, OcrPackCatalog.V6TinyDictFileName), "a\n");
    }

    private static void SeedV5Mobile(OcrPackLocator locator)
    {
        string dir = locator.GetPackDirectory("v5-mobile");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, OcrPackCatalog.V5MobileDetFileName), [1]);
        File.WriteAllBytes(Path.Combine(dir, OcrPackCatalog.V5MobileRecFileName), [2]);
        File.WriteAllText(Path.Combine(dir, OcrPackCatalog.V5MobileDictFileName), "あ\n");
    }

    private static void SeedCustomKoreanPack(OcrPackLocator locator)
    {
        string dir = Path.Combine(locator.PacksCollectionDirectory, "ko-dir");
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            Path.Combine(dir, "pack.json"),
            """
            {
              "id": "ko-custom",
              "displayName": "Korean Custom",
              "languages": "ko,en",
              "preset": "PPOCRv5",
              "detFile": "det.onnx",
              "recFile": "rec.onnx",
              "dictFile": "dict.txt"
            }
            """);
        File.WriteAllBytes(Path.Combine(dir, "det.onnx"), [1]);
        File.WriteAllBytes(Path.Combine(dir, "rec.onnx"), [2]);
        File.WriteAllText(Path.Combine(dir, "dict.txt"), "한\n");
    }

    private sealed class StubOcrService(Func<bool> isAvailable, string text) : IOcrService
    {
        public OcrAvailability GetAvailability() => new(isAvailable(), isAvailable() ? "zh-Hans" : null);

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            PixelRect rect = new(0, 0, image.Width, image.Height);
            return Task.FromResult(OcrRecognitionResult.Success("zh-Hans", [new OcrLine(text, [new OcrWord(text, rect)], rect)]));
        }
    }

    private sealed class NotFoundHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private sealed class MapHttpHandler(Dictionary<string, byte[]> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (responses.TryGetValue(url, out byte[]? payload))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
