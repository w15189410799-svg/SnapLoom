using System.IO;
using System.Net;
using System.Net.Http;
using ScreenshotApp.App.Windows.Ocr;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Ocr;

public sealed class OcrTrayControllerReviewRegressionTests
{
    [Fact]
    public async Task ImportFromDialog_DispatchesAsyncOutOfTrayMenuBlocksReentrancyAndTransitionsAtomically()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string packDir = Path.Combine(tempDir, "ocr-packs", OcrPackLocator.DefaultPackId);
            string localSourceDir = Path.Combine(tempDir, "local-source");
            OcrPackLocator locator = new(packDir);
            OcrPackDescriptor manifest = CreateFiveFileManifest(localSourceDir);

            using OcrEngineRouter router = new(
                new StubOcrService(() => true, "system"),
                new StubOcrService(() => locator.Inspect().IsReady, "onnx"),
                OcrEngineMode.Auto);

            CountingHttpHandler httpHandler = new();
            using HttpClient httpClient = new(httpHandler);
            OcrPackManager manager = new(manifest, locator, httpClient);
            List<(string Title, string Message, TrayBalloonIcon Icon)> balloons = [];

            Queue<Action> uiDispatchQueue = new();
            int pickerCalls = 0;
            string? nextPickedDirectory = null;
            Action? duringPickerAssertion = null;

            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: _ => { },
                isSystemChineseOnlyProvider: () => false,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)),
                pickLocalDirectory: () =>
                {
                    pickerCalls++;
                    duringPickerAssertion?.Invoke();
                    return nextPickedDirectory;
                },
                dispatchToUi: action =>
                {
                    uiDispatchQueue.Enqueue(action);
                    return true;
                });

            // 1. 点击托盘菜单「管理 / 下载语言包 -> 从本地目录导入...」：必须异步派发而非在菜单回调栈内同步弹窗
            TrayMenuItem initialMenu = controller.BuildTrayMenuItem();
            TrayMenuItem manageMenu = Assert.Single(initialMenu.Children, i => i.Text == OcrTrayController.ManagePacksSubMenuTitle);
            TrayMenuItem importItem = Assert.Single(manageMenu.Children, i => i.Text.Contains("从本地目录导入...", StringComparison.Ordinal));
            importItem.OnClick!.Invoke();

            Assert.Equal(0, pickerCalls);
            Assert.Single(uiDispatchQueue);
            Assert.Equal(OcrPackActivityKind.SelectingDirectory, controller.CurrentActivity);

            // 派发前占位态：托盘菜单呈忙碌态，禁止再次导入或并发下载
            TrayMenuItem selectingMenu = controller.BuildTrayMenuItem();
            Assert.Contains("正在选择本地离线包目录", selectingMenu.Children[0].Text, StringComparison.Ordinal);
            Assert.DoesNotContain(selectingMenu.Children, i => i.Text == OcrTrayController.ManagePacksSubMenuTitle);
            Assert.True(controller.StartImportFromDialogAsync().IsCompletedSuccessfully);
            Assert.True(controller.StartDownloadOrRepairAsync().IsCompletedSuccessfully);
            Assert.Single(uiDispatchQueue);
            Assert.Equal(0, httpHandler.CallCount);

            // 2. 模拟 UI 线程执行弹窗期间（模态消息泵内）：重复导入与并发下载均被重入守卫拦截；取消后释放占位态
            nextPickedDirectory = null;
            duringPickerAssertion = () =>
            {
                Assert.Equal(OcrPackActivityKind.SelectingDirectory, controller.CurrentActivity);
                Assert.True(controller.StartImportFromDialogAsync().IsCompletedSuccessfully);
                Assert.True(controller.StartDownloadOrRepairAsync().IsCompletedSuccessfully);
                Assert.Equal(0, httpHandler.CallCount);
            };
            uiDispatchQueue.Dequeue().Invoke();

            Assert.Equal(1, pickerCalls);
            Assert.Equal(OcrPackActivityKind.None, controller.CurrentActivity);
            Assert.False(locator.Inspect().IsReady);

            // 3. 再次导入并选择有效本地目录：无缝从 SelectingDirectory 切入 Importing 并原子安装成功
            nextPickedDirectory = localSourceDir;
            duringPickerAssertion = null;
            Task importTask = controller.StartImportFromDialogAsync();
            Assert.Equal(OcrPackActivityKind.SelectingDirectory, controller.CurrentActivity);
            Assert.Single(uiDispatchQueue);
            uiDispatchQueue.Dequeue().Invoke();

            await importTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, pickerCalls);
            Assert.Equal(OcrPackActivityKind.None, controller.CurrentActivity);
            Assert.True(locator.Inspect().IsReady);
            Assert.Equal(0, httpHandler.CallCount);
            Assert.Contains(balloons, b => b.Title.Contains("高精度离线包导入完成", StringComparison.Ordinal));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task Uninstall_FromHighAccuracyOnnxMode_AutoSwitchesToAutoPersistsAndFallsBackToSystemOcr()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);
            object persistLock = new();
            AppConfig currentConfig = AppConfig.CreateDefault() with
            {
                Ocr = new OcrPreferences { EngineMode = OcrEngineMode.HighAccuracyOnnx }
            };
            store.Save(currentConfig);

            string packDir = Path.Combine(tempDir, "ocr-packs", OcrPackLocator.DefaultPackId);
            OcrPackLocator locator = new(packDir);
            OcrPackDescriptor manifest = CreateFiveFileManifest(packDir);
            Assert.True(locator.Inspect().IsReady);

            using OcrEngineRouter router = new(
                new StubOcrService(() => true, "system-fallback"),
                new StubOcrService(() => locator.Inspect().IsReady, "onnx"),
                OcrEngineMode.HighAccuracyOnnx);

            using HttpClient httpClient = new(new CountingHttpHandler());
            OcrPackManager manager = new(manifest, locator, httpClient);
            List<(string Title, string Message, TrayBalloonIcon Icon)> balloons = [];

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
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)));

            await controller.StartUninstallAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(locator.Inspect().IsReady);
            Assert.Equal(OcrEngineMode.Auto, router.Mode);
            Assert.Equal(OcrEngineMode.Auto, store.Load().Config.Ocr.EngineMode);

            // 卸载后真实路由必须回退至系统内置 OCR，与托盘气泡文案完全一致。
            OcrRecognitionResult afterUninstall = await router.RecognizeAsync(new OcrImageInput(4, 4, 16, new byte[64]));
            Assert.Equal(OcrStatus.Success, afterUninstall.Status);
            Assert.Equal("system-fallback", afterUninstall.Lines[0].Text);

            var uninstallBalloon = Assert.Single(balloons, b => b.Title == "已卸载高精度离线包");
            Assert.Contains("自动", uninstallBalloon.Message, StringComparison.Ordinal);
            Assert.Contains("系统内置 OCR", uninstallBalloon.Message, StringComparison.Ordinal);

            // 若原本处于 SystemWinRt 模式卸载，保持 SystemWinRt 不被意外改写。
            _ = CreateFiveFileManifest(packDir);
            router.Mode = OcrEngineMode.SystemWinRt;
            currentConfig = currentConfig with { Ocr = new OcrPreferences { EngineMode = OcrEngineMode.SystemWinRt } };
            store.Save(currentConfig);

            await controller.StartUninstallAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(OcrEngineMode.SystemWinRt, router.Mode);
            Assert.Equal(OcrEngineMode.SystemWinRt, store.Load().Config.Ocr.EngineMode);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static OcrPackDescriptor CreateFiveFileManifest(string writeFilesDirectory)
    {
        Directory.CreateDirectory(writeFilesDirectory);
        string[] names =
        [
            OcrPackLocator.OnnxRuntimeFileName,
            OcrPackLocator.DetModelFileName,
            OcrPackLocator.RecModelFileName,
            OcrPackLocator.DictFileName,
            OcrPackLocator.ClsModelFileName
        ];

        List<OcrPackFileEntry> entries = [];
        for (int i = 0; i < names.Length; i++)
        {
            byte[] payload = [(byte)(i + 1), (byte)(i + 11), (byte)(i + 21), (byte)(i + 31)];
            File.WriteAllBytes(Path.Combine(writeFilesDirectory, names[i]), payload);
            entries.Add(new OcrPackFileEntry(
                names[i],
                payload.Length,
                OcrPackHashHelper.ComputeSha256Hex(payload),
                [new Uri($"https://local.test/{names[i]}")]));
        }

        return new OcrPackDescriptor("v6-tiny", "PP-OCRv6 Tiny", entries);
    }

    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_OcrReviewFix_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) { Directory.Delete(path, recursive: true); } }
        catch { }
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

    private sealed class CountingHttpHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
